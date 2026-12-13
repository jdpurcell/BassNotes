using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using Aprillz.MewUI.Rendering;

namespace BassNotes;

sealed class TabTimeline : UserControl {
	private static readonly Color RemoveColor = Color.FromRgb(0xFF, 0x77, 0x77);
	private static readonly PathGeometry Cross = PathGeometry.Parse("M 1,1 L 9,9 M 9,1 L 1,9");
	private readonly List<(TabNote Note, TextBlock Fret, Button Remove)> markers = [];
	private readonly Canvas markerCanvas = new() { ClipToBounds = true };
	private readonly TimelineDrawing drawing;
	private Point? pointerPosition;
	private const double MarkerWidth = 22;
	private const double FirstRowTop = 9;
	private const double RowHeight = 22;
	private bool isReadOnly;
	public bool IsReadOnly {
		get => isReadOnly;
		set {
			isReadOnly = value;
			foreach (var marker in markers)
				marker.Remove.IsEnabled = !value;
			RefreshCursor();
		}
	}
	private double viewStart;
	private double viewLength;
	private double cursorTime;

	public event Action<Guid>? RemoveRequested;
	public event Action<Guid, int>? StringChangeRequested;

	public TabTimeline() {
		Height = 142;
		Background = Palette.Panel;
		drawing = new TimelineDrawing(this);
		var root = new Grid { AutoIndexing = false, ClipToBounds = true };
		root.Add(drawing);
		root.Add(markerCanvas);
		Content = root;
	}

	public void SetNotes(IReadOnlyList<TabNote> notes) {
		markerCanvas.Clear();
		markers.Clear();
		foreach (var note in notes) {
			var fret = new TextBlock {
				Text = note.Fret.ToString(), Width = MarkerWidth, Height = 20,
				FontSize = 14, IsHitTestVisible = false,
				Foreground = Palette.Accent, TextAlignment = TextAlignment.Center
			};
			var remove = new Button {
				Content = new PathShape { Data = Cross, Stroke = new SolidColorBrush(RemoveColor), StrokeThickness = 2, Width = 10, Height = 10 }
					.Center(),
				IsEnabled = !IsReadOnly, Width = 22, Height = 22, Padding = new Thickness(4),
				StyleName = BuiltInStyles.FlatButton
			};
			remove.ToolTip($"Remove fret {note.Fret} at {Palette.Timestamp(note.Start)}");
			remove.Click += () => RemoveRequested?.Invoke(note.Id);
			markerCanvas.Add(fret);
			markerCanvas.Add(remove);
			markers.Add((note, fret, remove));
		}
		PositionMarkers();
		RefreshCursor();
		drawing.InvalidateVisual();
	}

	public void SetViewport(double start, double length, double cursor) {
		viewStart = start;
		viewLength = length;
		cursorTime = cursor;
		PositionMarkers();
		RefreshCursor();
		drawing.InvalidateVisual();
	}

	protected override void ArrangeContent(Rect bounds) {
		PositionMarkers(bounds.Width);
		base.ArrangeContent(bounds);
	}

	private double X(double time, double width) => (time - viewStart) / viewLength * width;

	private (TabNote Note, int Row)? StringTarget(Point point) {
		if (IsReadOnly || viewLength <= 0 || point.X < 0 || point.Y < 0 || point.X > Bounds.Width || point.Y > Bounds.Height ||
			point.Y < FirstRowTop || point.Y >= FirstRowTop + Pitch.TabStrings.Length * RowHeight)
			return null;

		int row = (int)((point.Y - FirstRowTop) / RowHeight);
		TabNote? closest = null;
		double distance = MarkerWidth / 2;
		// Prefer the topmost marker when two columns coincide.
		for (int i = markers.Count - 1; i >= 0; i--) {
			var note = markers[i].Note;
			if (note.Start < viewStart || note.Start > viewStart + viewLength)
				continue;
			double delta = Math.Abs(point.X - X(note.Start, Bounds.Width));
			if (delta <= distance && (closest is null || delta < distance)) {
				closest = note;
				distance = delta;
			}
		}
		return closest is not null && new Pitch(0, closest.Midi, 0).GetFret(0, row) is not null
			? (closest, row) : null;
	}

	private void RefreshCursor() =>
		Cursor = pointerPosition is Point point && StringTarget(point) is not null ? CursorType.Hand : CursorType.Arrow;

	protected override void OnMouseMove(MouseEventArgs e) {
		base.OnMouseMove(e);
		pointerPosition = e.GetPosition(this);
		RefreshCursor();
	}

	protected override void OnMouseLeave(MouseEventArgs e) {
		base.OnMouseLeave(e);
		pointerPosition = null;
		RefreshCursor();
	}

	protected override void OnMouseDown(MouseEventArgs e) {
		base.OnMouseDown(e);
		if (e.Handled || e.Button != MouseButton.Left ||
			StringTarget(e.GetPosition(this)) is not { } target)
			return;
		e.Handled = true;
		if (target.Note.String != target.Row)
			StringChangeRequested?.Invoke(target.Note.Id, target.Row);
	}

	private void PositionMarkers(double? availableWidth = null) {
		double width = availableWidth ?? Bounds.Width;
		foreach (var (note, fret, remove) in markers) {
			bool visible = viewLength > 0 && note.Start >= viewStart && note.Start <= viewStart + viewLength;
			fret.IsVisible = remove.IsVisible = visible;
			if (!visible)
				continue;
			double x = X(note.Start, width);
			Canvas.SetLeft(fret, x - 11);
			Canvas.SetTop(fret, 10 + note.String * 22);
			Canvas.SetLeft(remove, x - 11);
			Canvas.SetTop(remove, 119);
		}
	}

	private void DrawTimeline(IGraphicsFactory factory, IGraphicsContext context, Rect bounds, uint dpi) {
		if (bounds.Width <= 0 || bounds.Height <= 0)
			return;
		context.Save();
		try {
			context.IntersectClip(bounds);
			for (int row = 0; row < Pitch.TabStrings.Length; row++) {
				double y = bounds.Y + 20 + row * 22;
				context.DrawLine(new Point(bounds.X, y), new Point(bounds.Right, y), Palette.Grid, 1);
				Palette.DrawText(factory, context, Pitch.TabStrings[row], 11, Palette.Muted, new Point(bounds.X + 3, y - 15), dpi, mono: true);
			}
			// Erase string lines behind every label before the transparent labels are painted.
			// Keeping these backgrounds in one layer prevents neighbors from covering digits.
			if (viewLength > 0) {
				foreach (var (note, _, _) in markers) {
					if (note.Start < viewStart || note.Start > viewStart + viewLength)
						continue;
					context.FillRectangle(
						new Rect(bounds.X + X(note.Start, bounds.Width) - MarkerWidth / 2, bounds.Y + 10 + note.String * 22, MarkerWidth, 20),
						Palette.Panel);
				}
			}
			if (viewLength > 0 && cursorTime >= viewStart && cursorTime <= viewStart + viewLength) {
				double x = bounds.X + X(cursorTime, bounds.Width);
				context.DrawLine(new Point(x, bounds.Y), new Point(x, bounds.Y + 118), Palette.Cursor, 1);
			}
		}
		finally {
			context.Restore();
		}
	}

	private sealed class TimelineDrawing(TabTimeline owner) : Control {
		protected override void OnRender(IGraphicsContext context) =>
			owner.DrawTimeline(GetGraphicsFactory(), context, Bounds, GetDpi());
	}
}
