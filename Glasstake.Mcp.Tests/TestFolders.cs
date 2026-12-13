using System.IO;
using System.Runtime.CompilerServices;
using Glasstake.Core;

namespace Glasstake.Mcp.Tests;

/// <summary>
/// Every test of this assembly records into its own temporary folder, never into the user's recordings.
/// </summary>
internal static class TestFolders
{
    public static readonly string Recordings = Path.Combine(Path.GetTempPath(), "Glasstake.Tests", "Recordings-" + Guid.NewGuid().ToString("N")[..8]);

    /// <summary>
    /// A recording store of the calling test alone (an empty folder under the test folder), for tests that look at "the
    /// latest recording" or list the store. Other tests run in parallel and record into <see cref="Recordings"/>; this
    /// test does not see them. Dispose at the end of the test: it deletes the folder.
    /// </summary>
    public static IDisposable OwnStore()
    {
        var folder = Path.Combine(Path.GetDirectoryName(Recordings)!, "Store-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        var scope = RecordingStore.Use(folder);

        return new Cleanup(() =>
        {
            scope.Dispose();

            try
            {
                Directory.Delete(folder, true);
            }
            catch (IOException)
            {
                //A file still held by a test; the temp folder is cleaned up by the system.
            }
            catch (UnauthorizedAccessException)
            {
            }
        });
    }

    private sealed class Cleanup(Action action) : IDisposable
    {
        public void Dispose() => action();
    }

    [ModuleInitializer]
    internal static void Initialize() => Environment.SetEnvironmentVariable(RecordingStore.FolderVariable, Recordings);
}
