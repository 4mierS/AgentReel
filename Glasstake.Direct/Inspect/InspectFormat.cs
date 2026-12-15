using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Glasstake.Direct.Inspect;

/// <summary>
/// Writes an <see cref="InspectReport"/> as text (one element per line, indented by depth, with the locator to paste
/// into a shot list) or as JSON. The text is the same for <c>glasstake inspect</c> and MCP <c>inspect_app</c>.
/// </summary>
public static class InspectFormat
{
    /// <summary>
    /// Compact JSON for locators, the way they are written in shotlist.json (camelCase, no nulls).
    /// </summary>
    private static readonly JsonSerializerOptions LocatorJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonSerializerOptions ReportJson = new(LocatorJson) { WriteIndented = true };

    public static string LocatorText(Locator locator) => JsonSerializer.Serialize(locator with { Snapshot = null }, LocatorJson);

    public static string ToJson(InspectReport report) => JsonSerializer.Serialize(report, ReportJson);

    /// <summary>
    /// A report written by <see cref="ToJson"/>.
    /// </summary>
    public static InspectReport FromJson(string json) =>
        JsonSerializer.Deserialize<InspectReport>(json, new JsonSerializerOptions(ReportJson) { PropertyNameCaseInsensitive = true })
        ?? throw new JsonException("The inspect report is empty.");

    /// <summary>
    /// The report as text. <paramref name="maxLines"/> cuts it (the MCP answer stays small); null writes all.
    /// </summary>
    public static string ToText(InspectReport report, int? maxLines = null)
    {
        var text = new StringBuilder();
        var name = report.ProcessName == null ? "" : $" ({report.ProcessName})";
        text.Append(CultureInfo.InvariantCulture, $"Process {report.ProcessId}{name}: {report.Windows.Count} window{(report.Windows.Count == 1 ? "" : "s")}, {report.Total} elements");

        if (report.Depth != null)
            text.Append(CultureInfo.InvariantCulture, $", {report.Elements.Count} shown up to depth {report.Depth}");

        text.AppendLine(report.Truncated ? $" (stopped at {report.Total}; open less of the app)" : "");

        if (report.Launch != null)
            text.AppendLine((InspectLaunch.IsWarning(report.Launch) ? "! " : "") + report.Launch);

        if (report.CaptureNote != null)
            text.AppendLine("! " + report.CaptureNote);

        if (report.Clicked.Count > 0)
            text.AppendLine("Clicked first: " + string.Join(" > ", report.Clicked));

        foreach (var line in report.Popups ?? [])
            text.AppendLine(line);

        text.AppendLine("Each element: type \"name\" #automationId .class [x,y w×h in its window], then → the locator for a shot list step.");

        string? window = null;
        var lines = 0;

        for (var i = 0; i < report.Elements.Count; i++)
        {
            var entry = report.Elements[i];

            if (maxLines != null && lines >= maxLines)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"… {report.Elements.Count - i} more elements (use a smaller depth)");
                break;
            }

            if (window != entry.Window)
            {
                window = entry.Window;
                text.AppendLine();
                text.AppendLine($"Window \"{window}\"");
            }

            text.Append(' ', 2 * (entry.Depth + 1));
            text.Append(entry.ControlType);

            if (entry.Name != null)
                text.Append($" \"{OneLine(entry.Name)}\"");

            if (entry.AutomationId != null)
                text.Append($" #{entry.AutomationId}");

            if (entry.ClassName != null)
                text.Append($" .{entry.ClassName}");

            text.Append(CultureInfo.InvariantCulture, $" [{entry.Bounds.X},{entry.Bounds.Y} {entry.Bounds.Width}×{entry.Bounds.Height}]");
            text.Append("  → ").Append(LocatorText(entry.Locator));

            if (entry.Notes.Count > 0)
                text.Append("  ! ").Append(string.Join("; ", entry.Notes));

            text.AppendLine();
            lines++;
        }

        if (report.Masks != null)
            AppendMasks(text, report.Masks);

        return text.ToString();
    }

    /// <summary>
    /// A mask entry as written in a shot list's or registry's "masks" (no step: the author adds it).
    /// </summary>
    public static string MaskText(SuggestedMask mask) => JsonSerializer.Serialize(mask, LocatorJson);

    private static void AppendMasks(StringBuilder text, IReadOnlyList<MaskSuggestion> masks)
    {
        text.AppendLine();

        if (masks.Count == 0)
        {
            text.AppendLine("Suggested element masks: none (no shown value looks like a clock, date, measurement or machine line).");
            return;
        }

        var optional = masks.Count(c => c.Optional);
        text.Append(CultureInfo.InvariantCulture, $"Suggested element masks ({masks.Count}{(optional > 0 ? $", {optional} optional" : "")}): values that look like they change between runs or machines. ");
        text.AppendLine("Confirm each, then add it to the shot list's \"masks\" with the \"step\" that shows it." +
                        (optional > 0 ? " Optional ones change only with a value next to them: add them when they changed with it." : ""));

        foreach (var mask in masks)
        {
            text.Append("  ").Append(mask.ControlType).Append($" \"{OneLine(mask.Value)}\"");

            if (mask.AutomationId != null)
                text.Append($" #{mask.AutomationId}");

            if (mask.Window.Length > 0)
                text.Append($" in \"{mask.Window}\"");

            text.Append(mask.Optional ? $": optional, {mask.Kind}, {mask.Reason}" : $": {mask.Kind}, {mask.Reason}");
            text.Append("  → ").AppendLine(MaskText(mask.Mask));
        }
    }

    /// <summary>
    /// Long names (a Scintilla editor reports its whole text) are cut to one short line.
    /// </summary>
    private static string OneLine(string name)
    {
        var line = name.ReplaceLineEndings(" ");
        return line.Length <= 80 ? line : line[..77] + "…";
    }
}
