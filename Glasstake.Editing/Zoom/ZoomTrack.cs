namespace Glasstake.Editing.Zoom;

/// <summary>
/// One zoom in recording time: the view eases in from <see cref="StartMs"/>, holds until <see cref="EndMs"/> and
/// eases back out after it (or pans straight to the next zoom when that starts in the meantime).
/// </summary>
/// <param name="View">The part of the frame shown while the zoom holds (see <see cref="ZoomGeometry.View"/>).</param>
/// <param name="EaseMs">How long the zoom takes to move in and out; 0 cuts.</param>
/// <param name="Id">The zoom it came from, for listing.</param>
public sealed record ZoomSpan(int StartMs, int EndMs, ZoomRect View, int EaseMs = ZoomGeometry.DefaultEaseMs, string? Id = null);

/// <summary>
/// A sub-frame of an export: <see cref="Index"/> is the source frame, <see cref="View"/> the part of it to show
/// (null for the whole frame, as filmed).
/// </summary>
public readonly record struct ZoomFrame(int Index, int StartMs, int DelayMs, ZoomRect? View);

/// <summary>
/// The view of every moment of a recording, from its zoom spans. Built once, then asked per frame.
/// </summary>
public sealed class ZoomTrack
{
    /// <summary>
    /// A move from <see cref="From"/> to <see cref="To"/> over [Start, End), stopped early at <see cref="Cut"/> when
    /// the next zoom starts before it is done (it holds the view it reached).
    /// </summary>
    private readonly record struct Move(double Start, double End, ZoomRect From, ZoomRect To, double Cut)
    {
        public double Stop => Math.Min(End, Cut);

        public ZoomRect At(double t) => End <= Start ? To : ZoomGeometry.Lerp(From, To, ZoomGeometry.Ease((t - Start) / (End - Start)));
    }

    private readonly List<Move> _moves = [];

    public ZoomTrack(IEnumerable<ZoomSpan> spans, int width, int height)
    {
        if (width < 1 || height < 1)
            throw new ArgumentOutOfRangeException(nameof(width), "The frame must have a positive size.");

        Width = width;
        Height = height;

        //Later zooms win: a zoom ends where the next one starts.
        var sorted = spans.Where(w => w.EndMs > w.StartMs && !w.View.IsEmpty).OrderBy(o => o.StartMs).ThenBy(o => o.EndMs).ToList();
        var full = ZoomRect.Full(width, height);
        var kept = new List<ZoomSpan>();

        for (var i = 0; i < sorted.Count; i++)
        {
            var span = sorted[i];
            var end = i + 1 < sorted.Count ? Math.Min(span.EndMs, sorted[i + 1].StartMs) : span.EndMs;

            if (end > span.StartMs)
                kept.Add(span with { EndMs = end, View = Clamp(span.View) });
        }

        Spans = kept;

        for (var i = 0; i < kept.Count; i++)
        {
            var span = kept[i];
            var ease = Math.Clamp(span.EaseMs, 0, ZoomGeometry.MaxEaseMs);
            var next = i + 1 < kept.Count ? kept[i + 1].StartMs : double.PositiveInfinity;

            //In: from wherever the view is (the whole frame, or a zoom still moving out) to this zoom.
            _moves.Add(new Move(span.StartMs, span.StartMs + ease, Evaluate(span.StartMs), span.View, span.EndMs));

            //Out: back to the whole frame, unless the next zoom takes over first (then it pans from here).
            _moves.Add(new Move(span.EndMs, span.EndMs + ease, Evaluate(span.EndMs), full, next));
        }
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>
    /// The zooms in time order, each ending at the latest where the next one starts.
    /// </summary>
    public IReadOnlyList<ZoomSpan> Spans { get; }

    public bool IsEmpty => Spans.Count == 0;

    /// <summary>
    /// The view at <paramref name="ms"/>; null when the whole frame shows (no zoom), so a frame is passed on unchanged.
    /// </summary>
    public ZoomRect? ViewAt(double ms)
    {
        var view = Evaluate(ms);
        return view.IsFull(Width, Height) ? null : view;
    }

    /// <summary>
    /// The times where the view is moving: [start, end) of every ease that is not cut to nothing.
    /// </summary>
    public IEnumerable<(double Start, double End)> Moving() => _moves.Where(w => w.Stop > w.Start).Select(s => (s.Start, s.Stop));

    /// <summary>
    /// The frames of the export: every frame that shows a moving view is split into sub-frames of at most
    /// <paramref name="stepMs"/> (so a zoom on a frame held for 2 s still moves smoothly), and frames are split where a
    /// zoom starts, holds or ends. Each sub-frame shows the view at its start. The total duration stays the same.
    /// </summary>
    /// <param name="delays">How long each frame shows, in order.</param>
    /// <param name="stepMs">Longest sub-frame while the view moves; 1000 / frame rate.</param>
    public List<ZoomFrame> Split(IReadOnlyList<int> delays, int stepMs)
    {
        stepMs = Math.Max(10, stepMs);

        //Every time the view starts or stops moving, and the ticks while it moves.
        var points = new SortedSet<int>();

        foreach (var move in _moves)
        {
            var start = (int)Math.Round(move.Start);
            var stop = double.IsPositiveInfinity(move.Stop) ? int.MaxValue : (int)Math.Round(move.Stop);
            points.Add(start);

            if (stop == int.MaxValue)
                continue;

            points.Add(stop);

            for (var t = start + stepMs; t < stop; t += stepMs)
                points.Add(t);
        }

        var frames = new List<ZoomFrame>(delays.Count);
        var elapsed = 0;

        for (var i = 0; i < delays.Count; i++)
        {
            var delay = Math.Max(0, delays[i]);
            var end = elapsed + delay;
            var from = elapsed;

            foreach (var cut in points.GetViewBetween(elapsed + 1, Math.Max(elapsed + 1, end - 1)))
            {
                if (cut <= from || cut >= end)
                    continue;

                frames.Add(new ZoomFrame(i, from, cut - from, ViewAt(from)));
                from = cut;
            }

            frames.Add(new ZoomFrame(i, from, end - from, ViewAt(from)));
            elapsed = end;
        }

        return frames;
    }

    private ZoomRect Evaluate(double ms)
    {
        var view = ZoomRect.Full(Width, Height);

        foreach (var move in _moves)
        {
            if (ms < move.Start)
                break;

            if (ms < move.Stop)
                return move.At(ms);

            view = move.At(move.Stop);
        }

        return view;
    }

    private ZoomRect Clamp(ZoomRect view)
    {
        var w = Math.Clamp(view.Width, 1, Width);
        var h = Math.Clamp(view.Height, 1, Height);
        return new ZoomRect(Math.Clamp(view.X, 0, Width - w), Math.Clamp(view.Y, 0, Height - h), w, h);
    }
}
