namespace Glasstake.Editing.Zoom;

/// <summary>
/// A part of the frame in recording pixels (fractions allowed, so an ease moves smoothly).
/// </summary>
public readonly record struct ZoomRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;

    public double Bottom => Y + Height;

    public double CenterX => X + Width / 2;

    public double CenterY => Y + Height / 2;

    public bool IsEmpty => Width <= 0 || Height <= 0;

    public static ZoomRect Full(int width, int height) => new(0, 0, width, height);

    /// <summary>
    /// True when this is the whole <paramref name="width"/> x <paramref name="height"/> frame (to a thousandth of a pixel).
    /// </summary>
    public bool IsFull(int width, int height) =>
        Math.Abs(X) < 1e-3 && Math.Abs(Y) < 1e-3 && Math.Abs(Width - width) < 1e-3 && Math.Abs(Height - height) < 1e-3;
}

/// <summary>
/// Pure geometry of a zoom: which part of the frame fills the output, and how a view eases from one part to another.
/// No pixels, no WPF, so it is the same on every machine and testable anywhere.
/// </summary>
public static class ZoomGeometry
{
    /// <summary>
    /// "Fit" never zooms further than this: a small button filling the whole frame only shows blurred pixels.
    /// </summary>
    public const double MaxFitLevel = 3;

    /// <summary>
    /// The largest zoom level a person or the agent can ask for.
    /// </summary>
    public const double MaxLevel = 8;

    /// <summary>
    /// The default length of a zoom in or out.
    /// </summary>
    public const int DefaultEaseMs = 500;

    /// <summary>
    /// The longest allowed ease.
    /// </summary>
    public const int MaxEaseMs = 5000;

    /// <summary>
    /// The default space around the zoomed element, in recording pixels.
    /// </summary>
    public const int DefaultPadding = 40;

    /// <summary>
    /// The part of a <paramref name="width"/> x <paramref name="height"/> frame that shows <paramref name="target"/>.
    /// The view always has the frame's aspect ratio (so the output keeps its size and nothing is stretched) and lies
    /// inside the frame (no black borders: near an edge the view slides in, so the target is off center).
    /// </summary>
    /// <param name="target">What to show, in recording pixels.</param>
    /// <param name="padding">Pixels of space around the target (fit only).</param>
    /// <param name="level">2 shows half the width and height of the frame, centered on the target; null fits the target
    /// with its padding (at most <see cref="MaxFitLevel"/>).</param>
    public static ZoomRect View(ZoomRect target, double padding, double? level, int width, int height)
    {
        if (width < 1 || height < 1)
            throw new ArgumentOutOfRangeException(nameof(width), "The frame must have a positive size.");

        var aspect = (double)width / height;
        double w, h;

        if (level is { } zoom)
        {
            zoom = Math.Clamp(zoom, 1, MaxLevel);
            w = width / zoom;
            h = height / zoom;
        }
        else
        {
            w = Math.Max(1, target.Width + 2 * Math.Max(0, padding));
            h = Math.Max(1, target.Height + 2 * Math.Max(0, padding));

            //Grow the short side to the frame's shape.
            if (w / h < aspect)
                w = h * aspect;
            else
                h = w / aspect;

            //Not closer than MaxFitLevel, not wider than the frame.
            if (w < width / MaxFitLevel)
            {
                w = width / MaxFitLevel;
                h = height / MaxFitLevel;
            }

            if (w > width)
            {
                w = width;
                h = height;
            }
        }

        var x = Math.Clamp(target.CenterX - w / 2, 0, width - w);
        var y = Math.Clamp(target.CenterY - h / 2, 0, height - h);
        return new ZoomRect(x, y, w, h);
    }

    /// <summary>
    /// How far a zoom is, 0 to 1, after <paramref name="t"/> (0 to 1) of its ease: slow start, slow end (cubic ease in
    /// and out), so a zoom never jerks.
    /// </summary>
    public static double Ease(double t)
    {
        if (t <= 0)
            return 0;

        if (t >= 1)
            return 1;

        return t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
    }

    /// <summary>
    /// The view <paramref name="amount"/> (0 to 1) of the way from <paramref name="from"/> to <paramref name="to"/>.
    /// The size moves in proportion (the zoom level changes evenly), the corner follows the size so the view stays
    /// a straight line between both.
    /// </summary>
    public static ZoomRect Lerp(ZoomRect from, ZoomRect to, double amount)
    {
        if (amount <= 0)
            return from;

        if (amount >= 1)
            return to;

        return new ZoomRect(
            from.X + (to.X - from.X) * amount,
            from.Y + (to.Y - from.Y) * amount,
            from.Width + (to.Width - from.Width) * amount,
            from.Height + (to.Height - from.Height) * amount);
    }

    /// <summary>
    /// The zoom level a view shows: 1 for the whole frame, 2 for half its width.
    /// </summary>
    public static double Level(ZoomRect view, int width) => view.Width <= 0 ? 1 : width / view.Width;
}
