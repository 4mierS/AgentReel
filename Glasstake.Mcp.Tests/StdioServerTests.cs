using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Xunit;

namespace Glasstake.Mcp.Tests;

/// <summary>
/// The MCP server as Claude uses it: the built Glasstake.Mcp.exe as a child process, raw JSON-RPC over stdin/stdout,
/// initialized with clientInfo claude-code. Checks the protocol (tools/list, schemas, errors as isError results, nothing
/// but JSON-RPC on stdout); <see cref="StdioSampleAppTests"/> drives the shot list tools on the WPF sample app.
/// </summary>
[Collection("Stdio")]
public sealed class StdioServerTests : IAsyncLifetime
{
    /// <summary>
    /// The tools CLAUDE.md and the docs promise (a newer server may have more).
    /// </summary>
    public static readonly string[] DocumentedTools =
    [
        //Recording.
        "list_targets", "start_recording", "stop_recording", "get_status", "get_preview", "list_recordings", "delete_recording",
        //Editing.
        "trim", "optimize", "add_caption", "add_highlight", "get_contact_sheet", "scan_privacy", "redact",
        //Review.
        "request_review", "get_review", "open_in_studio",
        //Export and look.
        "export", "get_style", "set_style", "export_guide", "publish",
        //Direct.
        "inspect_app", "save_shot_list", "list_shot_lists", "run_shot_list", "check_drift", "film_shot_list", "reshoot",
        //Director.
        "draft_shot_list", "get_shot_approval", "add_step_captions"
    ];

    private readonly StdioScratch _scratch = new();
    private StdioClient _client = null!;

    public Task InitializeAsync()
    {
        _client = StdioClient.Start(_scratch.Recordings, _scratch.ShotLists, _scratch.Root);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _client.DisposeAsync();
        _scratch.Dispose();
    }

    [Fact]
    public async Task Initialize_answers_with_the_server_info_and_tool_capability()
    {
        var result = await _client.InitializeAsync();

        Assert.Equal("glasstake", result.GetProperty("serverInfo").GetProperty("name").GetString());
        Assert.False(string.IsNullOrEmpty(result.GetProperty("protocolVersion").GetString()));
        Assert.True(result.GetProperty("capabilities").TryGetProperty("tools", out _), result.GetRawText());
        Assert.True(result.GetProperty("capabilities").TryGetProperty("prompts", out _), result.GetRawText());

        _client.Result(await _client.RequestAsync("ping"));
        _client.AssertOnlyJsonRpcOnStdout();
    }

    [Fact]
    public async Task Every_documented_tool_is_listed_with_a_valid_input_schema()
    {
        await _client.InitializeAsync();
        var tools = await ListToolsAsync(_client);
        var names = tools.Select(s => s.GetProperty("name").GetString()!).ToList();

        Assert.Equal(names.Count, names.Distinct().Count());
        Assert.All(DocumentedTools, tool => Assert.Contains(tool, names));

        foreach (var tool in tools)
        {
            var name = tool.GetProperty("name").GetString()!;
            Assert.Matches("^[a-z][a-z0-9_]*$", name);
            Assert.False(string.IsNullOrWhiteSpace(tool.GetProperty("description").GetString()), $"{name} has no description.");

            var schema = tool.GetProperty("inputSchema");
            Assert.Equal("object", schema.GetProperty("type").GetString());

            var properties = schema.TryGetProperty("properties", out var found) ? found.EnumerateObject().ToList() : [];

            foreach (var property in properties)
            {
                Assert.Equal(JsonValueKind.Object, property.Value.ValueKind);
                Assert.True(property.Value.TryGetProperty("type", out _) || property.Value.TryGetProperty("anyOf", out _) || property.Value.TryGetProperty("oneOf", out _) || property.Value.TryGetProperty("enum", out _),
                    $"{name}.{property.Name} has no type: {property.Value.GetRawText()}");
            }

            //Injected parameters (the server, the cancellation token) must not show up as arguments.
            Assert.DoesNotContain(properties, a => a.Name.Equals("cancellationToken", StringComparison.OrdinalIgnoreCase) || a.Name.Equals("server", StringComparison.OrdinalIgnoreCase));

            if (schema.TryGetProperty("required", out var required))
                foreach (var item in required.EnumerateArray())
                    Assert.Contains(properties, a => a.Name == item.GetString());
        }

        //Spot checks of the tools added on 2026-12-13.
        var publish = Schema(tools, "publish");
        Assert.Contains("array", publish.GetProperty("properties").GetProperty("videoIds").GetProperty("type").GetRawText());
        Assert.Contains("registry", publish.GetProperty("required").EnumerateArray().Select(s => s.GetString()));
        Assert.True(Schema(tools, "export").GetProperty("properties").TryGetProperty("preset", out _));
        Assert.True(Schema(tools, "check_drift").GetProperty("properties").TryGetProperty("visual", out _));
        Assert.True(Schema(tools, "set_style").GetProperty("properties").TryGetProperty("shotList", out _));
        Assert.True(Schema(tools, "export_guide").GetProperty("properties").TryGetProperty("outputFolder", out _));

        var prompts = _client.Result(await _client.RequestAsync("prompts/list")).GetProperty("prompts").EnumerateArray().Select(s => s.GetProperty("name").GetString());
        Assert.Contains("direct_video", prompts);

        _client.AssertOnlyJsonRpcOnStdout();
    }

    [Fact]
    public async Task Bad_input_gives_error_results_and_the_server_keeps_running()
    {
        await _client.InitializeAsync();

        //Tool errors are results with isError, so the agent reads the reason.
        await AssertToolError(_client, "run_shot_list", new JsonObject { ["name"] = "no-such-list" });
        await AssertToolError(_client, "check_drift", new JsonObject { ["name"] = "no-such-list" });
        await AssertToolError(_client, "film_shot_list", new JsonObject { ["name"] = "no-such-list" });
        await AssertToolError(_client, "save_shot_list", new JsonObject { ["shotList"] = "{ not json" }, "not valid");
        await AssertToolError(_client, "set_style", new JsonObject { ["shotList"] = "no-such-list" }, "no-such-list");
        await AssertToolError(_client, "get_style", new JsonObject { ["recordingId"] = "no such recording" });
        await AssertToolError(_client, "export", new JsonObject { ["recordingId"] = "no such recording" });
        await AssertToolError(_client, "export_guide", new JsonObject(), "shot list name");
        await AssertToolError(_client, "export_guide", new JsonObject { ["name"] = "no-such-list" });
        await AssertToolError(_client, "publish", new JsonObject { ["registry"] = Path.Combine(_scratch.Root, "missing") }, "registry");

        //A missing required argument or an unknown tool must not take the server down either.
        var missing = await _client.RequestAsync("tools/call", new JsonObject { ["name"] = "run_shot_list", ["arguments"] = new JsonObject() });
        Assert.True(missing.TryGetProperty("error", out _) || StdioClient.IsError(missing.GetProperty("result")), missing.GetRawText());

        var unknown = await _client.RequestAsync("tools/call", new JsonObject { ["name"] = "no_such_tool", ["arguments"] = new JsonObject() });
        Assert.True(unknown.TryGetProperty("error", out _) || StdioClient.IsError(unknown.GetProperty("result")), unknown.GetRawText());

        var method = await _client.RequestAsync("no/such/method");
        Assert.True(method.TryGetProperty("error", out _), method.GetRawText());

        //Still alive and answering.
        _client.Result(await _client.RequestAsync("ping"));
        Assert.False(_client.Process.HasExited);
        Assert.Contains("No shot lists yet", StdioClient.Text(await _client.CallOkAsync("list_shot_lists")));

        _client.AssertOnlyJsonRpcOnStdout();
    }

    [Fact]
    public async Task The_server_exits_when_the_client_closes_stdin()
    {
        await _client.InitializeAsync();
        _client.Result(await _client.RequestAsync("ping"));

        Assert.True(await _client.ShutdownAsync(TimeSpan.FromSeconds(20)), "The server kept running after stdin closed. stderr:\n" + _client.Stderr);
        _client.AssertOnlyJsonRpcOnStdout();
    }

    internal static async Task<List<JsonElement>> ListToolsAsync(StdioClient client)
    {
        var tools = new List<JsonElement>();
        string? cursor = null;

        do
        {
            var parameters = cursor == null ? null : new JsonObject { ["cursor"] = cursor };
            var result = client.Result(await client.RequestAsync("tools/list", parameters));
            tools.AddRange(result.GetProperty("tools").EnumerateArray());
            cursor = result.TryGetProperty("nextCursor", out var next) && next.ValueKind == JsonValueKind.String ? next.GetString() : null;
        }
        while (cursor != null);

        return tools;
    }

    private static JsonElement Schema(List<JsonElement> tools, string name) => tools.Single(s => s.GetProperty("name").GetString() == name).GetProperty("inputSchema");

    internal static async Task<string> AssertToolError(StdioClient client, string tool, JsonObject arguments, string? contains = null)
    {
        var result = await client.CallAsync(tool, arguments);
        var text = StdioClient.Text(result);

        Assert.True(StdioClient.IsError(result), $"{tool} should fail but returned: {text}");
        Assert.False(string.IsNullOrWhiteSpace(text), $"{tool} failed without a message.");

        if (contains != null)
            Assert.Contains(contains, text, StringComparison.OrdinalIgnoreCase);

        return text;
    }
}

/// <summary>
/// The shot list tools on the WPF sample app, called over stdio in the order Claude uses them: save, baseline, drift
/// check (visual), film, look, export with a preset, text guide, publish (dry run into a local bare docs repository).
/// Starts real windows and records the screen: runs under the desktop lock, one test at a time.
/// </summary>
[Collection("Stdio")]
public sealed class StdioSampleAppTests
{
    private const string ListName = "stdio-invoice";

    private static readonly string SampleApp = Path.Combine(AppContext.BaseDirectory, "Glasstake.Direct.SampleApp.exe");

    private static string ShotListJson() => new JsonObject
    {
        ["name"] = ListName,
        ["description"] = "Export an invoice as PNG in the WPF sample app (stdio test).",
        ["app"] = new JsonObject { ["path"] = SampleApp, ["windowTitle"] = "Glasstake Sample" },
        ["steps"] = new JsonArray
        {
            new JsonObject { ["id"] = "open", ["action"] = "launch" },
            new JsonObject { ["id"] = "refresh", ["action"] = "click", ["target"] = new JsonObject { ["automationId"] = "RefreshButton", ["name"] = "Refresh", ["controlType"] = "Button" }, ["caption"] = "Refresh the list" },
            new JsonObject { ["id"] = "customer", ["action"] = "type", ["target"] = new JsonObject { ["automationId"] = "CustomerBox", ["controlType"] = "Edit" }, ["text"] = "Acme Corp", ["caption"] = "Enter the customer" },
            new JsonObject { ["id"] = "export", ["action"] = "click", ["target"] = new JsonObject { ["automationId"] = "ExportButton", ["controlType"] = "Button" }, ["caption"] = "Click Export…", ["expect"] = new JsonObject { ["windowTitle"] = "Export" } },
            new JsonObject { ["id"] = "format", ["action"] = "select", ["target"] = new JsonObject { ["automationId"] = "FormatBox", ["controlType"] = "ComboBox" }, ["text"] = "PNG", ["caption"] = "Pick PNG" },
            new JsonObject { ["id"] = "save", ["action"] = "click", ["target"] = new JsonObject { ["name"] = "Save", ["controlType"] = "Button", ["window"] = "Export" } },
            new JsonObject { ["id"] = "saved", ["action"] = "waitFor", ["target"] = new JsonObject { ["name"] = "Saved invoice-acme-corp.png", ["controlType"] = "Text" }, ["ms"] = 5000 }
        }
    }.ToJsonString();

    private static readonly string[] StepIds = ["open", "refresh", "customer", "export", "format", "save", "saved"];

    [StdioDesktopFact]
    public async Task The_shot_list_tools_work_end_to_end_over_stdio()
    {
        using var desktop = DesktopLock.Take(TimeSpan.FromMinutes(10));
        using var scratch = new StdioScratch();
        var started = DateTime.Now;
        await using var client = StdioClient.Start(scratch.Recordings, scratch.ShotLists, scratch.Root);

        try
        {
            await client.InitializeAsync();

            //save_shot_list.
            var saved = StdioClient.Text(await client.CallOkAsync("save_shot_list", new JsonObject { ["shotList"] = ShotListJson() }));
            Assert.Contains($"Saved \"{ListName}\" with 7 steps", saved);

            //check_drift needs a baseline first.
            await StdioServerTests.AssertToolError(client, "check_drift", new JsonObject { ["name"] = ListName }, "no baseline");

            //run_shot_list, baseline.
            var baseline = StdioClient.Text(await client.CallOkAsync("run_shot_list", new JsonObject { ["name"] = ListName, ["baseline"] = true, ["stepDelayMs"] = 150 }));
            Assert.Contains("all steps played", baseline);
            Assert.Contains("Baseline saved", baseline);
            Assert.All(StepIds, id => Assert.Contains($"\n{id} (", baseline));
            Assert.True(Directory.Exists(Path.Combine(scratch.ShotLists, ListName, "baseline", "steps")), "The baseline has no step frames.");

            Assert.Contains($"{ListName}: 7 steps, baseline 6/6", StdioClient.Text(await client.CallOkAsync("list_shot_lists")));

            //check_drift with the visual compare: same build, so every element is found.
            await StdioServerTests.AssertToolError(client, "check_drift", new JsonObject { ["name"] = ListName, ["masks"] = "not json" }, "masks");
            await StdioServerTests.AssertToolError(client, "check_drift", new JsonObject { ["name"] = ListName, ["visualThreshold"] = 0 }, "visualThreshold");

            var drift = await client.CallOkAsync("check_drift", new JsonObject { ["name"] = ListName, ["stepDelayMs"] = 150 });
            var driftText = StdioClient.Text(drift);
            Assert.StartsWith($"\"{ListName}\":", driftText);
            Assert.DoesNotContain("Looks were not compared", driftText);
            Assert.Contains("Report: ", driftText);
            Assert.All(StepIds.Skip(1), id => Assert.Contains($"\n{id} (", driftText));
            Assert.DoesNotContain(": missing", driftText);
            AssertPngs(drift, atLeast: 1);

            var reportPath = Regex.Match(driftText, @"Report: (.+)").Groups[1].Value.Trim();
            Assert.True(File.Exists(reportPath), reportPath);
            Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(reportPath)!, "drift.json")));

            //film_shot_list.
            var film = StdioClient.Text(await client.CallOkAsync("film_shot_list", new JsonObject { ["name"] = ListName, ["stepDelayMs"] = 300, ["framerate"] = 10 }, TimeSpan.FromMinutes(5)));
            var filmed = Regex.Match(film, $"Filmed \"{ListName}\" as recording '([^']+)': (\\d+) frames");
            Assert.True(filmed.Success, film);
            var take = filmed.Groups[1].Value;
            Assert.True(int.Parse(filmed.Groups[2].Value) > 0, film);
            Assert.All(StepIds, id => Assert.Contains($"\n{id} (", film));

            Assert.Contains(take, StdioClient.Text(await client.CallOkAsync("list_recordings")));

            //get_style / set_style on the shot list.
            var none = await client.CallOkAsync("get_style", new JsonObject { ["shotList"] = ListName });
            Assert.Contains("none, exports show the frames as filmed", StdioClient.Text(none));
            AssertPngs(none, atLeast: 1);

            await StdioServerTests.AssertToolError(client, "set_style", new JsonObject { ["shotList"] = ListName, ["background"] = "not-a-color" }, "not a color");
            await StdioServerTests.AssertToolError(client, "set_style", new JsonObject { ["shotList"] = ListName, ["padding"] = -5 }, "padding");
            await StdioServerTests.AssertToolError(client, "get_style", new JsonObject { ["shotList"] = ListName, ["previewWidth"] = 10 }, "previewWidth");

            var set = await client.CallOkAsync("set_style", new JsonObject { ["shotList"] = ListName, ["background"] = "ocean", ["padding"] = 32, ["cornerRadius"] = 8, ["previewWidth"] = 320 });
            Assert.Contains("Look saved", StdioClient.Text(set));
            AssertPngs(set, atLeast: 1);

            var style = StdioClient.Text(await client.CallOkAsync("get_style", new JsonObject { ["shotList"] = ListName }));
            Assert.Contains("\"padding\": 32", style);
            Assert.Contains("\"cornerRadius\": 8", style);
            Assert.Contains("#0EA5E9", style);
            Assert.True(File.Exists(Path.Combine(scratch.ShotLists, ListName, "style.json")));

            //export with a preset (and the look).
            await StdioServerTests.AssertToolError(client, "export", new JsonObject { ["recordingId"] = take, ["preset"] = "no-such-preset", ["outputPath"] = Path.Combine(scratch.Root, "bad.mp4") });

            var mp4 = Path.Combine(scratch.Root, "out", "take.mp4");
            var export = StdioClient.Json(await client.CallOkAsync("export", new JsonObject { ["recordingId"] = take, ["preset"] = "email", ["outputPath"] = mp4 }, TimeSpan.FromMinutes(5)));
            Assert.Equal(mp4, Prop(export, "path").GetString(), ignoreCase: true);
            Assert.Equal("mp4", Prop(export, "format").GetString());
            Assert.Equal("email", Prop(export, "preset").GetString());
            Assert.True(Prop(export, "styled").GetBoolean());
            Assert.True(Prop(export, "bytes").GetInt64() > 1000);
            Assert.True(Prop(export, "frames").GetInt32() > 0);
            Assert.InRange(Prop(export, "width").GetInt32(), 2, 854);
            Assert.InRange(Prop(export, "height").GetInt32(), 2, 480);
            Assert.True(File.Exists(mp4));
            Assert.False(string.IsNullOrEmpty(Prop(export, "privacyWarning").GetString()), "An unscanned recording must carry a privacy warning.");

            //A second export to the same file needs overwrite.
            await StdioServerTests.AssertToolError(client, "export", new JsonObject { ["recordingId"] = take, ["preset"] = "email", ["outputPath"] = mp4 }, "overwrite");

            var gif = Path.Combine(scratch.Root, "out", "take.gif");
            var gifExport = StdioClient.Json(await client.CallOkAsync("export", new JsonObject { ["recordingId"] = take, ["preset"] = "gif-docs", ["outputPath"] = gif, ["applyStyle"] = false }, TimeSpan.FromMinutes(5)));
            Assert.Equal("gif", Prop(gifExport, "format").GetString());
            Assert.False(Prop(gifExport, "styled").GetBoolean());
            Assert.True(File.Exists(gif));

            //export_guide.
            await StdioServerTests.AssertToolError(client, "export_guide", new JsonObject { ["name"] = ListName, ["language"] = "fr" }, "language");
            await StdioServerTests.AssertToolError(client, "export_guide", new JsonObject { ["name"] = ListName, ["captions"] = "sometimes" }, "captions");

            var guideFolder = Path.Combine(scratch.Root, "out", "guide");
            var guide = StdioClient.Json(await client.CallOkAsync("export_guide", new JsonObject { ["name"] = ListName, ["outputFolder"] = guideFolder }, TimeSpan.FromMinutes(5)));
            Assert.Equal(Path.Combine(guideFolder, "guide.md"), Prop(guide, "path").GetString(), ignoreCase: true);
            Assert.Equal(take, Prop(guide, "recordingId").GetString());
            Assert.False(string.IsNullOrWhiteSpace(Prop(guide, "title").GetString()));

            var steps = Prop(guide, "steps").EnumerateArray().ToList();
            Assert.NotEmpty(steps);
            Assert.Contains(steps, a => Prop(a, "stepId").GetString() == "export");

            foreach (var step in steps.Where(w => Prop(w, "image").ValueKind == JsonValueKind.String))
                Assert.True(File.Exists(Path.Combine(guideFolder, Prop(step, "image").GetString()!)), Prop(step, "image").GetString());

            Assert.True(File.Exists(Path.Combine(guideFolder, "guide.md")));
            Assert.Contains("Click Export…", File.ReadAllText(Path.Combine(guideFolder, "guide.md")));
            Assert.NotEmpty(Prop(guide, "changed").EnumerateArray());

            //The same take again gives identical files.
            var again = StdioClient.Json(await client.CallOkAsync("export_guide", new JsonObject { ["name"] = ListName, ["outputFolder"] = guideFolder }, TimeSpan.FromMinutes(5)));
            Assert.Empty(Prop(again, "changed").EnumerateArray());

            //publish, dry run into a local bare docs repository.
            var docs = DocsRepository.Create(Path.Combine(scratch.Root, "docs-remote"), Path.Combine(scratch.ShotLists, ListName), ListName);

            await StdioServerTests.AssertToolError(client, "publish", new JsonObject { ["registry"] = docs.Checkout, ["videoIds"] = new JsonArray("no-such-video") }, "no-such-video");
            //The registry has a second video, so files given by hand need the video id.
            await StdioServerTests.AssertToolError(client, "publish", new JsonObject { ["registry"] = docs.Checkout, ["videoFile"] = mp4 }, "exactly one video");

            var unaccepted = StdioClient.Json(await client.CallOkAsync("publish", new JsonObject { ["registry"] = docs.Checkout, ["videoIds"] = new JsonArray(ListName), ["videoFile"] = mp4, ["guideFolder"] = guideFolder }));
            Assert.True(Prop(unaccepted, "dryRun").GetBoolean());
            var skipped = Assert.Single(Prop(unaccepted, "videos").EnumerateArray());
            Assert.Equal(ListName, Prop(skipped, "videoId").GetString());
            Assert.Equal("skipped", Prop(skipped, "state").GetString());

            var dry = StdioClient.Json(await client.CallOkAsync("publish", new JsonObject { ["registry"] = docs.Checkout, ["videoIds"] = new JsonArray(ListName), ["videoFile"] = mp4, ["gifFile"] = gif, ["guideFolder"] = guideFolder, ["acceptPrivacy"] = true }));
            Assert.True(Prop(dry, "dryRun").GetBoolean());
            var video = Assert.Single(Prop(dry, "videos").EnumerateArray());
            Assert.Equal("dryrun", Prop(video, "state").GetString());
            var changed = Prop(video, "changed").EnumerateArray().Select(s => s.GetString()).ToList();
            Assert.Contains($"docs/videos/{ListName}.mp4", changed);
            Assert.Contains($"docs/videos/{ListName}.gif", changed);
            Assert.Contains($"docs/guides/{ListName}/guide.md", changed);
            Assert.False(docs.BranchExists($"glasstake/{ListName}"), "A dry run pushed a branch.");

            client.AssertOnlyJsonRpcOnStdout();
            Assert.False(client.Process.HasExited);
            Assert.True(await client.ShutdownAsync(TimeSpan.FromSeconds(20)), "The server kept running after stdin closed. stderr:\n" + client.Stderr);
        }
        finally
        {
            SampleApps.KillStartedAfter(started);
        }
    }

    /// <summary>
    /// An app the server launched and left open must not hold the server's stdin/stdout: a client waits for stdout to
    /// close when the server quits, and the app must not be able to write into the protocol.
    /// </summary>
    [StdioDesktopFact]
    public async Task An_app_left_open_does_not_hold_the_protocol_pipes()
    {
        using var desktop = DesktopLock.Take(TimeSpan.FromMinutes(10));
        using var scratch = new StdioScratch();
        var started = DateTime.Now;
        await using var client = StdioClient.Start(scratch.Recordings, scratch.ShotLists, scratch.Root);

        try
        {
            await client.InitializeAsync();
            await client.CallOkAsync("save_shot_list", new JsonObject { ["shotList"] = ShotListJson() });

            var run = StdioClient.Text(await client.CallOkAsync("run_shot_list", new JsonObject { ["name"] = ListName, ["keepAppOpen"] = true, ["stepDelayMs"] = 50 }));
            Assert.Contains("all steps played", run);
            Assert.NotEmpty(SampleApps.StartedAfter(started));

            client.Process.StandardInput.Close();
            Assert.True(await client.ExitedAsync(TimeSpan.FromSeconds(20)), "The server kept running after stdin closed. stderr:\n" + client.Stderr);

            //The sample app is still open; the server's stdout must be closed all the same.
            Assert.NotEmpty(SampleApps.StartedAfter(started));
            var closed = await Task.WhenAny(client.Closed, Task.Delay(TimeSpan.FromSeconds(10))) == client.Closed;
            Assert.True(closed, "stdout stayed open after the server exited: the app the server launched inherited it.");
            client.AssertOnlyJsonRpcOnStdout();
        }
        finally
        {
            SampleApps.KillStartedAfter(started);
        }
    }

    private static void AssertPngs(JsonElement result, int atLeast)
    {
        var images = StdioClient.Blocks(result).Where(w => w.GetProperty("type").GetString() == "image").ToList();
        Assert.True(images.Count >= atLeast, $"Expected at least {atLeast} image(s), got {images.Count}.");

        foreach (var image in images)
        {
            Assert.Equal("image/png", image.GetProperty("mimeType").GetString());
            var bytes = Convert.FromBase64String(image.GetProperty("data").GetString()!);
            Assert.True(bytes.Length > 100 && bytes[0] == 0x89 && bytes[1] == (byte)'P' && bytes[2] == (byte)'N' && bytes[3] == (byte)'G', "Not a PNG.");
        }
    }

    /// <summary>
    /// A property by name, ignoring case (the serializer may use camelCase or PascalCase); Undefined when absent.
    /// </summary>
    internal static JsonElement Prop(JsonElement element, string name)
    {
        foreach (var property in element.EnumerateObject())
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                return property.Value;

        throw new Xunit.Sdk.XunitException($"No property '{name}' in {element.GetRawText()}");
    }
}

/// <summary>
/// Scratch data folders for one server run.
/// </summary>
internal sealed class StdioScratch : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "Glasstake.Tests", "stdio-" + Guid.NewGuid().ToString("N")[..8]);

    public string Recordings => Path.Combine(Root, "Recordings");

    public string ShotLists => Path.Combine(Root, "ShotLists");

    public StdioScratch()
    {
        Directory.CreateDirectory(Recordings);
        Directory.CreateDirectory(ShotLists);
    }

    public void Dispose()
    {
        try
        {
            //git marks pack files read-only, which Directory.Delete refuses on Windows.
            foreach (var file in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);

            Directory.Delete(Root, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>
/// A docs "remote" (local bare repository) and a checkout of it that holds the video registry.
/// </summary>
internal sealed record DocsRepository(string Bare, string Checkout)
{
    public static DocsRepository Create(string root, string shotListFolder, string videoId)
    {
        var bare = Path.Combine(root, "docs.git");
        var checkout = Path.Combine(root, "docs");
        Directory.CreateDirectory(root);

        Git(root, "init", "--quiet", "--bare", "--initial-branch=main", bare);
        Git(root, "clone", "--quiet", bare, checkout);
        Git(checkout, "checkout", "--quiet", "-b", "main");

        File.WriteAllText(Path.Combine(checkout, "README.md"), "# Docs\n");
        File.WriteAllText(Path.Combine(checkout, "glasstake.json"), new JsonObject
        {
            ["version"] = 1,
            ["videos"] = new JsonArray
            {
                new JsonObject
                {
                    ["id"] = videoId,
                    ["title"] = "Export an invoice",
                    ["shotList"] = Path.GetRelativePath(checkout, shotListFolder).Replace('\\', '/'),
                    ["publish"] = new JsonObject
                    {
                        ["target"] = "docs-repo",
                        ["path"] = $"docs/videos/{videoId}.mp4",
                        ["gif"] = $"docs/videos/{videoId}.gif",
                        ["guide"] = $"docs/guides/{videoId}"
                    }
                },
                new JsonObject
                {
                    ["id"] = "other-video",
                    ["shotList"] = Path.GetRelativePath(checkout, shotListFolder).Replace('\\', '/'),
                    ["publish"] = new JsonObject { ["target"] = "docs-repo", ["path"] = "docs/videos/other-video.mp4" }
                }
            }
        }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

        Git(checkout, "add", "--all");
        Git(checkout, "-c", "user.name=Test", "-c", "user.email=test@example.com", "commit", "--quiet", "-m", "Initial docs");
        Git(checkout, "push", "--quiet", "-u", "origin", "main");

        return new DocsRepository(bare, checkout);
    }

    public bool BranchExists(string branch) => TryGit(Bare, "rev-parse", "--verify", "--quiet", "refs/heads/" + branch).Code == 0;

    private static void Git(string folder, params string[] args)
    {
        var result = TryGit(folder, args);

        if (result.Code != 0)
            throw new InvalidOperationException($"git {string.Join(' ', args)}: {result.Error}");
    }

    private static (int Code, string Error) TryGit(string folder, params string[] args)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };

        foreach (var arg in args)
            info.ArgumentList.Add(arg);

        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        _ = output.Result;
        return (process.ExitCode, error.Trim());
    }
}

/// <summary>
/// Sample app windows a test started (and must close again).
/// </summary>
internal static class SampleApps
{
    public static List<Process> StartedAfter(DateTime time) =>
        Process.GetProcessesByName("Glasstake.Direct.SampleApp").Where(w =>
        {
            try
            {
                return !w.HasExited && w.StartTime >= time.AddSeconds(-1);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                return false;
            }
        }).ToList();

    public static void KillStartedAfter(DateTime time)
    {
        foreach (var process in StartedAfter(time))
        {
            try
            {
                process.Kill(true);
                process.WaitForExit(5000);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
            }
        }
    }
}
