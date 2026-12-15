using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using Xunit;

namespace Glasstake.Capture.Tests;

/// <summary>
/// The cursor track of hand recordings (A4): positions relative to the recorded area, saved next to the frames, only
/// when asked for.
/// </summary>
public class CursorTrackTests
{
    [CaptureFact]
    public async Task RecordsTheCursorRelativeToTheRegionWhenAsked()
    {
        await using var service = new WgcCaptureService();
        var monitor = service.ListTargets().Single(s => s.Kind == CaptureTargetKind.Monitor && s.IsPrimary);
        var folder = Path.Combine(Path.GetTempPath(), "Glasstake.Tests", "CursorTrack-" + Guid.NewGuid().ToString("N")[..8]);
        GetCursorPos(out var before);

        try
        {
            await service.StartAsync(new CaptureOptions(monitor, Framerate: 10, ShowCursor: false, Region: new Int32Rect(10, 20, 200, 150), RecordCursor: true), folder);

            SetCursorPos(monitor.Bounds.X + 10 + 50, monitor.Bounds.Y + 20 + 40);
            await Task.Delay(400);
            SetCursorPos(monitor.Bounds.X + 10 + 120, monitor.Bounds.Y + 20 + 90);
            await Task.Delay(400);

            var result = await service.StopAsync();
            Assert.NotEmpty(result.Frames);

            var track = CursorTrack.Load(folder);
            Assert.NotNull(track);
            Assert.Contains(track.Samples, c => c.X == 50 && c.Y == 40);
            Assert.Contains(track.Samples, c => c.X == 120 && c.Y == 90);
            Assert.True(track.Samples.Zip(track.Samples.Skip(1)).All(a => a.Second.Ms >= a.First.Ms));
            Assert.All(track.Samples, a => Assert.True(a.Ms >= 0));
            Assert.InRange(track.Samples[^1].Ms, 0, result.Frames.Sum(s => s.Delay) + 200);
        }
        finally
        {
            SetCursorPos(before.X, before.Y);

            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }
    }

    [CaptureFact]
    public async Task RecordsNoTrackByDefault()
    {
        await using var service = new WgcCaptureService();
        var monitor = service.ListTargets().Single(s => s.Kind == CaptureTargetKind.Monitor && s.IsPrimary);
        var folder = Path.Combine(Path.GetTempPath(), "Glasstake.Tests", "CursorTrack-" + Guid.NewGuid().ToString("N")[..8]);

        try
        {
            await service.StartAsync(new CaptureOptions(monitor, Framerate: 10, Region: new Int32Rect(0, 0, 100, 100)), folder);
            await Task.Delay(300);
            await service.StopAsync();

            Assert.False(File.Exists(Path.Combine(folder, CursorTrack.FileName)));
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void ATrackSurvivesARoundTrip()
    {
        var folder = Path.Combine(Path.GetTempPath(), "Glasstake.Tests", "CursorTrack-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);

        try
        {
            var track = new CursorTrack([new CursorSample(0, 1, 2), new CursorSample(15, -3, 4)], [new CursorPress(15, -3, 4, 2)]);
            track.Save(folder);

            var loaded = CursorTrack.Load(folder);
            Assert.NotNull(loaded);
            Assert.Equal(track.Samples, loaded.Samples);
            Assert.Equal(track.Clicks, loaded.Clicks);

            File.WriteAllText(Path.Combine(folder, CursorTrack.FileName), "not json");
            Assert.Null(CursorTrack.Load(folder));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);
}
