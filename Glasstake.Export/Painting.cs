namespace Glasstake.Export;

/// <summary>
/// Changes every frame on its way to the encoder: a look (background, corners, shadow) or a smaller size. Painters must
/// be deterministic (same input, same pixels on every machine), because text guides and docs diffs compare exports.
/// Pixels are 0xAARRGGBB, top-down.
/// </summary>
public interface IFramePainter
{
    /// <summary>
    /// The size of the painted frame for a frame of <paramref name="width"/> x <paramref name="height"/>.
    /// </summary>
    (int Width, int Height) OutputSize(int width, int height);

    /// <summary>
    /// Paints <paramref name="source"/> (width * height) into <paramref name="target"/> (the size from
    /// <see cref="OutputSize"/>). Called with the same size for every frame of one export, so a painter may cache
    /// what does not depend on the frame.
    /// </summary>
    void Paint(uint[] source, int width, int height, uint[] target);
}

/// <summary>
/// A painter whose picture depends on when the frame plays (A4's cursor; time-based stages can share it). The exporter
/// calls <see cref="Seek"/> with the frame's start time before each <see cref="IFramePainter.Paint"/>.
/// </summary>
public interface ITimedPainter
{
    /// <param name="timeMs">When the frame starts, in milliseconds from the start of the exported frames.</param>
    void Seek(int timeMs);
}

public static class FramePainters
{
    /// <summary>
    /// Paints with <paramref name="first"/>, then with <paramref name="second"/>. Either may be null.
    /// </summary>
    public static IFramePainter? Then(this IFramePainter? first, IFramePainter? second) =>
        first == null ? second : second == null ? first : new Chain(first, second);

    private sealed class Chain(IFramePainter first, IFramePainter second) : IFramePainter, ITimedPainter
    {
        private uint[]? _middle;

        public void Seek(int timeMs)
        {
            (first as ITimedPainter)?.Seek(timeMs);
            (second as ITimedPainter)?.Seek(timeMs);
        }

        public (int Width, int Height) OutputSize(int width, int height)
        {
            var (w, h) = first.OutputSize(width, height);
            return second.OutputSize(w, h);
        }

        public void Paint(uint[] source, int width, int height, uint[] target)
        {
            var (w, h) = first.OutputSize(width, height);

            if (_middle == null || _middle.Length != w * h)
                _middle = new uint[w * h];

            first.Paint(source, width, height, _middle);
            second.Paint(_middle, w, h, target);
        }
    }
}

/// <summary>
/// Scales frames down to fit into a box, keeping the aspect ratio; never scales up (that only blurs screen text).
/// Averages the source pixels each target pixel covers, in integer math, so the result is exact and the same on every
/// machine.
/// </summary>
/// <param name="MaxWidth">Widest allowed frame; null for no limit.</param>
/// <param name="MaxHeight">Highest allowed frame; null for no limit.</param>
/// <param name="Even">Rounds width and height down to even numbers, as H.264 needs.</param>
public sealed record Resize(int? MaxWidth, int? MaxHeight, bool Even = false) : IFramePainter
{
    private long[]? _rows;

    public (int Width, int Height) OutputSize(int width, int height) => Fit(width, height, MaxWidth, MaxHeight, Even);

    /// <summary>
    /// The size of a <paramref name="width"/> x <paramref name="height"/> frame scaled down to fit into the box. With
    /// <paramref name="even"/>, a frame that is not scaled loses its odd last column or row (cropped, not scaled).
    /// </summary>
    public static (int Width, int Height) Fit(int width, int height, int? maxWidth, int? maxHeight, bool even = false)
    {
        long w = width, h = height;

        if (maxWidth is { } mw && w > mw)
        {
            h = Math.Max(1, h * mw / w);
            w = mw;
        }

        if (maxHeight is { } mh && h > mh)
        {
            w = Math.Max(1, w * mh / h);
            h = mh;
        }

        if (even)
        {
            w = Math.Max(2, w & ~1);
            h = Math.Max(2, h & ~1);
        }

        return ((int)w, (int)h);
    }

    public void Paint(uint[] source, int width, int height, uint[] target)
    {
        var (tw, th) = OutputSize(width, height);

        //Not scaled, only rounded down to even: crop the last column or row instead of blurring the whole frame.
        if (Fit(width, height, MaxWidth, MaxHeight) == (width, height))
        {
            if (tw > width || th > height)
                Array.Fill(target, 0xFF000000);

            for (var y = 0; y < Math.Min(th, height); y++)
                Array.Copy(source, y * width, target, y * tw, Math.Min(tw, width));

            return;
        }

        //Horizontal pass: each target column sums the source columns it covers, weighted by the overlap on a grid of
        //width * tw units (source pixel i spans [i * tw, (i + 1) * tw), target pixel x spans [x * width, (x + 1) * width)).
        //Sums per channel, not divided yet: the vertical pass divides once, so nothing is rounded twice.
        var rows = _rows != null && _rows.Length == tw * height * 4 ? _rows : _rows = new long[tw * height * 4];
        Array.Clear(rows);

        for (var y = 0; y < height; y++)
        {
            var line = y * width;

            for (var x = 0; x < tw; x++)
            {
                long start = (long)x * width, end = start + width;
                var at = (y * tw + x) * 4;

                for (var i = (int)(start / tw); i < width && (long)i * tw < end; i++)
                {
                    var weight = Math.Min(end, (long)(i + 1) * tw) - Math.Max(start, (long)i * tw);

                    if (weight <= 0)
                        continue;

                    var pixel = source[line + i];
                    rows[at] += ((pixel >> 24) & 0xFF) * weight;
                    rows[at + 1] += ((pixel >> 16) & 0xFF) * weight;
                    rows[at + 2] += ((pixel >> 8) & 0xFF) * weight;
                    rows[at + 3] += (pixel & 0xFF) * weight;
                }
            }
        }

        //Vertical pass on a grid of height * th units; the total weight is width * height.
        var total = (long)width * height;

        for (var y = 0; y < th; y++)
        {
            long start = (long)y * height, end = start + height;

            for (var x = 0; x < tw; x++)
            {
                long a = 0, r = 0, g = 0, b = 0;

                for (var j = (int)(start / th); j < height && (long)j * th < end; j++)
                {
                    var weight = Math.Min(end, (long)(j + 1) * th) - Math.Max(start, (long)j * th);

                    if (weight <= 0)
                        continue;

                    var at = (j * tw + x) * 4;
                    a += rows[at] * weight;
                    r += rows[at + 1] * weight;
                    g += rows[at + 2] * weight;
                    b += rows[at + 3] * weight;
                }

                target[y * tw + x] = (Round(a, total) << 24) | (Round(r, total) << 16) | (Round(g, total) << 8) | Round(b, total);
            }
        }
    }

    private static uint Round(long sum, long total) => (uint)Math.Min(255, (sum + total / 2) / total);
}
