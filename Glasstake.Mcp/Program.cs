using Glasstake.Capture;
using Glasstake.Editing;
using Glasstake.Mcp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

//stdin/stdout/stderr belong to the MCP client. Apps the server starts (shot list apps launched with UseShellExecute
//false, setup commands) would otherwise inherit these pipe handles: they could write into the protocol, and the client
//never sees stdout/stderr close while such an app stays open (M1: found by StdioSampleAppTests).
StdHandles.StopInheritance();

//Recordings of earlier versions, copied once.
LegacyImport.RunOnce();

var builder = Host.CreateApplicationBuilder(args);

//stdout belongs to the MCP protocol, every log line goes to stderr.
builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);

builder.Services.AddSingleton<ICaptureService, WgcCaptureService>();
builder.Services.AddSingleton<RecordingSession>();

builder.Services
    .AddMcpServer(o => o.ServerInfo = new() { Name = "glasstake", Version = "0.1.0" })
    .WithStdioServerTransport()
    .WithToolsFromAssembly()
    .WithPromptsFromAssembly();

await builder.Build().RunAsync();

/// <summary>
/// Marks the process's standard handles as not inheritable.
/// </summary>
internal static partial class StdHandles
{
    private const int StdInput = -10, StdOutput = -11, StdError = -12;
    private const uint HandleFlagInherit = 1;

    public static void StopInheritance()
    {
        foreach (var id in new[] { StdInput, StdOutput, StdError })
        {
            var handle = GetStdHandle(id);

            if (handle != IntPtr.Zero && handle != new IntPtr(-1))
                SetHandleInformation(handle, HandleFlagInherit, 0);
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int id);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetHandleInformation(IntPtr handle, uint mask, uint flags);
}
