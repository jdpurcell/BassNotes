using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using Aprillz.MewUI.Platform;
using Aprillz.MewUI.Rendering;
using Aprillz.MewUI.Resources;

namespace BassNotes;

sealed class MainWindow : Window {
	private const string Instructions = "Click to seek · Drag to select · Space play/pause · Esc stop · ←/→ jump · Enter add to tab";
	private static readonly PathGeometry PlayGeometry = PathGeometry.Parse("M 1,0 L 13,7 L 1,14 Z");
	private static readonly PathGeometry PauseGeometry = PathGeometry.Parse("M 1,0 H 5 V 14 H 1 Z M 9,0 H 13 V 14 H 9 Z");
	private static readonly PathGeometry StopGeometry = PathGeometry.Parse("M 1,1 H 13 V 13 H 1 Z");
	private readonly Waveform waveform = new();
	private readonly Waveform backingWaveform = new() { ShowRuler = false, IsVisible = false };
	private readonly Grid waveforms = new() { AutoIndexing = false, ClipToBounds = true, Spacing = 2 };
	private readonly Button openBacking = new Button().Content("Open…").Disable();
	private readonly TextBlock backingFilename = Label("No backing track loaded", 16);
	private readonly RadioButton hearBass = new RadioButton().Content("Bass stem").GroupName("listen").IsChecked(true);
	private readonly RadioButton hearBacking = new RadioButton().Content("Backing track").GroupName("listen").Disable();
	private bool playBacking;
	private readonly BassTab tab = new() { Height = 98, MinWidth = 145 };
	private int octave;
	private readonly TabTimeline tabTimeline = new();
	private readonly Button addToTab = new Button().Content("Add to Tab").Disable();
	private readonly TextBlock saveStatus = Label("", 12);
	private TabDocument? tabDocument;
	private readonly TextBlock tabStatus = Label("Outside the tab range", 12);
	private readonly Slider scroll = new() { Minimum = 0, Maximum = 0, IsEnabled = false };
	private readonly TextBlock filename = Label("No bass stem loaded", 16);
	private readonly TextBlock time = Label("00:00.000 / 00:00.000", 18, true);
	private readonly TextBlock selection = Label("Selection  —", 12, true);
	private readonly TextBlock note = Label("—", 39);
	private readonly TextBlock pitchDetails = Label("Drag across a single note to identify it.", 13);
	private readonly TextBlock status = Label(Instructions, 12);
	private readonly Button open = new Button().Content("Open…");
	private readonly PathShape playIcon = new() {
		Data = PlayGeometry,
		Width = 14, Height = 14,
		HorizontalAlignment = HorizontalAlignment.Center,
		VerticalAlignment = VerticalAlignment.Center
	};
	private readonly PathShape stopIcon = new() {
		Data = StopGeometry,
		Width = 14, Height = 14,
		HorizontalAlignment = HorizontalAlignment.Center,
		VerticalAlignment = VerticalAlignment.Center
	};
	private readonly Button play = new() { MinWidth = 40 };
	private readonly Button stop = new() { MinWidth = 40 };
	private readonly CheckBox loop = new CheckBox().Content("Loop");
	private readonly CheckBox centerPlayback = new CheckBox().Content("Center playback").IsChecked(false);
	private readonly ComboBox jump = new ComboBox().Items(["1", "2", "3", "4", "5"]).SelectedIndex(2).MinWidth(58);
	private readonly Button zoomIn = new Button().Content("+");
	private readonly Button zoomOut = new Button().Content("−");
	private readonly Button fit = new Button().Content("Fit");
	private readonly Command openCommand = new("bassnotes.file.open", "_Open…");
	private readonly Command newWindowCommand = new("bassnotes.file.newWindow", "_New Window");
	private readonly Command quitCommand = new("bassnotes.app.quit", "_Quit");
	private readonly DispatcherTimer timer = new(TimeSpan.FromMilliseconds(30));
	private readonly CancellationTokenSource lifetime = new();
	private CancellationTokenSource? analysis;
	private Playback? playback;
	private Pitch? detectedPitch;
	private bool loading;
	private bool playing;
	private bool paused;
	private bool resumeAfterWaveformClick;
	private double playbackEnd;
	private double anchor;
	private readonly AxisLocker scrollAxis = new();
	private ModifierKeys scrollModifiers;

	public MainWindow(string? initialPath = null) {
		Title = "BassNotes";
		Icon = IconSource.FromResource<MainWindow>("BassNotes.assets.App.ico");
		WindowSize = WindowSize.Resizable(950, 900, minWidth: 820, minHeight: 800);
		StartupLocation = WindowStartupLocation.CenterScreen;
		Background = Palette.Background;
		Padding = new Thickness(16, 8, 16, 12);

		play.Content = playIcon;
		stop.Content = stopIcon;

		filename.Foreground = Palette.Muted;
		filename.TextTrimming = TextTrimming.CharacterEllipsis;
		filename.VerticalAlignment = VerticalAlignment.Center;
		var fileHeader = new Grid { AutoIndexing = false, Spacing = 10 }.Columns("Auto,*");
		Put(fileHeader, open, 0, 0);
		Put(fileHeader, filename, 0, 1);
		time.VerticalAlignment = VerticalAlignment.Center;
		selection.Foreground = Palette.Muted;
		status.Foreground = Palette.Muted;
		status.TextTrimming = TextTrimming.CharacterEllipsis;

		backingFilename.Foreground = Palette.Muted;
		backingFilename.TextTrimming = TextTrimming.CharacterEllipsis;
		backingFilename.VerticalAlignment = VerticalAlignment.Center;
		var backingHeader = new Grid { AutoIndexing = false, Spacing = 10 }.Columns("Auto,*");
		Put(backingHeader, openBacking, 0, 0);
		Put(backingHeader, backingFilename, 0, 1);
		var fileHeaders = new StackPanel().Spacing(8).Children(fileHeader, backingHeader);
		open.ToolTip("Open bass stem");
		openBacking.ToolTip("Open backing track");

		var playbackChoice = Row(Label("Listen to", 12), hearBass, hearBacking, centerPlayback);
		centerPlayback.ToolTip("Scroll during playback to keep at least half the view ahead of the cursor");
		centerPlayback.CheckedChanged += isChecked => {
			if (playing && isChecked == true)
				FollowCursor();
		};
		hearBass.CheckedChanged += isChecked => { if (isChecked) SwitchPlaybackTrack(false); };
		hearBacking.CheckedChanged += isChecked => { if (isChecked) SwitchPlaybackTrack(true); };

		var transport = Row(play, stop, loop, Label("Jump (sec)", 12), jump);
		jump.ToolTip("Left/Right arrow jump distance in seconds");
		stop.ToolTip("Stop (Esc)");
		var zoom = Row(Label("Zoom", 12), zoomOut, zoomIn, fit);
		zoom.HorizontalAlignment = HorizontalAlignment.Right;
		var toolbar = new Grid { AutoIndexing = false }.Columns("Auto,*,Auto");
		Put(toolbar, transport, 0, 0);
		var clock = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center }.Children(time);
		Put(toolbar, clock, 0, 1);
		Put(toolbar, zoom, 0, 2);
		zoomIn.ToolTip("Zoom in around the selection or cursor");
		zoomOut.ToolTip("Zoom out");
		fit.ToolTip("Fit the entire track");

		note.Foreground = Palette.Accent;
		note.FontWeight = FontWeight.SemiBold;
		pitchDetails.Foreground = Palette.Muted;
		pitchDetails.TextWrapping = TextWrapping.Wrap;
		var tuner = new StackPanel().Spacing(2).Children(Label("Detected note", 14), note, pitchDetails);

		var octaveOptions = Row(Label("Octave", 12));
		for (int value = -2; value <= 2; value++) {
			int selectedOctave = value;
			var option = new RadioButton()
				.Content(value.ToString("+0;-0;0"))
				.GroupName("octave")
				.IsChecked(value == 0);
			option.VerticalAlignment = VerticalAlignment.Center;
			option.CheckedChanged += isChecked => {
				if (isChecked) {
					octave = selectedOctave;
					UpdateTab();
				}
			};
			octaveOptions.Add(option);
		}
		tab.StringClicked += SelectTabString;
		tab.CanPlayString = stringIndex => detectedPitch?.GetFret(octave * 12, stringIndex) is not null;
		tabStatus.Foreground = Palette.Muted;
		tabStatus.IsVisible = false;
		var tablature = new StackPanel().Spacing(4).Children(octaveOptions, tab, tabStatus, addToTab);
		var results = new Grid { AutoIndexing = false, Spacing = 24 }.Columns("*,*");
		Put(results, tuner, 0, 0);
		Put(results, tablature, 0, 1);

		var main = new Grid {
			AutoIndexing = false,
			Spacing = 8
		}.Rows("Auto,Auto,*,Auto,Auto,Auto,Auto,Auto,Auto");
		Put(main, fileHeaders, 0);
		Put(main, new StackPanel().Spacing(6).Children(toolbar, playbackChoice), 1);

		waveforms.Rows("*,Auto");
		Put(waveforms, waveform, 0);
		Put(waveforms, backingWaveform, 1);
		Put(main, waveforms, 2);
		Put(main, tabTimeline, 3);
		Put(main, scroll, 4);
		Put(main, selection, 5);
		Put(main, new Border {
			Background = Palette.Panel,
			CornerRadius = 8,
			Padding = new Thickness(15, 11),
			Child = results
		}, 6);
		saveStatus.Foreground = Palette.Muted;
		saveStatus.TextWrapping = TextWrapping.Wrap;
		saveStatus.IsVisible = false;
		Put(main, saveStatus, 7);
		Put(main, status, 8);

		Commands.Register(openCommand, () => _ = OpenFile(), () => !loading);
		Commands.Register(newWindowCommand, () => new MainWindow().Show());
		InputMap.Map(openCommand, new KeyGesture(Key.O, ModifierKeys.Primary));
		InputMap.Map(newWindowCommand, new KeyGesture(Key.N, ModifierKeys.Primary));
		if (OperatingSystem.IsMacOS()) {
			Commands.Register(quitCommand, MacMenu.Quit);
			InputMap.Map(quitCommand, new KeyGesture(Key.Q, ModifierKeys.Meta));
		}
		Content = main;

		addToTab.Click += AddToTab;
		addToTab.ToolTip("Add the selected fingering to the timeline (Enter)");
		tabTimeline.RemoveRequested += RemoveTabNote;
		tabTimeline.StringChangeRequested += ChangeSavedTabString;
		AllowDrop = true;
		DragOver += e => e.Accepted = false;
		AllowAudioDrop(fileHeader, backing: false);
		AllowAudioDrop(waveform, backing: false);
		AllowAudioDrop(backingHeader, backing: true);
		AllowAudioDrop(backingWaveform, backing: true);
		open.Click += () => _ = OpenFile();
		openBacking.Click += () => _ = OpenFile(true);
		play.Click += TogglePlayback;
		stop.Click += StopPlayback;
		zoomIn.Click += () => Zoom(0.5);
		zoomOut.Click += () => Zoom(2);
		fit.Click += FitTrack;
		scroll.ValueChanged += value => {
			waveform.ViewStart = value;
			waveform.InvalidateVisual();
			SyncTabTimeline();
		};
		backingWaveform.GestureStarted += BeginWaveformGesture;
		backingWaveform.Gesture += SeekOrSelect;
		backingWaveform.GestureCompleted += CompleteWaveformGesture;
		backingWaveform.MouseWheel += e => OnTimelineWheelChanged(backingWaveform, e);
		waveform.GestureStarted += BeginWaveformGesture;
		waveform.Gesture += SeekOrSelect;
		waveform.GestureCompleted += CompleteWaveformGesture;
		waveform.MouseWheel += e => OnTimelineWheelChanged(waveform, e);
		tabTimeline.MouseWheel += e => OnTimelineWheelChanged(tabTimeline, e);
		PreviewKeyDown += OnTransportKeyDown;
		timer.Tick += UpdatePlayback;
		if (initialPath is not null)
			Loaded += () => _ = LoadFile(initialPath);
		Closed += OnWindowClosed;
		UpdateButtons();
	}

	private static TextBlock Label(string value, double size, bool mono = false) {
		var label = new TextBlock { Text = value, FontSize = size };
		if (mono)
			label.FontFamily = Palette.MonoFont;
		return label;
	}

	private static StackPanel Row(params FrameworkElement[] children) {
		var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center };
		foreach (var child in children) {
			child.VerticalAlignment = VerticalAlignment.Center;
			row.Add(child);
		}
		return row;
	}

	private static void Put(Grid grid, Element element, int row, int column = 0) {
		Grid.SetRow(element, row);
		Grid.SetColumn(element, column);
		grid.Add(element);
	}

	private void SetBackingVisible(bool visible) {
		backingWaveform.IsVisible = visible;
		waveforms.RowDefinitions[1].Height = visible ? GridLength.Star : GridLength.Auto;
	}

	private void AllowAudioDrop(UIElement target, bool backing) {
		string? AcceptAudioFile(DragEventArgs e) {
			if (loading || (backing && waveform.Track is null) ||
				(e.AllowedEffects & DragDropEffects.Copy) == 0 ||
				!e.Data.TryGetData(DataFormats.StorageItems, out var paths) || paths.Count != 1)
				return null;

			string extension = Path.GetExtension(paths[0]);
			if (!extension.Equals(".wav", StringComparison.OrdinalIgnoreCase) &&
				!extension.Equals(".flac", StringComparison.OrdinalIgnoreCase))
				return null;

			e.Accepted = true;
			e.Effect = DragDropEffects.Copy;
			return paths[0];
		}

		target.AllowDrop = true;
		target.DragOver += e => AcceptAudioFile(e);
		target.Drop += async e => {
			if (AcceptAudioFile(e) is { } path)
				await (backing ? LoadBackingFile(path) : LoadFile(path));
		};
	}

	private async Task OpenFile(bool backing = false) {
		if (loading || (backing && waveform.Track is null))
			return;
		loading = true;
		UpdateButtons();
		try {
			var path = await FileDialog.OpenFileAsync(new OpenFileDialogOptions {
				Owner = this,
				Title = backing ? "Open Backing Track" : "Open Bass Stem",
				PreferNative = true,
				Filters = [new FileFilter("WAV or FLAC audio", "*.wav", "*.flac")]
			}, lifetime.Token);
			if (path is not null) {
				if (backing)
					await LoadBackingFile(path);
				else
					await LoadFile(path);
			}
		}
		catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
		catch (Exception ex) when (!lifetime.IsCancellationRequested) {
			status.Text = ex.Message;
		}
		finally {
			loading = false;
			UpdateButtons();
		}
	}

	private async Task LoadFile(string path) {
		StopPlayback();
		analysis?.Cancel();
		loading = true;
		UpdateButtons();
		status.Text = $"Loading {Path.GetFileName(path)}…";
		try {
			var track = await Task.Run(() => AudioTrack.Load(path, lifetime.Token));
			if (lifetime.IsCancellationRequested)
				return;

			analysis?.Cancel();
			backingWaveform.Track = null;
			SetBackingVisible(false);
			backingFilename.Text = "No backing track loaded";
			playBacking = false;
			hearBass.IsChecked = true;
			waveform.Track = track;
			waveform.Selection = null;
			waveform.CursorTime = anchor = 0;
			tabDocument?.Dispose();
			tabDocument = null;
			try {
				tabDocument = new TabDocument(path, track.Duration);
				SetSaveStatus(tabDocument.IsReadOnly ? "Tab is read-only. Another window may be editing it, or the folder is not writable." : null);
			}
			catch (Exception ex) {
				SetSaveStatus($"Could not load tab file. {ex.Message}");
			}
			tabTimeline.IsReadOnly = tabDocument?.IsReadOnly != false;
			tabTimeline.SetNotes(tabDocument?.Notes ?? []);
			filename.Text = track.Name;
			Title = $"BassNotes — {track.Name}";
			FitTrack();
			ShowPitch(null, "Drag across a single note to identify it.");
			status.Text = Instructions;
			RefreshWaveform();
			if (tabDocument?.IsReadOnly == true)
				await ShowReadOnlyWarning();
		}
		catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
		catch (Exception ex) {
			status.Text = $"Could not open file. {ex.Message}";
		}
		finally {
			loading = false;
			UpdateButtons();
		}
	}

	private async Task LoadBackingFile(string path) {
		if (waveform.Track is not { } bass)
			return;
		PausePlayback();
		loading = true;
		UpdateButtons();
		status.Text = $"Loading backing track {Path.GetFileName(path)}…";
		try {
			var track = await Task.Run(() =>
				AudioTrack.Load(path, lifetime.Token, durationReferenceTrack: bass));
			if (lifetime.IsCancellationRequested)
				return;
			backingWaveform.Track = track;
			SetBackingVisible(true);
			backingFilename.Text = track.Name;
			status.Text = Instructions;
			RefreshWaveform();
		}
		catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
		catch (Exception ex) {
			status.Text = $"Could not open backing track. {ex.Message}";
		}
		finally {
			loading = false;
			UpdateButtons();
		}
	}

	private void SwitchPlaybackTrack(bool backing) {
		// The newly checked radio can fire before the previous radio is unchecked.
		playBacking = backing;
		bool resume = playing;
		PausePlayback();
		if (resume)
			TogglePlayback();
	}

	private void BeginWaveformGesture() {
		scrollAxis.Reset();
		resumeAfterWaveformClick = playing;
		SuspendPlayback();
	}

	private void SeekOrSelect(double start, double? end) {
		paused = false;
		analysis?.Cancel();
		waveform.Selection = end is double other && other != start
			? (Math.Min(start, other), Math.Max(start, other)) : null;
		anchor = waveform.Selection?.Start ?? start;
		waveform.CursorTime = anchor;
		ShowPitch(null, waveform.Selection is null ? "Drag across a single note to identify it." : "Release to identify the note.");
		RefreshWaveform();
	}

	private void CompleteWaveformGesture(bool isClick) {
		bool resume = resumeAfterWaveformClick && isClick;
		resumeAfterWaveformClick = false;
		if (resume && waveform.Track is { } track && anchor < track.Duration)
			TogglePlayback();
		else {
			if (!playing)
				ReleasePlayback();
			AnalyzeSelection();
		}
	}

	private async void AnalyzeSelection() {
		if (waveform.Track is not { } track || waveform.Selection is not { } range)
			return;
		if (range.End - range.Start < PitchDetector.MinimumDuration) {
			ShowPitch(null, "Select at least 75 ms of a note.");
			return;
		}

		using var cancellation = new CancellationTokenSource();
		analysis = cancellation;
		ShowPitch(null, "Identifying note…");
		try {
			int start = (int)Math.Round(range.Start * track.Rate);
			int end = Math.Min(track.Samples.Length, (int)Math.Round(range.End * track.Rate));
			var result = await Task.Run(() => PitchDetector.Detect(track.Samples, track.Rate, start, end, cancellation.Token));
			if (!cancellation.IsCancellationRequested)
				ShowPitch(result, "No steady pitch detected.");
		}
		catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
		finally {
			if (analysis == cancellation)
				analysis = null;
		}
	}

	private void ShowPitch(Pitch? result, string empty) {
		detectedPitch = result;
		note.Text = result?.Note ?? "—";
		pitchDetails.Text = result is Pitch p
			? $"{p.Cents:+0.0;-0.0;0.0} cents  ·  {p.Frequency:0.00} Hz"
			: empty;
		UpdateTab();
	}

	private void UpdateTab() {
		int semitones = octave * 12;
		tab.Fingering = detectedPitch?.GetFingering(semitones);
		tabStatus.IsVisible = detectedPitch is not null && tab.Fingering is null;
		tab.RefreshCursor();
		tab.InvalidateVisual();
		UpdateAddToTab();
	}

	private void SelectTabString(int stringIndex) {
		int semitones = octave * 12;
		if (detectedPitch?.GetFret(semitones, stringIndex) is not int fret)
			return;
		tab.Fingering = (stringIndex, fret);
		tab.InvalidateVisual();
		UpdateAddToTab();
	}

	private Task ShowReadOnlyWarning() =>
		MessageBox.NotifyAsync(
			"Tab is read-only",
			icon: PromptIconKind.Warning,
			detail: "This tab could not be locked for editing. Another BassNotes window may have it open, or the folder may not be writable. You can view the saved notes and use playback. Reopen the audio after closing the editing window to edit its tab.",
			owner: this);

	private void SyncTabTimeline() {
		tabTimeline.SetViewport(waveform.ViewStart, waveform.ViewLength, waveform.CursorTime);
		backingWaveform.ViewStart = waveform.ViewStart;
		backingWaveform.ViewLength = waveform.ViewLength;
		backingWaveform.CursorTime = waveform.CursorTime;
		backingWaveform.Selection = waveform.Selection;
		backingWaveform.InvalidateVisual();
	}

	private void UpdateAddToTab() =>
		addToTab.IsEnabled = !loading && tabDocument is { IsReadOnly: false } && detectedPitch is not null &&
							 waveform.Selection is not null && tab.Fingering is not null;

	private void SetSaveStatus(string? message) {
		saveStatus.Text = message ?? string.Empty;
		saveStatus.IsVisible = message is not null;
	}

	private void AddToTab() {
		if (!addToTab.IsEnabled || tabDocument is null || detectedPitch is not Pitch pitch ||
			waveform.Selection is not { } range || tab.Fingering is not { } fingering)
			return;
		try {
			tabDocument.Add(new TabNote(Guid.NewGuid(), range.Start, range.End,
				fingering.String, fingering.Fret, pitch.Midi + octave * 12));
			tabTimeline.SetNotes(tabDocument.Notes);
			SetSaveStatus(null);
		}
		catch (Exception ex) {
			SetSaveStatus($"Could not save tab. {ex.Message} The note was not added.");
		}
	}

	private void RemoveTabNote(Guid id) {
		if (loading || tabDocument is not { IsReadOnly: false })
			return;
		try {
			tabDocument.Remove(id);
			tabTimeline.SetNotes(tabDocument.Notes);
			SetSaveStatus(null);
		}
		catch (Exception ex) {
			SetSaveStatus($"Could not save tab. {ex.Message} The note was not removed.");
		}
	}

	private void ChangeSavedTabString(Guid id, int stringIndex) {
		if (loading || tabDocument is not { IsReadOnly: false })
			return;
		try {
			tabDocument.ChangeString(id, stringIndex);
			tabTimeline.SetNotes(tabDocument.Notes);
			SetSaveStatus(null);
		}
		catch (Exception ex) {
			SetSaveStatus($"Could not save tab. {ex.Message} The fingering was not changed.");
		}
	}

	private void TogglePlayback() {
		resumeAfterWaveformClick = false;
		if (loading || waveform.Track is not { } track)
			return;
		if (playing) {
			PausePlayback();
			return;
		}

		double end = waveform.Selection?.End ?? track.Duration;
		double start = paused ? waveform.CursorTime : anchor;
		if (start >= end)
			start = waveform.Selection?.Start ?? 0;
		try {
			StartPlayback(track, start, end);
		}
		catch (Exception ex) {
			status.Text = $"Playback failed. {ex.Message}";
		}
	}

	private void StartPlayback(AudioTrack track, double start, double end) {
		var audibleTrack = playBacking && backingWaveform.Track is { } backing ? backing : track;
		playback ??= Playback.Open(audibleTrack);
		playback.Play(start, end);
		playbackEnd = end;
		waveform.CursorTime = start;
		playing = true;
		paused = false;
		timer.Start();
		UpdateButtons();
		FollowCursor();
		RefreshWaveform();
	}

	private void ReleasePlayback() {
		playback?.Dispose();
		playback = null;
	}

	private void PausePlayback() {
		SuspendPlayback();
		ReleasePlayback();
	}

	// Keep the audio stream running across seeks to avoid a slow device restart.
	private void SuspendPlayback() {
		if (!playing)
			return;
		try {
			playback!.Pause();
			waveform.CursorTime = Math.Clamp(playback.Position, 0, playbackEnd);
		}
		catch (Exception ex) {
			status.Text = $"Playback failed. {ex.Message}";
		}
		EndPlayback(pausedAtCursor: true);
	}

	private void StopPlayback() {
		resumeAfterWaveformClick = false;
		PausePlayback();
		paused = false;
		waveform.CursorTime = anchor;
		FollowCursor();
		RefreshWaveform();
	}

	private void UpdatePlayback() {
		try {
			if (!playback!.IsPlaying) {
				double loopStart = waveform.Selection?.Start ?? 0;
				if (loop.IsChecked == true && waveform.Track is { } track &&
					track.FrameAt(loopStart) < track.FrameAt(playbackEnd))
				{
					StartPlayback(track, loopStart, playbackEnd);
					return;
				}

				waveform.CursorTime = playbackEnd;
				ReleasePlayback();
				EndPlayback(pausedAtCursor: false);
				return;
			}
			bool cursorWasVisible = waveform.CursorTime >= waveform.ViewStart &&
									waveform.CursorTime <= waveform.ViewStart + waveform.ViewLength;
			waveform.CursorTime = Math.Min(playback.Position, playbackEnd);
			if (cursorWasVisible || centerPlayback.IsChecked == true)
				FollowCursor();
			RefreshWaveform();
		}
		catch (Exception ex) {
			status.Text = $"Playback failed. {ex.Message}";
			ReleasePlayback();
			EndPlayback(pausedAtCursor: false);
		}
	}

	private void EndPlayback(bool pausedAtCursor) {
		timer.Stop();
		playing = false;
		paused = pausedAtCursor;
		UpdateButtons();
		RefreshWaveform();
	}

	private void FollowCursor() {
		if (playing && centerPlayback.IsChecked == true) {
			if (waveform.CursorTime < waveform.ViewStart)
				scroll.Value = Math.Clamp(waveform.CursorTime, 0, scroll.Maximum);
			else if (waveform.CursorTime > waveform.ViewStart + waveform.ViewLength / 2)
				scroll.Value = Math.Clamp(waveform.CursorTime - waveform.ViewLength / 2, 0, scroll.Maximum);
			return;
		}
		if (waveform.CursorTime < waveform.ViewStart || waveform.CursorTime > waveform.ViewStart + waveform.ViewLength)
			scroll.Value = Math.Clamp(waveform.CursorTime - waveform.ViewLength * 0.15, 0, scroll.Maximum);
	}

	private void FitTrack() {
		if (waveform.Track is { } track)
			SetViewport(0, track.Duration);
	}

	private void Zoom(double factor) {
		if (waveform.Track is null)
			return;
		double focus = waveform.Selection is { } range ? (range.Start + range.End) / 2 : waveform.CursorTime;
		Zoom(factor, focus, 0.5);
	}

	private void OnTimelineWheelChanged(UIElement surface, MouseWheelEventArgs e) {
		if (e.Handled || waveform.Track is null || surface.Bounds.Width <= 0 || e.Delta == default)
			return;

		if (scrollModifiers != e.Modifiers)
			scrollAxis.Reset();
		scrollModifiers = e.Modifiers;
		Vector delta = e.Delta;
		if (e.Modifiers == ModifierKeys.Shift && delta.X == 0)
			delta = new Vector(delta.Y, 0);
		delta = scrollAxis.Filter(delta);
		if (delta != default) {
			double pointerFraction = Math.Clamp(e.GetPosition(surface).X / surface.Bounds.Width, 0, 1);
			ScrollWaveform(delta, pointerFraction);
		}
		e.Handled = true;
	}

	private void ScrollWaveform(Vector delta, double pointerFraction) {
		if (delta.X != 0) {
			scroll.Value = Math.Clamp(waveform.ViewStart - delta.X * waveform.ViewLength * 0.10, 0, scroll.Maximum);
			return;
		}

		double focus = waveform.ViewStart + pointerFraction * waveform.ViewLength;
		Zoom(Math.Pow(1.25, -delta.Y), focus, pointerFraction);
	}

	private void Zoom(double factor, double focus, double focusFraction) {
		double duration = waveform.Track!.Duration;
		double length = Math.Clamp(waveform.ViewLength * factor, Math.Min(0.05, duration), duration);
		if (length != waveform.ViewLength)
			SetViewport(focus - length * focusFraction, length);
	}

	private void SetViewport(double start, double length) {
		waveform.ViewLength = length;
		scroll.Maximum = Math.Max(0, waveform.Track!.Duration - length);
		scroll.SmallChange = length * 0.1;
		scroll.LargeChange = length * 0.8;
		scroll.Value = Math.Clamp(start, 0, scroll.Maximum);
		waveform.ViewStart = scroll.Value;
		UpdateButtons();
		waveform.InvalidateVisual();
		SyncTabTimeline();
	}

	private void RefreshWaveform() {
		time.Text = $"{Palette.Timestamp(waveform.CursorTime)} / {Palette.Timestamp(waveform.Track?.Duration ?? 0)}";
		selection.Text = waveform.Selection is { } range
			? $"Selection  {Palette.Timestamp(range.Start)} – {Palette.Timestamp(range.End)}  ({Palette.Timestamp(range.End - range.Start)})"
			: "Selection  —";
		waveform.InvalidateVisual();
		SyncTabTimeline();
	}

	private void UpdateButtons() {
		UpdateAddToTab();
		bool loaded = waveform.Track is not null;
		open.IsEnabled = !loading;
		openBacking.IsEnabled = loaded && !loading;
		hearBass.IsEnabled = loaded && !loading;
		hearBacking.IsEnabled = backingWaveform.Track is not null && !loading;
		play.IsEnabled = loaded && !loading;
		playIcon.Data = playing ? PauseGeometry : PlayGeometry;
		play.ToolTip(playing ? "Pause (Space)" : "Play (Space)");
		stop.IsEnabled = loaded && !loading;
		var iconBrush = new SolidColorBrush(play.IsEnabled ? Theme.Palette.WindowText : Theme.Palette.DisabledText);
		playIcon.Fill = iconBrush;
		stopIcon.Fill = iconBrush;
		zoomIn.IsEnabled = loaded && waveform.ViewLength > 0.05;
		zoomOut.IsEnabled = fit.IsEnabled = scroll.IsEnabled = loaded && scroll.Maximum > 0;
	}

	private void OnTransportKeyDown(KeyEventArgs e) {
		if (e.Handled || e.Modifiers != ModifierKeys.None || !play.IsEnabled || jump.IsDropDownOpen)
			return;

		if (e.Key == Key.Enter) {
			if (addToTab.IsEnabled) {
				e.Handled = true;
				AddToTab();
			}
			return;
		}

		if (e.Key is not (Key.Space or Key.Left or Key.Right))
			return;
		e.Handled = true;
		if (e.Key == Key.Space)
			TogglePlayback();
		else
			JumpCursor(e.Key == Key.Right ? 1 : -1);
	}

	private void JumpCursor(int direction) {
		if (waveform.Track is not { } track)
			return;

		bool resume = playing;
		SuspendPlayback();
		double target = Math.Clamp(waveform.CursorTime + direction * (jump.SelectedIndex + 1), 0, track.Duration);
		SeekOrSelect(target, null);
		resumeAfterWaveformClick = false;
		FollowCursor();
		if (resume && target < track.Duration)
			TogglePlayback();
		else
			ReleasePlayback();
	}

	protected override void OnKeyDown(KeyEventArgs e) {
		base.OnKeyDown(e);
		if (e.Handled)
			return;
		if (e.Key == Key.Escape && e.Modifiers == ModifierKeys.None) {
			StopPlayback();
			e.Handled = true;
		}
	}

	private void OnWindowClosed() {
		lifetime.Cancel();
		analysis?.Cancel();
		timer.Stop();
		timer.Dispose();
		playback?.Dispose();
		tabDocument?.Dispose();
	}
}
