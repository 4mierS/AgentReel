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
