# Dogfooding on real third-party Windows software (D2, D3)

Until D2, Glasstake had only played our own sample apps. This file logs where it breaks on real apps. Every finding
names the app, the step, the symptom, the cause if known, and the run. Run 1 (D2) is described first; Run 2 (D3, after
wave 5 fixed D2's blockers) has [its own section](#run-2-d3).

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
| F11 | tooling: UIA dump in Windows PowerShell | The dump showed every Win32 control as a bare `Pane` and no menu bar, while Glasstake found the menus. | Managed UIA's Win32 proxies (menus, list views, toolbars) are client-side providers. Glasstake's .NET host loads them; Windows PowerShell does not. | tooling | `uia-dump.ps1` registered the providers, but in the final run it failed to (`RegisterClientSideProviders`: null reference) for the first dump. D3 replaced it with `glasstake inspect` (P3, I2). |
| F12 | timings (run 1) | Notepad++ showed its first window after 0.2–0.6 s; 7-Zip after 0.1–0.4 s. A UIA click took 0.6–1.0 s, a failing step 5 s (find timeout), a 6-step baseline 4–13 s, and a film of a broken list 21 s. | – | info | No load-time problems with these apps. |
| F13 | Scintilla editor (Notepad++) | The text area is a `Pane` with its whole text as the name and no patterns (no Value, no Text). | Custom control without UIA support. Shot lists cannot type into it or check its text. | limit | Documented. Typing into such an editor needs `keys` (real input) or the clipboard; not attempted. |
| F14 | Notepad++ 8.6.9, every list, the item of an opened menu (`Word wrap`, `Find...`, `Preferences...`) | `MenuItem "Word wrap" was not found.` The menu bar item opened (F1 fallback), its items were never found. | Likely the Win32 popup menu (`#32768`, control type Menu), which `Uia.TopWindows` skipped. Unconfirmed: the dump could not load the Win32 providers (F11). | blocker | Fixed in wave 5 (U1, P10: open popup menus are walked). To be verified in Run 2. |
| F15 | 7-Zip 24.08, `options` and `benchmark`, `check` against the same release | `changed`: 6×9 px at the minute digits of the Modified and Created columns (score 12.1 %). | Read from the run's log in D3: the first row of the list was the folder "Invoices 2026" that `create-folder`'s film had left (only `create-folder`'s setup deleted it), and the check's own `create-folder` run made it again with a new time. | wrong | D3: every 7-Zip list's setup removes the folders and gives the files fixed times (`7zip/reset-files.ps1`); the new folder's row is an element mask (V1, P6). |
| F16 | 7-Zip 24.08, `create-folder`, step `created` (`waitFor` ListItem "Invoices 2026") | `ListItem "Invoices 2026" was not found.` | Read from the final run's dump in D3: the file list is a `DataGrid` (SysListView32 in report view); its rows are `DataItem`, not `ListItem`. A locator written without inspecting the app. | blocker (shot list) | D3: `controlType: DataItem`. `glasstake inspect` (P3) shows the type. |
| F17 | Notepad++ 8.6.9 → 8.7.9, every step | `looks-different` in 925×109 at 69,77 (toolbar), score 46.9 %. | 8.7 has new toolbar icons. | – | **Correct:** a true visual change, found on every step. |
| F18 | – | – | The D2 session's last docs commit (`a6b4d78`, with F14–F18) was never pushed. F14–F17 are reconstructed here from the final run's log (49133827947) and PR #20; F18 could not be recovered. | – | – |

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
| P9 | Dialogs in child processes (7-Zip's benchmark in 7zG.exe): follow the app's process tree, close leftovers after the run. | F6, F10 | M |
| P10 | Items of an opened Win32 popup menu (`#32768`), skipped by `Uia.TopWindows`. | F14 | S |

Status after wave 5 (PRs #22–#25): P1, P2, P4 done (F1); P3 done (I2); P5, P9, P10 done (U1: Win32 menu ids are
positions for submenu items, the name decides); P6 done (V1). P7 open. P8 is D3 (Run 2).

## Run 2 (D3)

The second dogfood run, after wave 5 fixed D2's blockers: U1 (popup menus P10, dialogs in child processes P9,
positional menu ids P5), F1 (fail safely P1/P2/P4), I2 (`glasstake inspect`, P3), V1 (element masks, P6). Same
workflow, same releases of Notepad++ and 7-Zip, plus a Qt app (P8). One run, no iteration (Amir's CI rule).

### What changed for Run 2

- **Workflow** (`.github/workflows/dogfood.yml`): `workflow_dispatch` only (it is on main now, so the PR does not run
  it a second time). Three jobs: `notepadpp`, `7zip`, `keepassxc`. New steps:
  - *Can Glasstake run without administrator rights?* `samples/dogfood/glasstake.ps1 -Probe` starts
    `whoami /groups` through `runas /trustlevel:0x20000` (the same account with a basic-user token: Administrators
    deny-only, medium integrity) and prints the groups as evidence. If that works, every `glasstake` call of the job
    runs that way (the wrapper `glasstake.ps1`), so the apps it launches are not elevated either (F9). If not, the job
    runs elevated as before and the log says why. Input `limited: false` forces elevated runs.
  - *glasstake inspect* on the old and on the new release (`samples/dogfood/inspect.ps1`): the tree as the matcher
    sees it, with suggested locators, at the start and after each click path (text in the log, JSON in the artifact
    under `inspect/<old|new>/`). Replaces D2's PowerShell dump (F11). For 7-Zip the benchmark dialog is clicked open,
    then inspected with `glasstake inspect --attach 7zG` (the dialog lives in the helper process, P9).
  - *Element masks for the benchmark numbers*: `samples/dogfood/masks-from-inspect.ps1` reads the 7zG inspect JSON
    and adds an element mask (by automation id) for every value control of the dialog (a Text/Edit whose name has a
    digit and whose id is unique there) on the steps that show the dialog. That is what an author does after reading
    the report; here it is scripted because the run cannot be repeated. The masked shot list is in the artifact.
  - *Programs left running* after the job (F10): lists any process still running from the app folder.
  - `check` against the new release passes `--app-version` (Q1).
- **Notepad++**: shot lists unchanged. They already click the menu bar item, then the item in the opened popup menu,
  which U1 makes reachable (F14). The names stay as a user reads them; the inspect dumps show whether Win32 menu names
  carry the accelerator (e.g. `Find...` with `Ctrl+F`), which the matcher would not match.
- **7-Zip**:
  - `create-folder`: the new folder is waited for as a `DataItem` (F16), and its row is an element mask on `ok` and
    `created` (its Modified/Created times are "now" in every run).
  - all three lists: setup runs `7zip/reset-files.ps1` (remove the folders the videos make, give the files fixed
    times) besides resetting HKCU (F15).
  - `benchmark`: unchanged steps; the dialog is now in the app's process family (U1), so `expect: Benchmark` and
    `Cancel in "Benchmark"` can be found; the numbers are element masks (above).
- **KeePassXC (Qt 5), new** (`samples/dogfood/keepassxc/`), 2.7.9 → 2.7.10 portable zips (pinned by SHA-256, checked
  against the release's `.DIGEST` files):
  - `reset.ps1` (setup of every list): settings folder reset (portable mode keeps them in `config\` next to the exe;
    the first-start update question is turned off), and a **throwaway** database `dogfood.kdbx` made with the release's
    own `keepassxc-cli` plus one made-up entry ("Example mail", user `demo-user`). The password is a random value the
    workflow makes per job, masked in the log (`KPXC_PASSWORD`); the shot lists reference it only as
    `${env:KPXC_PASSWORD}`.
  - `unlock`: type the password into the password field (a filmed `type` of a secret, allowed only into a password
    field; the player checks UIA's IsPassword on Qt's field before typing), Unlock, wait for the entry.
  - `new-entry`: unlocked in setup steps (not filmed), then Entries > New Entry… (a Qt menu bar and popup), title,
    user name, OK, wait for the entry.
  - `generator`: Tools > Password Generator, the random password as an element mask, Close.
  - The locators were written as a user reads the app, without inspecting it first (no Windows desktop in the cloud
    session). The inspect dumps of this run are the data to fix them.
- **install.ps1**: a zip with one top folder (KeePassXC's) is unpacked into the app folder itself, so the old and the
  new release have the same exe path.

### Results

Run [49234231516](https://github.com/4mierS/AgentReel/actions/runs/49234231516) on `c2433e3` (one dispatch; jobs
green by design, findings never fail a job). Build [49234224640](https://github.com/4mierS/AgentReel/actions/runs/49234224640)
on the PR: green. Elevated (see F25). Exit codes: 0 fine, 1 error / no baseline, 2 needs a person.

| App | Video | Baseline | Film | Guide | Check vs. same release | Check vs. new release (+ re-shoot) |
|---|---|---|---|---|---|---|
| 7-Zip 24.08 → 25.01 | create-folder | 0 (5/5 snapshots) | 0 (12 frames, 4.9 s) | 0 (6 shots) | changed: status bar (F20) | changed (same status bar); re-shot 6/6 edits, privacy clean, pending approval |
| | options (grid lines) | 0 | 0 (11 frames) | 0 | **unchanged** (F15 fixed) | **changed, correct**: `grid` 420→450 px, `ok` +30 px; re-shot 6/6 edits, pending approval |
| | benchmark (7zG.exe) | 0 (3/3) | 0 (16 frames) | 0 (5 shots) | **unchanged** | unchanged (but see F21) |
| Notepad++ 8.6.9 → 8.7.9 | word-wrap, find, dark-mode | 2 (only the menu bar item) | 2, stopped at the menu item, no MP4 | 2, refused | broken (menu item missing) | broken, plus the new toolbar icons (F17) |
| KeePassXC 2.7.9 → 2.7.10 | unlock | 1 (no baseline) | 2, stopped at `password` | 2, refused | broken | broken |
| | new-entry | 1 (setup failed at `setup-password`) | 1, nothing filmed | 1 | broken | broken |
| | generator | 2 (only `tools`) | 2, stopped at `generator` | 2, refused | broken | broken |

In short: **7-Zip is now filmed and re-shot end to end**: all three videos, including a dialog in a helper process,
two release halves, with no false positive left except one masked-element gap. Notepad++ is still blocked at the
first popup menu item (now a player problem, not a reach problem, F23). KeePassXC's Qt tree is fully usable (F26), but
the first locators, written without inspecting, missed (F26), and Qt popup menus are not reached (F27).

Fail-safe behaviour (wave 5 F1) worked on every failing list: film stopped at the first failed step, nothing more was
clicked, no MP4; guide refused the failed take; baseline said what it recorded ("Baseline saved for 1 of 5 steps",
"No baseline recorded"). No program was left running after any job (F10 fixed: "Programs left running: None").

#### Findings (Run 2)

| # | App, step | Symptom | Cause | Severity | Status |
|---|---|---|---|---|---|
| F19 | 7-Zip 24.08/25.01, all three lists | Every step played; the benchmark dialog of 7zG.exe was found (`expect: Benchmark`), its Cancel clicked, and the helper closed. | U1 (process family, P9), the DataItem fix (F16), the folder reset (F15). | – | **Works.** |
| F20 | 7-Zip, `create-folder`, steps `ok`/`created`, check vs. the same release | `looks-different` 13×9 px at 522,496 (score 30.9 %): the status bar. | 7-Zip shows the selected item's time in status bar pane 3; the new folder is selected and its time is "now". The row mask covered the list only. | wrong (false positive) | Shot list fixed after the run (element mask `#StatusBar.Pane3` on `ok`/`created`, id from the run's inspect dump). Not re-run. |
| F21 | 7-Zip, `benchmark`, masks from inspect | 15 value controls masked, among them `#105` "7-Zip 24.08 (x64)" and the CPU/OS lines. 24.08 → 25.01 is "unchanged". | The scripted rule (text with a digit, unique id) also hides labels that change only between releases or machines. Masking the version hides a true change; the CPU/OS lines must stay masked (another runner, another CPU). | risk | Masks should be picked by a person from the inspect report (or by Claude with review), not by a pattern. Follow-up P16. |
| F22 | 7-Zip 24.08 → 25.01, `options` | changed, re-shot, 6 of 6 edits carried over, privacy clean, guide rewritten, pending approval; `--app-version` shows "24.08 → 25.01". | – | – | **Correct**, as in D2's final run. |
| F23 | Notepad++ 8.6.9/8.7.9, every list, step 2 (item in the opened menu) | `MenuItem "Word wrap" was not found.` after the menu bar item was clicked. But `glasstake inspect --click "View"` lists the open `#32768` popup with `MenuItem "Word wrap" #Item 44022`, and `inspect --click "Search>Find..."` and `"Settings>Preferences..."` open the dialogs. | Not reach (U1 works: inspect walks the same `Uia.Elements()`). The popup is closed or not open by the time the player looks. Something the player does around a step and inspect does not closes it, or the player's click does not open it (inspect waits 400 ms after its click; the player 300 ms plus a frame capture). | blocker | Open, P11. |
| F24 | Notepad++, Win32 menu ids | `#Item 44022` (Word wrap), and inspect says "automation id looks like a position (not suggested)". | Command items carry the app's command id (U1 P5: only submenu items get positions). I2's `IsPositionalId` flags every `Item <n>`. | friction | P12 (small): tell command ids from positions (inspect could compare with U1's rule). |
| F25 | F9, non-elevated runs | `runas /trustlevel:0x20000` on windows-latest (UAC on, user `runneradmin`): Administrators **deny-only**, but the token keeps the **High** mandatory label (`S-1-16-12288`). The probe therefore refused it and the run stayed elevated. Titles still say "[Administrator]". | A basic-user trust level drops the group, not the integrity level. A really non-elevated app needs a medium-integrity token: a second, non-admin account with an interactive logon, or a product launcher that starts the app with the shell's (explorer's) token. | friction | P13. Feasible only with a product change or a runner-level second user; documented. |
| F26 | KeePassXC (Qt 5.15), UIA tree | Usable: 63–71 elements; every widget has an automation id from Qt's objectName path (`databaseOpenWidget.formContainer.….editPassword.passwordEdit`), buttons and actions have names, the toolbar is complete. The password field itself has **no name** (its parent Group is "Password field"), so `{ name: "Password", controlType: Edit }` failed. | Locator written without inspecting (as in D2 F16). | blocker (shot list) | Shot lists fixed after the run from the dump (automation id; the secret rule accepts it: the id contains "password"). Not re-run. |
| F27 | KeePassXC, a click on a Qt menu bar item (`Tools`, `Entries`) | No popup in the walk afterwards (still 1 window, no MenuItems below the bar). `inspect --click "Tools>Password Generator"` only worked because a toolbar button has that name. | Qt's `QMenu` popup is not among `Uia.TopWindows` (or not opened by the pattern click). Not diagnosed: the dump only shows the app's windows. | blocker (Qt menus) | P14. Shot lists use the toolbar meanwhile. |
| F28 | KeePassXC, main window | A message bar: "Warning: Failed to block screenshot capture on a top-level window." | KeePassXC excludes its windows from screen capture (display affinity). On the runner that failed, so frames had content; on a user's PC a video of it could be black. | risk | P15: detect excluded windows (black frames, `GetWindowDisplayAffinity`) and say so; KeePassXC can allow capture in its settings. |
| F29 | KeePassXC, setup | `reset.ps1` made the throwaway database with `keepassxc-cli` from a pipe; the setup commands of every list passed (the unlock screen shows the new database). The scripts never print the password, and GitHub masks it in any case. | – | – | **Works.** |
| F30 | timings | 7-Zip: baseline 3.7–6.9 s, film 4.9–6.7 s per list. Inspect: 1.2–2 s per dump; 5.6 s for KeePassXC's first start. | – | info | – |

#### Proposed tasks (Run 2)

| Id | Task | Why | Estimate |
|---|---|---|---|
| P11 | Find out why the player loses Notepad++'s popup menu between "click View" and "click Word wrap" while inspect does not (log the top-level windows at the failing find; compare with inspect's click; check the frame capture and the foreground handling between steps). | F23: the last Notepad++ blocker. | S–M |
| P12 | Inspect: treat `Item <n>` as a position only where U1's rule does (submenu items), not for command items. | F24 | XS |
| P13 | Non-elevated filming: launch the app with a medium-integrity token (e.g. the shell's) when Glasstake runs elevated, or document a second CI user. | F25 (F9) | M |
| P14 | Qt popup menus: dump all top-level windows after a Qt menu click and add Qt's popup to `TopWindows`. | F27 | S |
| P15 | Detect windows excluded from capture and fail the step with a clear message. | F28 | S |
| P16 | Inspect suggests element masks: a list of changing-looking values the author confirms (MCP and CLI), instead of a script's pattern. | F21 | S |

### P13 done in the product (E1)

An elevated Glasstake (the windows-latest runner, a console "as administrator") now starts the shot list's app with a
medium-integrity token, as a user's double-click would (`Glasstake.Direct/Launch/AppLauncher.cs`). Tried in order:

1. a copy of the shell's (explorer's) token, `CreateProcessWithTokenW`;
2. the shell as the new process's parent (`PROC_THREAD_ATTRIBUTE_PARENT_PROCESS`);
3. Glasstake's own token as a basic-user token (administrators deny-only, like `runas /trustlevel:0x20000`) **plus** a
   Medium label, which `runas` leaves at High (F25).

If none works (no shell, or the shell itself runs at High), the app starts elevated as before and a warning goes to
standard error (CLI log, MCP server log). The app is started suspended and resumed after its process is taken, so the
process family (U1) is rooted at its id as before. Glasstake keeps its own token, so the setup commands, UI Automation,
capture and the guarded input are unchanged.

Rules:

- The opt-out keeps the app elevated: `"app": { "elevated": true }` in the shot list, `--elevated` on any CLI
  command, or `GLASSTAKE_ELEVATED=1` (also for the MCP server).
- Setup commands keep Glasstake's token: they reset files, settings and registry keys, which may need it. They must not
  start the app to be filmed; the list's `launch` (also used by setup steps that need the app) starts it non-elevated.
- `glasstake inspect` (I3's `Inspect/`) still starts apps with Glasstake's token; the locators are the same either way.

For D4: the `runas /trustlevel` probe and wrapper in `samples/dogfood/glasstake.ps1` are no longer needed for F9; an
elevated CLI lowers the app by itself. Checked by `Glasstake.Direct.Tests/LaunchTests.cs` on the elevated Build runner
(the WPF sample runs at Medium, its title is found through the launched id, and `app.elevated: true` keeps it High).

## Run 3 (D4): wave 6 on the real apps

Third run with the same three apps (Notepad++ 8.6.9 → 8.7.9, 7-Zip 24.08 → 25.01, KeePassXC 2.7.9 → 2.7.10) after
wave 6 (U2 menus in the player, E1 non-elevated launch, X1 capture exclusion, I3 inspect ids and mask suggestions).
One dispatch of `dogfood.yml`.

### What changed for the run

- **Shot lists**:
  - Notepad++: unchanged. They already click the menu bar item, then the item in the open popup (`View` → `Word wrap`,
    `Search` → `Find...`, `Settings` → `Preferences...`): the F23 blocker U2 (P11) targets.
  - KeePassXC: back from the toolbar to the Qt menus where a user would use them (U2, P14). `new-entry` clicks
    `Entries` → `New Entry…`, `generator` clicks `Tools` → `Password Generator` (the toolbar button still closes it).
    `unlock` has no menu. Captions and edits follow.
  - 7-Zip: unchanged.
- **Workflow** (`.github/workflows/dogfood.yml`):
  - D3's `runas /trustlevel` probe and wrapper are gone (F25). The runner stays elevated and Glasstake lowers the app
    itself (E1). Input `limited` became `elevated` (default false; true sets `GLASSTAKE_ELEVATED=1`, E1's opt-out).
    Step *Elevation* prints the evidence (shell elevated, explorer present).
  - The dogfood folder grants the runner user Modify (inherited): it is made by the elevated runner (owner
    Administrators, deny-only in a filtered token), and the lowered apps write into it (Notepad++'s portable
    `config.xml`, 7-Zip's new folder, KeePassXC's database).
  - `samples/dogfood/watch-apps.ps1` watches every window of the app folder while baseline/film and the new-release
    check run: title, Win32 class, display affinity, the process's integrity level and the **launch way**, inferred
    without product logs (the token's logon session is the shell's → `ShellToken`, or `ShellParent` when the parent is
    explorer; the elevated session with Medium → `RestrictedToken`; High → not lowered). It warns about every title
    with "[Administrator]" and writes `windows-<phase>.csv` to the artifact and a line to the step summary.
  - *KeePassXC's capture block (X1)*: one `film unlock` as a user would start KeePassXC, watched (display affinity),
    before the other runs. Then, if `KeePassXC.exe` names `allow-screencapture`, the other runs pass
    `--allow-screencapture`, so a capture block cannot hide the menu results.
  - `inspect.ps1` passes `--masks` (I3, P16) to every dump; the 7-Zip benchmark masks come from
    `masks-from-inspect.ps1`, which since I3 takes `glasstake inspect --report … --masks` suggestions instead of D3's
    regex (F21).
- **Product code**: none changed.
- **After the run** (owned files, validated on Linux, not re-run): Notepad++ setup removes `updater\GUP.exe` (F32);
  KeePassXC generator masks the strength bar and quality label and closes with its Close button (F38); the watcher
  waits until its helper is compiled (F43).

### Results

Run [49354571613](https://github.com/4mierS/AgentReel/actions/runs/49354571613) on `24bd8df` (one dispatch, all three
jobs green by design). Build [49354586669](https://github.com/4mierS/AgentReel/actions/runs/49354586669) on PR #33:
green. Every filmed app ran **as a normal user**. Exit codes: 0 fine, 1 error / no baseline, 2 needs a person.

| App | Video | Baseline | Film | Guide | Check vs. same release | Check vs. new release (+ re-shoot) |
|---|---|---|---|---|---|---|
| 7-Zip 24.08 → 25.01 | create-folder | 0 | 0 | 0 | **unchanged** (F20 fixed) | **unchanged** |
| | options (grid lines) | 0 | 0 | 0 | **unchanged** | **changed, correct** (`grid` 420→450 px, `ok` +30 px); re-shot 6/6 edits, privacy clean, pending approval |
| | benchmark (7zG.exe) | 0 | 0 | 0 | **unchanged** (12 suggested masks) | **changed, correct**: the version label "7-Zip 24.08 (x64)" → "25.01" (21×9 px in `#105`, F21 fixed); re-shot 5/5 edits, pending approval |
| Notepad++ 8.6.9 → 8.7.9 | word-wrap, find, dark-mode | 2 | 2, stopped at the menu item | 2, refused | broken (F32) | broken (F32) |
| KeePassXC 2.7.9 → 2.7.10 | unlock | 0 (3/3 snapshots) | 0 (15 frames, 3.8 s) | 0 | changed: caret and one small area (F39) | changed, correct (2.7.10 redesigned the unlock screen); re-shot 4/4 edits, pending approval |
| | new-entry (`Entries` → `New Entry…`) | 2 (2/6 snapshots) | 2, stopped at `title` | 2, refused | broken (F36) | broken (F36) |
| | generator (`Tools` → `Password Generator`) | 0 (3/3) | 0 (20 frames, 5.4 s) | 0 | changed: strength bar and label, not masked (F38) | changed (new layout, `close` +96 px); re-shot 5/5 edits, pending approval |
| KeePassXC capture probe (X1) | unlock, KeePassXC as shipped | – | 2 at `open`: "excluded from screen capture (WDA_EXCLUDEFROMCAPTURE)" | – | – | – |

Window watcher (`watch-apps.ps1`), all phases: **0 titles with "[Administrator]"**. Every app started via
**ShellToken** (the shell's token, `CreateProcessWithTokenW`) at **Medium**: notepad++.exe, 7zFM.exe, KeePassXC.exe;
their helpers (7zG.exe, Notepad++'s GUP.exe) inherited Medium. No display affinity in the runs with
`--allow-screencapture`. No program was left running after any job.

In short: **E1 (P13) and X1 (P15) work on the real apps; Qt popup menus are reached and `Tools > Password
Generator` is filmed end to end (P14); I3's mask suggestions found the true 7-Zip version change that D3's pattern hid
(P12/P16).** Notepad++'s menus could not be judged: run non-elevated, Notepad++ starts its updater, whose dialog takes
the foreground before the menu item is clicked (F32). U2's new step error named exactly that window.

#### Findings (Run 3)

| # | App, step | Symptom | Cause | Severity | Status |
|---|---|---|---|---|---|
| F31 | all apps, E1 | Titles "dogfood.txt - Notepad++", "dogfood.kdbx - KeePassXC", 7-Zip's: no "[Administrator]"; integrity Medium; launch way ShellToken (watcher: the app's logon session is the shell's, its parent is glasstake.exe). `glasstake inspect` still starts apps elevated (its dumps say "[Administrator]"). | E1 as designed; inspect is outside E1's hook. | – / friction | **P13 resolved** for baseline, film, check, re-shoot. Inspect: P17. |
| F32 | Notepad++ 8.6.9/8.7.9, every list, step 2 | `MenuItem "Word wrap" was not found. Top-level windows now, front first: #32770 Window pid 5096 "Notepad++ Update Available" foreground; Notepad++ Window …; cursor at 512,384.` Same for `Find...` and `Preferences...`, in baseline, film and both checks. | Started as a normal user (and with a writable folder), Notepad++ launches its updater GUP.exe (a child, Medium), whose "Update Available" dialog takes the foreground right after launch; the open menu closes or never opens. Elevated (runs 1, 2) there was no such dialog. | blocker (shot lists) | Setup now removes `updater\GUP.exe` (all three lists, after the run; not re-run). U2's diagnostics worked: they named the dialog. **P11 still open** (not observable in this run). |
| F33 | Notepad++, inspect `View` | The open `#32768` popup is walked; `MenuItem "Word wrap" #Item 44022` no longer says "looks like a position". The id is shared by 3 elements (the toolbar button carries the same command id, plus F34's copy), so inspect suggests the name. | I3's command-id rule. | – | **P12 resolved.** |
| F34 | Notepad++ `#32768` and KeePassXC `QMenu` popups, inspect | Every popup item is listed twice: in the popup with screen bounds, and again as a stray MenuItem with popup-relative bounds (`[0,0 264×23]`, `[3,219 351×22]`), "ambiguous: the matcher picks another element". | UIA lists the popup's items also outside the popup (from the window's raw children or the proxy). The matcher prefers the real one (inspect's notes), but a locator by automation id (`new` matched "via AutomationId") may hit either. | risk | P18. |
| F35 | KeePassXC 2.7.9/2.7.10, `generator` | `tools` (Qt menu bar item) and `generator` (item in the `Qt51511QWindowPopupDropShadowSaveBits` popup) Done in baseline, film, both checks; the page opens; guide written. | U2: Expand before Invoke; Qt popup class in `TopWindows`. | – | **P14 resolved** for reach and a checkable item. |
| F36 | KeePassXC, `new-entry`, step `new` (`Entries` → `New Entry…`) | `entries` opens the popup, `new` reports Done (via AutomationId), but the popup is still open afterwards and `Edit "Title"` is never found (window title unchanged). | Not diagnosed. Either the click went to F34's stray copy or Invoke on a Qt leaf item in an open `QMenu` does not trigger it, or the entry editor's edits have no names (like the password field, F26; the editor was never inspected). The working generator item is checkable (Toggle), New Entry is not. | blocker (Qt leaf menu items) | P19. |
| F37 | KeePassXC 2.7.9, capture probe (X1) | `film unlock` as shipped: `open (Launch): Failed – The window "dogfood.kdbx [Locked] - KeePassXC" (KeePassXC.exe) is excluded from screen capture (display affinity WDA_EXCLUDEFROMCAPTURE)…`, exit 2, nothing more clicked. Inspect prints the same note (`!` line). With `--allow-screencapture` (named in KeePassXC.exe) the affinity is 0 and frames are normal. The message's hint ("Settings > Security, Allow screen capture") was not checked; the command-line option is what worked. | X1 as designed. KeePassXC's in-app "Failed to block screenshot capture" (F28) shows in the elevated inspect runs, yet the affinity is set. | – | **P15 resolved.** Hint text: P20. |
| F38 | I3 mask suggestions | 7-Zip benchmark: 41 suggestions, 12 taken (speeds, ratings, CPU, OS, threads, frequencies, elapsed time); `#105` "7-Zip 24.08 (x64)" left out, so 24.08 → 25.01 is a true change. 29 suggestions are the dictionary-size list items ("256 KB" … "4 GB", fixed options, `finds: false`). KeePassXC generator: none suggested ("Entropy: 131.40 bit": no "bit" unit; "Password Quality: Excellent" and the strength bar change but have no digits), so the hand masks missed the bar and the label (false positive in the same-release check). | Rules in `MaskSuggestions`: list items of a combo/list are classified like values; "bit" is not a unit; non-numeric changing labels are out of scope. | friction | **P16 resolved** (the pattern is gone, F21 fixed). Noise and gaps: P21. Generator masks for the bar and the label added after the run (not re-run). |
| F39 | KeePassXC `unlock`, check vs. the same release | `open`/`password` differ in a 1×15 px area at the password field (score ~5 %), `unlock` in 11×12 px at 750,78. | The blinking text caret; the second area is unknown (top right of the unlock screen). | wrong (false positive) | P22. |
| F40 | KeePassXC `new-entry`, check, step `saved` (`waitFor` "Example bank") | "Found" with fuzzyName 65, although the entry was never made: it matched "Example mail". | A `waitFor` accepts a fuzzy name match. | risk | P23. |
| F41 | 7-Zip, all lists, as a normal user | Every step played, 7zG.exe followed (Medium); the new folder was made in the dogfood folder after the ACL grant (the runner makes it as Administrators). | – | – | **Works**, as in run 2, now non-elevated. |
| F42 | KeePassXC 2.7.9 → 2.7.10 | All three videos changed (redesigned unlock screen, generator layout), two re-shot with every edit carried over, pending approval. | Real UI changes. | – | **Correct.** |
| F43 | watcher | The 0.6 s capture-probe film was not seen (the watcher compiles its helper first). | Script. | info | Fixed after the run (waits until ready; not re-run). |

#### Status of P11–P16

| Id | Status after run 3 |
|---|---|
| P11 | **Open.** Not observable: Notepad++'s updater dialog took the foreground (F32). U2's diagnostics part works. Setup fixed; needs one more run. |
| P12 | **Resolved** (F33). |
| P13 | **Resolved** for the player (F31); `inspect` still elevated (P17). |
| P14 | **Resolved** for reach and checkable items (F35); leaf item New Entry fails (F36, P19). |
| P15 | **Resolved** (F37). |
| P16 | **Resolved** (F38); noise and gaps in P21. |

#### Proposed tasks (Run 3)

| Id | Task | Why | Estimate |
|---|---|---|---|
| P17 | `glasstake inspect` / MCP `inspect_app` start the app through `AppLauncher` (non-elevated like a run). | F31: dumps show "[Administrator]" titles and may differ from what the player sees (F32: no updater when elevated). | XS |
| P18 | Drop the stray copies of popup items (popup-relative bounds outside the popup) from the walk, or make the matcher prefer the element inside the open popup also for automation-id matches. | F34, maybe F36 | S |
| P19 | Qt leaf menu items: inspect `Entries>New Entry…` on an unlocked database (inspect with setup steps), check whether Invoke triggers the action and close the popup (or fall back to the mouse click). | F36 | S |
| P20 | X1 hint for KeePassXC: name the `--allow-screencapture` option (and check the settings path). | F37 | XS |
| P21 | Mask suggestions: skip items of option lists/combo boxes; add "bit"/"bits"; consider labels that change with a value next to them (quality labels, progress bars). | F38 | S |
| P22 | Visual drift: ignore the text caret (a 1-px-wide vertical difference in an edit) or hide it before the step frame. | F39 | S |
| P23 | `waitFor` (and `expect`) should not accept a fuzzy name match below a high threshold. | F40 | XS |
| – | Re-run Notepad++ (with the updater removed) and KeePassXC new-entry once, to close P11 and P19. | F32, F36 | run |

## Run 4 (D5): wave 7 on the real apps

Fourth run with the same three apps (Notepad++ 8.6.9 → 8.7.9, 7-Zip 24.08 → 25.01, KeePassXC 2.7.9 → 2.7.10) after
wave 7 (M2 matching in open menus and waits, I4 inspect polish, V2 caret). One dispatch of `dogfood.yml`. Run 3 already
used F41–F43, so this run's findings start at **F44**; V2 proposed P24, so new follow-ups start at **P25**.

### What changed for the run

- **Shot lists**: unchanged since D4's last push, which was never run: Notepad++'s setup deletes `updater\GUP.exe`
  (F32), KeePassXC `generator` masks the strength bar and quality label and closes with its Close button (F38).
- **Inspect** (`samples/dogfood/inspect.ps1`):
  - Notepad++ gets a reset before its dumps (`samples/dogfood/notepadpp/reset.ps1`: no `config.xml`, no
    `updater\GUP.exe`), the state the shot lists' setup makes, so the updater cannot close the inspected menus now that
    inspect also starts the app as a normal user (I4, P17).
  - Every dump goes into a summary (step summary and `inspect-summary.csv`): the launch line inspect writes (I4),
    the number of titles with "[Administrator]", elements, mask suggestions (all, optional, finding their element).
  - KeePassXC, new: dumps on an **unlocked** database (`-Unlocked "-;Entries>New Entry..."`), the entry editor that
    was never inspected (P19, F36). Inspect cannot type a password, so the script starts KeePassXC itself with its
    documented `--pw-stdin` option (the throwaway password on standard input) and inspect attaches. That start is the
    runner's own (elevated), so those dumps do not count for P17.
- **Masks** (`samples/dogfood/masks-from-inspect.ps1`): counts per kind and optional go to the step summary (7-Zip
  benchmark: suggestions vs. taken, I4 P21). New `-Compare` (KeePassXC generator): sets inspect's suggestions against
  D4's hand masks without writing anything.
- **Report** (`samples/dogfood/report.ps1`): the look per step from `visual.json` (status, score, changed areas, what
  was masked, text-caret masks counted apart; V2 P22), and one line per video in the step summary, so F39's two areas
  can be judged without the artifact (P24).
- **Workflow**: the matrix passes the Notepad++ reset and the KeePassXC unlocked click paths; the KeePassXC capture
  probe keeps the CLI's output and says in the summary whether X1's message names `--allow-screencapture` (I4 P20);
  a step compares the generator suggestions with the hand masks; headers per check in the step summary.
- **Product code**: none changed.

### Results

Run [49411682372](https://github.com/4mierS/AgentReel/actions/runs/49411682372) on `b3b7e0a` (one dispatch, all three
jobs green by design). Build [49411679341](https://github.com/4mierS/AgentReel/actions/runs/49411679341) on PR #39:
green. Read from the job logs (the artifacts could not be downloaded from the cloud session; the scripts print what is
needed). Every filmed app ran **as a normal user**. Exit codes: 0 fine, 1 error / no baseline, 2 needs a person.

| App | Video | Baseline | Film | Guide | Check vs. same release | Check vs. new release (+ re-shoot) |
|---|---|---|---|---|---|---|
| Notepad++ 8.6.9 → 8.7.9 | word-wrap (`View` → `Word wrap`) | 0 | 0 (16 frames, 3.4 s) | 0 | **unchanged** | changed (text area and margin look different, 47 %); re-shot 4/4 edits, pending approval |
| | find (`Search` → `Find...`, dialog) | 0 | 0 (20 frames, 5.2 s) | 0 | **unchanged** | changed (`find` menu item 373→346 px wide, popup size, `Find Next` area, text area); re-shot 6/6 edits, pending approval |
| | dark-mode (`Settings` → `Preferences...`, list, radio) | 2 (3/5 snapshots) | 2, stopped at `dark` | 2, refused | broken (F45) | broken (F45) |
| 7-Zip 24.08 → 25.01 | create-folder | 0 | 0 | 0 | **unchanged** | **unchanged** |
| | options (grid lines) | 0 | 0 | 0 | **unchanged** | **changed, correct** (`grid` 420→450 px, `ok` +30 px); re-shot 6/6 edits, pending approval |
| | benchmark (7zG.exe) | 0 | 0 | 0 | **unchanged** (12 masks from 12 suggestions) | **changed, correct** (version label, 21×9 px at 471,394); re-shot 5/5 edits, pending approval |
| KeePassXC 2.7.9 → 2.7.10 | unlock | 0 (3/3) | 0 (15 frames, 3.5 s) | 0 | **unchanged** (caret masked, F39 gone) | changed, correct (redesign); re-shot 4/4 edits, pending approval |
| | new-entry (`Entries` → `New Entry…`) | 2 (2/6) | 2, stopped at `title` | 2, refused | broken: `title`, `url`… not found (shot list, F53); `saved` fails honestly (F52) | broken (same) |
| | generator (`Tools` → `Password Generator`) | 0 (3/3) | 0 (17 frames, 4.9 s) | 0 | **unchanged** (4 hand masks) | changed (redesign, `close` −10 px); re-shot 5/5 edits, pending approval |
| KeePassXC capture probe (X1) | unlock, KeePassXC as shipped | – | 2 at `open`, the message names `--allow-screencapture` | – | – | – |

Window watcher, all phases and apps: **0 titles with "[Administrator]"**; every app via **ShellToken** at **Medium**
(7zG.exe a Medium child of 7zFM). Inspect: **0 "[Administrator]" titles in all 26 launched dumps**, launch line
"Launched with a basic-user token (administrators denied, Medium integrity)" (F50). No program left running.

In short: **P11 is resolved: Notepad++'s Win32 menu items play end to end** (`Word wrap`, `Find...`, `Preferences...`)
on both releases, non-elevated, once the updater is removed. **I4 works**: inspect runs non-elevated, the 7-Zip mask
noise is gone (41 → 12 suggestions, all 12 useful), the KeePassXC generator suggestions match the hand masks, the
X1 hint names `--allow-screencapture`. **V2 works**: KeePassXC unlock is unchanged against its own release, the caret
is masked (also Notepad++'s), F39's second area did not appear. **M2**: waits no longer take a fuzzy name (P23); the
stray popup copies are still listed on Qt (P18 open); `Entries > New Entry…` opens the entry editor in inspect, the
player's run failed on the shot list's field names (fixed after the run, not re-run). New blocker: a Win32 list item in a dialog
reports Done but its page does not switch (F45, P25).

#### Findings (Run 4)

| # | App, step | Symptom | Cause | Severity | Status |
|---|---|---|---|---|---|
| F44 | Notepad++ 8.6.9/8.7.9, word-wrap, find, dark-mode | `view`/`wrap`, `search`/`find`, `settings`/`preferences` all "Done via Name" in baseline, film and both checks; the `Find` and `Preferences` dialogs open. Watcher: the `#32768` popup appears, no "Notepad++ Update Available" window. | D4's setup removes `updater\GUP.exe` (F32); U2's cursor restore and Expand before Invoke. | – | **P11 resolved.** |
| F45 | Notepad++, dark-mode, `category` (ListItem "Dark Mode" in the Preferences list) | Done (name score 95), but `dark` (RadioButton "Dark mode") is never found; the `preferences` and `category` frames are identical (the new-release check groups them with the same areas), so the page did not switch. Inspect lists only the General page's controls (hidden pages are not in the tree). | Most likely the item is selected through UIA (SelectionItem) without the list's change notification (`LBN_SELCHANGE`), so the dialog never shows the page: the F36 pattern for list items. Which pattern the player used is not in the logs. | blocker (Win32 list-driven dialogs) | P25. |
| F46 | Notepad++ 8.6.9 → 8.7.9 | word-wrap and find "changed": text area 925×109 at 69,77 and a 7 px column at x 34 (score 47 %), find's menu item and dialog sizes. Same-release check: unchanged. | A different text rendering/margin in 8.7.9 (not looked at: no artifacts). | – | Correct as far as the numbers go; re-shot, pending approval. |
| F47 | 7-Zip, all lists, both releases | As Run 3: every step played, 7zG.exe followed; same release unchanged, new release: grid-lines and the benchmark version label changed and re-shot with every edit. | – | – | **Works** (third run in a row). |
| F48 | I4 mask suggestions, 7-Zip | Benchmark (7zG): 12 suggestions (10 measurements, 2 machine lines), 0 optional, all 12 find their element and were taken (Run 3: 41, 29 dictionary-size items). File-list dumps: 4 suggestions (file dates `Edit "2026-12-14 22:43"`), none with a locator ("use a pixel mask"). Options: 5. | I4's fixed-choice rule. | – | **P21 resolved** for 7-Zip. |
| F49 | I4 mask suggestions, KeePassXC generator | 3 suggestions: `entropyLabel` ("Entropy: 93.45 bit", measurement), `strengthLabel` ("Password Quality: Good", optional), `entropyProgressBar` (optional); all three are among D4's hand masks. Not suggested: the generated password itself (`editNewPassword`, a Group). Same-release check unchanged with the 4 hand masks. Entry editor: 1 optional (its quality bar). | Value types only (Group is not one). | – | **P21 resolved**; the generated value is a gap for P28. |
| F50 | I4 inspect launch | All 26 launched dumps: "Launched with a basic-user token (administrators denied, Medium integrity), as a shot list run starts it."; 0 titles with "[Administrator]". The player, same runner: ShellToken (watcher). | Inspect does not get the shell token (E1's first way) where the player does; reason not known. Medium either way. | friction | **P17 resolved**; the difference: P26. |
| F51 | KeePassXC 2.7.9, capture probe | `open (Launch): Failed – … excluded from screen capture (display affinity WDA_EXCLUDEFROMCAPTURE)… KeePassXC allows it when started with the command-line option --allow-screencapture: add it to the shot list's app.arguments (glasstake inspect: --args "--allow-screencapture"). Its menu item View > "Allow Screen Capture" is not kept after a restart.` Affinity 0x11. | I4's hint. | – | **P20 resolved.** |
| F52 | KeePassXC, new-entry, `saved` (`waitFor` "Example bank") | Both checks: `"Example bank" was not found. The closest was TreeItem "Example mail" (name 75 % similar), not taken: a waitFor or expect needs the exact name.` | M2's exact-name waits. | – | **P23 resolved.** |
| F53 | KeePassXC, new-entry, `title` | The player: `new` Done (via Name in the baseline, via AutomationId in film/check), then `Edit "Title" was not found`; the main title does not change either way. Inspect on an unlocked database (`--pw-stdin`, attached): `Entries > New Entry...` opens the editor ("Passwords • Add entry"); its title edit is `Edit "Title field"` (`…container.titleEdit`), the user name is `ComboBox "Username field"` whose inner edit has no name or id. | The shot list's targets were guesses (never inspected, F36). Whether the player's click opened the editor is not visible in the logs. | blocker (shot list) | Shot list fixed after the run (title by automation id, the URL edit instead of the user name); **not re-run**. |
| F54 | KeePassXC `QMenu` popups, inspect | With the Entries popup open (dump `2-Entries`), every item is still listed twice: in the popup (`[62,26 264×23]`) and as a stray copy under the status bar (`[0,0 264×23]`), "ambiguous". The player's `new` and `generator` steps match "via AutomationId" in film and check. | M2's stray-copy rule does not fire on Qt's popup (maybe the popup's window box, with its drop shadow, does not give the expected origin; not diagnosed). | risk | **P18 open.** |
| F55 | V2 caret, KeePassXC unlock and Notepad++ | KeePassXC unlock vs. 2.7.9: all 4 steps unchanged, "text caret" masked on `open` and `password`. Notepad++: caret masked on most steps (Scintilla), all unchanged. F39's 11×12 px area at the `unlock` step did not appear (unchanged, score 0). | V2. | – | **P22 resolved.** P24 not reproduced in this run. |
| F56 | KeePassXC 2.7.9 → 2.7.10 | unlock and generator changed (redesign) and re-shot with every edit, pending approval; new-entry's menu popup is narrower (264→236 px). | Real UI changes. | – | **Correct.** |
| F57 | inspect.ps1, KeePassXC 2.7.10 unlocked | The second `--pw-stdin` start showed no window within 15 s (title ""), so the editor dump on 2.7.10 is missing. | Script timing (single instance). | info | Waits for the previous instance and up to 30 s now. |

#### Status of P11 and P17–P24

| Id | Status after run 4 |
|---|---|
| P11 | **Resolved** (F44). |
| P17 | **Resolved** (F50); inspect's launch way differs from the player's: P26. |
| P18 | **Open** (F54): the stray copies are still walked on Qt popups. |
| P19 | **Half resolved**: inspect's click (the same `Uia.Click`) opens the entry editor (F53); the player's run failed on the shot list's field names, fixed after the run but **not re-run**. |
| P20 | **Resolved** (F51). |
| P21 | **Resolved** (F48, F49); gap: P28. |
| P22 | **Resolved** (F55). |
| P23 | **Resolved** (F52). |
| P24 | Not reproduced (F55); keep as a watch item, no task yet. |

#### Proposed tasks (Run 4)

| Id | Task | Why | Estimate |
|---|---|---|---|
| P25 | Win32 list items that drive a dialog page: after selecting a ListItem by pattern, check that something happened (window content or a new child) and otherwise fall back to the guarded mouse click (M2's rule for menu items); report the pattern used in the step result. | F45 | S |
| P26 | `AppInspector` should start the app the way the player does (ShellToken first); find out why it falls back to the basic-user token, and print the reason. | F50 | XS |
| P27 | P18 on Qt: log the popup window box, the twin's box and the copy's box when a stray copy survives; fix the origin (drop shadow) in `PopupItems.StrayCopies`. | F54 | S |
| P28 | Mask suggestions for generated values that are not text elements (a Group/Edit holding a random password next to an entropy value): optional suggestion. | F49 | XS |

After the run (owned files only, not re-run): KeePassXC new-entry's `title`/`url` locators from the editor inspect
(F53) and `inspect.ps1`'s wait for the previous KeePassXC instance (F57). A KeePassXC-only dispatch would close P19.

## Run 5 (D6): wave 8 on the real apps

Fifth run with the same three apps (Notepad++ 8.6.9 → 8.7.9, 7-Zip 24.08 → 25.01, KeePassXC 2.7.9 → 2.7.10) after
wave 8 (M3 list items that drive a page and stray Qt popup copies, I5 inspect launch reason and generated-value masks).
One dispatch of `dogfood.yml`. Findings start at **F58**, follow-ups at **P29**.

### What changed for the run

- **Shot lists**: KeePassXC `new-entry` with D5's field locators from the editor inspect (`title` and `url` by automation
  id), never played before this run. Everything else as in Run 4.
- **CLI log** (`samples/dogfood/glasstake.ps1`): every call's standard output and standard error go to `$OUT\cli.log`
  (still printed), so the lines the CLI writes to standard error only are kept: the launch way
  (`glasstake: Started the app through …; earlier ways did not work: …`, I5 P26) and popup copies kept outside an open
  popup (`glasstake: MenuItem … kept outside the open popup: …`, M3 P27).
- **Watcher** (`samples/dogfood/watch-apps.ps1`): reads the shell's integrity first. Under a High shell AppLauncher
  uses neither ShellToken nor ShellParent, and the shell's logon session can be the watcher's own, so Run 4's
  "ShellToken" could have been RestrictedToken (I5's reading of F50). A lowered app under a High shell is now
  "RestrictedToken (shell at High)"; every row and the summary name the shell and its integrity.
- **Evidence** (`samples/dogfood/evidence.ps1`, new step at the end of each job): CLI launch lines next to inspect's
  launch lines (P26), kept-copy lines and MenuItems listed twice per inspect dump with their bounds (P27), and every
  click step's way (`clicked by …`, P25) per command.
- **Report** (`samples/dogfood/report.ps1`): run.json's `via` per step, one line per checked video in the step summary.
- **Masks** (`samples/dogfood/masks-from-inspect.ps1`): suggestions by kind (incl. `generated`) and each compared
  suggestion with its kind in the step summary (I5 P28).
- **Inspect**: Notepad++ gets a fifth dump `Settings>Preferences...>Dark Mode` (the radio buttons of the Dark Mode page
  should be listed after M3's click).
- **Product code**: none changed.

### Results

Run [49417135384](https://github.com/4mierS/AgentReel/actions/runs/49417135384) on `4b00ccb` (one dispatch, all three
jobs green). Build [49417128644](https://github.com/4mierS/AgentReel/actions/runs/49417128644) on PR #44: green. Read
from the job logs. Every filmed app ran **as a normal user** (Medium). Exit codes: 0 fine, 2 needs a person (here:
re-shots pending approval).

| App | Video | Baseline | Film | Check vs. same release | Check vs. new release (+ re-shoot) |
|---|---|---|---|---|---|
| Notepad++ 8.6.9 → 8.7.9 | word-wrap | 0 | 0 | **unchanged** | changed (text area, as F46); re-shot 4/4 edits, pending approval |
| | find | 0 | 0 | **unchanged** | changed (`find` 373→346 px, popup size, `Find Next` area); re-shot 6/6, pending approval |
| | **dark-mode** | **0** | **0** | **unchanged** | changed (category list area 105×152, the editor after `close`); re-shot 6/6, pending approval |
| 7-Zip 24.08 → 25.01 | create-folder | 0 | 0 | **unchanged** | **unchanged** |
| | options (grid lines) | 0 | 0 | **unchanged** | changed, correct; re-shot 6/6, pending approval |
| | benchmark (7zG.exe) | 0 | 0 | **unchanged** | changed, correct (version label); re-shot 5/5, pending approval |
| KeePassXC 2.7.9 → 2.7.10 | unlock | 0 | 0 | **unchanged** | changed (redesign, `unlock` +7 px); re-shot 4/4, pending approval |
| | **new-entry** | **0** | **0** | **unchanged** | changed (menu 264→236 px, entry row 98→118 px wide); re-shot 7/7, pending approval |
| | generator | 0 | 0 | **unchanged** | changed (redesign); re-shot 5/5, pending approval |
| KeePassXC capture probe | unlock as shipped | – | 2 at `open`, names `--allow-screencapture` | – | – |

**Every video of all three apps plays end to end on both releases for the first time** (9 of 9), every same-release
check is unchanged (9 of 9), and no window title says "[Administrator]".

How the clicks were done (`via`, from the CLI's step lines and run.json):
- Notepad++: menu bars `Expand`, menu items `Invoke`, **`category` (ListItem "Dark Mode") `SelectionItem, then mouse
  (nothing in the window changed)`** (about 1.7 s, the 1 s wait included), `dark` (RadioButton) `SelectionItem`,
  buttons `Invoke`. The same in baseline, film and both checks.
- 7-Zip: menus `Expand`/`Invoke`, the Options tab `settings` `SelectionItem` (the page changed, no mouse), `grid`
  `Toggle`, buttons `Invoke`.
- KeePassXC: `entries`/`tools` `Expand`, `New Entry…`/`Password Generator` `Invoke` (no mouse fallback needed),
  `ok`/`unlock`/`close` `Invoke`.

#### Findings (Run 5)

| # | App, step | Symptom | Cause | Severity | Status |
|---|---|---|---|---|---|
| F58 | Notepad++, dark-mode | Plays on both releases: `category` Done via Name, clicked by `SelectionItem, then mouse (nothing in the window changed)`; `dark` (RadioButton "Dark mode", `#7132`) found and clicked; same release unchanged. Inspect's new dump `Settings>Preferences...>Dark Mode` lists "Light mode", "Dark mode", "Follow Windows" and the tone radio buttons. | M3: SelectionItem selects without `LBN_SELCHANGE`; the content check sees no change and clicks with the mouse. | – | **P25 resolved.** |
| F59 | All apps, launch way | Explorer runs at **High** on the runner (Notepad++ job: process 5592, 7-Zip 832, KeePassXC 7552). All 44 CLI launches print `glasstake: Started the app through RestrictedToken; earlier ways did not work: ShellToken: not tried, the shell (explorer, process …) itself runs at High integrity, so its token would start the app elevated; ShellParent: not tried, …`; all 26 launched inspect dumps say the same ("Launched with a basic-user token …"). The fixed watcher: "RestrictedToken (shell at High)", Medium, for every app. | Same way and same reason for run and inspect; Run 4's "ShellToken" was the watcher's label (same logon session as the elevated runner). | – | **P26 resolved** (no product difference; watcher fixed). |
| F60 | KeePassXC 2.7.9 / 2.7.10, new-entry | `entries` Expand, `new` Invoke (via Name in the baseline, via AutomationId in film), `title` and `url` typed by automation id, `ok` Invoke, **`saved` waitFor "Example bank" Done**. Same release unchanged; new release changed and re-shot with all 7 edits. | D5's field locators from the editor inspect. | – | **P19 resolved.** |
| F61 | Popup items in inspect dumps (Qt and Win32) | 0 "kept outside the open popup" lines in all three jobs, yet every open popup's items are listed twice, both under the **main window's** title: KeePassXC Entries `"Clone Entry…" [62,72 264×23]` and `[0,46 264×23]` (offset 62,26 as in Run 4), Tools `[163,26 184×23]`/`[0,0 184×23]`; also Win32: Notepad++ View, 29 items `[126,53 351×22]`/`[3,3 351×22]`; 7-Zip File, 21 items `[11,516 243×22]`/`[3,466 243×22]`. (A dialog's "System" MenuItem `[0,0 0×0]` is also listed twice; harmless.) Player not affected: every menu step Done via Name or AutomationId. | M3's rule only judges copies that have a twin in a recognised open popup; with both copies attributed to the main window no popup is recognised, so nothing is dropped or logged. Why the popup is not recognised in inspect's walk is not diagnosed. | risk | **P18/P27 open** → P30. |
| F62 | KeePassXC generator, inspect `--masks` (I5) | 4 suggestions: `entropyLabel` measurement, `strengthLabel` dependent (optional), `entropyProgressBar` progress (optional), and **generated (optional) on the page Group `…stackedWidget.pagePasswordGenerator` `[0,135 800×441]`**, not on `editNewPassword` ("Generated password", `[69,186 584×29]`); the hand mask on `editNewPassword` is reported "not suggested" because it lies inside the page. Taking the suggestion would mask the whole page. | The generated rule matches the page's id (`…Password…Generator`) and the entropy reading lies inside it; a container is not excluded, and the inner group is then skipped as covered. | friction | **P28 half resolved** (kind works, wrong element) → P29. |
| F63 | 7-Zip, all lists | As Runs 3 and 4: all 0, same release unchanged, new release grid lines and benchmark version label changed and re-shot. M3's item check did not slow the Options tab (`SelectionItem`, page changed). | – | – | **Works** (fourth run in a row). |
| F64 | KeePassXC capture probe | Exit 2 at `open`, the message names `--allow-screencapture`; watcher: affinity 0x11, "RestrictedToken (shell at High)". | X1, I4. | – | As Run 4. |
| F65 | inspect.ps1, KeePassXC 2.7.10, unlocked start dump | The first `--pw-stdin` start on the new release: title "", not unlocked after 30 s (pid 1092); the next start (entry editor dump) unlocked at once. | Script timing on the first start after the update (F57 again, only the first). | info | P31. |
| F66 | Notepad++ 8.7.9, dark-mode `close` | Score 100 % (4 areas): the editor in dark mode looks different in 8.7.9 (text area as in F46). | Real rendering change. | – | Correct; re-shot, pending approval. |

#### Status of P18–P28

| Id | Status after run 5 |
|---|---|
| P18 | **Open** (F61): copies still listed; also on Win32 menus. Merged into P30. |
| P19 | **Resolved** (F60). |
| P20–P23 | Resolved (Run 4); unchanged in this run. |
| P24 | Not reproduced again (KeePassXC unlock unchanged against its own release). Watch item. |
| P25 | **Resolved** (F58). |
| P26 | **Resolved** (F59): run and inspect take the same way for the same reason; the watcher is fixed. |
| P27 | **Open** (F61): no kept-copy line because no popup is recognised; merged into P30. |
| P28 | **Half resolved** (F62): the `generated` kind is suggested, on the wrong (containing) element → P29. |

#### Proposed tasks (Run 5)

| Id | Task | Why | Estimate |
|---|---|---|---|
| P29 | Generated-value masks: never suggest an element that contains the entropy reading or another suggestion (a page or panel); prefer the innermost named match ("Generated password"), so the field is suggested, not the page. | F62 | XS |
| P30 | Popup copies (P18/P27): in inspect's walk both copies of an open popup's items carry the main window's title, so no popup is recognised. Log which top-level popup windows (`#32768`, `QWindowPopup`) inspect sees, and drop copies by the twin rule when both lie under the same window (one at the popup's offset). | F61 | S |
| P31 | inspect.ps1: retry the first `--pw-stdin` start once when no window shows (dogfood script only). | F65 | XS |
