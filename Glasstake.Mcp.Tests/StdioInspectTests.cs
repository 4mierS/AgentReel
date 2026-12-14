using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Glasstake.Mcp.Tests;

/// <summary>
/// inspect_app over stdio on the WPF sample app: launch with a click path, then attach as JSON; the same report as
/// glasstake inspect (both come from Glasstake.Direct.Inspect).
/// </summary>
[Collection("Stdio")]
public sealed class StdioInspectTests
{
    private static readonly string SampleApp = Path.Combine(AppContext.BaseDirectory, "Glasstake.Direct.SampleApp.exe");

    [StdioDesktopFact]
    public async Task Inspect_app_launches_clicks_and_attaches()
    {
        using var desktop = DesktopLock.Take(TimeSpan.FromMinutes(10));
        using var scratch = new StdioScratch();
        var started = DateTime.Now;
        await using var client = StdioClient.Start(scratch.Recordings, scratch.ShotLists, scratch.Root);

        try
        {
            await client.InitializeAsync();

            await StdioServerTests.AssertToolError(client, "inspect_app", new JsonObject(), "windowTitle");
            await StdioServerTests.AssertToolError(client, "inspect_app", new JsonObject { ["windowTitle"] = "No such window " + Guid.NewGuid().ToString("N") }, "No running process");

            //Launched, with the Export dialog opened through the menu; the app stays open for drafting.
            var text = StdioClient.Text(await client.CallOkAsync("inspect_app", new JsonObject
            {
                ["path"] = SampleApp,
                ["click"] = new JsonArray("File>Export…")
            }));

            Assert.Contains("Clicked first: File > Export…", text);
            Assert.Contains("Window \"Export\"", text);
            Assert.Contains("→ {\"automationId\":\"ExportButton\",\"controlType\":\"Button\"}", text);
            Assert.Contains("→ {\"automationId\":\"FormatBox\",\"controlType\":\"ComboBox\",\"window\":\"Export\"}", text);

            var sample = Assert.Single(SampleApps.StartedAfter(started));

            //Attached by process id, as JSON, one level deep.
            var json = StdioClient.Text(await client.CallOkAsync("inspect_app", new JsonObject
            {
                ["processId"] = sample.Id,
                ["depth"] = 0,
                ["json"] = true,
                ["masks"] = true
            }));

            using var report = JsonDocument.Parse(json);
            Assert.Equal(sample.Id, report.RootElement.GetProperty("processId").GetInt32());
            Assert.Equal(0, report.RootElement.GetProperty("depth").GetInt32());
            Assert.All(report.RootElement.GetProperty("elements").EnumerateArray(), e => Assert.Equal(0, e.GetProperty("depth").GetInt32()));
            Assert.Contains(report.RootElement.GetProperty("windows").EnumerateArray(), w => w.GetString() == "Export");
            //I3/P16: masks were asked for, so the list is there (the sample shows no clocks or readings: it may be empty).
            Assert.Equal(JsonValueKind.Array, report.RootElement.GetProperty("masks").ValueKind);
            Assert.All(report.RootElement.GetProperty("masks").EnumerateArray(), m => Assert.True(m.GetProperty("mask").TryGetProperty("element", out _)));

            client.AssertOnlyJsonRpcOnStdout();
        }
        finally
        {
            SampleApps.KillStartedAfter(started);
        }
    }
}
