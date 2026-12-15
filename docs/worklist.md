# Work list

Ranked work for agent sessions. Only the orchestrator edits this file. Status: `open`, `claimed (<session>)`,
`in review (<PR>)`, `done`. Read `docs/agents.md` first.

## Shared formats (decided before wave 1, so parallel tasks agree)

- **Per-step frames.** A filmed or played run can save one full window frame per step after the step's action:
  `<folder>/steps/<step-id>.png` plus `<folder>/steps/steps.json`
  (`[{ "stepId", "file", "width", "height", "timeMs" }]`). B2 owns the type (`Glasstake.Direct/Visual/StepFrames.cs`);
  B1 reads it. D1 does not depend on it: it takes its pictures from the filmed take (step times in `shots.json`).
- **Baseline of a published video** = the shot list folder's existing `baseline/` (locators and element crops, from
  `glasstake baseline`) plus `baseline/steps/` (per-step frames as above).
- **Registry** = `glasstake.json` in the customer's repository (B1 owns the schema). Per video: `id`, `title`,
  `shotList` (folder, relative to the registry), `baseline`, `appVersion`, `publishedAt`, `publish` (target and
  path, see C1), `approval` (`always` | `auto-below-threshold`, default `always`), `visualThreshold`, `masks`,
  `blockRelease` (default false).
- **Check result** = `check.json` + `check.md` (job summary): per video `unchanged` | `changed` | `broken` with the
  reasons (structural drift items, visual drift per step), and a list of videos to re-shoot.

## Wave 1 (done, 2026-12-13)

| Id | Task | Owns | Status |
|---|---|---|---|
| B1 | Video registry (`glasstake.json`) and `glasstake check` (structural drift for every registered video, summary JSON + Markdown, exit code 0 / 2). Re-shoot the changed ones with `--reshoot`. | `Glasstake.Direct/Registry/`, `Glasstake.Cli/` (all CLI changes in wave 1), `Glasstake.Direct.Tests/Registry*`, `samples/glasstake.json` | done (#2) |
| B2 | Visual drift: per-step frames (shared format above), per-step compare against the baseline with threshold and ignore masks; a new icon or color counts as `changed` even when all locators match. Library + MCP parameter on `check_drift`; CLI wiring is B3. | `Glasstake.Direct/Visual/`, `Glasstake.Direct.Tests/Visual*`, `check_drift` in `Glasstake.Mcp` | done (#3) |
| D1 | Text guide export: Markdown how-to with one screenshot per step (step text in plain words, captions from `edits.json`, optional highlight of the step's element), from a shot list and a filmed take; regenerated on every re-shoot. MCP tool `export_guide` (new file `Glasstake.Mcp/GuideTools.cs`); CLI wiring is B3. | `Glasstake.Editing/Guides/`, `Glasstake.Mcp/GuideTools.cs`, tests in `Glasstake.Mcp.Tests/Guide*` | done (#1) |

## Wave 2 (done, 2026-12-13)

| Id | Task | Owns | Status |
|---|---|---|---|
| B3 | Wire B2 and D1 into the CLI: `glasstake check` uses visual drift (`IVideoCheck` from B1, per-video threshold and masks from the registry); `baseline` also stores `baseline/steps/`; `reshoot` and `check --reshoot` regenerate the guide next to the MP4; new `glasstake guide <shot list folder>`. Extend `.github/workflows/reshoot.yml` into a full demo on the WPF sample: registry → check (v1 vs `--v2`) → reshoot → guide, artifacts uploaded. This is the first end-to-end run of B1/B2/D1 on a real desktop. | `Glasstake.Cli/Program.cs`, `Glasstake.Direct/Registry/`, `.github/workflows/reshoot.yml`, `samples/` | done (#5) |
| C1 | Publish to a docs repository: after approval, copy MP4/GIF and the guide into a configured folder of a git checkout, commit on a new branch and open a pull request (the PR is the approval step; GitHub first via `gh`/REST, token from the pipeline). Skip when nothing changed (`GuideResult.Changed` empty, same video bytes). Small adapter interface (`IPublishTarget`) for later targets. MCP tool `publish`, CLI `glasstake publish` in its own file. | `Glasstake.Publish/` (new project) or `Glasstake.Direct/Publish/`, `Glasstake.Mcp/PublishTools.cs`, `Glasstake.Cli/PublishCommand.cs` (+ one dispatch line in `Program.cs`), tests `Publish*`, `docs/publish.md` | done (#7) |
| B5 | Reproducible app state: a `setup` part in the shot list (commands or steps run before step 1: reset data, sign in a test account; secrets only from environment variables, never in the shot list) and resizing/moving the app window to the baseline size before playing, so visual drift works on runners with another resolution. | `Glasstake.Direct/ShotList.cs` (setup and window size fields), `Glasstake.Direct/ShotPlayer.cs`, `Glasstake.Direct/Setup/`, tests `Setup*` | done (#6) |

## Wave 3 (done, 2026-12-13)

| Id | Task | Owns | Status |
|---|---|---|---|
| B4 | Approval state + GitHub Action: new takes `pending approval` in a state file next to the registry with a review link; `glasstake approve|reject <video>`; approved → `publish`. Composite action `glasstake/check` (check → reshoot → publish as PR per video; never blocks the release unless `blockRelease`). Plus: refuse secrets outside `setup` and password fields. | `Glasstake.Direct/Registry/`, `Glasstake.Direct/Setup/Secrets.cs`, `Glasstake.Cli/` (all CLI changes in wave 3), `action/`, `docs/approval.md` | done (#10) |
| A1 | Look and export presets: background (color/gradient), padding, rounded corners, shadow per shot list (style file) and per recording; export presets (YouTube, help center, email, GIF for docs). MCP parameters + Studio controls (both languages). No CLI edits (B4 owns the CLI; note the flags for a later wiring). | `Glasstake.Editing/Style/`, `Glasstake.Export/` (presets), `Glasstake.Mcp/EditTools.cs` + export tool, Studio editor inspector, new resx keys in their own block | done (#11) |
| I1 | Installer: MSIX or setup with bundled .NET runtime (self-contained publish), start menu entry, and a "Connect to Claude" action that writes the MCP config for Claude Code and Claude Desktop (never overwrites other servers; backup first). Release workflow that builds the installer as an artifact (no publishing). | `installer/`, `.github/workflows/release.yml`, `Glasstake.Studio` settings/connect files (new), resx keys in their own block | done (#13) |
| C2 | Docs repo demo, for real: a workflow that runs the release demo on the WPF sample and publishes into this repository's `docs-demo` base branch (folder `docs-demo/`) as a real pull request per video; second run must be a no-op. Fix what breaks in `Glasstake.Publish` minimally. | `.github/workflows/docs-demo.yml`, `samples/docs-demo/`, fixes in `Glasstake.Publish/` | done (#12) |

## Wave 4 (done, 2026-12-13)

| Id | Task | Owns | Status |
|---|---|---|---|
| D2 | Dogfooding in CI on real third-party Windows software: pick 1–2 open-source apps with downloadable old and new releases (e.g. Notepad++, ShareX, 7-Zip File Manager; run binaries only, never read their source), write 2–3 real shot lists each, baseline on the old version, install the new one, check → reshoot → guide. Log every failure (dialogs, load times, unnamed elements, custom controls, DPI) in `docs/dogfood.md` with run ids; fix small issues minimally, list bigger ones as new tasks. | `.github/workflows/dogfood.yml`, `samples/dogfood/`, `docs/dogfood.md`, minimal fixes in `Glasstake.Direct/` | done (#20) |
| Q1 | Output polish from docs PR #14: group identical visual reasons across steps; guide screenshots of dialog steps cropped to the dialog; app version of the new build (not the baseline's) in check/publish; Claude proposes caption updates for changed steps through review-before-apply; fix the shared-store race in `RecordingSessionTests` (tests use their own store folder). | `Glasstake.Direct/Registry/`, `Glasstake.Direct/Visual/`, `Glasstake.Editing/Guides/`, `Glasstake.Publish/`, the race-affected tests | done (#19) |
| M1 | MCP end to end over stdio, as Claude uses it: a test (or CI step) that starts `Glasstake.Mcp.exe`, initializes with clientInfo `claude-code`, lists tools, and drives `run_shot_list` (baseline), `check_drift` (visual), `film_shot_list`, `export` (preset + style), `set_style`/`get_style`, `export_guide`, `publish` (dry run) on the WPF sample; checks every response shape and that nothing writes to stdout except JSON-RPC. Fix what breaks. | `Glasstake.Mcp.Tests/Stdio*`, fixes in `Glasstake.Mcp/` | done (#17) |
| R1 | Fresh repo preparation (no new repo yet, no change to today's LICENSE.txt/NOTICE.md): proprietary license text draft (all rights reserved, Amir), third-party NOTICE (every NuGet/package and bundled component with its license), new README for Glasstake (what it is, install, Claude connect, CLI, pipeline action), and a step-by-step migration script/plan that creates a history-free copy (fresh `git init` of the current tree minus fork leftovers like `README.upstream.md`). Everything under `fresh-repo/` for Amir and an attorney to review. | `fresh-repo/` | done (#18) |

## Wave 5 (done, PRs #22–#25): dogfood blockers

Source: `docs/dogfood.md` (F1–F18, P1–P10) and the final run in `docs/progress/D2.md`.

| Id | Task | Owns | Status |
|---|---|---|---|
| U1 | Reach more of real apps: P10 popup menu items (Win32 `#32768` menus, control type Menu, skipped by `Uia.TopWindows`); P9 dialogs in child processes (follow the launched app's process tree, e.g. 7-Zip's 7zG.exe; close them all after the run so updates are not locked); P5 trust Name over a positional AutomationId for Win32 menu items if ids are positions. | `Glasstake.Direct/Uia.cs`, `Glasstake.Direct/LocatorMatcher.cs`, new `Glasstake.Direct/Processes/`, a minimal launch/cleanup hook in `ShotPlayer.cs` | merged #24 |
| F1 | Fail safely: P1 `film`/`reshoot` stop at the first failed step (take marked failed, no further clicks; `drift`/`check` keep going); P2 `guide`, `export_guide`, `publish` refuse a take with failed steps (exit 2, list them) unless forced; P4 baseline says which steps got a snapshot and "no baseline recorded" when none. | the `ContinueOnError` path in `ShotPlayer.cs`, `Glasstake.Editing/Shots/`, `Glasstake.Editing/Guides/`, `Glasstake.Publish/`, CLI/MCP wiring for these | merged #25 |
| I2 | P3 `glasstake inspect <exe> [--args] [--click "View>Word wrap"] [--depth n] [--json]`: the UIA tree exactly as Glasstake's matcher sees it (control type, name, automation id, window, path, suggested locator), shared with MCP `inspect_app`. | `Glasstake.Cli/InspectCommand.cs` (+ one dispatch line), new `Glasstake.Direct/Inspect/`, `inspect_app` in `Glasstake.Mcp` | merged #22 |
| V1 | P6 masks by element: a mask names a locator (`{"element": {...}, "step": "open"}`) and follows the element's bounds in each step frame (dates in file lists, benchmark numbers, clocks); pixel masks keep working. | `Glasstake.Direct/Visual/`, mask schema in `docs/registry.md`, step-frame element bounds (minimal hook) | merged #23 |

After wave 5: D3, a second dogfood run with the same apps plus one non-Win32 app (Qt or WinUI, P8), one run only.

## Wave 6 (done, PRs #29–#32, D4 #33): dogfood run 2 follow-ups

Source: `docs/dogfood.md` "Run 2" (F19–F30, P11–P16) and `docs/progress/D3.md`.

| Id | Task | Owns | Status |
|---|---|---|---|
| U2 | Menus in the player: P11 why the player loses Notepad++'s open `#32768` popup between "click View" and "click Word wrap" while inspect finds it (F23); P14 Qt `QMenu` popups (KeePassXC Tools/Entries, F27) among the app's top windows. Add diagnostics (top-level windows at a failed find) to the step error. | `Glasstake.Direct/Uia.cs`, `Glasstake.Direct/ShotPlayer.cs` (step loop, find/wait, foreground handling), `Glasstake.Direct/LocatorMatcher.cs` | merged #30 |
| I3 | Inspect: P12 treat `Item <n>` as positional only where U1's rule does (submenu items), not command items (F24); P16 inspect suggests element masks (changing-looking values the author confirms; CLI `--masks`, MCP `inspect_app`), replacing `samples/dogfood/masks-from-inspect.ps1`'s pattern (F21). | `Glasstake.Direct/Inspect/`, `Glasstake.Cli/InspectCommand.cs`, `inspect_app` in `Glasstake.Mcp` | merged #32 |
| X1 | P15 windows excluded from capture: detect `GetWindowDisplayAffinity` (WDA_EXCLUDEFROMCAPTURE/WDA_MONITOR) and all-black frames of the app's windows; fail the step (film/baseline) or warn (draft, inspect) with a clear message naming the app's setting (F28, KeePassXC). | `Glasstake.Direct/Visual/WindowFrames.cs` (detection helper only), new `Glasstake.Direct/Capture/` or `Glasstake.Capture/Exclusion*`, one call in the film/baseline path | merged #29 |
| E1 | P13 non-elevated filming: when Glasstake runs elevated, launch the shot list's app (and setup commands that start it) with a medium-integrity token, e.g. the shell's (explorer's) token via `CreateProcessWithTokenW`/parent-process attribute; opt-out flag; if impossible, document a second CI user. Verify the title has no "[Administrator]" in CI (F25/F9). | new `Glasstake.Direct/Launch/`, the launch call in `ShotPlayer.cs`/setup runner (one hook), `docs/dogfood.md` note | merged #31 |

D4, the third dogfood run: merged #33 (run 49354571613). Follow-ups P17–P23 in `docs/dogfood.md`.

## Wave 7 (done, PRs #36–#38, D5 #39): dogfood run 3 follow-ups

Source: `docs/dogfood.md` "Run 3" (F31–F40, P17–P23) and `docs/progress/D4.md`.

| Id | Task | Owns | Status |
|---|---|---|---|
| M2 | Matching in open menus and waits: P18 stray copies of popup items (popup-relative bounds outside the popup, F34) dropped from the walk or never preferred, also for automation-id matches; P19 Qt leaf items in an open `QMenu` (KeePassXC Entries > New Entry…, F36): check the action happened (popup closed / window changed), else fall back to the guarded mouse click; P23 `waitFor`/`expect` accept no fuzzy name below a high threshold (F40). | `Glasstake.Direct/Uia.cs`, `Glasstake.Direct/LocatorMatcher.cs`, `Glasstake.Direct/ShotPlayer.cs` (step/find/wait code) | merged #37 |
| I4 | Inspect polish: P17 `glasstake inspect`/MCP `inspect_app` launch through `AppLauncher` (non-elevated like a run, F31); P21 mask suggestions skip option-list/combo items, add "bit"/"bits", consider value-dependent labels (F38); P20 X1's KeePassXC hint names `--allow-screencapture` (F37). | `Glasstake.Direct/Inspect/`, `Glasstake.Cli/InspectCommand.cs`, `inspect_app` in `Glasstake.Mcp`, the hint text in `Glasstake.Direct/Capture/` | merged #38 |
| V2 | P22 visual drift ignores the text caret (a 1–2 px wide vertical difference in an edit/document element, F39), e.g. by hiding the caret before the step frame or masking focused edits' caret column; investigate F39's second area. | `Glasstake.Direct/Visual/` (and the frame hook in `WindowFrames.cs`) | merged #36 |

D5, the fourth dogfood run: merged #39 (run 49411682372). Follow-ups P25–P28 in `docs/dogfood.md`.

## Wave 8 (done, PRs #42–#43, D6 #44): dogfood run 4 follow-ups

Source: `docs/dogfood.md` "Run 4" (F41–F57, P25–P28) and `docs/progress/D5.md`.

| Id | Task | Owns | Status |
|---|---|---|---|
| M3 | Player: P25 Win32 list items that drive a dialog page (Notepad++ Preferences "Dark Mode", F45): after selecting a ListItem by pattern, verify something happened (window content/new child) and otherwise fall back to the guarded mouse click (M2's rule); report the pattern used in the step result. P27 stray Qt popup copies survive M2's rule (F54): log popup/twin/copy boxes, fix the origin (drop shadow) in `PopupItems.StrayCopies`. | `Glasstake.Direct/ShotPlayer.cs` (step code), `Glasstake.Direct/PopupItems.cs`, `Glasstake.Direct/Uia.cs` | merged #43 |
| I5 | Inspect: P26 `AppInspector` starts the app the way the player does (ShellToken first; F50: all dumps fell back to the basic-user token), find out why and print the reason; P28 optional mask suggestion for generated values in non-text elements (KeePassXC generated password next to the entropy, F49). | `Glasstake.Direct/Inspect/`, `Glasstake.Direct/Launch/` (only if the reason is there) | merged #42 |

D6, the fifth dogfood run: merged #44 (run 49417135384), 9 of 9 videos end to end. Follow-ups P29–P31 in `docs/dogfood.md`.

## Wave 9 (done, PRs #47–#50): package A (editor control) + inspect leftovers

Source: `docs/handoff-2026-12-13.md` "Package A" (items 2, 3, 4, 6; items 1 and 5 were A1) and its two design rules:
anchored to steps (stored in `edits.json`/style file, survives a re-shoot), same control for Claude and the user (MCP
tool or parameter + Studio control, agent changes through review-before-apply). Studio texts in both resx files, each
task in its own key block. Studio has never been seen on screen by a session: each A task adds a desktop test that
saves PNG screenshots of its new Studio controls (EN and DE) and uploads them as a CI artifact.

| Id | Task | Owns | Status |
|---|---|---|---|
| A2 | Zoom and pan anchored to steps: zoom on a step's element (padding, zoom level, ease in/out), held until a given step; manual zoom areas for hand recordings; rendered at export and in preview; survives `reshoot` (element bounds of the new take). MCP `add_zoom` (or a parameter on an existing tool), Studio zoom track/inspector. | new `Glasstake.Editing/Zoom/`, the zoom stage in `RecordingExport.cs`, zoom kind in `Shots/AnchoredEdits.cs` (additive), new `Glasstake.Studio/Editor/EditorWindow.Zoom.cs`, MCP zoom tool | merged #48 |
| A3 | Overlay style + brand: caption font, size, color, box/shadow, free position (drag); highlight color, stroke, dim strength; arrows and number badges; fade in/out (exposes `AnchoredEdit.Thickness`/`FontSize`); a brand template (saved set of colors, font, background from A1's `style.json`) applied to all videos with per-video overrides. MCP parameters on `add_caption`/`add_highlight`/`set_style`, Studio inspector. | `Glasstake.Editing/Overlay.cs`, style fields in `Shots/AnchoredEdits.cs` (additive), `Glasstake.Editing/Style/` (brand), new `Glasstake.Studio/Editor/EditorWindow.Overlay.cs`, `OverlayLayer.cs` | merged #50 |
| A4 | Cursor: larger cursor, smoothing, click effect (ripple) from the click positions of `ShotFilm`'s step results (and per-frame cursor positions recorded for hand recordings if needed); MCP `set_cursor` (or style parameter), Studio toggle. | new `Glasstake.Editing/Cursor/`, cursor recording in `Glasstake.Capture` (additive), click positions in `Shots/ShotFilm.cs` (minimal), new `Glasstake.Studio/Editor/EditorWindow.Cursor.cs` | merged #49 |
| P9x | Inspect leftovers from D6: P29 `generated` mask on the innermost field, never a page/panel holding the entropy or another suggestion; P30 popup items listed twice in inspect (both under the main window's title): log the popup windows inspect sees, drop copies by the twin rule under one window; P31 dogfood script retry. | `Glasstake.Direct/Inspect/`, `Glasstake.Direct/PopupItems.cs`, `samples/dogfood/inspect.ps1` | merged #47 |

Shared files (`RecordingExport.cs`, `AnchoredEdits.cs`, `EditorWindow.xaml(.cs)`, resx, `EditTools.cs`): additive
changes only, each task in its own region; the orchestrator merges in order A3 → A2 → A4 and resolves conflicts.

After wave 9: one demo run (reshoot of the WPF sample against `--v2` keeps zoom, background, overlay styles and cursor)
plus Studio screenshots for Amir to try the controls by hand.

## Later

Text guide in German with translated captions; one Glasstake link that always serves the newest take; upload adapters (YouTube, help centers); Git LFS for large videos; a hosted Glasstake runner; FCPXML export for real editing in other editors.

## Needs Amir on Windows (not for cloud sessions)

- Dogfooding: 3 real videos of a real Windows app, newer version, re-shoot; note every failure.
- Hand-testing Studio gestures and the F8 hotkey.

## DEMO1 (done, PR #52): styled demo video

`.github/workflows/styled-demo.yml` + `samples/styled-demo/`: WPF sample filmed with step captions (caption style),
highlights, arrow, badges, a step-anchored zoom, own cursor, brand and youtube look; re-shot against `--v2` with
13 of 13 edits carried over; artifact `styled-demo` (run 49492997888). Details in `docs/progress/DEMO1.md`.

## FIX1 (done, PR #54): DEMO1 findings

Styling files are read from the folder a take was filmed from (outside the store too); `get_style` without computed
properties. Details in `docs/progress/FIX1.md`.
