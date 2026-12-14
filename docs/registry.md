# Video registry (`glasstake.json`) and `glasstake check`

The registry lists the videos a customer has published, so that every release can check them all. It lives in the
customer's repository (anywhere; `glasstake check` looks in the current folder by default). All paths in it are
relative to the registry file.

Code: `Glasstake.Direct/Registry/` (`VideoRegistry`, `RegistryCheck`, `StructuralCheck`, `VideoCheck.cs`).

## Example

```json
{
  "version": 1,
  "app": { "path": "build/MyApp.exe", "arguments": "--demo-data" },
  "videos": [
    {
      "id": "invoice-export",
      "title": "Export an invoice as PNG",
      "shotList": "shotlists/invoice-export",
      "appVersion": "1.0.0",
      "publishedAt": "2026-12-13T00:00:00Z",
      "publish": { "target": "docs-repo", "path": "docs/videos/invoice-export.mp4" },
      "approval": "always",
      "visualThreshold": 1.0,
      "masks": [ { "step": "saved", "x": 0, "y": 0, "width": 120, "height": 24 } ],
      "blockRelease": false
    }
  ]
}
```

`samples/glasstake.json` is a working example for the WPF sample app (pass the app with `--app`).

## Fields

Top level:

| Field | Required | Meaning |
|---|---|---|
| `version` | no (default 1) | Schema version. Only `1` is read today. |
| `app` | no | `{ "path", "arguments", "windowTitle" }`: the app every video plays, in place of each shot list's own app. `path` is relative to the registry. The command line's `--app`/`--args` win over both. |
| `videos` | yes | At least one video. |

Per video:

| Field | Required | Meaning |
|---|---|---|
| `id` | yes | Stable id: letters, digits, `.`, `-`, `_`; unique (case-insensitive). Names the video's report folder and links check results, approvals and publishing. |
| `title` | no | For people (summaries). |
| `shotList` | yes | The shot list folder (`shotlist.json`, `edits.json`, `baseline/`). |
| `baseline` | no | The published take's baseline folder. Default: `<shotList>/baseline` (what `glasstake baseline` writes). Per-step frames go in `<baseline>/steps/` (shared format, B2). When set, the folder must exist or the video is broken. |
| `appVersion` | no | The app version the published take shows. |
| `publishedAt` | no | ISO 8601 date and time the published take went online. |
| `publish` | no | `{ "target", "path", … }`. `target` is required when `publish` is set (e.g. `docs-repo`); other settings are kept for the publishing adapter (package C). |
| `approval` | no | `always` (default): a person approves every new take. `auto-below-threshold`: approve automatically when the visual drift stays below `visualThreshold` (needs `visualThreshold`; used by B4). |
| `visualThreshold` | no | 0–100: percentage of a step frame that may change before the step counts as changed (visual drift, B2). |
| `masks` | no | Areas the visual compare ignores: pixel boxes `{ "x", "y", "width", "height" }` in pixels of the step frame, or elements `{ "element": { locator }, "padding" }` that follow layout moves. Optional `step` limits a mask to one step, `name` labels it in reports. See [Masks](#masks). |
| `blockRelease` | no | Default `false`: a video that needs a person never blocks the release. `true` marks it `blocksRelease` in the check result (the pipeline wrapper, B4, decides what to do with it). |

### Masks

Masks hide parts of the step frames from the visual compare: a clock, the signed-in user, the dates in a file list,
benchmark numbers. A mask is one of:

| Kind | Shape | Use |
|---|---|---|
| Pixel mask | `{ "x", "y", "width", "height" }` in pixels of the step frame (window top-left = 0,0) | Content at a fixed place in a window of fixed size. |
| Element mask | `{ "element": { "automationId", "name", "controlType", "className", "window" }, "padding": 0 }` | Content inside an element that may move (a list, a status bar field). Same locator shape as a shot list step's `target`; it needs an `automationId`, `name` or `controlType`, and no `x`/`y`/`width`/`height`. |

Both take `step` (only that step's frame; default every step) and `name` (the label in visual.json and warnings;
default the locator, e.g. `List #1001`, or the box). `padding` grows an element mask by that many pixels on every
side; a negative padding shrinks it, which masks a field's text but keeps its border compared.

```json
"masks": [
  { "x": 1200, "y": 8, "width": 90, "height": 20, "name": "clock" },
  { "element": { "controlType": "List", "automationId": "1001" }, "padding": 2, "name": "file list" },
  { "element": { "name": "Speed", "controlType": "Edit", "window": "Benchmark" }, "padding": -3, "step": "benchmark" }
]
```

How element masks work: whenever a run saves step frames (`glasstake baseline`, `drift`, `check`, MCP
`run_shot_list` with `baseline`, `check_drift`), the player looks up every element mask that applies to the step right
after taking the frame and stores the element's bounds in frame pixels with the frame in `steps/steps.json`
(`"elements": [ { "mask": "<name or locator>", "bounds": { "x", "y", "width", "height" } } ]`, or `"note"` instead of
`bounds` when it was not found or lies in another window than the frame shows). steps.json files without `elements`
still load. The compare needs no live app: it masks the element where it was in the baseline frame and where it is in
this run's frame (the compare is pixel by pixel, so both places are ignored in both frames).

When the element is missing from one frame, the mask uses the other frame's bounds; missing from both, nothing is
masked. Either way visual.json lists a warning on the step (`"warnings"`), and `glasstake check` adds one warning to
the video. A mask added after the baseline was taken has no baseline bounds (warning: run the baseline again).

Where to declare them: the registry's `masks` (per video) or the shot list's own `masks` (same shape, in
`shotlist.json`). The registry's masks are added to the shot list's for `glasstake check`. Only the shot list's masks
are known to `glasstake baseline` (it does not read the registry), so element masks that must follow a move between
the baseline and later runs belong in the shot list. The MCP tool `check_drift` takes extra masks in its `masks`
parameter, in the same shape.

visual.json lists the masks applied to every step: `"masked": [ { "mask", "before", "after" } ]` with the box each
hid in the baseline frame and in this run's frame (padded and clipped; missing when there was none). The diff
pictures hatch masked pixels in blue on both sides.

Unknown properties are errors (catches typos such as `shotlist`), except inside `publish`. Comments and trailing
commas are allowed. The loader reports every problem at once, each with its place:

```
glasstake.json is not valid:
  - videos[1] "export-pdf".shotList: required (the shot list folder, relative to the registry).
  - videos[2] "auto".approval: "auto-below-threshold" needs a visualThreshold.
```

## `glasstake check`

```
glasstake check [<registry file or folder>] [--app <exe>] [--args <arguments>] [--out <folder>]
                [--video <id>]... [--reshoot] [--step-delay <ms>] [--fps <n>] [--recordings <dir>]
```

For every video (or only the `--video` ones), one after the other:

1. Load the shot list, put in the registry's app and then `--app`/`--args`.
2. Run every check, in this order:
   - `structure`: the same run as `glasstake drift` (UI Automation, every step compared with its baseline snapshot),
     writing `drift.json/html/png` and `run.json` into `<out>/<id>/`. The run also saves a frame of the app's window
     per step into `<out>/<id>/steps/` (B2's shared format).
   - `visual`: compares those frames with `<baseline>/steps/` (from `glasstake baseline`) using the video's
     `visualThreshold` (default 3) and `masks`; writes `visual.json` and a diff picture per changed step into
     `<out>/<id>/visual/`, and adds the look of every step to that run's `drift.html`. The app is not played again.
     A baseline without step frames (taken before B3) gives a warning and only the structure counts.
3. Classify the video by the worst effect among all reasons:

| Reason kind | Source | Effect |
|---|---|---|
| step played, element unchanged | structure | none |
| `moved` (position, size or parent changed) | structure | changed |
| `changed` (name changed, weaker match, found only by picture) | structure | changed |
| `no-baseline` on a step (a step with a target but no snapshot yet) | structure | changed |
| `missing`, `failed`, `not-played` | structure | broken |
| `no-baseline` for the whole list (never baselined) | structure | broken |
| `looks-different` (some area of the step's frame changed beyond the threshold, masks aside) | visual | changed |
| `window-size` (the window has another size, the look could not be compared) | visual | changed |
| `no-baseline-frame` (the step played but the baseline has no frame of it) | visual | changed |
| `shot-list` (folder or shotlist.json unreadable), `no-baseline` (explicit `baseline` folder missing) | registry | broken |
| `error` (the check itself threw, e.g. the app did not start) | any | broken |

A video that fails in any way is marked broken; the other videos are still checked. Real keyboard or mouse input
during a run is reported as a warning on the video.

Output in `--out` (default `<registry folder>/glasstake-runs/<time>`; pass `--out` in CI so the customer's repository
stays clean):

- `check.json`: `{ registry, created, videos: [{ id, title, status, reasons: [{ source, effect, kind, note, stepId, areas }],
  changes: [{ source, effect, kind, note, steps, areas }], appVersion, publishedVersion,
  reports: { structure: "<id>/drift.html", visual: "<id>/visual.json" }, warnings, blockRelease, blocksRelease, reshoot }], toReshoot,
  needsPerson, blocksRelease, exitCode, summary }`. Statuses are `unchanged`, `changed`, `broken`.
  - `reasons` has every step's own finding; visual ones carry their changed `areas` (window pixels).
  - `changes` are the reasons that matter, worst first, with equal findings on several steps as one entry (Q1): the
    same source, effect, kind and changed areas (visual) or note (all others). One new toolbar that every main-window
    step shows is one change, "`open`, `customer`, `save` and `saved` looks-different: …", not four.
  - `appVersion` is the version of the checked build: `--app-version`, else `GLASSTAKE_APP_VERSION`, else the product
    (or file) version of the app's exe without "+build"; null when unknown (a list that attaches to a running window).
    `publishedVersion` is the registry's `appVersion`.
- `check.md`: a table per video with an "App version" column ("1.0.0 → 1.1.0") when a version is known, the grouped
  changes (up to 5, then "… and n more"), the videos to re-shoot, the broken ones, and the re-shot versions pending
  approval. In GitHub Actions it is also appended to the job summary.
- Exit code `0` when every video is unchanged, `2` when anything needs a person, `1` on errors (no registry, invalid
  registry, bad options).

With `--reshoot`, every `changed` video is re-shot with its anchored edits (the `glasstake reshoot` path), the new
version is exported to `<out>/<id>/<id>.mp4` and listed as `reshoot: { state: "pending-approval", take, version,
folder, export, clean, summary, privacy, guide }`. Nothing is published. The text guide (D1) is written again from
the new raw take into `<out>/<id>/guide/` (`guide.md`, `images/`; screenshots scanned and medium/high findings
covered) and listed as `guide: { path, steps, images, changed, redacted, privacyWarning, error }`; a guide that cannot
be written is noted there and does not fail the re-shoot. The screenshot of a step inside a dialog shows only the
dialog (its visible frame, recorded in `shots.json` as the step's `dialog`) with a 12 px plain margin, so a change in
the main window behind it does not change the dialog's screenshot in the docs diff. Every re-shot version is scanned by Privacy Shield
(local OCR and secret detectors, as `scan_privacy`); the findings are saved as `Privacy.json` next to the version (so
Studio and export warn too) and listed as `privacy: { scanned, findings, open, clean, items, error }` with masked
values only. `open` counts medium and high findings. A version with open findings, or one that could not be scanned,
stays pending and `check.md` says to redact it or confirm before approving. Broken videos are not re-shot (their shot list needs a fix
first). A failed re-shoot is noted as `state: "failed"` and the others go on. The exit code stays 2: a person approves.

## Adding a check

A check implements `IVideoCheck` (`Source`, `CheckAsync(VideoCheckContext)`) and returns `CheckReason`s, each with
its own `Effect`; the video takes the worst. `VideoCheckContext` gives the registry entry (`visualThreshold`,
`masks`), the prepared shot list, the shot list and baseline folders and the video's output folder. Pass the check to
`RegistryCheck` next to `StructuralCheck` and `VisualCheck` (`Glasstake.Cli/Program.cs`, `CheckAsync`). A check that
needs pictures of the run reads them from the output folder, as `VisualCheck` does, instead of playing the app again.

## Publishing (`publish`, C1)

The `publish` entry is read by `glasstake publish` and the MCP tool `publish`. For `"target": "docs-repo"` its keys
are `path` (MP4), `gif`, `guide` (folder for guide.md and images/), `repo`, `remote`, `base`, `branch`, `github`,
`apiUrl`, `tokenVariable` and `draft`; unknown keys and any `token` key are errors when publishing (the registry loader
itself still keeps them as they are). Full description: docs/publish.md.
