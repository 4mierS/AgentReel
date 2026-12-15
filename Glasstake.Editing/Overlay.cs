using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Glasstake.Editing.Style;

namespace Glasstake.Editing;

public enum CaptionPosition
{
    Top,
    Center,
    Bottom
}

public enum HighlightShape
{
    Rectangle,
    Ellipse
}

/// <summary>
/// Draws on frame images. Coordinates and sizes are in pixels of the image.
/// </summary>
public static class Overlay
{
    /// <summary>
    /// Draws on every image and overwrites the file. Only for images the caller owns, such as the copies of a derived recording.
    /// </summary>
    public static void Apply(IEnumerable<string> paths, Action<DrawingContext, int, int> draw)
    {
        Sta.Run(() =>
        {
            foreach (var path in paths)
                Draw(path, draw);

            return true;
        }, "Drawing on the frames failed");
    }

    /// <summary>
    /// Text in a rounded box, centered horizontally. Long text wraps.
    /// </summary>
    public static Action<DrawingContext, int, int> Caption(string text, CaptionPosition position, double? fontSize, Color foreground, Color background) =>
        Caption(text, position, new OverlayStyle(FontSize: fontSize, TextColor: OverlayStyle.Hex(foreground), BoxColor: OverlayStyle.Hex(background)));

    /// <summary>
    /// A caption with <paramref name="style"/> (font, size, colors, box or shadow, free position); values the style
    /// leaves empty are Glasstake's defaults, which draw exactly like the caption above.
    /// </summary>
    public static Action<DrawingContext, int, int> Caption(string text, CaptionPosition position, OverlayStyle? style) => (context, width, height) =>
    {
        var layout = LayoutCaption(text, position, style ?? OverlayStyle.Empty, width, height);
        var s = style ?? OverlayStyle.Empty;

        switch (s.BackdropOrDefault)
        {
            case CaptionBackdrop.Box:
                context.DrawRoundedRectangle(Brush(s.BoxColorOrDefault), null, layout.Box, layout.Padding / 2, layout.Padding / 2);
                break;

            case CaptionBackdrop.Shadow:
                //A soft shadow: the text a few times, dark and see-through, around a point a little below it.
                var shadow = layout.Shadow!;
                var step = Math.Max(1, layout.Padding / 7);

                foreach (var (dx, dy) in new[] { (0.0, 1.5), (-1.0, 1.0), (1.0, 1.0), (-1.0, 2.0), (1.0, 2.0), (0.0, 2.5) })
                    context.DrawText(shadow, new Point(layout.Origin.X + dx * step, layout.Origin.Y + dy * step));
                break;
        }

        context.DrawText(layout.Text, layout.Origin);
    };

    /// <summary>
    /// Where a caption sits (its box, also for <see cref="CaptionBackdrop.Shadow"/> and <see cref="CaptionBackdrop.None"/>),
    /// for hit tests and dragging in Studio.
    /// </summary>
    public static Rect CaptionBounds(string text, CaptionPosition position, OverlayStyle? style, int width, int height) =>
        LayoutCaption(text, position, style ?? OverlayStyle.Empty, width, height).Box;

    private sealed record CaptionLayout(FormattedText Text, FormattedText? Shadow, Rect Box, Point Origin, double Padding);

    private static CaptionLayout LayoutCaption(string text, CaptionPosition position, OverlayStyle style, int width, int height)
    {
        var size = style.FontSize ?? OverlayStyle.DefaultFontSize(height);
        var margin = Math.Max(8, height / 30.0);
        var padding = size * 0.4;
        var typeface = new Typeface(new FontFamily(style.FontOrDefault), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

        FormattedText Make(Color color) => new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, size, Brush(color), 1)
        {
            MaxTextWidth = Math.Max(1, width - 2 * (margin + padding)),
            TextAlignment = TextAlignment.Center
        };

        var formatted = Make(style.TextColorOrDefault);
        var shadow = style.BackdropOrDefault == CaptionBackdrop.Shadow ? Make(Color.FromArgb(0x50, 0, 0, 0)) : null;

        var boxWidth = formatted.Width + 2 * padding;
        var boxHeight = formatted.Height + 2 * padding;

        var top = style.Y is { } y
            ? Math.Clamp(y * height - boxHeight / 2, 0, Math.Max(0, height - boxHeight))
            : position switch
            {
                CaptionPosition.Top => margin,
                CaptionPosition.Center => (height - boxHeight) / 2,
                _ => height - margin - boxHeight
            };

        var left = style.X is { } x
            ? Math.Clamp(x * width - boxWidth / 2, 0, Math.Max(0, width - boxWidth))
            : (width - boxWidth) / 2;

        //The text is centered in a MaxTextWidth wide block; that block is centered on the box.
        var origin = new Point(left + boxWidth / 2 - formatted.MaxTextWidth / 2, top + padding);
        return new CaptionLayout(formatted, shadow, new Rect(left, top, boxWidth, boxHeight), origin, padding);
    }

    /// <summary>
    /// An outline around <paramref name="bounds"/>, optionally with everything outside it darkened.
    /// </summary>
    public static Action<DrawingContext, int, int> Highlight(Rect bounds, HighlightShape shape, Color color, double thickness, bool dimOutside) =>
        Highlight(bounds, shape, color, thickness, dimOutside, OverlayStyle.DefaultDim);

    /// <summary>
    /// An outline around <paramref name="bounds"/>; with <paramref name="dimOutside"/> everything outside it gets
    /// darker by <paramref name="dim"/> (0 to 1).
    /// </summary>
    public static Action<DrawingContext, int, int> Highlight(Rect bounds, HighlightShape shape, Color color, double thickness, bool dimOutside, double dim) => (context, width, height) =>
    {
        Geometry geometry = shape == HighlightShape.Ellipse ? new EllipseGeometry(bounds) : new RectangleGeometry(bounds);

        if (dimOutside && dim > 0)
            context.DrawGeometry(Brush(Color.FromArgb((byte)Math.Round(Math.Clamp(dim, 0, 1) * 255), 0, 0, 0)), null,
                new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0, 0, width, height)), geometry));

        if (thickness > 0)
            context.DrawGeometry(null, new Pen(Brush(color), thickness), geometry);
    };

    /// <summary>
    /// A solid box over <paramref name="bounds"/>: what is under it cannot be read back (unlike a blur).
    /// </summary>
    public static Action<DrawingContext, int, int> Box(Rect bounds, Color color) => (context, _, _) =>
    {
        if (!bounds.IsEmpty)
            context.DrawRectangle(Brush(color), null, bounds);
    };

    /// <summary>
    /// An arrow from <paramref name="tail"/> (pixels; null: a spot beside the target, toward the middle of the frame)
    /// that points at <paramref name="target"/> and stops just outside it.
    /// </summary>
    public static Action<DrawingContext, int, int> Arrow(Point? tail, Rect target, Color color, double thickness) => (context, width, height) =>
    {
        if (target.IsEmpty)
            return;

        var (from, tip) = ArrowLine(tail, target, thickness, width, height);
        var direction = tip - from;

        if (direction.Length < 1)
            return;

        direction.Normalize();
        var headLength = Math.Max(10, thickness * 4.5);
        var headWidth = headLength * 0.95;
        var normal = new Vector(-direction.Y, direction.X);
        var neck = tip - direction * headLength;

        var head = new StreamGeometry();

        using (var geometry = head.Open())
        {
            geometry.BeginFigure(tip, true, true);
            geometry.LineTo(neck + normal * headWidth / 2, true, true);
            geometry.LineTo(neck - normal * headWidth / 2, true, true);
        }

        head.Freeze();

        //A thin dark edge keeps the arrow visible on a background of its own color.
        var edge = new Pen(Brush(Color.FromArgb(0x60, 0, 0, 0)), thickness + 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Flat };
        var line = new Pen(Brush(color), thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Flat };
        var shaftEnd = tip - direction * headLength * 0.8;

        context.DrawLine(edge, from, shaftEnd);
        context.DrawGeometry(null, new Pen(Brush(Color.FromArgb(0x60, 0, 0, 0)), 2) { LineJoin = PenLineJoin.Round }, head);
        context.DrawLine(line, from, shaftEnd);
        context.DrawGeometry(Brush(color), null, head);
    };

    /// <summary>
    /// Tail and tip of an arrow to <paramref name="target"/>: the tip sits where the line toward the target's middle
    /// meets its edge (a small gap outside it).
    /// </summary>
    public static (Point Tail, Point Tip) ArrowLine(Point? tail, Rect target, double thickness, int width, int height)
    {
        var center = new Point(target.X + target.Width / 2, target.Y + target.Height / 2);
        var from = tail ?? DefaultTail(target, width, height);
        var gap = Math.Max(3, thickness * 1.5);
        var outer = new Rect(target.X - gap, target.Y - gap, target.Width + 2 * gap, target.Height + 2 * gap);

        if (outer.Contains(from))
            return (from, center);

        //Where the ray from the tail to the middle enters the box (slab method).
        var direction = center - from;
        var enter = 0.0;

        if (Math.Abs(direction.X) > 1e-9)
            enter = Math.Max(enter, Math.Min((outer.Left - from.X) / direction.X, (outer.Right - from.X) / direction.X));

        if (Math.Abs(direction.Y) > 1e-9)
            enter = Math.Max(enter, Math.Min((outer.Top - from.Y) / direction.Y, (outer.Bottom - from.Y) / direction.Y));

        return (from, from + direction * Math.Clamp(enter, 0, 1));
    }

    /// <summary>
    /// Where an arrow starts when no tail was given: beside the target, toward the middle of the frame.
    /// </summary>
    public static Point DefaultTail(Rect target, int width, int height)
    {
        var center = new Point(target.X + target.Width / 2, target.Y + target.Height / 2);
        var length = Math.Max(40, height / 6.0);
        var dx = center.X > width / 2.0 ? -1 : 1;
        var dy = center.Y > height / 2.0 ? -1 : 1;
        var margin = Math.Max(8, height / 30.0);

        return new Point(
            Math.Clamp(center.X + dx * (target.Width / 2 + length), margin, Math.Max(margin, width - margin)),
            Math.Clamp(center.Y + dy * (target.Height / 2 + length * 0.6), margin, Math.Max(margin, height - margin)));
    }

    /// <summary>
    /// A round badge with a short label (a step number) on the top left corner of <paramref name="target"/>, kept
    /// inside the frame. <paramref name="fontSize"/>: label size; default about 1/32 of the height.
    /// </summary>
    public static Action<DrawingContext, int, int> Badge(Rect target, string label, Color color, double? fontSize, string? font = null) => (context, width, height) =>
    {
        if (target.IsEmpty)
            return;

        var circle = BadgeBounds(target, fontSize, width, height);
        var size = circle.Width / 1.9;
        var typeface = new Typeface(new FontFamily(string.IsNullOrWhiteSpace(font) ? OverlayStyle.DefaultFont : font), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        var luminance = 0.299 * color.R + 0.587 * color.G + 0.114 * color.B;
        var ink = luminance > 160 ? Colors.Black : Colors.White;
        var text = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, size, Brush(ink), 1);
        var center = new Point(circle.X + circle.Width / 2, circle.Y + circle.Height / 2);
        var radius = circle.Width / 2;

        context.DrawEllipse(Brush(Color.FromArgb(0x60, 0, 0, 0)), null, new Point(center.X, center.Y + Math.Max(1, radius / 10)), radius + 1, radius + 1);
        context.DrawEllipse(Brush(color), new Pen(Brush(Colors.White), Math.Max(1.5, radius / 8)), center, radius, radius);
        context.DrawText(text, new Point(center.X - text.Width / 2, center.Y - text.Height / 2));
    };

    /// <summary>
    /// The circle of a badge on <paramref name="target"/>.
    /// </summary>
    public static Rect BadgeBounds(Rect target, double? fontSize, int width, int height)
    {
        var size = fontSize ?? Math.Max(11, height / 32.0);
        var diameter = size * 1.9;
        var x = Math.Clamp(target.X - diameter / 3, 0, Math.Max(0, width - diameter));
        var y = Math.Clamp(target.Y - diameter / 3, 0, Math.Max(0, height - diameter));
        return new Rect(x, y, diameter, diameter);
    }

    /// <summary>
    /// <paramref name="draw"/> at <paramref name="opacity"/> (fades).
    /// </summary>
    public static Action<DrawingContext, int, int> Faded(Action<DrawingContext, int, int> draw, double opacity) => (context, width, height) =>
    {
        context.PushOpacity(Math.Clamp(opacity, 0, 1));
        draw(context, width, height);
        context.Pop();
    };

    private static void Draw(string path, Action<DrawingContext, int, int> draw)
    {
        //Loaded from memory, so the file is not locked when it gets overwritten.
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = new MemoryStream(File.ReadAllBytes(path));
        image.EndInit();
        image.Freeze();

        var width = image.PixelWidth;
        var height = image.PixelHeight;
        var visual = new DrawingVisual();

        using (var context = visual.RenderOpen())
        {
            context.DrawImage(image, new Rect(0, 0, width, height));
            draw(context, width, height);
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));

        using var output = File.Create(path);
        encoder.Save(output);
    }

    private static SolidColorBrush Brush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}

/// <summary>
/// An arrow that points at <paramref name="Bounds"/> (pixels of the recording); its tail is <see cref="OverlayStyle.X"/>/
/// <see cref="OverlayStyle.Y"/> of <paramref name="Style"/>, else beside the target.
/// </summary>
public sealed record ArrowItem(Guid Id, int SourceStartMs, int SourceEndMs, Rect Bounds, OverlayStyle? Style = null) : OverlayItem(Id, SourceStartMs, SourceEndMs), IAreaOverlay
{
    public override string Kind => "arrow";

    public override string Label => $"arrow to {(int)Bounds.X}, {(int)Bounds.Y}, {(int)Bounds.Width}x{(int)Bounds.Height}";

    public override OverlayStyle? OwnStyle => Style;

    public override Action<DrawingContext, int, int> Drawing(int width, int height) => Drawing(width, height, null);

    public override Action<DrawingContext, int, int> Drawing(int width, int height, OverlayStyle? defaults)
    {
        var style = OverlayStyle.Merge(Style, defaults) ?? OverlayStyle.Empty;
        return Overlay.Arrow(OverlayItems.Tail(style, width, height), Bounds, style.ColorOrDefault, style.Thickness ?? OverlayItems.ArrowThickness(height));
    }

    public OverlayItem WithBounds(Rect bounds) => this with { Bounds = bounds };
}

/// <summary>
/// A round badge with <paramref name="Text"/> (a step number) on the top left corner of <paramref name="Bounds"/>.
/// </summary>
public sealed record BadgeItem(Guid Id, int SourceStartMs, int SourceEndMs, Rect Bounds, string Text, OverlayStyle? Style = null) : OverlayItem(Id, SourceStartMs, SourceEndMs), IAreaOverlay
{
    public override string Kind => "badge";

    public override string Label => $"\"{Text}\" on {(int)Bounds.X}, {(int)Bounds.Y}, {(int)Bounds.Width}x{(int)Bounds.Height}";

    public override OverlayStyle? OwnStyle => Style;

    public override Action<DrawingContext, int, int> Drawing(int width, int height) => Drawing(width, height, null);

    public override Action<DrawingContext, int, int> Drawing(int width, int height, OverlayStyle? defaults)
    {
        var style = OverlayStyle.Merge(Style, defaults) ?? OverlayStyle.Empty;
        return Overlay.Badge(Bounds, Text, style.ColorOrDefault, style.FontSize, style.Font);
    }

    public OverlayItem WithBounds(Rect bounds) => this with { Bounds = bounds };
}

/// <summary>
/// Shared helpers of the overlay items.
/// </summary>
public static class OverlayItems
{
    /// <summary>
    /// Arrows are a little bolder than highlight outlines.
    /// </summary>
    public static double ArrowThickness(int height) => Math.Max(3, Math.Round(height / 180.0));

    /// <summary>
    /// The free position of <paramref name="style"/> in pixels, null when it has none.
    /// </summary>
    public static Point? Tail(OverlayStyle style, int width, int height) =>
        style.X is { } x && style.Y is { } y ? new Point(x * width, y * height) : null;

    /// <summary>
    /// The longest label a badge takes.
    /// </summary>
    public const int MaxBadgeText = 3;
}
