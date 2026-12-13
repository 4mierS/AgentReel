# Parallel agent sessions

Glasstake is extended by several Claude Code cloud sessions at once, coordinated by one orchestrator session.
These rules apply to every session; they add to the hard rules in `CLAUDE.md`, they do not replace them.
The pattern (shared rules, a ranked work list, claims, one progress fragment per change, task ids in commits)
follows FilmCraft's agent setup (storytold/filmcraft, MIT/Apache; ideas only, no code).

## Product focus

The main function is **docs and videos that are always current**: when a customer ships a new build, every published
video and text guide is checked, re-shot where the app changed, approved by a person and published again.
Decisions (Amir, 2026-12-13):
- Package B (release pipeline) and the text guide export come first; package A (editor control) follows.
- Every new take or guide waits for approval before it is published. Auto-publish is a per-video opt-in only.
- First publish target: commit or pull request into the customer's docs repository (Markdown, MP4, GIF, PNG).
  No hosting. A stable Glasstake link and upload adapters (YouTube, help centers) come later.
Decisions (Amir, 2026-12-13, after waves 1 and 2):
- Secrets (`${env:NAME}`) may be typed only in `setup` steps and into password fields of filmed steps; any other use
  is refused when the shot list is loaded.
- Publishing: one pull request per video (as built in C1).
- License of the fresh repository: proprietary (all rights reserved); attorney review before the switch.
- The open questions in `docs/progress/*.md` are answered with the sessions' current defaults until Amir changes
  them (moved = changed, too-small screen = warning, guides redact, reshoot writes the guide, a guide privacy warning
  exits 2, window-size change = changed, masks in frame pixels).

## How a session works

1. Read `CLAUDE.md`, `docs/handoff-2026-12-13.md` and `docs/worklist.md`. Take only the task id you were given.
2. Work on your own branch `claude/<task-id-lowercase>-<topic>` from `main`.
3. Touch only the files your task owns (`docs/worklist.md` lists them). If you must change a shared file
   (`Directory.Packages.props`, a `.csproj`, `Glasstake.sln`, an existing public type), keep the change minimal and
   say so in the PR description. Never edit `CLAUDE.md`, `docs/worklist.md` or another task's files; the
   orchestrator updates them.
4. Write your progress and hand-off notes to `docs/progress/<task-id>.md` (one file per task, so parallel branches
   never conflict). Include: what was built, what was verified and how, what was not, open questions for Amir.
5. Commit subjects start with the task id (`B1: add video registry`). Small commits; `git add` explicit paths only.
6. Cloud sessions run on Linux: WPF, UI Automation, capture and Studio cannot run there. Write tests anyway; the
   Windows CI (`.github/workflows/build.yml`, runs on every pull request) is the check. Prefer code that is testable
   without a desktop (pure functions over pictures, JSON and file trees).
7. **No CI while iterating** (Amir, 2026-12-13): every red run notifies him. Do not push or dispatch workflows while
   you work; commit locally and check what you can without CI. At the end, push once and open the draft PR (one
   Build run) and dispatch a needed demo workflow once. If that is red, fix it in at most one more push.
   When the task is done, open a **draft** pull request to `main` and wait for CI. If CI fails, fix it. If two
   different fixes for the same failure did not work, leave the PR a draft, write what fails and what you tried,
   and stop. Never skip, weaken or delete a test to get green. Do not merge; the orchestrator reviews and merges.
8. Do not report a check that did not run as passed. Say plainly what ran on Windows CI and what was never run
   (for example anything that needs a real app on a real desktop).
9. New user-facing Studio text goes into both `Strings.resx` and `Strings.de.resx`. Files the agent reads stay
   English.
10. Every new capability gets an MCP tool or parameter and a CLI path where it fits (same control for Claude and the
    user), and anything that changes a video goes through review-before-apply.
