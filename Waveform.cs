using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using Aprillz.MewUI.Rendering;
using Aprillz.MewUI.Text;

namespace BassNotes;

static class Palette {
	public static readonly Color Background = Color.FromRgb(0x10, 0x16, 0x1F);
	public static readonly Color Panel = Color.FromRgb(0x1A, 0x24, 0x31);
	public static readonly Color Grid = Color.FromRgb(0x32, 0x42, 0x54);
	public static readonly Color Muted = Color.FromRgb(0xA4, 0xB5, 0xC8);
	public static readonly Color Accent = Color.FromRgb(0x60, 0xE0, 0xCC);
	public static readonly Color Selection = Color.FromRgb(0x30, 0x4A, 0x5B);
	public static readonly Color Cursor = Color.FromRgb(0xFF, 0xD1, 0x90);
	public static readonly string MonoFont = OperatingSystem.IsMacOS() ? "Menlo" : "Consolas";

	public static ITextLayout LayoutText(IGraphicsFactory factory, string value, double size, uint dpi, bool mono = false) =>
		factory.TextEngine.GetOrCreateLayout(
			new TextLayoutRequest {
				Text = value.AsMemory(),
				Dpi = dpi,
				DefaultStyle = new TextRunStyle(mono ? MonoFont : ThemeManager.DefaultMetrics.FontFamily, size)
			},
			TextLayoutCachePolicy.Content);

	public static void DrawText(IGraphicsFactory factory, IGraphicsContext context, string value, double size, Color color, Point origin, uint dpi, bool mono = false) {
		var layout = LayoutText(factory, value, size, dpi, mono);
		var options = new TextDrawOptions(color);
		context.Text.Draw(layout, origin, in options);
	}

	public static void DrawCenteredText(IGraphicsFactory factory, IGraphicsContext context, string value, double size, Color color, Point center, uint dpi, bool mono = false) {
		var layout = LayoutText(factory, value, size, dpi, mono);
		var options = new TextDrawOptions(color);
		var origin = new Point(center.X - layout.MeasuredSize.Width / 2, center.Y - layout.ContentHeight / 2);
		context.Text.Draw(layout, origin, in options);
	}

	public static string Timestamp(double seconds) {
		long ms = (long)Math.Round(Math.Max(0, seconds) * 1000);
		return $"{ms / 60000:00}:{ms / 1000 % 60:00}.{ms % 1000:000}";
	}
}

sealed class Waveform : Control {
	private const double RulerHeight = 30;
	public bool ShowRuler { get; set; } = true;
	private Point? press;
	private bool dragged;
	public AudioTrack? Track { get; set; }
	public double ViewStart { get; set; }
	public double ViewLength { get; set; }
	public double CursorTime { get; set; }
	public (double Start, double End)? Selection { get; set; }
	public event Action? GestureStarted;
	public event Action<double, double?>? Gesture;
	public event Action<bool>? GestureCompleted;

	protected override void OnRender(IGraphicsContext context) {
		var bounds = Bounds;
		double rulerHeight = ShowRuler ? RulerHeight : 0;
		double width = bounds.Width, height = bounds.Height;
		if (width <= 0 || height <= 0)
			return;

		context.Save();
		try {
			context.IntersectClip(bounds);
			context.FillRectangle(bounds, Palette.Panel);
			var factory = GetGraphicsFactory();
			uint dpi = GetDpi();
			if (Track is not { } track || height <= rulerHeight || ViewLength <= 0) {
				Palette.DrawCenteredText(factory, context, "Open a bass stem", 16, Palette.Muted,
					new Point(bounds.X + width / 2, bounds.Y + height / 2), dpi);
				return;
			}

			double plotHeight = height - rulerHeight;
			double center = bounds.Y + rulerHeight + plotHeight / 2;
			double X(double time) => bounds.X + (time - ViewStart) / ViewLength * width;
			if (Selection is { } range) {
				double left = Math.Clamp(X(range.Start), bounds.X, bounds.Right);
				double right = Math.Clamp(X(range.End), bounds.X, bounds.Right);
				context.FillRectangle(new Rect(left, bounds.Y + rulerHeight, right - left, plotHeight), Palette.Selection);
			}

			context.DrawLine(new Point(bounds.X, center), new Point(bounds.Right, center), Palette.Grid, 1);
			double ideal = ViewLength / Math.Max(1, width / 125);
			double magnitude = Math.Pow(10, Math.Floor(Math.Log10(ideal)));
			double step = (ideal <= magnitude ? 1 : ideal <= 2 * magnitude ? 2 : ideal <= 5 * magnitude ? 5 : 10) * magnitude;
			for (double time = Math.Ceiling(ViewStart / step) * step; time <= ViewStart + ViewLength; time += step) {
				double x = X(time);
				context.DrawLine(new Point(x, bounds.Y + Math.Max(0, rulerHeight - 5)), new Point(x, bounds.Bottom), Palette.Grid, 1);
				if (ShowRuler)
					Palette.DrawText(factory, context, Palette.Timestamp(time), 11, Palette.Muted, new Point(x + 5, bounds.Y + 6), dpi, mono: true);
			}

			double scale = plotHeight * 0.46;
			// Anchor peak groups to the track so panning only moves whole columns.
			double samplesPerColumn = track.Rate * ViewLength / width;
			double firstColumn = Math.Round(ViewStart * width / ViewLength);
			int pixelCount = (int)Math.Ceiling(width);
			for (int x = 0; x < pixelCount; x++) {
				double column = firstColumn + x;
				int start = (int)Math.Clamp(column * samplesPerColumn, 0, track.Samples.Length - 1);
				int end = (int)Math.Clamp((column + 1) * samplesPerColumn, start + 1, track.Samples.Length);
				var (min, max) = track.GetPeaks(start, end);
				double y1 = center - max * scale;
				double y2 = center - min * scale;
				if (y2 - y1 < 1.0) {
					double midpoint = (y1 + y2) / 2;
					y1 = midpoint - 0.5;
					y2 = midpoint + 0.5;
				}
				double drawX = bounds.X + x + 0.5;
				context.DrawLine(new Point(drawX, y1), new Point(drawX, y2), Palette.Accent, 1);
			}

			double cursorLocalX = (CursorTime - ViewStart) / ViewLength * width;
			if (cursorLocalX >= -1 && cursorLocalX <= width + 1) {
				cursorLocalX = Math.Clamp(cursorLocalX, 0.75, Math.Max(0.75, width - 0.75));
				double cursorX = bounds.X + cursorLocalX;
				context.DrawLine(new Point(cursorX, bounds.Y + Math.Max(0, rulerHeight - 8)), new Point(cursorX, bounds.Bottom), Palette.Cursor, 1.5);
			}
		}
		finally {
			context.Restore();
		}
	}

	private double TimeAt(double x) =>
		Math.Clamp(ViewStart + Math.Clamp(x / Bounds.Width, 0, 1) * ViewLength, 0, Track!.Duration);

	protected override void OnMouseDown(MouseEventArgs e) {
		base.OnMouseDown(e);
		if (Track is null || e.Button != MouseButton.Left)
			return;
		press = e.GetPosition(this);
		dragged = false;
		(FindVisualRoot() as Window)?.CaptureMouse(this, OnCaptureLost);
		GestureStarted?.Invoke();
		Gesture?.Invoke(TimeAt(press.Value.X), null);
		e.Handled = true;
	}

	protected override void OnMouseMove(MouseEventArgs e) {
		base.OnMouseMove(e);
		if (press is Point start)
			UpdateGesture(start, e.GetPosition(this));
	}

	protected override void OnMouseUp(MouseEventArgs e) {
		base.OnMouseUp(e);
		if (press is not Point start || e.Button != MouseButton.Left)
			return;
		UpdateGesture(start, e.GetPosition(this));
		press = null;
		(FindVisualRoot() as Window)?.ReleaseMouseCapture();
		GestureCompleted?.Invoke(!dragged);
		e.Handled = true;
	}

	private void OnCaptureLost() {
		if (press is null)
			return;
		press = null;
		GestureCompleted?.Invoke(false);
	}

	private void UpdateGesture(Point start, Point current) {
		double anchor = TimeAt(start.X);
		bool moved = Math.Abs(start.X - current.X) >= 3;
		dragged |= moved;
		Gesture?.Invoke(anchor, moved ? TimeAt(current.X) : null);
	}
}

sealed class BassTab : Control {
	private int? hoveredString;
	public (int String, int Fret)? Fingering { get; set; }
	public Func<int, bool>? CanPlayString { get; set; }
	public event Action<int>? StringClicked;

	public void RefreshCursor() =>
		Cursor = hoveredString is int row && CanPlayString?.Invoke(row) == true ? CursorType.Hand : CursorType.Arrow;

	protected override void OnRender(IGraphicsContext context) {
		var bounds = Bounds;
		if (bounds.Width <= 0 || bounds.Height <= 0)
			return;

		var factory = GetGraphicsFactory();
		uint dpi = GetDpi();
		for (int i = 0; i < Pitch.TabStrings.Length; i++) {
			double y = bounds.Y + (i + 0.5) * bounds.Height / Pitch.TabStrings.Length;
			Palette.DrawText(factory, context, Pitch.TabStrings[i], 12, Palette.Muted, new Point(bounds.X, y - 8), dpi, mono: true);
			context.DrawLine(new Point(bounds.X + 20, y), new Point(bounds.Right, y), Palette.Grid, 1);
			if (Fingering is { } position && position.String == i) {
				double x = bounds.X + (bounds.Width + 20) / 2;
				context.FillRoundedRectangle(new Rect(x - 14, y - 9, 28, 18), 4, 4, Palette.Accent);
				Palette.DrawCenteredText(factory, context, position.Fret.ToString(), 15, Palette.Background, new Point(x, y), dpi, mono: true);
			}
		}
	}

	protected override void OnMouseDown(MouseEventArgs e) {
		base.OnMouseDown(e);
		if (e.Button != MouseButton.Left || Bounds.Height <= 0)
			return;
		if (StringAt(e.GetPosition(this)) is not int row || CanPlayString?.Invoke(row) != true)
			return;
		StringClicked?.Invoke(row);
		e.Handled = true;
	}

	protected override void OnMouseMove(MouseEventArgs e) {
		base.OnMouseMove(e);
		hoveredString = StringAt(e.GetPosition(this));
		RefreshCursor();
	}

	protected override void OnMouseLeave(MouseEventArgs e) {
		base.OnMouseLeave(e);
		hoveredString = null;
		RefreshCursor();
	}

	private int? StringAt(Point point) {
		if (Bounds.Height <= 0 || point.X < 0 || point.Y < 0 || point.X > Bounds.Width || point.Y > Bounds.Height)
			return null;
		return Math.Min((int)(point.Y / Bounds.Height * Pitch.TabStrings.Length), Pitch.TabStrings.Length - 1);
	}
}
