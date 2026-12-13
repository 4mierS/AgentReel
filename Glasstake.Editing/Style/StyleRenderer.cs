using Glasstake.Export;

namespace Glasstake.Editing.Style;

/// <summary>
/// Paints a <see cref="VideoStyle"/>: the frame (the filmed window) centered on the background with padding, its
/// corners rounded and a soft shadow under it. Integer math only (anti-aliased corners by 4x4 supersampling, the
/// shadow by three box blurs), so the same frame and style give the same pixels on every machine. The background and
/// shadow are computed once per frame size.
/// </summary>
public sealed class StyleRenderer(VideoStyle style) : IFramePainter
{
    private readonly VideoStyle _style = style.Validate();

    private int _width = -1, _height = -1;
    private uint[] _base = [];
    private byte[] _mask = [];
    private int _left, _top, _canvasWidth;

    public VideoStyle Style => _style;

    public (int Width, int Height) OutputSize(int width, int height)
    {
        var w = width + 2 * _style.Padding;
        var h = height + 2 * _style.Padding;

        if (_style.Aspect != null)
        {
            var (aw, ah) = VideoStyle.ParseAspect(_style.Aspect);

            //Widen whichever side is too short; ceiling division so the window always fits.
            if ((long)w * ah < (long)h * aw)
                w = (int)(((long)h * aw + ah - 1) / ah);
            else if ((long)w * ah > (long)h * aw)
                h = (int)(((long)w * ah + aw - 1) / aw);
        }

        return (w, h);
    }

    /// <summary>
    /// Where the frame lands in the painted picture: left, top (the frame keeps its size).
    /// </summary>
    public (int Left, int Top) Offset(int width, int height)
    {
        var (w, h) = OutputSize(width, height);
        return ((w - width) / 2, (h - height) / 2);
    }

    public void Paint(uint[] source, int width, int height, uint[] target)
    {
        Prepare(width, height);
        Array.Copy(_base, target, _base.Length);

        for (var y = 0; y < height; y++)
        {
            var row = (y + _top) * _canvasWidth + _left;

            for (var x = 0; x < width; x++)
            {
                var cover = _mask[y * width + x];

                if (cover == 255)
                    target[row + x] = source[y * width + x] | 0xFF000000;
                else if (cover != 0)
                    target[row + x] = Blend(target[row + x], source[y * width + x], cover);
            }
        }
    }

    /// <summary>
    /// Paints one frame into a new array; for previews.
    /// </summary>
    public (uint[] Pixels, int Width, int Height) Render(uint[] source, int width, int height)
    {
        var (w, h) = OutputSize(width, height);
        var target = new uint[w * h];
        Paint(source, width, height, target);
        return (target, w, h);
    }

    private void Prepare(int width, int height)
    {
        if (width == _width && height == _height)
            return;

        var (cw, ch) = OutputSize(width, height);
        (_left, _top) = Offset(width, height);
        _canvasWidth = cw;
        _width = width;
        _height = height;

        var radius = Math.Min(_style.CornerRadius, Math.Min(width, height) / 2);
        _mask = RoundedMask(width, height, radius);
        _base = Background(cw, ch);

        if (_style.Shadow > 0 && (_style.Padding > 0 || _style.Aspect != null))
            DrawShadow(_base, cw, ch, width, height, radius);
    }

    private uint[] Background(int width, int height)
    {
        var pixels = new uint[width * height];
        var from = VideoStyle.ParseColor(_style.Background);

        if (_style.BackgroundTo == null)
        {
            Array.Fill(pixels, from);
            return pixels;
        }

        var to = VideoStyle.ParseColor(_style.BackgroundTo);

        //Direction in fixed point. The pixel centers in doubled coordinates around the middle ((2x + 1 - width) / 2) are
        //projected onto it; t = (projection + reach) / (2 * reach) runs from 0 to 1 across the picture.
        long dx = (long)Math.Round(Math.Cos(_style.GradientAngle * Math.PI / 180) * 4096);
        long dy = (long)Math.Round(Math.Sin(_style.GradientAngle * Math.PI / 180) * 4096);
        var reach = Math.Max(1, Math.Abs(dx) * (width - 1) + Math.Abs(dy) * (height - 1));

        for (var y = 0; y < height; y++)
        {
            var py = (2L * y + 1 - height) * dy;

            for (var x = 0; x < width; x++)
            {
                var projection = Math.Clamp((2L * x + 1 - width) * dx + py, -reach, reach);
                pixels[y * width + x] = Mix(from, to, reach - projection, reach + projection, 2 * reach);
            }
        }

        return pixels;
    }

    private void DrawShadow(uint[] canvas, int width, int height, int frameWidth, int frameHeight, int radius)
    {
        //The frame's shape where it lands, moved down by the offset, then blurred.
        var alpha = new int[width * height];
        var shape = RoundedMask(frameWidth, frameHeight, radius);
        var top = _top + _style.ShadowOffset;

        for (var y = 0; y < frameHeight; y++)
        {
            var cy = y + top;

            if (cy < 0 || cy >= height)
                continue;

            for (var x = 0; x < frameWidth; x++)
                alpha[cy * width + x + _left] = shape[y * frameWidth + x];
        }

        var box = _style.ShadowBlur / 3;

        if (box > 0)
        {
            var line = new int[Math.Max(width, height)];

            for (var pass = 0; pass < 3; pass++)
            {
                BlurRows(alpha, width, height, box, line);
                BlurColumns(alpha, width, height, box, line);
            }
        }

        for (var i = 0; i < canvas.Length; i++)
        {
            var a = alpha[i] * _style.Shadow / 100;

            if (a > 0)
                canvas[i] = Mix(canvas[i], 0xFF000000, 255 - a, a, 255);
        }
    }

    private static void BlurRows(int[] values, int width, int height, int radius, int[] line)
    {
        var size = 2 * radius + 1;

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            Array.Copy(values, row, line, 0, width);
            var sum = 0;

            for (var x = -radius; x <= radius; x++)
                sum += x >= 0 && x < width ? line[x] : 0;

            for (var x = 0; x < width; x++)
            {
                values[row + x] = (sum + size / 2) / size;
                var leave = x - radius;
                var enter = x + radius + 1;
                sum += (enter < width ? line[enter] : 0) - (leave >= 0 ? line[leave] : 0);
            }
        }
    }

    private static void BlurColumns(int[] values, int width, int height, int radius, int[] line)
    {
        var size = 2 * radius + 1;

        for (var x = 0; x < width; x++)
        {
            for (var y = 0; y < height; y++)
                line[y] = values[y * width + x];

            var sum = 0;

            for (var y = -radius; y <= radius; y++)
                sum += y >= 0 && y < height ? line[y] : 0;

            for (var y = 0; y < height; y++)
            {
                values[y * width + x] = (sum + size / 2) / size;
                var leave = y - radius;
                var enter = y + radius + 1;
                sum += (enter < height ? line[enter] : 0) - (leave >= 0 ? line[leave] : 0);
            }
        }
    }

    /// <summary>
    /// How much of each pixel (0 to 255) lies inside a rectangle of this size with rounded corners: 255 everywhere but
    /// in the corners, where 16 sample points per pixel are tested against the corner circle.
    /// </summary>
    internal static byte[] RoundedMask(int width, int height, int radius)
    {
        var mask = new byte[width * height];
        Array.Fill(mask, (byte)255);

        if (radius <= 0)
            return mask;

        //In 1/8 pixel units: sample k of pixel x sits at 8x + 2k + 1, the corner circle's center at 8 * radius.
        long center = 8L * radius, limit = center * center;

        for (var y = 0; y < radius; y++)
        {
            for (var x = 0; x < radius; x++)
            {
                var inside = 0;

                for (var j = 0; j < 4; j++)
                {
                    var qy = 8L * y + 2 * j + 1 - center;

                    for (var i = 0; i < 4; i++)
                    {
                        var qx = 8L * x + 2 * i + 1 - center;

                        if (qx * qx + qy * qy <= limit)
                            inside++;
                    }
                }

                var cover = (byte)((inside * 255 + 8) / 16);

                //The same value in all four corners, mirrored.
                mask[y * width + x] = cover;
                mask[y * width + (width - 1 - x)] = cover;
                mask[(height - 1 - y) * width + x] = cover;
                mask[(height - 1 - y) * width + (width - 1 - x)] = cover;
            }
        }

        return mask;
    }

    private static uint Blend(uint under, uint over, int cover) => Mix(under, over | 0xFF000000, 255 - cover, cover, 255);

    /// <summary>
    /// (a * wa + b * wb) / total per channel, rounded, opaque.
    /// </summary>
    private static uint Mix(uint a, uint b, long wa, long wb, long total)
    {
        uint Channel(int shift) => (uint)((((a >> shift) & 0xFF) * wa + ((b >> shift) & 0xFF) * wb + total / 2) / total);

        return 0xFF000000 | (Channel(16) << 16) | (Channel(8) << 8) | Channel(0);
    }
}
