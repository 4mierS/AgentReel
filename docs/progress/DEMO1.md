# DEMO1: styled demo (v1 → v2)

Branch `claude/demo1-styled-demo`. Linux cloud session: the report tool and the CLI were built here with the .NET 10
SDK and `EnableWindowsTargeting`; nothing ran here (no WPF, capture or UI Automation on Linux). The one dispatched run
of `.github/workflows/styled-demo.yml` on windows-latest is the check (see "Run" below).

## What was built

No product code changed. New files only:

- `.github/workflows/styled-demo.yml` (workflow_dispatch): build → baseline v1 and film it plain (`v1-plain.mp4`) →
  copy edits/look/cursor in and `glasstake reshoot` against v1 (`v1-styled.mp4`, preset youtube) → `glasstake check
  --reshoot` against `--v2` (`v2-styled.mp4`) → `glasstake approve` (headless) and `glasstake status` → stills, facts,
  summary and contact sheet → read-only MCP calls over stdio → artifact `styled-demo`.
- `samples/styled-demo/`: shot list, `edits.json` (13 anchored edits), `style.json` (brand + one override),
  `cursor.json`, `brands/glasstake-demo.json`, registry `glasstake.json`, README.
- `samples/styled-demo/DemoReport/` (`styled-demo-report.exe`, not in the solution):
  - `stills`: builds the same `ExportRequest` as the CLI's export (`RecordingExport.RequestFor` with the preset and
    `StyleLocation.Of(version).Load()`), seeks the timed painter chain and paints single frames: the first frame, each
    step at 60 % of its time, 150 ms after each click, and the middle of each zoom. Writes `facts.json` (frames,
    durations, sizes, element boxes and drift per step, where each anchored edit landed or why it was dropped, zooms
    with their views, the look/brand/cursor in effect, the re-shoot's own summary).
  - `summary`: `summary.md` (videos, edits carried over, steps moved, zooms, styling, re-shoot reports, stills list)
    and `contact-sheet.png` (v1 left, v2 right, one row per moment). The workflow appends `summary.md` to the job
    summary.
  - `mcp`: starts `Glasstake.Mcp.exe`, initializes as `claude-code`, calls `get_style`, `get_cursor` and
    `list_zooms` (with `previewMs` in the zoom) on the v2 version, saves texts, images and the JSON-RPC log.

## Choices

- Edits are written as files (`edits.json`, `style.json`, `cursor.json`, brand), the format the MCP tools and Studio
  save. The agent path (`add_zoom` etc.) goes through Studio's review window, which needs a person or UIA; the CLI has
  no headless review. The video's approval uses the CLI's real approval step instead (`glasstake approve`).
- The shot list folder is copied into a scratch `GLASSTAKE_SHOTLISTS`: look, cursor, brand overlays and zooms of a
  filmed video are found with its shot list by name (`ShotListStore.FolderOf`), not by the folder the CLI was given
  (from reading `StyleLocation`, `CursorLocation` and `ZoomPlan`; not tested separately).
  A shot list folder outside the store gets no look/cursor/zoom at export (see questions).
- Zoom and captions: captions are burned into the version before the zoom stage (A2's known limit 1), so the zoomed
  step's caption sits at the top and the zoom is 1.5x, which keeps it in view whether Export is on the left (v1) or
  the right (v2).

## Run

Styled demo run 49492997888 (green, pull request trigger; dispatch needs the workflow on main), artifact
`styled-demo`. Build run 49492997782 green.

- v1 styled: 13 of 13 edits placed; 8.2 s; 102 version frames -> 151 export frames; 626x373 -> 862x484; 0.74 MB.
- v2 (`check --reshoot`): `changed` (Customer->Client, Export +510 px); 13 of 13 edits carried over; 8.1 s;
  150 export frames; 0.66 MB; privacy clean; `glasstake approve` worked headless, `status` exit 0.
- Arrow, badge 1 and the 1.5x zoom followed Export +510 px (zoom view x 0-417 -> 209-626); the customer captions and
  highlight are flagged "step changed: check that it still fits".
- MCP stdio: `get_style`, `get_cursor`, `list_zooms` answered. Finding: `get_style` includes OverlayStyle's computed
  properties (`fontOrDefault`, `textColorOrDefault` as a WPF color object), noise for the agent; not fixed.
- Nobody has watched the pixels yet (artifact downloads are blocked in cloud sessions).

## Not verified

- Nothing of this ran on Linux; only the build of the report tool.
- Studio is not used: no review window, no Studio screenshot.

## Open questions for Amir

1. A shot list used by the CLI from a folder outside the shot list store (`%LOCALAPPDATA%\Glasstake\ShotLists` or
   `GLASSTAKE_SHOTLISTS`) gets its edits.json for the re-shoot but not its look, cursor, brand overlays or zooms at
   export, because those are looked up by the shot list's name in the store. Should the CLI point the store at the
   folder it was given (or the take remember its shot list folder)?
2. Should there be a headless "accept review" for a re-shot version (CLI), or is `glasstake approve` the only approval
   CI needs?
