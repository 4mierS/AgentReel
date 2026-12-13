# Dogfooding on real third-party Windows software (D2)

Until D2, Glasstake had only played our own sample apps. This file logs where it breaks on real apps. Every finding
names the app, the step, the symptom, the cause if known, and the run.

## Setup

- Workflow: `.github/workflows/dogfood.yml` (windows-latest, 1024×768, one screen, elevated runner). It runs on
  `workflow_dispatch`, and on a pull request that changes it or `samples/dogfood/**`, because a workflow that is not
  on the default branch cannot be dispatched. One job per app:
  1. install the old release;
  2. dump the UIA tree after a few clicks;
  3. on the old release, `baseline`, `film` and `guide` for each shot list;
  4. `check` against the same release (false positives);
  5. update in place to the new release (same folder);
  6. `check --reshoot` against the new release.

  Glasstake's exit codes never fail the job. They are summarized, and `samples/dogfood/report.ps1` prints every
  reason and step result into the log.
- Apps (official release binaries only, downloaded by the workflow and pinned by SHA-256; never committed, their
  source never read):

  | App | Old | New | Package | Settings reset by the shot lists' `setup` |
  |---|---|---|---|---|
  | Notepad++ (Win32, Scintilla editor) | 8.6.9 | 8.7.9 | portable x64 zip | delete `config.xml` in the app folder |
  | 7-Zip File Manager (Win32, list view, property sheets) | 24.08 | 25.01 | x64 installer, unpacked with the runner's 7-Zip | `reg delete HKCU\Software\7-Zip`, delete folders made by the video |

- Shot lists (`samples/dogfood/<app>/<list>/`, captions plus one highlight in `edits.json`):
  - Notepad++:
    - `word-wrap`: View > Word wrap;
    - `find`: Search > Find…, type, Find Next, Close;
    - `dark-mode`: Settings > Preferences…, Dark Mode category, Dark mode radio, Close.
  - 7-Zip:
    - `create-folder`: File > Create Folder, name it, OK, wait for the list item;
    - `options`: Tools > Options…, Settings tab, Show grid lines, OK;
    - `benchmark`: Tools > Benchmark, pause 3 s, Cancel.

  The locators were written from the menus as a user sees them, **without** inspecting the apps first. That is how a
  customer or Claude writes them, and it is part of what is tested here.

## Runs

| Run | Commit | What ran |
|---|---|---|
| [49132650314](https://github.com/4mierS/AgentReel/actions/runs/49132650314) | `6f25080` (first try, before any fix) | Both apps. Notepad++: every step up to `check --reshoot`. 7-Zip: up to the update to 25.01, which failed (F10). |
| final run on the draft PR | see the PR | With the fixes below. Its results are in the PR description and the orchestrator report. Per Amir's rule, there were no more runs to iterate. |

## Findings

Severity: **blocker** (the video cannot be made), **wrong** (the result is misleading), **friction**.

| # | App, step | Symptom | Cause | Severity | Status |
|---|---|---|---|---|---|
| F1 | Notepad++ 8.6.9, every list, step 2 (`View`/`Search`/`Settings`) | `Failed – Operation cannot be performed.` All three Notepad++ videos were broken before any dialog. | The menu bar item was found (MenuItem by name), but its ExpandCollapse pattern refuses `Expand`. Glasstake clicked only through patterns, with no fallback. 7-Zip's menu bar, also Win32, expands fine. | blocker | **Fixed, not yet verified on CI:** `Uia.Click` falls back to the guarded real mouse click when a listed pattern refuses with `InvalidOperationException`. A disabled element (`ElementNotEnabledException`) still fails. |
| F2 | 7-Zip 24.08, `create-folder`, step `name` (`{ controlType: Edit, window: "Create Folder" }`) | `Edit in "Create Folder" was not found.` | A locator with only a control type scores 30, under the 50 threshold, when there is no baseline. So a type-only locator could never be found on the first run, even when the dialog has one edit box. | blocker | **Fixed** (`LocatorMatcher.Best`, new `MatchKind.OnlyOfType`): when exactly one element of the type is in the locator's window (and class, if given), it is taken. The baseline then records its id and name. Tests in `LocatorMatcherTests` (pure; also run in a Linux harness). |
| F3 | 7-Zip, `create-folder`, `film` after the failed step | `film` played on after `name` failed, clicked **OK** in the dialog with 7-Zip's prefilled "New Folder", and created a folder. The next run's file list then differed: `check` against the **same** release reported `open looks-different … score 71.5 %`. | `film` (and `drift`) keep going after a failed step (`ContinueOnError`). For drift this gives every step's status. For filming it means clicking in a state the shot list never expected, which can change real data. The setup also deleted the wrong path (shot list bug, fixed: `%DOGFOOD_FILES%\7zip\…`, and it now also removes "New Folder"). | wrong | Open, proposed task P1. |
| F4 | both apps, `guide` after a failed `film` | `guide` exits 0 and writes a guide of a broken take: Notepad++ had 6 steps, 1–2 screenshots and "2 files changed". | `guide` does not look at the take's step results. | wrong | Open, P2. |
| F5 | Notepad++, `baseline` when step 2 fails | The CLI says "Baseline saved for the steps that played", then `check` says "The shot list has no baseline yet". | Only `launch` played, and it has no element, so nothing was recorded. The message promises more than happened. | friction | Open, P4. |
| F6 | 7-Zip 24.08, `benchmark`, step `benchmark` | `Expected a window titled "Benchmark".` The Tools menu opened, and the click on Benchmark reported done. | Unknown. The UIA dump of run 1 was unusable (F11). The final run dumps the tree after Tools > Benchmark. Possibly the dialog title differs, or it opens after more than 5 s. | blocker | To be read from the final run. |
| F7 | 7-Zip 24.08, `options` (menu, property sheet tab, check box, OK) | Baseline, film (11 frames, 5.4 s), guide (6 screenshots) and `check` against the same release: **unchanged**. | – | – | **Works.** First real-app video through the whole old-release half. |
| F8 | 7-Zip 24.08, menus after the baseline | Steps matched "via Name" in the baseline and "via AutomationId" afterwards. | Win32 menu items get automation ids from the proxy. If those ids are positions ("Item 3"), a new menu entry in a later release shifts them, and the strong id match could pick the wrong item with full confidence. | risk | To be read from the final run (25.01 vs 24.08). P5 if confirmed. |
| F9 | Notepad++ 8.6.9, main window | 1044×700 at 0,0 on a 1024×768 screen. The title says `… - Notepad++ [Administrator]`. | The app sizes itself larger than the work area. The runner is elevated, so the title differs from a user's machine. Videos filmed in CI show "[Administrator]". | friction | Open. Note for customers: run CI non-elevated or mask the title bar. |
| F10 | 7-Zip, update in place to 25.01 | `Remove-Item: Access to the path '…\7z.dll' is denied.` The job stopped, and the new release was never checked. | Something still held 7z.dll from the app folder after the runs. Most likely a 7zFM process left running, e.g. behind the benchmark dialog that never closed (F6). Glasstake's `Close` closes windows, waits 3 s, then kills; the handle may outlive that briefly. | blocker (pipeline) | `install.ps1` now logs and stops leftover processes, and retries. Whether Glasstake leaves the app running is to be read from the final run's warning. |
| F11 | tooling: UIA dump in Windows PowerShell | The dump showed every Win32 control as a bare `Pane` and no menu bar, while Glasstake found the menus. | Managed UIA's Win32 proxies (menus, list views, toolbars) are client-side providers. Glasstake's .NET host loads them; Windows PowerShell does not. | tooling | Fixed in `uia-dump.ps1` (registers the providers). It shows how easily the tree another tool sees can differ from Glasstake's. P3 (`glasstake inspect`) would remove the guesswork. |
| F12 | timings (run 1) | Notepad++ showed its first window after 0.2–0.6 s; 7-Zip after 0.1–0.4 s. A UIA click took 0.6–1.0 s, a failing step 5 s (find timeout), a 6-step baseline 4–13 s, and a film of a broken list 21 s. | – | info | No load-time problems with these apps. |
| F13 | Scintilla editor (Notepad++) | The text area is a `Pane` with its whole text as the name and no patterns (no Value, no Text). | Custom control without UIA support. Shot lists cannot type into it or check its text. | limit | Documented. Typing into such an editor needs `keys` (real input) or the clipboard; not attempted. |

## Proposed tasks

| Id | Task | Why | Estimate |
|---|---|---|---|
| P1 | `film`/`reshoot` stop at the first failed step. The take is marked failed, and the app is not clicked any further. `drift`/`check` keep `ContinueOnError`. | F3: clicking on in an unexpected state changes real data and films nonsense. | S (0.5 d, ShotPlayer option plus CLI/MCP wiring and tests) |
| P2 | `guide`, `export_guide` and `publish` refuse a take whose steps failed (exit 2 with the failed steps), unless forced. | F4 | S (0.5 d) |
| P3 | `glasstake inspect <exe> [--args] [--click "View>Word wrap"]`: prints the UIA tree as Glasstake's matcher sees it (control type, name, automation id, window, path), the same data as MCP `inspect_app`. | Writing locators for a real app without it is guesswork (F2, F6, F11). | S–M (1 d) |
| P4 | The baseline reports which steps got a snapshot, and says "no baseline recorded" when none did. | F5 | XS |
| P5 | Check whether Win32 menu automation ids are positional. If so, the matcher should trust name over id for `MenuItem` in Win32 menus. | F8 | M (1 d incl. a test app with a changing menu) |
| P6 | Masks for dynamic content by element (a locator) instead of pixels: dates in file lists, benchmark numbers, clocks. | F3/F6: real apps show time-dependent content that pixel masks in frame coordinates cannot follow when the layout moves. | M (1–2 d) |
| P7 | Text entry into custom editors (Scintilla and similar) through `keys` with a focus guard, and a caption that says so. | F13 | S |
| P8 | A dogfood app with a different UI stack (Qt, e.g. KeePassXC; or WinUI) and a non-elevated runner user. | Only Win32 was covered here. | M |
