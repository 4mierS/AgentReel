# FIX1: findings of the DEMO1 run

Branch `claude/fix1-style-folder`. Linux cloud session: the solution and `samples/styled-demo/DemoReport` were built
here with the .NET 10 SDK (Ubuntu package) and `EnableWindowsTargeting`, no errors; no test ran here (no WPF, capture
or UI Automation on Linux). Windows CI (build.yml and styled-demo.yml on the pull request) is the check.

## 1. Styling of a shot list outside the store

**Problem.** The look (style.json), cursor (cursor.json), brand overlays and anchored zooms (edits.json) of a filmed
video were found through the shot list store by the take's shot list name (`ShotListStore.FolderOf`). A shot list
folder the CLI was given anywhere else (a customer's docs repository, the GitHub Action) got its edits.json placed by
the re-shoot, but exports had no look, cursor, brand overlays or zooms.

**Fix.** A take remembers the folder it was filmed from:

- `ShotTake.ShotListFolder` (shots.json key `shotListFolder`, full path, omitted when null): set by `ShotCamera` from
  `FilmOptions.ShotListFolder` (the CLI's and MCP's folder), else the folder the shot list was loaded from.
- `ShotTake.FolderIn(store)`: that folder while it exists, else the store's folder by name (takes filmed before FIX1,
  or a deleted scratch folder).
- Used by every lookup that starts from a recording: `StyleLocation.Of` (look, brand overlays, and through it
  `CursorLocation.Of`), `ZoomPlan.Locate` (zooms in export, `list_zooms`, add/remove_zoom, Studio's zoom panel),
  `ShotEdits.Remember(ShotTake, …)` (Studio saves anchored edits), MCP `export_guide`, `add_step_captions`,
  `propose_captions`/`get_caption_proposal` (via the review's take), the add_* tools' anchored edits
  (`ShotTools.Remember`), Studio's shot list edits panel.
- Kept by name (the store): MCP tools that take a `shotList` name (`get_style`/`set_style`/`get_cursor`/`set_cursor`
  with `shotList`, `film_shot_list`, `reshoot`, …).

CLI coverage: `film`, `reshoot` and `check --reshoot` already passed the given folder as `FilmOptions.ShotListFolder`;
the take now keeps it, so their exports (`--export`, `<out>/<id>/<id>.mp4`/`.gif`) and every later export of those
takes and their versions get the styling. `guide` reads edits.json from the given folder (unchanged; guides draw no
look). `publish` copies the files `check --reshoot` exported, so it inherits the fix.

## 2. Tool answers without computed values

**Problem.** `get_style` printed the brand as JSON including `OverlayStyle`'s computed properties (`fontOrDefault`,
`textColorOrDefault`/`boxColorOrDefault`/`colorOrDefault` as WPF `Color` objects, `backdropOrDefault`).

**Fix.** `[JsonIgnore]` on the five `*OrDefault` properties. `get_style` adds one line with the effective overlay values
as plain strings (`Overlay style in effect: font Segoe UI, fontSize auto, textColor #FFFFFF, boxColor #B4000000,
backdrop box, color #E5484D, thickness auto, dim 0.5, fade 0/0 ms`; `OverlayStyle.DescribeEffective`).

Checked the other tools of waves 3 and 9: `get_cursor` prints `CursorSettings` (no computed properties); `list_zooms`
already answers with DTOs (`ZoomItem`, `ZoomArea`); `VideoStyle` has no computed properties.

**Files on disk.** style.json, cursor.json and shots.json written as before (shots.json gains the optional
`shotListFolder`). Brand files and edits.json keep every stored key; what they lose is the computed noise that every
save wrote since A3 (`fontOrDefault`, the WPF color objects, `backdropOrDefault`), which was never read back. Files
saved before FIX1 with that noise still load (test).

## Tests (Windows CI)

- `Glasstake.Mcp.Tests/ShotListFolderTests.cs`: a take filmed from a folder outside the store (a temp "docs repo",
  an empty store) gets its look, brand overlays (relative brand path), cursor and zooms, also for a version through
  Edit.json, and its export grows by the look's padding; fallback to the store without a folder or with a deleted
  one; shots.json round trip (old files without the key); `ShotEdits.Remember` on a take writes into its folder;
  `get_style`/`get_cursor`/`list_zooms` answers have no `*OrDefault`, no WPF color fields and name the docs folder;
  `DescribeEffective`; exact key sets and round trips of the brand file, edits.json styles, style.json, cursor.json;
  a pre-FIX1 brand file with the computed values loads.
- `Glasstake.Direct.Tests/CliTests.cs`: `Options.Film(folder)` passes the given folder on.

## Proof run: styled-demo.yml

The workflow now keeps the shot list in `styled-demo-output/docs-repo/docs/videos/styled-demo` with the registry next
to it, and `GLASSTAKE_SHOTLISTS` points at an empty folder. New checks:

- `samples/styled-demo/check-styling.ps1` after v1 and v2: `facts.json`'s style folder is the docs folder, a look,
  brand overlays, cursor and a playing zoom are in effect, the export is larger than the recording, and the store has
  no `styled-demo` folder.
- After the MCP step: `get_style`, `get_cursor`, `list_zooms` name the docs folder and contain no `OrDefault`/
  `colorContext`; `get_style` shows the effective overlay style.

Runs: see the pull request (filled in below once CI ran).

## Not verified

- Nothing ran on Linux; only the build.
- Studio (zoom panel, shot list edits, saving anchored edits) with a shot list outside the store: built, never run.
- MCP `film_shot_list`/`reshoot` record the store folder (as before); a take filmed by MCP from the store and later
  re-shot by the CLI from another folder takes the newest take's folder (each take keeps its own).

## Open questions for Amir

1. A take whose recorded folder still exists wins over a same-named shot list in the store. Fine, or should MCP tools
   that are given a recording prefer the store?
