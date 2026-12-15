namespace Glasstake.Editing.Cursor;

/// <summary>
/// Draws the cursor and its click effects into a frame (A4): an arrow with a white body, a dark outline and a soft
/// shadow, anti-aliased by 4x4 supersampling; click effects as anti-aliased rings below it. Pixels are 0xAARRGGBB;
/// frames stay opaque. Pure math, so the same state gives the same pixels everywhere.
/// </summary>
public static class CursorDrawing
{
    /// <summary>
    /// The arrow at scale 1, tip at (0, 0), in pixels (about the Windows cursor at 100 %).
    /// </summary>
    internal static readonly (double X, double Y)[] Arrow =
    [
        (0, 0), (0, 16.5), (4.1, 12.8), (6.9, 19.2), (9.5, 18.1), (6.8, 11.9), (12, 11.9)
    ];

    private const double Outline = 1.15;
    private const double ShadowAlpha = 0.32;
    private const int Samples = 4;

    /// <summary>
    /// Draws <paramref name="state"/> into <paramref name="pixels"/> (<paramref name="width"/> x <paramref name="height"/>).
    /// </summary>
    public static void Paint(uint[] pixels, int width, int height, CursorState state, CursorSettings settings)
    {
        var scale = settings.Scale;
        var color = CursorSettings.ParseColor(settings.ClickColor);

        foreach (var mark in state.Marks)
        {
            switch (settings.ClickEffect)
            {
                case CursorSettings.Ripple:
                {
                    var t = CursorMotion.EaseOut(mark.Progress);
                    var radius = (5 + 21 * t) * scale;
                    var thickness = (3 - 1.4 * t) * scale;
                    Ring(pixels, width, height, mark.X, mark.Y, radius, thickness, color, 0.9 * Math.Pow(1 - mark.Progress, 1.3), 0.18 * (1 - mark.Progress));
                    break;
                }
                case CursorSettings.Ring:
                {
                    var alpha = mark.Progress < 0.35 ? 1 : 1 - (mark.Progress - 0.35) / 0.65;
                    Ring(pixels, width, height, mark.X, mark.Y, 13 * scale, 2.6 * scale, color, 0.95 * alpha, 0.3 * alpha);
                    break;
                }
            }
        }

        if (state.Visible)
            Pointer(pixels, width, height, state.X, state.Y, scale * state.Press);
    }

    /// <summary>
    /// A ring around (cx, cy) with an optional soft fill inside.
    /// </summary>
    private static void Ring(uint[] pixels, int width, int height, double cx, double cy, double radius, double thickness, uint color, double alpha, double fill)
    {
        if (alpha <= 0.002 || radius <= 0)
            return;

        var outer = radius + thickness / 2 + 1;
        var (left, top, right, bottom) = Clip(width, height, cx - outer, cy - outer, cx + outer, cy + outer);

        for (var y = top; y < bottom; y++)
        {
            for (var x = left; x < right; x++)
            {
                var dx = x + 0.5 - cx;
                var dy = y + 0.5 - cy;
                var distance = Math.Sqrt(dx * dx + dy * dy);
                var ring = Math.Clamp(thickness / 2 + 0.5 - Math.Abs(distance - radius), 0, 1) * alpha;
                var inside = Math.Clamp(radius - thickness / 2 + 0.5 - distance, 0, 1) * fill;
                var a = Math.Max(ring, inside);

                if (a > 0)
                    Blend(ref pixels[y * width + x], color, a);
            }
        }
    }

    /// <summary>
    /// The arrow with its tip at (tipX, tipY): shadow, outline, body.
    /// </summary>
    private static void Pointer(uint[] pixels, int width, int height, double tipX, double tipY, double scale)
    {
        var points = Arrow.Select(s => (X: tipX + s.X * scale, Y: tipY + s.Y * scale)).ToArray();
        var outline = Outline * Math.Max(1, scale * 0.85);
        var shadow = (X: 1.2 * scale, Y: 1.8 * scale);

        var minX = points.Min(m => m.X) - outline - 1;
        var minY = points.Min(m => m.Y) - outline - 1;
        var maxX = points.Max(m => m.X) + outline + shadow.X + 1;
        var maxY = points.Max(m => m.Y) + outline + shadow.Y + 1;
        var (left, top, right, bottom) = Clip(width, height, minX, minY, maxX, maxY);
        const double step = 1.0 / Samples;
        const double share = 1.0 / (Samples * Samples);

        for (var y = top; y < bottom; y++)
        {
            for (var x = left; x < right; x++)
            {
                double body = 0, edge = 0, dark = 0;

                for (var sy = 0; sy < Samples; sy++)
                {
                    for (var sx = 0; sx < Samples; sx++)
                    {
                        var px = x + (sx + 0.5) * step;
                        var py = y + (sy + 0.5) * step;
                        var (inside, distance) = Measure(points, px, py);

                        if (inside && distance >= outline)
                            body += share;
                        else if (inside || distance < outline)
                            edge += share;

                        var (shadowInside, shadowDistance) = Measure(points, px - shadow.X, py - shadow.Y);

                        if (shadowInside || shadowDistance < outline + 0.6)
                            dark += share;
                    }
                }

                if (body + edge + dark <= 0)
                    continue;

                ref var pixel = ref pixels[y * width + x];

                if (dark > 0)
                    Blend(ref pixel, 0xFF000000, dark * ShadowAlpha * (1 - body - edge));

                if (edge > 0)
                    Blend(ref pixel, 0xFF141414, edge);

                if (body > 0)
                    Blend(ref pixel, 0xFFFFFFFF, body / (1 - Math.Min(edge, 0.999)));
            }
        }
    }

    /// <summary>
    /// Whether (x, y) is inside the polygon (even-odd) and its distance to the nearest edge.
    /// </summary>
    internal static (bool Inside, double Distance) Measure((double X, double Y)[] points, double x, double y)
    {
        var inside = false;
        var best = double.MaxValue;

        for (int i = 0, j = points.Length - 1; i < points.Length; j = i++)
        {
            var (ax, ay) = points[j];
            var (bx, by) = points[i];

            if ((by > y) != (ay > y) && x < (ax - bx) * (y - by) / (ay - by) + bx)
                inside = !inside;

            var ex = ax - bx;
            var ey = ay - by;
            var length = ex * ex + ey * ey;
            var t = length == 0 ? 0 : Math.Clamp(((x - bx) * ex + (y - by) * ey) / length, 0, 1);
            var dx = x - (bx + t * ex);
            var dy = y - (by + t * ey);
            best = Math.Min(best, dx * dx + dy * dy);
        }

        return (inside, Math.Sqrt(best));
    }

    private static (int Left, int Top, int Right, int Bottom) Clip(int width, int height, double minX, double minY, double maxX, double maxY) =>
        ((int)Math.Max(0, Math.Floor(minX)), (int)Math.Max(0, Math.Floor(minY)), (int)Math.Min(width, Math.Ceiling(maxX)), (int)Math.Min(height, Math.Ceiling(maxY)));

    /// <summary>
    /// Paints <paramref name="color"/> over the pixel with coverage <paramref name="alpha"/>; the pixel stays opaque.
    /// </summary>
    internal static void Blend(ref uint pixel, uint color, double alpha)
    {
        alpha = Math.Clamp(alpha, 0, 1);

        if (alpha <= 0)
            return;

        var a = (int)Math.Round(alpha * 256);
        var r = Mix((pixel >> 16) & 0xFF, (color >> 16) & 0xFF, a);
        var g = Mix((pixel >> 8) & 0xFF, (color >> 8) & 0xFF, a);
        var b = Mix(pixel & 0xFF, color & 0xFF, a);
        pixel = 0xFF000000 | (r << 16) | (g << 8) | b;

        static uint Mix(uint under, uint over, int a) => (uint)((under * (256 - a) + over * a + 128) >> 8);
    }
}
