using Glasstake.Export;

namespace Glasstake.Editing.Zoom;

/// <summary>
/// Crop and scale: shows one part of a frame at the frame's full size. Bilinear in integer math (weights in 1/256
/// steps, computed once per row and column), so the same frame and view give the same pixels on every machine.
/// </summary>
public static class ZoomRenderer
{
    /// <summary>
    /// Paints <paramref name="view"/> of <paramref name="source"/> (width * height, 0xAARRGGBB) into
    /// <paramref name="target"/> (the same size). Null or the whole frame copies the frame unchanged.
    /// </summary>
    public static void Render(uint[] source, int width, int height, ZoomRect? view, uint[] target)
    {
        if (source.Length < width * height || target.Length < width * height)
            throw new ArgumentException("The pixel arrays must hold width * height pixels.");

        if (view is not { } v || v.IsFull(width, height) || v.IsEmpty)
        {
            Array.Copy(source, target, width * height);
            return;
        }

        var (x0, x1, fx) = Axis(v.X, v.Width, width);
        var (y0, y1, fy) = Axis(v.Y, v.Height, height);

        for (var y = 0; y < height; y++)
        {
            var top = y0[y] * width;
            var bottom = y1[y] * width;
            var wy = fy[y];
            var line = y * width;

            for (var x = 0; x < width; x++)
            {
                var wx = fx[x];
                target[line + x] = Blend(source[top + x0[x]], source[top + x1[x]], source[bottom + x0[x]], source[bottom + x1[x]], wx, wy);
            }
        }
    }

    /// <summary>
    /// For every output pixel along one axis: the two source pixels around its center and the weight (0 to 256) of
    /// the second one.
    /// </summary>
    private static (int[] First, int[] Second, int[] Weight) Axis(double start, double length, int size)
    {
        var first = new int[size];
        var second = new int[size];
        var weight = new int[size];
        var scale = length / size;

        //Samples stay inside the view, so nothing outside it bleeds into the edge pixels.
        var lowest = Math.Clamp(start, 0, size - 1);
        var highest = Math.Clamp(start + length - 1, lowest, size - 1);

        for (var i = 0; i < size; i++)
        {
            var at = Math.Clamp(start + (i + 0.5) * scale - 0.5, lowest, highest);
            var low = (int)Math.Floor(at);
            first[i] = low;
            second[i] = Math.Min(low + 1, size - 1);
            weight[i] = (int)Math.Round((at - low) * 256);
        }

        return (first, second, weight);
    }

    private static uint Blend(uint a, uint b, uint c, uint d, int wx, int wy)
    {
        if (wx == 0 && wy == 0)
            return a;

        uint result = 0;

        for (var shift = 0; shift <= 24; shift += 8)
        {
            long top = ((a >> shift) & 0xFF) * (256 - wx) + ((b >> shift) & 0xFF) * wx;
            long bottom = ((c >> shift) & 0xFF) * (256 - wx) + ((d >> shift) & 0xFF) * wx;
            var value = (top * (256 - wy) + bottom * wy + 32768) >> 16;
            result |= (uint)Math.Min(255, value) << shift;
        }

        return result;
    }
}

/// <summary>
/// The zoom stage of an export: paints each frame with its own view, keeping the frame's size. With a track it is an
/// <see cref="ITimedPainter"/>: the exporter seeks it to each frame's start time, so other stages that split frames too
/// (A4's cursor) can come before or after it. Without a seek (or a track) the views are used in order, one per Paint.
/// </summary>
public sealed class ZoomPainter(IReadOnlyList<ZoomRect?> views, ZoomTrack? track = null) : IFramePainter, ITimedPainter
{
    private int _next;
    private bool _seeked;
    private ZoomRect? _view;

    public IReadOnlyList<ZoomRect?> Views { get; } = views;

    public ZoomTrack? Track { get; } = track;

    public (int Width, int Height) OutputSize(int width, int height) => (width, height);

    public void Seek(int timeMs)
    {
        if (Track == null)
            return;

        _seeked = true;
        _view = Track.ViewAt(timeMs);
    }

    public void Paint(uint[] source, int width, int height, uint[] target)
    {
        var view = _seeked ? _view : Views.Count == 0 ? null : Views[_next % Views.Count];
        _next++;
        ZoomRenderer.Render(source, width, height, view, target);
    }
}
