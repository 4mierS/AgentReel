using System.Text.RegularExpressions;

namespace Glasstake.Direct.Inspect;

/// <summary>
/// An element mask in the shape a shot list's or registry's <c>masks</c> entry takes (<see cref="Visual.VisualMask"/>):
/// add a <c>step</c> to limit it to the steps that show the element.
/// </summary>
/// <param name="Padding">Pixels around the element (negative: only its inside); always written, so the author sees
/// where to change it.</param>
public sealed record SuggestedMask(Locator Element, int Padding, string Name)
{
    public Visual.VisualMask ToVisualMask(string? step = null) => Visual.VisualMask.Of(Element, step, Padding, Name);
}

/// <summary>
/// A value that looks like it changes between runs or machines, with the mask that would hide it.
/// </summary>
/// <param name="Kind">clock, date, measurement, number or machine.</param>
/// <param name="Value">What the element shows now (its name), cut to one line.</param>
/// <param name="Reason">Why it looks volatile, for the author.</param>
/// <param name="Finds">True when the mask's locator (which never names the value) picks this element. False: no
/// automation id or type tells it apart; a pixel mask is the fallback.</param>
public sealed record MaskSuggestion(SuggestedMask Mask, string Window, string ControlType, string? AutomationId, string Value, string Kind, string Reason, bool Finds);

/// <summary>
/// Suggests element masks for values that look volatile (dogfood P16, F21): clocks and durations, dates, numbers
/// with a measuring unit (KB/s, MIPS, %, GHz, ms), bare numbers in text, and lines that describe the machine (CPU,
/// Windows build). Labels and version strings ("7-Zip 24.08 (x64)", "Version 8.6.9") are not suggested: masking them
/// would hide a true change between releases. Only shown text is looked at (Text, Edit, list and data items, status
/// bars); buttons and menus are labels. The author confirms each suggestion; nothing is masked by itself.
/// </summary>
public static partial class MaskSuggestions
{
    private static readonly HashSet<string> ValueTypes = ["Text", "Edit", "DataItem", "ListItem", "StatusBar"];

    /// <summary>
    /// Longer names are document text (an editor reports its whole content), not a value.
    /// </summary>
    private const int MaxValueLength = 160;

    // "12:05", "00:00:05", "3:07 PM"; not "16:9" inside words, not ids like "Item 12".
    [GeneratedRegex(@"(?<![\d:])\d{1,2}:\d{2}(?::\d{2})?(?:[.,]\d+)?(?:\s?[AaPp]\.?[Mm]\.?)?(?![\d:])", RegexOptions.CultureInvariant)]
    private static partial Regex Clock();

    // 2026-12-14, 12/14/2026, 14.12.2026, 14 Dec 2026, December 14, 2026, 5 minutes ago.
    [GeneratedRegex(@"(?<!\d)\d{4}-\d{1,2}-\d{1,2}(?!\d)|(?<![\d/])\d{1,2}/\d{1,2}/\d{2,4}(?![\d/])|(?<![\d.])\d{1,2}\.\d{1,2}\.\d{4}(?![\d.])|" +
                    @"(?<!\d)\d{1,2}\.?\s+(?:jan|feb|mar|mär|apr|may|mai|jun|jul|aug|sep|oct|okt|nov|dec|dez)\p{L}*\.?\s+\d{4}(?!\d)|" +
                    @"\b(?:jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)\p{L}*\.?\s+\d{1,2},?\s+\d{4}(?!\d)|" +
                    @"\b\d+\s+(?:seconds?|minutes?|hours?|days?|weeks?)\s+ago\b",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Date();

    // A number with a unit that measures something: sizes, speeds, rates, ratios, times, frequencies, temperatures.
    [GeneratedRegex(@"(?<![\p{L}\d.,])\d+(?:[,\u00a0\u202f' ]\d{3})*(?:[.,]\d+)?\s?(?:[KMGT]i?B(?:/s)?|B/s|bytes?|[KMG]?bit/s|MIPS|GIPS|%|ms|µs|s|sec|min|fps|[kMG]?Hz|°[CF])(?![\p{L}\d])",
                    RegexOptions.CultureInvariant)]
    private static partial Regex Measurement();

    // The whole text is one number: a count or a reading ("4321", "1 234 567", "0.98").
    [GeneratedRegex(@"^[+-]?\d+(?:[,\u00a0\u202f' ]\d{3})*(?:[.,]\d+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex BareNumber();

    // A CPU line: a vendor or "CPU"/"Processor" and a model number. "CPU Usage" (a label) has no digit.
    [GeneratedRegex(@"\b(?:CPU|Processor|Intel|AMD|Ryzen|EPYC|Xeon|Core\(TM\)|Snapdragon|ARMv?\d)\b", RegexOptions.CultureInvariant)]
    private static partial Regex Cpu();

    // The Windows build ("Windows 10.0 22631", "Windows 10.0.20348"), which differs between machines.
    [GeneratedRegex(@"\bWindows\b.*?\b\d{1,2}\.\d{1,2}[ .]\d{4,5}\b", RegexOptions.CultureInvariant)]
    private static partial Regex WindowsBuild();

    /// <summary>
    /// Why <paramref name="text"/> looks volatile, or null: (kind, reason). Version strings and labels give null.
    /// </summary>
    public static (string Kind, string Reason)? Classify(string? text, string controlType = "Text")
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxValueLength || !text.Any(char.IsAsciiDigit))
            return null;

        if (Cpu().IsMatch(text))
            return ("machine", "describes the CPU: differs between machines");

        if (WindowsBuild().IsMatch(text))
            return ("machine", "names the Windows build: differs between machines");

        if (Clock().IsMatch(text))
            return ("clock", "a time or duration");

        if (Date().IsMatch(text))
            return ("date", "a date");

        if (Measurement().IsMatch(text))
            return ("measurement", "a number with a measuring unit");

        //A lone number in an edit box is usually a setting the shot list typed; in a text it is a reading.
        if (controlType == "Text" && BareNumber().IsMatch(text.Trim()))
            return ("number", "a bare number (a count or a reading)");

        return null;
    }

    /// <summary>
    /// Mask suggestions for every element of <paramref name="all"/> whose shown value looks volatile, in walk order.
    /// The locator never names the value (it changes): the automation id when it is unique and not a position, else
    /// only the control type (found when it is the only one of its type in its window), plus window and class as
    /// <see cref="Inspector.Suggest(ElementInfo, IReadOnlyList{ElementInfo}, string?)"/> narrows them.
    /// </summary>
    public static IReadOnlyList<MaskSuggestion> Suggest(IReadOnlyList<ElementInfo> all, string? mainWindow = null)
    {
        mainWindow ??= Inspector.MainWindow(all);
        var list = new List<MaskSuggestion>();

        foreach (var element in all)
        {
            if (!ValueTypes.Contains(element.ControlType) || Classify(element.Name, element.ControlType) is not { } found)
                continue;

            var (locator, finds) = Inspector.Suggest(element, all, mainWindow, useName: false);
            var what = element.AutomationId != null ? $"#{element.AutomationId}" : element.ControlType;
            var name = string.IsNullOrEmpty(element.WindowTitle) ? $"{found.Kind} {what}" : $"{element.WindowTitle} {found.Kind} {what}";
            var value = element.Name!.ReplaceLineEndings(" ");

            list.Add(new MaskSuggestion(new SuggestedMask(locator, 0, name), element.WindowTitle, element.ControlType, element.AutomationId, value, found.Kind,
                finds ? found.Reason : found.Reason + "; no locator without the value finds it: use a pixel mask", finds));
        }

        return list;
    }
}
