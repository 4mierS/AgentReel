using System.IO;
using Glasstake.Export.Apng;
using Glasstake.Export.Gif;
using Glasstake.Export.Mp4;

namespace Glasstake.Export;

/// <summary>
/// A format writer that takes frames one at a time. New formats (WebM, WebP …) plug in here.
/// </summary>
internal interface IAnimationWriter : IDisposable
{
    /// <summary>
    /// Adds a frame: Width * Height pixels as 0xAARRGGBB, top-down. The array may be reused after the call.
    /// </summary>
    void Add(uint[] pixels, int delayMs);

    void Finish();
}

public static class Exporter
{
    /// <summary>
    /// Exports the frames to <see cref="ExportRequest.OutputPath"/>, reading one frame at a time. A failed or canceled
    /// export leaves no file behind.
    /// </summary>
    public static Task ExportAsync(ExportRequest request, IProgress<ExportProgress>? progress = null, CancellationToken cancellationToken = default) =>
        Task.Run(() => Export(request, progress, cancellationToken), cancellationToken);

    public static void Export(ExportRequest request, IProgress<ExportProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (request.Frames.Count == 0)
            throw new ArgumentException("There are no frames to export.", nameof(request));

        if (request.Width < 1 || request.Height < 1)
            throw new ArgumentException("Width and height must be positive.", nameof(request));

        var folder = Path.GetDirectoryName(Path.GetFullPath(request.OutputPath));

        if (!string.IsNullOrEmpty(folder))
            Directory.CreateDirectory(folder);

        var reader = new FrameReader(request.Width, request.Height);
        var pixels = new uint[request.Width * request.Height];
        var (width, height) = request.OutputSize;

        if (width < 1 || height < 1)
            throw new ArgumentException("The painted frames must have a positive size.", nameof(request));

        var painted = request.Painter == null ? pixels : new uint[width * height];
        Stream? stream = null;

        try
        {
            IAnimationWriter writer;

            if (request.Format == ExportFormat.Mp4)
            {
                //Media Foundation opens the file itself.
                File.Delete(request.OutputPath);
                writer = new Mp4Writer(request.OutputPath, width, height, request.Mp4);
            }
            else
            {
                stream = new FileStream(request.OutputPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 16);

                writer = request.Format switch
                {
                    ExportFormat.Gif => new GifWriter(stream, width, height, request.Gif),
                    ExportFormat.Apng => new ApngWriter(stream, width, height, request.Apng),
                    _ => throw new NotSupportedException($"Format {request.Format} is not supported.")
                };
            }

            using (writer)
            {
                var timed = request.Painter as ITimedPainter;
                var time = 0;

                for (var i = 0; i < request.Frames.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var frame = request.Frames[i];
                    reader.Read(frame.Path, pixels);
                    timed?.Seek(time);
                    request.Painter?.Paint(pixels, request.Width, request.Height, painted);
                    writer.Add(painted, frame.DelayMs);
                    time += frame.DelayMs;
                    progress?.Report(new ExportProgress(i + 1, request.Frames.Count));
                }

                writer.Finish();
            }

            stream?.Dispose();
        }
        catch
        {
            stream?.Dispose();

            try
            {
                File.Delete(request.OutputPath);
            }
            catch (IOException)
            {
            }

            throw;
        }
    }
}
