using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Glasstake.Capture;

/// <summary>
/// Samples the cursor position and the left button about 60 times a second while a recording runs (A4). Only changes
/// are kept, so a still cursor costs nothing. Positions are in physical screen pixels minus the recorded area's corner;
/// the host must be per-monitor DPI aware (the MCP server and Studio are) for them to match the frames.
/// </summary>
internal sealed class CursorRecorder
{
    private const int SampleMs = 15;
    private const int LeftButton = 0x01;

    private readonly Stopwatch _clock;
    private readonly int _originX;
    private readonly int _originY;
    private readonly CancellationTokenSource _stop = new();
    private readonly List<CursorSample> _samples = [];
    private readonly List<CursorPress> _presses = [];
    private Task? _loop;

    private CursorRecorder(Stopwatch clock, int originX, int originY)
    {
        _clock = clock;
        _originX = originX;
        _originY = originY;
    }

    public static CursorRecorder Start(Stopwatch clock, int originX, int originY)
    {
        var recorder = new CursorRecorder(clock, originX, originY);
        recorder._loop = Task.Run(recorder.RunAsync);
        return recorder;
    }

    public async Task<CursorTrack> StopAsync()
    {
        await _stop.CancelAsync();

        try
        {
            await _loop!;
        }
        catch (OperationCanceledException)
        {
        }

        return new CursorTrack(_samples, _presses);
    }

    private async Task RunAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(SampleMs));
        var down = false;

        do
        {
            if (!GetCursorPos(out var point))
                continue;

            var ms = (int)_clock.ElapsedMilliseconds;
            var x = point.X - _originX;
            var y = point.Y - _originY;

            if (_samples.Count == 0 || _samples[^1].X != x || _samples[^1].Y != y)
                _samples.Add(new CursorSample(ms, x, y));

            var pressed = (GetAsyncKeyState(LeftButton) & 0x8000) != 0;

            if (pressed && !down)
                _presses.Add(new CursorPress(ms, x, y, CursorPresses.CountOf(_presses, ms, x, y, (int)GetDoubleClickTime())));

            down = pressed;
        }
        while (await timer.WaitForNextTickAsync(_stop.Token));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();
}

public static class CursorPresses
{
    /// <summary>
    /// 2 when a press at (<paramref name="x"/>, <paramref name="y"/>) follows a single press within the double-click time
    /// and 4 pixels, else 1.
    /// </summary>
    public static int CountOf(IReadOnlyList<CursorPress> before, int ms, int x, int y, int doubleClickMs)
    {
        if (before.Count == 0)
            return 1;

        var last = before[^1];
        return last.Count == 1 && ms - last.Ms <= doubleClickMs && Math.Abs(last.X - x) <= 4 && Math.Abs(last.Y - y) <= 4 ? 2 : 1;
    }
}
