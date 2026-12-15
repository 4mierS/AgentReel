using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Glasstake.Editing;
using Glasstake.Editing.Style;

namespace Glasstake.Studio.Editor;

/// <summary>
/// Draws the overlays that show at the playhead over the stage, with the same drawing code that burns them into the
/// saved frames, so the preview is exact. Sized in pixels of the recording (the stage scales it).
/// Drag on the picture to draw a highlight (Shift+drag: a redaction), drag a highlight or redaction to move it, drag a
/// corner of the selected one to resize it. The element of the picked step shows as a dashed outline.
/// Drag a caption to put it anywhere (free position), drag the round handle of the selected arrow to move its tail.
/// </summary>
public sealed class OverlayLayer : FrameworkElement
{
    private const double MinSize = 12;

    private IReadOnlyList<PlacedOverlay> _overlays = [];
    private OverlayItem? _replacement;
    private double _position;
    private Guid? _selected;
    private Rect? _element;

    private enum Drag { None, Draw, Move, Resize, Caption, Tail }

    private OverlayItem? _positioned;
    private Point _positionOffset;
    private Point? _position2;

    private Drag _drag;
    private bool _drawRedaction;
    private Point _down;
    private IAreaOverlay? _grabbed;
    private Rect _original;
    private Rect? _current;
    private int _corner;

    public OverlayLayer()
    {
        Cursor = Cursors.Cross;
        Focusable = false;
    }

    /// <summary>
    /// A new area was drawn (pixels of the recording): a highlight, or a redaction when Shift was held.
    /// </summary>
    public event Action<Rect, bool>? AreaDrawn;

    /// <summary>
    /// A highlight or redaction was moved or resized.
    /// </summary>
    public event Action<OverlayItem, Rect>? AreaChanged;

    public event Action<Guid?>? OverlayClicked;

    /// <summary>
    /// A caption was dragged to a new place, or an arrow's tail: the new point as fractions of the frame (0 to 1).
    /// </summary>
    public event Action<OverlayItem, Point>? PositionChanged;

    /// <summary>
    /// The brand's overlay style, under each overlay's own (as on export).
    /// </summary>
    public OverlayStyle? Defaults
    {
        get => _defaults;
        set
        {
            _defaults = value;
            InvalidateVisual();
        }
    }

    private OverlayStyle? _defaults;

    public void SetContent(IReadOnlyList<PlacedOverlay> overlays, double position, Guid? selected)
    {
        _overlays = overlays;
        _position = position;
        _selected = selected;
        InvalidateVisual();
    }

    /// <summary>
    /// The element of the picked step (pixels of the recording), null for none.
    /// </summary>
    public void SetElement(Rect? element)
    {
        if (_element == element)
            return;

        _element = element;
        InvalidateVisual();
    }

    public void SetPosition(double position)
    {
        if (Math.Abs(_position - position) < 0.5)
            return;

        var before = Active().Select(s => s.Item.Id).ToList();
        _position = position;

        if (!before.SequenceEqual(Active().Select(s => s.Item.Id)))
            InvalidateVisual();
    }

    /// <summary>
    /// Shows <paramref name="item"/> instead of the overlay with its id (or as a new one) without changing the edit,
    /// e.g. while a caption is typed. Null ends the preview.
    /// </summary>
    public void Preview(OverlayItem? item)
    {
        _replacement = item;
        InvalidateVisual();
    }

    private int PixelWidth => (int)Math.Max(1, Width);

    private int PixelHeight => (int)Math.Max(1, Height);

    private IEnumerable<PlacedOverlay> Active() => _overlays.Where(w => w.StartMs <= _position && _position < w.EndMs);

    private List<IAreaOverlay> ActiveAreas() => Active().Select(s => s.Item).OfType<IAreaOverlay>().ToList();

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, PixelWidth, PixelHeight));

        var items = Active().Select(s => _replacement?.Id == s.Item.Id ? _replacement : s.Item).ToList();

        if (_replacement != null && items.All(a => a.Id != _replacement.Id))
            items.Add(_replacement);

        //The same order as when saving.
        foreach (var item in items.OrderBy(EditDocument.Layer))
        {
            if (item is IAreaOverlay area && area.Id == _grabbed?.Id && _current is { } moving)
                Draw(dc, area.WithBounds(moving));
            else if (item.Id == _positioned?.Id && _position2 is { } moved)
                Draw(dc, Positioned(item, moved));
            else
                Draw(dc, item);
        }

        if (_drag == Drag.Draw && _current is { } drawn)
            Draw(dc, _drawRedaction ? new RedactionItem(Guid.Empty, 0, 0, drawn) : new HighlightItem(Guid.Empty, 0, 0, drawn, HighlightShape.Rectangle, false));

        var scale = HandleSize;

        if (_element is { } element)
        {
            var step = TryFindResource("Step.Brush") as Brush ?? new SolidColorBrush(Color.FromRgb(0x14, 0xB8, 0xA6));
            dc.DrawRectangle(null, new Pen(step, Math.Max(1.5, scale / 4)) { DashStyle = DashStyles.Dot }, element);
        }

        //Selection frame with corner handles.
        if (items.OfType<IAreaOverlay>().FirstOrDefault(f => f.Id == _selected) is { } selected)
        {
            var bounds = selected.Id == _grabbed?.Id && _current is { } current ? current : selected.Bounds;
            var pen = new Pen(Brushes.White, Math.Max(1, scale / 6)) { DashStyle = DashStyles.Dash };
            dc.DrawRectangle(null, pen, Inflate(bounds, scale / 2));

            foreach (var corner in Corners(Inflate(bounds, scale / 2)))
                dc.DrawRoundedRectangle(Brushes.White, new Pen(new SolidColorBrush(Color.FromRgb(0x8B, 0x5C, 0xF6)), scale / 6), new Rect(corner.X - scale / 2, corner.Y - scale / 2, scale, scale), scale / 4, scale / 4);

            //The tail of a selected arrow: a round handle.
            if (selected is ArrowItem arrow)
            {
                var tail = _positioned?.Id == arrow.Id && _position2 is { } moved ? Pixels(moved) : TailOf(arrow);
                dc.DrawEllipse(Brushes.White, new Pen(new SolidColorBrush(Color.FromRgb(0x8B, 0x5C, 0xF6)), scale / 6), tail, scale * 0.6, scale * 0.6);
            }
        }

        //A selected caption gets a dashed frame, so it is clear it can be dragged.
        if (items.OfType<CaptionItem>().FirstOrDefault(f => f.Id == _selected) is { Text.Length: > 0 } caption)
        {
            var shown = _positioned?.Id == caption.Id && _position2 is { } moved ? (CaptionItem)Positioned(caption, moved) : caption;
            dc.DrawRectangle(null, new Pen(Brushes.White, Math.Max(1, scale / 6)) { DashStyle = DashStyles.Dash }, Inflate(CaptionBox(shown), scale / 3));
        }
    }

    private void Draw(DrawingContext dc, OverlayItem item)
    {
        //A caption that is still being typed shows nothing until it has text.
        if (item is CaptionItem { Text: var text } && string.IsNullOrWhiteSpace(text))
            return;

        item.Drawing(PixelWidth, PixelHeight, Defaults)(dc, PixelWidth, PixelHeight);
    }

    private Rect CaptionBox(CaptionItem caption) =>
        Overlay.CaptionBounds(caption.Text, caption.Position, OverlayStyle.Merge(caption.Style, Defaults), PixelWidth, PixelHeight);

    private Point TailOf(ArrowItem arrow)
    {
        var style = OverlayStyle.Merge(arrow.Style, Defaults) ?? OverlayStyle.Empty;
        return OverlayItems.Tail(style, PixelWidth, PixelHeight) ?? Overlay.DefaultTail(arrow.Bounds, PixelWidth, PixelHeight);
    }

    private Point Pixels(Point fraction) => new(fraction.X * PixelWidth, fraction.Y * PixelHeight);

    private Point Fraction(Point pixels) => new(Math.Round(Math.Clamp(pixels.X / PixelWidth, 0, 1), 4), Math.Round(Math.Clamp(pixels.Y / PixelHeight, 0, 1), 4));

    /// <summary>
    /// The item with its free position (caption center, arrow tail) at <paramref name="fraction"/>.
    /// </summary>
    private static OverlayItem Positioned(OverlayItem item, Point fraction) => item switch
    {
        CaptionItem caption => caption with { Style = (caption.Style ?? OverlayStyle.Empty) with { X = fraction.X, Y = fraction.Y } },
        ArrowItem arrow => arrow with { Style = (arrow.Style ?? OverlayStyle.Empty) with { X = fraction.X, Y = fraction.Y } },
        _ => item
    };

    private double HandleSize => Math.Max(8, PixelHeight / 70.0);

    private static Rect Inflate(Rect rect, double by) => new(rect.X - by, rect.Y - by, rect.Width + 2 * by, rect.Height + 2 * by);

    private static Point[] Corners(Rect rect) => [rect.TopLeft, rect.TopRight, rect.BottomRight, rect.BottomLeft];

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var point = e.GetPosition(this);
        _down = point;
        var areas = ActiveAreas();

        //The tail handle of the selected arrow.
        if (areas.FirstOrDefault(f => f.Id == _selected) is ArrowItem arrow && (TailOf(arrow) - point).Length <= HandleSize * 1.5)
        {
            _positioned = arrow;
            _positionOffset = new Point(0, 0);
            _position2 = Fraction(point);
            _drag = Drag.Tail;
            CaptureMouse();
            e.Handled = true;
            return;
        }

        //A corner of the selected area resizes it.
        if (areas.FirstOrDefault(f => f.Id == _selected) is { } selected)
        {
            var corners = Corners(Inflate(selected.Bounds, HandleSize / 2));

            for (var i = 0; i < corners.Length; i++)
            {
                if ((corners[i] - point).Length > HandleSize * 1.5)
                    continue;

                Grab(selected, Drag.Resize);
                _corner = i;
                e.Handled = true;
                return;
            }
        }

        if (areas.LastOrDefault(f => f.Bounds.Contains(point)) is { } hit)
        {
            OverlayClicked?.Invoke(hit.Id);
            Grab(hit, Drag.Move);
            e.Handled = true;
            return;
        }

        //A caption: drag it anywhere.
        if (Active().Select(s => _replacement?.Id == s.Item.Id ? _replacement : s.Item).OfType<CaptionItem>().Where(w => !string.IsNullOrWhiteSpace(w.Text)).LastOrDefault(f => CaptionBox(f).Contains(point)) is { } caption)
        {
            OverlayClicked?.Invoke(caption.Id);
            var box = CaptionBox(caption);
            _positioned = caption;
            _positionOffset = new Point(box.X + box.Width / 2 - point.X, box.Y + box.Height / 2 - point.Y);
            _position2 = null;
            _drag = Drag.Caption;
            CaptureMouse();
            e.Handled = true;
            return;
        }

        _drag = Drag.Draw;
        _drawRedaction = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        _current = null;
        CaptureMouse();
        e.Handled = true;
    }

    private void Grab(IAreaOverlay item, Drag drag)
    {
        _grabbed = item;
        _original = item.Bounds;
        _current = item.Bounds;
        _drag = drag;
        CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var point = e.GetPosition(this);

        if (!IsMouseCaptured)
        {
            var over = ActiveAreas().Any(a => a.Bounds.Contains(point))
                       || Active().Select(s => s.Item).OfType<CaptionItem>().Any(a => !string.IsNullOrWhiteSpace(a.Text) && CaptionBox(a).Contains(point));
            Cursor = over ? Cursors.SizeAll : Cursors.Cross;
            return;
        }

        point = new Point(Math.Clamp(point.X, 0, PixelWidth), Math.Clamp(point.Y, 0, PixelHeight));

        switch (_drag)
        {
            case Drag.Draw:
                _current = new Rect(_down, point);
                break;

            case Drag.Move:
                var offset = point - _down;
                _current = new Rect(Math.Clamp(_original.X + offset.X, -_original.Width / 2, PixelWidth - _original.Width / 2),
                    Math.Clamp(_original.Y + offset.Y, -_original.Height / 2, PixelHeight - _original.Height / 2), _original.Width, _original.Height);
                break;

            case Drag.Resize:
                //The opposite corner stays where it is.
                var opposite = Corners(_original)[(_corner + 2) % 4];
                _current = new Rect(opposite, point);
                break;

            case Drag.Caption or Drag.Tail:
                //A small wiggle on a click does not move a caption.
                if (_drag == Drag.Caption && _position2 == null && (point - _down).Length < 4)
                    return;

                _position2 = Fraction(new Point(point.X + _positionOffset.X, point.Y + _positionOffset.Y));
                break;
        }

        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!IsMouseCaptured)
            return;

        ReleaseMouseCapture();
        var drag = _drag;
        var current = _current;
        var grabbed = _grabbed;

        var positioned = _positioned;
        var position = _position2;

        _drag = Drag.None;
        _current = null;
        _grabbed = null;
        _positioned = null;
        _position2 = null;

        switch (drag)
        {
            case Drag.Draw when current is { Width: >= MinSize, Height: >= MinSize } drawn:
                AreaDrawn?.Invoke(Round(drawn), _drawRedaction);
                break;

            case Drag.Draw:
                OverlayClicked?.Invoke(null);
                break;

            case Drag.Move or Drag.Resize when grabbed is OverlayItem item && current is { Width: >= MinSize, Height: >= MinSize } changed && changed != _original:
                AreaChanged?.Invoke(item, Round(changed));
                break;

            case Drag.Caption or Drag.Tail when positioned != null && position is { } moved:
                PositionChanged?.Invoke(positioned, moved);
                break;
        }

        InvalidateVisual();
    }

    private static Rect Round(Rect rect) => new(Math.Round(rect.X), Math.Round(rect.Y), Math.Round(rect.Width), Math.Round(rect.Height));
}
