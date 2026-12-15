# P9x: inspect leftovers from D6 (P29, P30, P31)

Branch `claude/p9x-inspect-leftovers`, from `main` (`e0bf4ab`). Written in a Linux cloud session.

## P29: the `generated` mask on the field, not the page (F62)

- Cause: the third pass of `MaskSuggestions.Suggest` took the first match in walk order. KeePassXC's page Group
  `…stackedWidget.pagePasswordGenerator` (`[0,135 800×441]`) matches by its id ("Password", "Generator") and the
  entropy reading lies inside it, so the page was suggested and "Generated password" was then skipped as covered.
- Now: an element that holds the entropy reading or any other suggestion (a value, a quality label, a progress bar)
  is never a `generated` suggestion. Of the matches nested in each other, the innermost **named** one wins (the Group
  "Generated password" over the nameless line edit inside it with the same bounds), else the innermost.
- `Inside` by path now needs the whole segment id (`Group#id:`), so `…editNewPassword` no longer "holds" an element
  under `…editNewPasswordX`.

## P30: popup items listed twice in inspect (F61)

- In D6's dumps both copies of every open popup's items carried the main window's title, and no copy was dropped or
  logged: M3's rule only runs on popups the walk recognised, and in inspect's walk none was. Why the walk does not
  recognise them is still not known on a real desktop; the new log says it.
- `glasstake inspect` / MCP `inspect_app` (`Inspect/InspectPopups.cs`, called by `AppInspector.Inspect`):
  - lists every visible Win32 popup window (`#32768`, `Qt…QWindowPopup…`, any process) with pid, window and client box
    and whether the UIA walk took it as a top-level window (and with how many elements). The lines go into the report
    (`popups` in the JSON, lines after "Clicked first" in the text) and to stderr (`glasstake: inspect: …`), so the
    dogfood `cli.log` has them. After a click path with no popup open: "No popup window (#32768, QWindowPopup) is open."
  - drops copies by the twin rule with the app's own popup windows from Win32 (`PopupItems.SameWindowCopies`): a copy
    and its twin walked under the same window, the twin inside the popup's window box, the copy at the twin's box less
    a popup corner (window, client, the twin's own corner, or the **corner of the popup's first item**, new: KeePassXC's
    "Clone Entry…" copy `[0,46]` against the real `[62,72]`, first item `[62,26]`). A "Dropped N stray copies" line
    names the first few; copies kept although a twin lies in a popup are listed with all boxes and why (other window,
    not at a shifted place).
- The player is unchanged: `Uia.Elements` and `PopupItems.StrayCopies` are as before (`OpenPopup.FirstItem` is set
  only by the inspect rule).

## P31: inspect.ps1 retry

- `samples/dogfood/inspect.ps1`: the `--pw-stdin` start is a function (`Start-Unlocked`); the first start of a job
  that shows no window within 30 s (title empty, F65) is stopped and started once more.

## Files

- `Glasstake.Direct/Inspect/MaskSuggestions.cs` (P29), new `Glasstake.Direct/Inspect/InspectPopups.cs`,
  `AppInspector.cs`, `InspectReport.cs` (`Popups`, kept by `Rebuild`), `InspectFormat.cs` (text lines),
  `Glasstake.Direct/PopupItems.cs` (`SameWindowCopies`, `KeptSameWindowCopies`, `OpenPopup.FirstItem`) (P30),
  `samples/dogfood/inspect.ps1` (P31).
- Tests: new `Glasstake.Direct.Tests/InspectLeftoversTests.cs` (pure; D6's boxes: Notepad++ View 29 items
  `[126,53]`/`[3,3]` 351×22, 7-Zip File `[11,516]`/`[3,466]` 243×22, KeePassXC Entries `[62,26]`/`[0,0]` and
  `[62,72]`/`[0,46]` 264×23, Tools `[163,26]`/`[0,0]` 184×23; the generator page `[0,135 800×441]` and "Generated
  password" `[69,186 584×29]`).

## Verified

- Linux, SDK 8 stand-in (no .NET 9 SDK here; `Lock` stubbed, two `Split([...])` calls in Editing rewritten in the
  scratch copy only): `Glasstake.Direct` and `Glasstake.Cli` compile against the WindowsDesktop 8 reference assemblies.
- Linux: a scratch xunit host with the real test files `InspectLeftoversTests`, `InspectGeneratedTests`,
  `QtPopupCopiesTests`, `PopupItemsTests`, `InspectMaskTests`, `InspectTests`, `InspectPolishTests`: 138 passed,
  1 skipped (desktop). The three P29 tests fail against `main`'s `MaskSuggestions.cs`.
- Windows CI: the Build run of the draft PR (see the PR).
- Not run: `inspect.ps1` (PowerShell is not available here; read by hand), any real app. Whether the Win32 popup boxes
  give the copies' shift on the runner (the Qt popup's margin, a 3 px Win32 menu frame) shows in the next dogfood run:
  a kept copy is logged with all boxes.

## Open questions for Amir

- None new. If the next dogfood run shows copies kept "walked under another window", the walk does recognise the
  popups and the player's rule would need the same Win32 boxes; that would be a player change, left out on purpose.
