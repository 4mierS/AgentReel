using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Glasstake.Mcp.Tests;

/// <summary>
/// Starts the built Glasstake.Mcp.exe the way Claude Code does (a child process, JSON-RPC over stdin/stdout, one
/// message per line) and talks raw JSON-RPC to it. Every line the server writes to stdout is kept: anything that is not
/// a JSON-RPC 2.0 message is stray output that would break a real client.
/// </summary>
internal sealed class StdioClient : IAsyncDisposable
{
    public const string ProtocolVersion = "2025-06-18";

    private readonly Process _process;
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly StringBuilder _stderr = new();
    private readonly Task _reader;
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _nextId;

    /// <summary>
    /// Every stdout line that is not a JSON-RPC 2.0 message.
    /// </summary>
    public ConcurrentQueue<string> Stray { get; } = new();

    /// <summary>
    /// Notifications and requests the server sent on its own (logging, progress, list changes).
    /// </summary>
    public ConcurrentQueue<JsonElement> ServerMessages { get; } = new();

    public int StdoutLines;

    public string Stderr
    {
        get
        {
            lock (_stderr)
                return _stderr.ToString();
        }
    }

    /// <summary>
    /// Completes when the server closed its stdout (it exited, and no child process holds the pipe).
    /// </summary>
    public Task Closed => _closed.Task;

    public Process Process => _process;

    private StdioClient(Process process)
    {
        _process = process;
        _reader = Task.Run(ReadAsync);

        _process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data == null)
                return;

            lock (_stderr)
                _stderr.AppendLine(e.Data);
        };
        _process.BeginErrorReadLine();
    }

    /// <summary>
    /// The server next to the tests (the test project references Glasstake.Mcp, which copies its exe here), else the
    /// one in Glasstake.Mcp/bin of the same configuration.
    /// </summary>
    public static string ServerPath()
    {
        var local = Path.Combine(AppContext.BaseDirectory, "Glasstake.Mcp.exe");

        if (File.Exists(local))
            return local;

        //bin/<Configuration>/<tfm>/ of the test project → Glasstake.Mcp/bin/<Configuration>/<tfm>/.
        var tfm = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var configuration = tfm.Parent!;
        var root = configuration.Parent!.Parent!.Parent!;
        var other = Path.Combine(root.FullName, "Glasstake.Mcp", "bin", configuration.Name, tfm.Name, "Glasstake.Mcp.exe");

        return File.Exists(other) ? other : throw new FileNotFoundException("Glasstake.Mcp.exe is not built.", local);
    }

    /// <summary>
    /// Starts the server with scratch data folders (never the user's recordings or shot lists).
    /// </summary>
    public static StdioClient Start(string recordings, string shotLists, string workingDirectory)
    {
        var info = new ProcessStartInfo(ServerPath())
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            WorkingDirectory = workingDirectory,
            CreateNoWindow = true
        };

        info.Environment["GLASSTAKE_RECORDINGS"] = recordings;
        info.Environment["GLASSTAKE_SHOTLISTS"] = shotLists;
        info.Environment.Remove("AGENTREEL_RECORDINGS");
        info.Environment.Remove("AGENTREEL_SHOTLISTS");

        //The apphost needs to find the runtime when the SDK is user-local (not on PATH); use the one running the tests.
        if (string.IsNullOrEmpty(info.Environment.TryGetValue("DOTNET_ROOT", out var root) ? root : null))
        {
            var runtime = RuntimeEnvironment.GetRuntimeDirectory();
            var dotnet = Directory.GetParent(runtime.TrimEnd(Path.DirectorySeparatorChar))?.Parent?.Parent?.FullName;

            if (dotnet != null && File.Exists(Path.Combine(dotnet, "dotnet.exe")))
                info.Environment["DOTNET_ROOT"] = dotnet;
        }

        var process = Process.Start(info) ?? throw new InvalidOperationException("The server did not start.");
        return new StdioClient(process);
    }

    private async Task ReadAsync()
    {
        try
        {
            while (await _process.StandardOutput.ReadLineAsync() is { } line)
            {
                Interlocked.Increment(ref StdoutLines);

                if (line.Length == 0)
                    continue;

                JsonElement message;

                try
                {
                    using var document = JsonDocument.Parse(line);
                    message = document.RootElement.Clone();
                }
                catch (JsonException)
                {
                    Stray.Enqueue(line);
                    continue;
                }

                if (message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("jsonrpc", out var version) || version.GetString() != "2.0")
                {
                    Stray.Enqueue(line);
                    continue;
                }

                var isResponse = message.TryGetProperty("result", out _) || message.TryGetProperty("error", out _);

                if (isResponse && message.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number && _pending.TryRemove(id.GetInt32(), out var waiting))
                {
                    waiting.TrySetResult(message);
                    continue;
                }

                ServerMessages.Enqueue(message);

                //A request from the server (it has an id and a method): this client offers no capabilities, so refuse it.
                if (!isResponse && message.TryGetProperty("id", out var requestId) && message.TryGetProperty("method", out _))
                    await WriteAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = JsonNode.Parse(requestId.GetRawText()), ["error"] = new JsonObject { ["code"] = -32601, ["message"] = "Not supported by the test client." } });
            }
        }
        finally
        {
            _closed.TrySetResult();

            foreach (var waiting in _pending.Values)
                waiting.TrySetException(new IOException("The server closed stdout. stderr:\n" + Stderr));
        }
    }

    private readonly SemaphoreSlim _write = new(1, 1);

    private async Task WriteAsync(JsonNode message)
    {
        await _write.WaitAsync();

        try
        {
            await _process.StandardInput.WriteAsync(message.ToJsonString() + "\n");
            await _process.StandardInput.FlushAsync();
        }
        finally
        {
            _write.Release();
        }
    }

    /// <summary>
    /// Sends a request and returns the whole response message (with result or error).
    /// </summary>
    public async Task<JsonElement> RequestAsync(string method, JsonObject? parameters = null, TimeSpan? timeout = null)
    {
        var id = Interlocked.Increment(ref _nextId);
        var waiting = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = waiting;

        var message = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method };

        if (parameters != null)
            message["params"] = parameters;

        await WriteAsync(message);

        var limit = timeout ?? TimeSpan.FromSeconds(30);
        var done = await Task.WhenAny(waiting.Task, Task.Delay(limit));

        if (done != waiting.Task)
        {
            _pending.TryRemove(id, out _);
            throw new TimeoutException($"{method} got no answer in {limit.TotalSeconds:0} s. stderr:\n{Stderr}");
        }

        return await waiting.Task;
    }

    public Task NotifyAsync(string method, JsonObject? parameters = null)
    {
        var message = new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method };

        if (parameters != null)
            message["params"] = parameters;

        return WriteAsync(message);
    }

    /// <summary>
    /// initialize as Claude Code does, then notifications/initialized. Returns the initialize result.
    /// </summary>
    public async Task<JsonElement> InitializeAsync()
    {
        var response = await RequestAsync("initialize", new JsonObject
        {
            ["protocolVersion"] = ProtocolVersion,
            ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = "claude-code", ["version"] = "2.0.0" }
        }, TimeSpan.FromSeconds(60));

        var result = Result(response);
        await NotifyAsync("notifications/initialized");
        return result;
    }

    /// <summary>
    /// The result of a response; fails the test with the error when there is one.
    /// </summary>
    public JsonElement Result(JsonElement response)
    {
        if (response.TryGetProperty("error", out var error))
            throw new Xunit.Sdk.XunitException($"JSON-RPC error: {error.GetRawText()}\nstderr:\n{Stderr}");

        return response.GetProperty("result");
    }

    /// <summary>
    /// tools/call; returns the call result (content, isError, structuredContent). A JSON-RPC error fails the test.
    /// </summary>
    public async Task<JsonElement> CallAsync(string tool, JsonObject? arguments = null, TimeSpan? timeout = null)
    {
        var response = await RequestAsync("tools/call", new JsonObject { ["name"] = tool, ["arguments"] = arguments ?? new JsonObject() }, timeout ?? TimeSpan.FromMinutes(3));
        return Result(response);
    }

    /// <summary>
    /// A tool call that must succeed (isError absent or false); returns its result.
    /// </summary>
    public async Task<JsonElement> CallOkAsync(string tool, JsonObject? arguments = null, TimeSpan? timeout = null)
    {
        var result = await CallAsync(tool, arguments, timeout);
        Assert.False(IsError(result), $"{tool} failed: {Text(result)}\nstderr:\n{Stderr}");
        return result;
    }

    public static bool IsError(JsonElement result) => result.TryGetProperty("isError", out var error) && error.ValueKind == JsonValueKind.True;

    /// <summary>
    /// The text blocks of a call result, joined by newlines.
    /// </summary>
    public static string Text(JsonElement result) =>
        string.Join("\n", Blocks(result).Where(w => w.GetProperty("type").GetString() == "text").Select(s => s.GetProperty("text").GetString()));

    public static IEnumerable<JsonElement> Blocks(JsonElement result) =>
        result.TryGetProperty("content", out var content) ? content.EnumerateArray() : [];

    /// <summary>
    /// A tool that returns a record: its structured content, else its one text block parsed as JSON.
    /// </summary>
    public static JsonElement Json(JsonElement result)
    {
        if (result.TryGetProperty("structuredContent", out var structured) && structured.ValueKind == JsonValueKind.Object)
            return structured;

        using var document = JsonDocument.Parse(Text(result));
        return document.RootElement.Clone();
    }

    /// <summary>
    /// Fails when the server wrote anything but JSON-RPC to stdout.
    /// </summary>
    public void AssertOnlyJsonRpcOnStdout()
    {
        Assert.True(Stray.IsEmpty, "The server wrote non-JSON-RPC lines to stdout:\n" + string.Join("\n", Stray.Take(20)));
    }

    /// <summary>
    /// Closes stdin like a client that quits; returns true when the server exited and stdout closed within the time.
    /// </summary>
    public async Task<bool> ShutdownAsync(TimeSpan timeout)
    {
        try
        {
            _process.StandardInput.Close();
        }
        catch (IOException)
        {
        }

        var until = DateTime.UtcNow + timeout;

        if (!await ExitedAsync(timeout))
            return false;

        var left = until - DateTime.UtcNow;
        return await Task.WhenAny(Closed, Task.Delay(left > TimeSpan.Zero ? left : TimeSpan.Zero)) == Closed;
    }

    /// <summary>
    /// Whether the server process exited within the time. Unlike WaitForExitAsync this does not also wait for the
    /// redirected streams to close (a process that inherited them would hold them open).
    /// </summary>
    public async Task<bool> ExitedAsync(TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;

        while (!_process.HasExited)
        {
            if (DateTime.UtcNow > until)
                return false;

            await Task.Delay(100);
        }

        return true;
    }

    public async ValueTask DisposeAsync()
    {
        if (!_process.HasExited)
        {
            if (!await ShutdownAsync(TimeSpan.FromSeconds(10)) && !_process.HasExited)
            {
                try
                {
                    _process.Kill(true);
                }
                catch (InvalidOperationException)
                {
                }
            }
        }

        await Task.WhenAny(_reader, Task.Delay(TimeSpan.FromSeconds(5)));
        _process.Dispose();
    }
}

/// <summary>
/// Skipped where no interactive desktop exists (service sessions), or when GLASSTAKE_SKIP_UI is set.
/// </summary>
public sealed class StdioDesktopFactAttribute : FactAttribute
{
    public StdioDesktopFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("GLASSTAKE_SKIP_UI") is { Length: > 0 })
            Skip = "GLASSTAKE_SKIP_UI is set.";
        else if (!HasInputDesktop())
            Skip = "No interactive desktop.";
    }

    private static bool HasInputDesktop()
    {
        var desktop = OpenInputDesktop(0, false, 0x0001);

        if (desktop == IntPtr.Zero)
            return false;

        CloseDesktop(desktop);
        return true;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);

    [DllImport("user32.dll")]
    private static extern bool CloseDesktop(IntPtr desktop);
}

/// <summary>
/// The desktop lock of CLAUDE.md: one UI Automation, recording or Direct run on the desktop at a time.
/// </summary>
internal sealed class DesktopLock : IDisposable
{
    private static readonly string File = Path.Combine(Path.GetTempPath(), "glasstake-desktop.lock");

    private DesktopLock()
    {
    }

    public static DesktopLock Take(TimeSpan wait)
    {
        var until = DateTime.UtcNow + wait;

        while (true)
        {
            try
            {
                using var stream = new FileStream(File, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                stream.Write(Encoding.UTF8.GetBytes($"Glasstake.Mcp.Tests (stdio), process {Environment.ProcessId}, {DateTime.Now:O}"));
                return new DesktopLock();
            }
            catch (IOException) when (DateTime.UtcNow < until)
            {
                Thread.Sleep(1000);
            }
            catch (IOException ex)
            {
                throw new TimeoutException($"The desktop lock {File} is held by another run: {SafeRead()}", ex);
            }
        }
    }

    private static string SafeRead()
    {
        try
        {
            return System.IO.File.ReadAllText(File);
        }
        catch (IOException)
        {
            return "(unreadable)";
        }
    }

    public void Dispose()
    {
        try
        {
            System.IO.File.Delete(File);
        }
        catch (IOException)
        {
        }
    }
}
