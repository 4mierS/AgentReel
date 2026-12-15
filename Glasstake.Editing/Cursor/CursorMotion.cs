using Glasstake.Capture;

namespace Glasstake.Editing.Cursor;

/// <summary>
/// The cursor at one moment of a video: where its tip is (recording pixels), how far it is pressed in (1 = not pressed,
/// smaller while a click goes down) and the click effects showing.
/// </summary>
public readonly record struct CursorState(bool Visible, double X, double Y, double Press, IReadOnlyList<ClickMark> Marks);

/// <param name="Progress">0 when the click happens, 1 when its effect is gone.</param>
public readonly record struct ClickMark(double X, double Y, double Progress);

/// <summary>
/// Where the drawn cursor is at any time of a video (A4). Two sources:
/// <list type="bullet">
/// <item>Filmed videos know only the clicks (the player clicks through UI Automation or a guarded mouse click and puts
/// the real cursor back): the cursor glides to each click with an eased move that ends exactly when the click happens,
/// so a viewer sees where it goes, then rests there until it leaves for the next one.</item>
/// <item>Hand recordings with a cursor track: the recorded path, smoothed over a short time window.</item>
/// </list>
/// Pure math in recording time and pixels; the same inputs give the same states everywhere.
/// </summary>
public sealed class CursorMotion
{
    /// <summary>How long a click effect shows.</summary>
    public const int EffectMs = 500;

    /// <summary>How long the cursor is pressed in at a click.</summary>
    public const int PressMs = 220;

    /// <summary>How long the cursor rests on a click before it may leave for the next one.</summary>
    public const int DwellMs = 180;

    private readonly IReadOnlyList<Move> _moves;
    private readonly IReadOnlyList<CursorSample> _samples;
    private readonly int _window;
    private readonly (double X, double Y) _rest;

    private CursorMotion(IReadOnlyList<CursorPress> clicks, IReadOnlyList<Move> moves, IReadOnlyList<CursorSample> samples, int window, (double X, double Y) rest)
    {
        Clicks = clicks;
        _moves = moves;
        _samples = samples;
        _window = window;
        _rest = rest;
    }

    public IReadOnlyList<CursorPress> Clicks { get; }

    /// <summary>
    /// True when the cursor comes from a recorded track (hand recording), false when it glides between clicks.
    /// </summary>
    public bool Recorded => _samples.Count > 0;

    /// <summary>
    /// A move from one place to the next, eased in and out over [<see cref="StartMs"/>, <see cref="EndMs"/>].
    /// </summary>
    public readonly record struct Move(int StartMs, int EndMs, double FromX, double FromY, double ToX, double ToY);

    public IReadOnlyList<Move> Moves => _moves;

    /// <summary>
    /// Glides between <paramref name="clicks"/> (in time order). Before the first move the cursor rests in the middle of
    /// the <paramref name="width"/> x <paramref name="height"/> frame.
    /// </summary>
    /// <param name="smoothing">0 to 100: longer, calmer moves with higher values.</param>
    public static CursorMotion FromClicks(IReadOnlyList<CursorPress> clicks, int width, int height, int smoothing)
    {
        var ordered = clicks.OrderBy(o => o.Ms).ToList();
        var moves = new List<Move>();
        var (x, y) = (width / 2.0, height / 2.0);
        var free = 0;

        foreach (var click in ordered)
        {
            var distance = Math.Sqrt((click.X - x) * (click.X - x) + (click.Y - y) * (click.Y - y));

            if (distance >= 0.5)
            {
                var wanted = MoveMs(distance, smoothing);
                var start = Math.Max(free, click.Ms - wanted);

                //No time left (two clicks at once): the cursor jumps.
                moves.Add(new Move(Math.Min(start, click.Ms), click.Ms, x, y, click.X, click.Y));
            }

            (x, y) = (click.X, click.Y);
            free = click.Ms + DwellMs;
        }

        return new CursorMotion(ordered, moves, [], 0, (width / 2.0, height / 2.0));
    }

    /// <summary>
    /// Follows a recorded track, smoothed over ±<paramref name="smoothing"/> × 2.5 ms.
    /// </summary>
    public static CursorMotion FromTrack(CursorTrack track, int smoothing)
    {
        var samples = track.Samples.OrderBy(o => o.Ms).ToList();
        return new CursorMotion(track.Clicks.OrderBy(o => o.Ms).ToList(), [], samples, (int)Math.Round(Math.Clamp(smoothing, 0, 100) * 2.5), (0, 0));
    }

    /// <summary>
    /// How long a move over <paramref name="distance"/> pixels takes: longer for far moves, calmer with more smoothing.
    /// </summary>
    public static int MoveMs(double distance, int smoothing)
    {
        var calm = 0.6 + Math.Clamp(smoothing, 0, 100) / 100.0 * 0.8;
        return (int)Math.Round(Math.Clamp((220 + 0.45 * distance) * calm, 150, 1400));
    }

    /// <summary>
    /// Slow start, slow end (cubic).
    /// </summary>
    public static double EaseInOut(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
    }

    /// <summary>
    /// Fast start, slow end (cubic).
    /// </summary>
    public static double EaseOut(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return 1 - Math.Pow(1 - t, 3);
    }

    public CursorState At(int ms)
    {
        var (visible, x, y) = Recorded ? Smoothed(ms) : Glide(ms);
        var press = 1.0;
        var marks = new List<ClickMark>();

        foreach (var click in Clicks)
        {
            if (click.Ms > ms)
                break;

            var since = ms - click.Ms;

            if (since < PressMs)
                press = Math.Min(press, 1 - 0.18 * Math.Sin(Math.PI * since / PressMs));

            if (since < EffectMs)
                marks.Add(new ClickMark(click.X, click.Y, (double)since / EffectMs));
        }

        return new CursorState(visible, x, y, press, marks);
    }

    /// <summary>
    /// The times when the picture changes from moment to moment (moves, clicks), merged and in order. Outside them the
    /// cursor stands still, so a long frame there can stay one frame.
    /// </summary>
    public IReadOnlyList<(int StartMs, int EndMs)> Busy()
    {
        var spans = new List<(int, int)>();

        foreach (var click in Clicks)
            spans.Add((click.Ms, click.Ms + EffectMs));

        foreach (var move in _moves)
            spans.Add((move.StartMs, move.EndMs + 1));

        for (var i = 0; i + 1 < _samples.Count; i++)
        {
            if (_samples[i].X != _samples[i + 1].X || _samples[i].Y != _samples[i + 1].Y)
                spans.Add((_samples[i].Ms - _window, _samples[i + 1].Ms + _window + 1));
        }

        return Merge(spans);
    }

    public static IReadOnlyList<(int StartMs, int EndMs)> Merge(IEnumerable<(int StartMs, int EndMs)> spans)
    {
        var merged = new List<(int StartMs, int EndMs)>();

        foreach (var (start, end) in spans.Where(w => w.EndMs > w.StartMs).OrderBy(o => o.StartMs))
        {
            if (merged.Count > 0 && start <= merged[^1].EndMs)
                merged[^1] = (merged[^1].StartMs, Math.Max(merged[^1].EndMs, end));
            else
                merged.Add((start, end));
        }

        return merged;
    }

    private (bool Visible, double X, double Y) Glide(int ms)
    {
        var (x, y) = _rest;

        foreach (var move in _moves)
        {
            if (ms >= move.EndMs)
            {
                (x, y) = (move.ToX, move.ToY);
                continue;
            }

            if (ms > move.StartMs)
            {
                var t = EaseInOut((double)(ms - move.StartMs) / (move.EndMs - move.StartMs));
                (x, y) = (move.FromX + (move.ToX - move.FromX) * t, move.FromY + (move.ToY - move.FromY) * t);
            }
            else
            {
                (x, y) = (move.FromX, move.FromY);
            }

            break;
        }

        return (true, x, y);
    }

    /// <summary>
    /// The recorded position averaged over ±window ms (9 taps, triangular weights). Hidden before the first sample.
    /// </summary>
    private (bool Visible, double X, double Y) Smoothed(int ms)
    {
        if (ms < _samples[0].Ms)
            return (false, _samples[0].X, _samples[0].Y);

        if (_window == 0)
        {
            var (rx, ry) = Raw(ms);
            return (true, rx, ry);
        }

        double x = 0, y = 0, total = 0;

        for (var k = -4; k <= 4; k++)
        {
            var weight = 5 - Math.Abs(k);
            var (px, py) = Raw(ms + k * _window / 4.0);
            x += px * weight;
            y += py * weight;
            total += weight;
        }

        return (true, x / total, y / total);
    }

    /// <summary>
    /// The recorded position at <paramref name="ms"/>: samples are taken on change about every 15 ms, so close samples
    /// are joined by a line and a sample after a pause is reached in the last 30 ms before it.
    /// </summary>
    private (double X, double Y) Raw(double ms)
    {
        if (ms <= _samples[0].Ms)
            return (_samples[0].X, _samples[0].Y);

        //The last sample at or before ms.
        int low = 0, high = _samples.Count - 1;

        while (low < high)
        {
            var middle = (low + high + 1) / 2;

            if (_samples[middle].Ms <= ms)
                low = middle;
            else
                high = middle - 1;
        }

        var a = _samples[low];

        if (low + 1 >= _samples.Count)
            return (a.X, a.Y);

        var b = _samples[low + 1];
        var from = Math.Max(a.Ms, b.Ms - 30);

        if (ms <= from)
            return (a.X, a.Y);

        var t = (ms - from) / Math.Max(1, b.Ms - from);
        return (a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
    }
}
