using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Glasstake.Cli;
using Glasstake.Direct.Inspect;
using Xunit;

namespace Glasstake.Direct.Tests;

/// <summary>
/// glasstake inspect on the WPF sample app: launch, a menu click path into the Export dialog, the report as JSON, and
/// every suggested locator checked against a real shot list run's matcher.
/// </summary>
[Collection("Desktop")]
public class InspectSampleTests
{
    private static readonly string SampleApp = Path.Combine(AppContext.BaseDirectory, "Glasstake.Direct.SampleApp.exe");

    [DesktopFact]
    public async Task Inspect_clicks_through_the_menu_and_suggests_locators_that_play()
    {
        var started = DateTime.Now;
        var file = Path.Combine(Path.GetTempPath(), "glasstake-inspect-" + Guid.NewGuid().ToString("N") + ".json");

        try
        {
            Assert.Equal(Program.Ok, await Program.RunAsync(["inspect", SampleApp, "--click", "File>Export…", "--json", "--out", file]));

            using var json = JsonDocument.Parse(File.ReadAllText(file));
            var root = json.RootElement;
            var elements = root.GetProperty("elements").EnumerateArray().ToList();

            Assert.Equal(new[] { "File", "Export…" }, root.GetProperty("clicked").EnumerateArray().Select(s => s.GetString()).ToArray());
            Assert.StartsWith("Glasstake Sample", root.GetProperty("windows")[0].GetString());

            var export = elements.Single(s => s.TryGetProperty("automationId", out var id) && id.GetString() == "ExportButton");
            Assert.Equal("""{"automationId":"ExportButton","controlType":"Button"}""", Compact(export.GetProperty("locator")));
            Assert.True(export.GetProperty("finds").GetBoolean());

            //The dialog the menu opened: its elements name their window.
            var format = elements.Single(s => s.TryGetProperty("automationId", out var id) && id.GetString() == "FormatBox");
            Assert.Equal("Export", format.GetProperty("window").GetString());
            Assert.Equal("""{"automationId":"FormatBox","controlType":"ComboBox","window":"Export"}""", Compact(format.GetProperty("locator")));

            var save = elements.Single(s => s.TryGetProperty("name", out var name) && name.GetString() == "Save" && s.GetProperty("controlType").GetString() == "Button");
            Assert.True(save.GetProperty("finds").GetBoolean());

            //The launched app was closed again (its windows, else the process; Dispose waits up to 3 s, then kills).
            var watch = Stopwatch.StartNew();

            while (StartedAfter(started).Count > 0 && watch.ElapsedMilliseconds < 10_000)
                await Task.Delay(200);

            Assert.Empty(StartedAfter(started));
        }
        finally
        {
            File.Delete(file);
            KillStartedAfter(started);
        }
    }

    [DesktopFact]
    public async Task Suggested_locators_find_their_elements_in_a_shot_list_run()
    {
        var started = DateTime.Now;

        try
        {
            using var inspector = await AppInspector.OpenAsync(new InspectRequest(SampleApp));
            var report = inspector.Inspect(depth: 6);
            var text = InspectFormat.ToText(report);

            Assert.Contains("Window \"Glasstake Sample – Invoices\"", text);
            Assert.Contains("→ {\"automationId\":\"RefreshButton\",\"controlType\":\"Button\"}", text);
            Assert.Contains("→ {\"automationId\":\"CustomerBox\",\"controlType\":\"Edit\"}", text);

            //What inspect suggests is what Uia.FindAsync (the run's finder) picks.
            foreach (var entry in report.Elements.Where(w => w.Finds && w.AutomationId is "RefreshButton" or "CustomerBox" or "ExportButton" or "MenuExport" or "StatusText"))
            {
                var (live, match) = await inspector.Uia.FindAsync(entry.Locator, 2000, CancellationToken.None);
                Assert.NotNull(match);
                Assert.Equal(entry.AutomationId, live!.Info.AutomationId);
            }

            //Attaching (by process id; names and titles resolve to a process too) sees the same tree and leaves the app open.
            Assert.True(AppInspector.FindProcess("Glasstake.Direct.SampleApp.exe") > 0);
            Assert.True(AppInspector.FindProcess("Glasstake Sample – Invoices") > 0);

            var attached = await AppInspector.RunAsync(new InspectRequest(Attach: report.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture), Depth: 6));
            Assert.Equal(report.ProcessId, attached.ProcessId);
            Assert.Equal(report.Elements.Select(s => (s.ControlType, s.AutomationId, s.Name)), attached.Elements.Select(s => (s.ControlType, s.AutomationId, s.Name)));
            Assert.Single(StartedAfter(started));
        }
        finally
        {
            KillStartedAfter(started);
        }
    }

    /// <summary>
    /// The locator as compact JSON: --json output is indented, the expectations are written on one line.
    /// </summary>
    private static string Compact(JsonElement element) =>
        System.Text.Json.Nodes.JsonNode.Parse(element.GetRawText())!.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    private static List<Process> StartedAfter(DateTime time) =>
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

    private static void KillStartedAfter(DateTime time)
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
                //Gone meanwhile.
            }
        }
    }
}
