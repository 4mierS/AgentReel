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

## Wave 2 (running)

| Id | Task | Owns | Status |
|---|---|---|---|
| B3 | Wire B2 and D1 into the CLI: `glasstake check` uses visual drift (`IVideoCheck` from B1, per-video threshold and masks from the registry); `baseline` also stores `baseline/steps/`; `reshoot` and `check --reshoot` regenerate the guide next to the MP4; new `glasstake guide <shot list folder>`. Extend `.github/workflows/reshoot.yml` into a full demo on the WPF sample: registry → check (v1 vs `--v2`) → reshoot → guide, artifacts uploaded. This is the first end-to-end run of B1/B2/D1 on a real desktop. | `Glasstake.Cli/Program.cs`, `Glasstake.Direct/Registry/`, `.github/workflows/reshoot.yml`, `samples/` | claimed (session_01P6FiUUT4TfYtFwc1st5ZL3) |
| C1 | Publish to a docs repository: after approval, copy MP4/GIF and the guide into a configured folder of a git checkout, commit on a new branch and open a pull request (the PR is the approval step; GitHub first via `gh`/REST, token from the pipeline). Skip when nothing changed (`GuideResult.Changed` empty, same video bytes). Small adapter interface (`IPublishTarget`) for later targets. MCP tool `publish`, CLI `glasstake publish` in its own file. | `Glasstake.Publish/` (new project) or `Glasstake.Direct/Publish/`, `Glasstake.Mcp/PublishTools.cs`, `Glasstake.Cli/PublishCommand.cs` (+ one dispatch line in `Program.cs`), tests `Publish*`, `docs/publish.md` | claimed (session_01P6FiUUYD2UKxodEMivNgSc) |
| B5 | Reproducible app state: a `setup` part in the shot list (commands or steps run before step 1: reset data, sign in a test account; secrets only from environment variables, never in the shot list) and resizing/moving the app window to the baseline size before playing, so visual drift works on runners with another resolution. | `Glasstake.Direct/ShotList.cs` (setup and window size fields), `Glasstake.Direct/ShotPlayer.cs`, `Glasstake.Direct/Setup/`, tests `Setup*` | claimed (session_01P6FiUX6osxa9UoWTdciGVA) |

## Later

| Id | Task |
|---|---|
| B4 | Approval state: new takes are `pending approval` in the registry with a link to review; approved → C1. GitHub Action wrapper (`glasstake/check`), never blocks the release unless `blockRelease`. |
| A1 | Background and frame (color/gradient, padding, rounded corners, shadow) per shot list; export presets (YouTube, help center, email, GIF for docs). |

## Needs Amir on Windows (not for cloud sessions)

- Dogfooding: 3 real videos of a real Windows app, newer version, re-shoot; note every failure.
- Hand-testing Studio gestures and the F8 hotkey.
