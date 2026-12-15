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
/// <param name="Optional">True for elements that change only with a value next to them (a quality label, a progress
/// bar; kinds "dependent" and "progress"): mask them when that value is masked and they changed with it. Also for
/// generated values in fields and groups (kind "generated", dogfood P28): a password generator's output next to its
/// entropy, or a field that shows a random-looking key; a shot list that types the value itself does not need it.</param>
public sealed record MaskSuggestion(SuggestedMask Mask, string Window, string ControlType, string? AutomationId, string Value, string Kind, string Reason, bool Finds, bool Optional = false);

/// <summary>
/// Suggests element masks for values that look volatile (dogfood P16, F21): clocks and durations, dates, numbers
/// with a measuring unit (KB/s, MIPS, %, GHz, ms), bare numbers in text, and lines that describe the machine (CPU,
/// Windows build). Labels and version strings ("7-Zip 24.08 (x64)", "Version 8.6.9") are not suggested: masking them
/// would hide a true change between releases. Only shown text is looked at (Text, Edit, list and data items, status
/// bars); buttons and menus are labels. Items of option lists and combo boxes are fixed choices, not readings (7-Zip's
/// dictionary sizes "256 KB" … "4 GB", dogfood F38, P21), and are left out. Labels whose text follows a value next to
/// them ("Password Quality: Excellent" beside "Entropy: 131.40 bit") and progress bars are optional suggestions, as
/// are generated values that UI Automation does not show as text (KeePassXC's generated password, a Group next to the
/// entropy reading, F49) and fields whose shown text is a random-looking key. The author confirms each suggestion;
/// nothing is masked by itself.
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

    // A number with a unit that measures something: sizes, speeds, rates, ratios, times, frequencies, temperatures,
    // bits (a password's entropy, "131.40 bit"). "32 bit"/"64 bits" is an architecture, as in a version label.
    [GeneratedRegex(@"(?<![\p{L}\d.,])(?!(?:16|32|64)\s?bits?(?![\p{L}\d/]))\d+(?:[,\u00a0\u202f' ]\d{3})*(?:[.,]\d+)?\s?(?:[KMGT]i?B(?:/s)?|B/s|bytes?|[KMG]?bit/s|bits?|MIPS|GIPS|%|ms|µs|s|sec|min|fps|[kMG]?Hz|°[CF])(?![\p{L}\d])",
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

    // The whole text is one value: what an option of a list or combo box shows ("256 KB", "4 GB", "16", "75 %").
    [GeneratedRegex(@"^[+-]?\d+(?:[,\u00a0\u202f' ]\d{3})*(?:[.,]\d+)?\s?\p{L}{0,5}(?:/s)?\s?%?$", RegexOptions.CultureInvariant)]
    private static partial Regex SingleValue();

    // "Password Quality: Excellent": a label, a colon and a word or two of state (no digits; checked by the caller).
    [GeneratedRegex(@"^[^:]{2,40}:\s*\p{L}[\p{L} '-]{0,30}$", RegexOptions.CultureInvariant)]
    private static partial Regex StateLabel();

    // An element that holds a generated secret or key, by its name or automation id ("Generated password",
    // "editNewPassword", "passphraseEdit", "tokenBox", "Random seed"); "keyboard", "Hotkey" or "Passwords" (a menu) are
    // not matched by these words alone, the caller also needs an entropy reading next to it.
    [GeneratedRegex(@"generat|password|passphrase|passwort|kennwort|secret|token|random|\bseed\b|\buuid\b|\bguid\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GeneratedWord();

    // A reading of how random a value is: "Entropy: 131.40 bit", "Entropie: 93 Bit", "64 bits of entropy".
    [GeneratedRegex(@"entrop|\d\s?bits?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EntropyReading();

    // Text that is not a key: paths, URLs, mail addresses, versions, file names.
    [GeneratedRegex(@"[\/:@]|\d+\.\d+|\.[A-Za-z]{2,4}$|\s", RegexOptions.CultureInvariant)]
    private static partial Regex NotAKey();

    // A GUID or a long hex string with letters and digits (an API key, a hash): 16 or more hex digits.
    [GeneratedRegex(@"^\{?[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}?$|^(?=[0-9A-Fa-f]*\d)(?=[0-9A-Fa-f]*[A-Fa-f])[0-9A-Fa-f]{16,}$", RegexOptions.CultureInvariant)]
    private static partial Regex HexKey();

    /// <summary>
    /// Control types that hold a generated value without showing it as text to UI Automation (a password field, a
    /// custom widget around it), or that show it in their name (an edit box).
    /// </summary>
    private static readonly HashSet<string> GeneratedTypes = ["Edit", "Group", "Custom", "Pane", "Document"];

    /// <summary>
    /// Shortest text that counts as a random-looking key.
    /// </summary>
    private const int MinKeyLength = 12;

    /// <summary>
    /// True for text that looks like a generated key or password: a GUID or long hex string, or at least
    /// <see cref="MinKeyLength"/> characters without spaces that mix at least three of lower case, upper case, digits
    /// and symbols and switch between them often ("x7$Kq9!mPz2&amp;"). Paths, URLs, versions and file names, words with
    /// a number ("Build20261214", "PasswordGeneratorWidget") are not keys. Pure.
    /// </summary>
    public static bool LooksRandom(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        text = text.Trim();

        if (text.Length > MaxValueLength)
            return false;

        if (HexKey().IsMatch(text))
            return true;

        if (text.Length < MinKeyLength || NotAKey().IsMatch(text))
            return false;

        static int Class(char c) => char.IsLower(c) ? 0 : char.IsUpper(c) ? 1 : char.IsDigit(c) ? 2 : 3;

        var classes = text.Select(Class).ToList();

        if (classes.Distinct().Count() < 3)
            return false;

        //Random text changes its character class at about every second character; words and numbers keep it for runs.
        var switches = classes.Zip(classes.Skip(1)).Count(c => c.First != c.Second);
        return switches >= (text.Length - 1) * 0.4;
    }

    /// <summary>
    /// Why <paramref name="element"/> looks like it holds a generated value, or null (dogfood P28): a field or group
    /// named for a password, key or token with an entropy reading next to it, or an edit box whose text looks random.
    /// </summary>
    private static string? Generated(ElementInfo element, IReadOnlyList<ElementInfo> all, IReadOnlyDictionary<ElementInfo, (string Kind, string Reason)> values)
    {
        if (!GeneratedTypes.Contains(element.ControlType))
            return null;

        if (element.ControlType == "Edit" && LooksRandom(element.Name))
            return "its text looks generated (a random key or password): mask it unless the shot list types it";

        var id = element.AutomationId == null ? null : element.AutomationId[(element.AutomationId.LastIndexOf('.') + 1)..];

        if (!GeneratedWord().IsMatch(element.Name ?? "") && !GeneratedWord().IsMatch(id ?? ""))
            return null;

        var reading = all.Where(w => !ReferenceEquals(w, element) && w.WindowTitle == element.WindowTitle && values.ContainsKey(w) && EntropyReading().IsMatch(w.Name ?? ""))
            .Select(s => (Element: s, Gap: Gap(element.Bounds, s.Bounds)))
            .Where(w => w.Gap <= NeighbourGap)
            .OrderBy(o => o.Gap)
            .Select(s => s.Element)
            .FirstOrDefault();

        return reading == null ? null : $"holds a generated value (next to \"{OneLine(reading.Name!)}\"); UI Automation does not show it as text: mask it when the run generates a new one";
    }

    /// <summary>
    /// Vertical pixels between a state label and the value or bar it describes (same row, or the row next to it).
    /// </summary>
    private const int NeighbourGap = 40;

    /// <summary>
    /// Option lists of at least this many items whose texts are all single values are fixed choices.
    /// </summary>
    private const int MinOptions = 3;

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
        var found = new Dictionary<ElementInfo, (string Kind, string Reason)>(ReferenceEqualityComparer.Instance);

        foreach (var element in all)
        {
            if (ValueTypes.Contains(element.ControlType) && !IsFixedChoice(element, all) && Classify(element.Name, element.ControlType) is { } kind)
                found[element] = kind;
        }

        //Second pass: what changes with a value next to it. Only the values found above count as neighbours.
        var optional = new Dictionary<ElementInfo, (string Kind, string Reason)>(ReferenceEqualityComparer.Instance);

        foreach (var element in all)
        {
            if (found.ContainsKey(element))
                continue;

            if (element.ControlType == "ProgressBar")
                optional[element] = ("progress", "a bar that shows a value (a strength meter, progress): mask it when that value is masked");
            else if (IsStateLabel(element) && Neighbour(element, all, found) is { } next)
                optional[element] = ("dependent", $"its text may follow the value next to it (\"{OneLine(next.Name ?? next.ControlType)}\"): mask it with that value if it changed too");
        }

        //Third pass: generated values (P28). Never an element that holds the entropy reading or another suggestion (a
        //page or panel named for the generator, KeePassXC's pagePasswordGenerator, dogfood F62, P29); of the matches
        //nested in each other the innermost named one wins (the Group "Generated password" over the nameless line
        //edit inside it with the same bounds), else the innermost.
        var candidates = all.Where(w => !found.ContainsKey(w) && !optional.ContainsKey(w))
            .Select(s => (Element: s, Why: Generated(s, all, found)))
            .Where(w => w.Why != null)
            .Where(w => !found.Keys.Concat(optional.Keys).Any(a => Holds(w.Element, a)))
            .ToList();

        var generated = new List<ElementInfo>();

        foreach (var (element, why) in candidates.OrderByDescending(o => !string.IsNullOrWhiteSpace(o.Element.Name)).ThenByDescending(o => o.Element.Path.Count))
        {
            if (generated.Any(a => Holds(a, element) || Holds(element, a)))
                continue;

            generated.Add(element);
            optional[element] = ("generated", why!);
        }

        var list = new List<MaskSuggestion>();

        foreach (var element in all)
        {
            if (found.TryGetValue(element, out var value))
                list.Add(Make(element, all, mainWindow, value, false));
            else if (optional.TryGetValue(element, out var maybe))
                list.Add(Make(element, all, mainWindow, maybe, true));
        }

        return list;
    }

    private static MaskSuggestion Make(ElementInfo element, IReadOnlyList<ElementInfo> all, string? mainWindow, (string Kind, string Reason) found, bool optional)
    {
        var (locator, finds) = Inspector.Suggest(element, all, mainWindow, useName: false);
        var what = element.AutomationId != null ? $"#{element.AutomationId}" : element.ControlType;
        var name = string.IsNullOrEmpty(element.WindowTitle) ? $"{found.Kind} {what}" : $"{element.WindowTitle} {found.Kind} {what}";
        var value = (element.Name ?? "").ReplaceLineEndings(" ");

        return new MaskSuggestion(new SuggestedMask(locator, 0, name), element.WindowTitle, element.ControlType, element.AutomationId, value, found.Kind,
            finds ? found.Reason : found.Reason + "; no locator without the value finds it: use a pixel mask", finds, optional);
    }

    /// <summary>
    /// True for an option of a list a user picks from: anything inside a combo box (its items and its selection
    /// box), and the items of a list whose items (at least <see cref="MinOptions"/>, same window and parent) all show
    /// a single value ("256 KB" … "4 GB"). Readings are text or data items, not the options of a list.
    /// </summary>
    public static bool IsFixedChoice(ElementInfo element, IReadOnlyList<ElementInfo> all)
    {
        if (element.Path.Any(a => a.StartsWith("ComboBox#", StringComparison.Ordinal)))
            return true;

        if (element.ControlType != "ListItem" || element.Path.Count == 0 || !element.Path[^1].StartsWith("List#", StringComparison.Ordinal))
            return false;

        var siblings = all.Where(w => w.ControlType == "ListItem" && w.WindowTitle == element.WindowTitle && w.Path.SequenceEqual(element.Path)).ToList();

        return siblings.Count >= MinOptions && siblings.All(a => a.Name != null && SingleValue().IsMatch(a.Name.Trim()));
    }

    /// <summary>
    /// "Password Quality: Excellent": a text label with a state after its colon and no digits ("Dictionary size:" has
    /// nothing after it, "Entropy: 131.40 bit" is a value itself).
    /// </summary>
    public static bool IsStateLabel(ElementInfo element) =>
        element.ControlType == "Text" && element.Name is { } name && !name.Any(char.IsAsciiDigit) && StateLabel().IsMatch(name.Trim());

    private static ElementInfo? Neighbour(ElementInfo label, IReadOnlyList<ElementInfo> all, IReadOnlyDictionary<ElementInfo, (string Kind, string Reason)> values) =>
        all.Where(w => !ReferenceEquals(w, label) && w.WindowTitle == label.WindowTitle && (values.ContainsKey(w) || w.ControlType == "ProgressBar"))
            .Select(s => (Element: s, Gap: Gap(label.Bounds, s.Bounds)))
            .Where(w => w.Gap <= NeighbourGap)
            .OrderBy(o => o.Gap)
            .Select(s => s.Element)
            .FirstOrDefault();

    /// <summary>
    /// True when <paramref name="inner"/> lies below <paramref name="outer"/> in the tree (same window, its path goes
    /// through it) or within its bounds.
    /// </summary>
    private static bool Inside(ElementInfo inner, ElementInfo outer)
    {
        if (inner.WindowTitle != outer.WindowTitle)
            return false;

        if (outer.AutomationId != null && inner.Path.Any(a => a.StartsWith($"{outer.ControlType}#{outer.AutomationId}:", StringComparison.Ordinal)))
            return true;

        Box o = outer.Bounds, i = inner.Bounds;
        return o.Width > 0 && o.Height > 0 && i.X >= o.X && i.Y >= o.Y && i.X + i.Width <= o.X + o.Width && i.Y + i.Height <= o.Y + o.Height;
    }

    /// <summary>
    /// True when <paramref name="outer"/> holds <paramref name="inner"/> (<see cref="Inside"/>), another element. Two
    /// elements with the same bounds hold each other.
    /// </summary>
    private static bool Holds(ElementInfo outer, ElementInfo inner) => !ReferenceEquals(outer, inner) && Inside(inner, outer);

    /// <summary>
    /// Vertical pixels between two boxes; 0 when they share a row.
    /// </summary>
    private static int Gap(Box a, Box b) => Math.Max(0, Math.Max(a.Y, b.Y) - Math.Min(a.Y + a.Height, b.Y + b.Height));

    private static string OneLine(string text)
    {
        var line = text.ReplaceLineEndings(" ");
        return line.Length <= 40 ? line : line[..37] + "…";
    }
}
