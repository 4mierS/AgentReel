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

Run 49492997888 (https://github.com/4mierS/AgentReel/actions/runs/49492997888), triggered by draft PR #52
(`pull_request`): **green**, every step passed. Artifact `styled-demo` (MP4s, stills, contact sheet, summary, JSON
files). The dispatch API answered 404 because a workflow that is only on a branch is not registered, so the second
(fix) push added a `pull_request` trigger limited to the demo's paths, as `action-demo.yml` has. From the log:

- Plain v1 take: 13 frames, 8.2 s, 626x373 (`v1-plain.mp4`, no look).
- Styled v1 (`glasstake reshoot`): "13 of 13 edits carried over, nothing changed in the app"; version 102 frames,
  8.2 s; the export splits it into 151 frames (cursor and zoom stages), 862x484 (look with 16:9 padding; youtube
  never scales up), `v1-styled.mp4` 0.74 MB.
- v2 (`glasstake check --reshoot --app-version 2.0.0`): `changed` (customer renamed "Customer" → "Client", export moved
  +510,0 px, 4 steps look different); re-shot "13 of 13 edits carried over, 2 steps to check"; version 101 frames,
  8.1 s, export 150 frames, 862x484, `v2-styled.mp4` 0.66 MB. Privacy: no private data found.
- Arrow, badge "1" and the zoom on Export followed the button (+510 px; zoom view x 0–417 in v1, 209–626 in v2).
  Badges 2 and 3, the Save highlight and all captions landed on their steps. The customer captions and highlight are
  marked "step changed in this build: check that it still fits" (the label next to the box was renamed).
- `glasstake approve styled-demo` approved the version on the first try (no `--accept-privacy` needed); `glasstake
  status` then exited 0.
- MCP over stdio: `get_style`, `get_cursor` and `list_zooms` (preview in the zoom) on the v2 version all answered, each
  with one image.
- Look, brand and cursor in effect on both: brand `glasstake-demo` (gradient #0EA5E9 → #6366F1, padding 56, corners
  14, 16:9) with the video's own shadow 60; overlays from the brand (Segoe UI 20, box #E61E1B4B, accent #F59E0B,
  fades 250 ms); cursor scale 1.8, ripple #F59E0B, 2 clicks.

Findings:
- `get_style` prints the brand's overlay style with its computed properties (`fontOrDefault`, `textColorOrDefault` as
  a WPF color object with `scA`, `scR` …): noise in the agent's answer. Product code, not fixed here.
- The launch note "Started the app through RestrictedToken; … explorer runs at High integrity" shows on every run
  (known from I5, harmless on CI).

Not checked by me: the pixels. This session cannot download artifacts (the blob host is not allowed in its network),
so nobody has looked at the MP4s, stills or contact sheet yet; the numbers above come from the job log and the job
summary.

## Not verified

- Nothing of this ran on Linux; only the build of the report tool. The run above is the only execution.
- Nobody has watched the videos (see above). Whether captions stay readable inside the zoom, and how the 862x484
  size looks, needs a person.
- Studio is not used: no review window, no Studio screenshot.

## Open questions for Amir

1. A shot list used by the CLI from a folder outside the shot list store (`%LOCALAPPDATA%\Glasstake\ShotLists` or
   `GLASSTAKE_SHOTLISTS`) gets its edits.json for the re-shoot but not its look, cursor, brand overlays or zooms at
   export, because those are looked up by the shot list's name in the store. Should the CLI point the store at the
   folder it was given (or the take remember its shot list folder)?
2. The look makes small videos: a 626x373 window becomes 862x484, and the youtube preset never scales up. Upscale to
   1080p for YouTube (blurs text), or film a bigger window?
3. Should there be a headless "accept review" for a re-shot version (CLI), or is `glasstake approve` the only approval
   CI needs?
