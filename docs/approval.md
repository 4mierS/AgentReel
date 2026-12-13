# Approval and the GitHub Action

Every version that `glasstake check --reshoot` makes waits for a person before it is published (Amir's decision,
2026-12-13). A video may opt in to automatic approval for small changes. The GitHub Action in `action/` runs the whole
release pipeline (check → re-shoot → publish as pull requests → approvals) in a customer's release job.

Code: `Glasstake.Direct/Registry/Approval.cs` (state, rules), `Glasstake.Cli/ApprovalCommand.cs` (`approve`, `reject`,
`status`), the approval gate in `Glasstake.Cli/PublishCommand.cs`, `action/action.yml`. Tests:
`Glasstake.Direct.Tests/ApprovalTests.cs`, `PublishCliTests.cs`, `SecretRulesTests.cs` (no desktop needed).

## The flow

```
glasstake check --reshoot      changed videos re-shot → each new version "pending" in glasstake.state.json
                               (or "approved" by the video's auto-below-threshold rule)
glasstake status               what waits for whom, with the review command per video
  review                       Studio's review window, or the MP4 and guide.md in the check folder
glasstake approve <video>      → "approved"     (or: glasstake reject <video> --note "why" → "rejected", never published)
glasstake publish              approved versions → one pull request per video in the docs repository → "published"
```

| State | Meaning | `glasstake publish` |
|---|---|---|
| `pending` | Re-shot, waits for a person. | Skipped (exit 2), or with `--pending draft` proposed as a **draft** pull request; the entry stays pending and remembers the proposal. |
| `approved` | A person approved it (`approve`), or the auto rule did (`decision.by` = `auto`). | Published from the check run it came from (not from a newer run). |
| `rejected` | A person rejected it. | Never. The next `check --reshoot` makes a new pending version. |
| `published` | Approved and handed to the docs repository (the pull request link is kept). | Published again (idempotent: "unchanged"). |

A newer `check --reshoot` replaces a video's entry, whatever its state: the newest version is the one to decide on.
Videos that were not re-shot (unchanged, broken, failed re-shoot) keep their entry.

Files given by hand (`publish --file/--gif/--guide`) skip the state: the person running the command chose them (they
still need `--accept-privacy`, as in C1).

### Privacy

A version with medium or high Privacy Shield findings in the video or the guide, or one that could not be scanned, is
approved only with `glasstake approve <video> --accept-privacy` (after looking at it; better: redact first). The state
remembers that the person accepted it, so `publish` does not ask again. The auto rule never approves such a version, and
a draft proposal never accepts privacy findings (such a video is skipped by publish until a person decides).

### Automatic approval (`approval: auto-below-threshold`)

Per video, in the registry (docs/registry.md). The rule approves a new version without a person only when **all** hold:

1. The look of every step could be compared (`visual.json` exists; no step with a new window size, without a baseline
   frame or without a frame), and the **visual score** (the worst step's score: percent of the worst 16×16 area that
   changed) is **below** the video's `visualThreshold`.
2. The re-shoot was clean: every step played and every edit was placed.
3. Privacy Shield found nothing medium or high in the video and the guide.

Otherwise the version stays pending and `auto` says why (`needs a person: visual score 12 % is not below the threshold
3 %`). Since a step whose look changes beyond the threshold already makes the video `changed`, the rule approves the
re-shoots that structural drift alone triggered (an element moved or renamed without a visible change beyond the
threshold), never a visible change. Default is `always`: a person approves every version.

## `glasstake.state.json`

**Decision:** the state is a working file of the machine or CI job that ran the check, **not committed** to the
repository. It holds absolute paths (check folder, takes, MP4, guide) that only exist there.

- Locally it sits next to the registry (`<registry folder>/glasstake.state.json`; add it and `glasstake-runs/` to the
  repository's `.gitignore`). `check --reshoot`, `approve`, `reject`, `status` and `publish` all use it; `--state <file>`
  points them elsewhere.
- In CI the action writes it into the results folder (`--state <out>/glasstake.state.json`) and uploads it with the
  artifacts. The approval in CI is the **docs pull request**: the action proposes pending versions as draft pull
  requests; a person reviews the video and guide in the pull request (before/after links) and the run's artifacts,
  marks it ready and merges it. Merging is the approval. Closing it is the rejection.

```json
{
  "version": 1,
  "videos": [
    {
      "id": "export-png",
      "state": "pending",
      "check": "D:\\a\\_temp\\glasstake",
      "checkedAt": "2026-12-13T10:00:00",
      "take": "export-png 2026-12-13 10-00-00",
      "version": "export-png 2026-12-13 10-00-00 edit 1",
      "versionFolder": "D:\\a\\_temp\\glasstake\\recordings\\export-png 2026-12-13 10-00-00 edit 1",
      "export": "D:\\a\\_temp\\glasstake\\export-png\\export-png.mp4",
      "guide": "D:\\a\\_temp\\glasstake\\export-png\\guide\\guide.md",
      "changes": [ "customer changed: name \"Customer\" → \"Client\"", "export moved: moved by +510,0 px" ],
      "visualScore": 41.8,
      "visualThreshold": 3,
      "clean": true,
      "privacyClean": true,
      "privacy": "No private data found.",
      "approval": "auto-below-threshold",
      "auto": "needs a person: visual score 41.8 % is not below the threshold 3 %",
      "review": {
        "studio": "Glasstake.Studio.exe review \"D:\\a\\_temp\\glasstake\\recordings\\export-png 2026-12-13 10-00-00 edit 1\"",
        "report": "D:\\a\\_temp\\glasstake\\export-png\\drift.html",
        "run": "https://github.com/acme/app/actions/runs/42"
      },
      "decision": { "by": "amir", "at": "…", "note": "looks right", "acceptPrivacy": false },
      "publish": { "state": "opened", "at": "…", "pullRequest": "https://github.com/acme/docs/pull/7", "branch": "glasstake/export-png", "proposal": true }
    }
  ]
}
```

`decision` is set once someone (or `auto`) decided; `publish` once publishing ran (`proposal: true` for a draft
proposal of a pending version).

## Commands

```
glasstake check [<registry>] --reshoot [--state <file>] …       adds the new versions (see docs/registry.md)
glasstake status [<registry>] [--check <folder>] [--state <file>]
glasstake approve <video>... [--registry <path>] [--state <file>] [--note <text>] [--by <name>] [--accept-privacy]
glasstake reject <video>... [--registry <path>] [--state <file>] [--note <text>] [--by <name>]
glasstake publish [<registry>] [--state <file>] [--pending skip|draft] [--check <folder>] …   (docs/publish.md)
```

- `--by` defaults to `GLASSTAKE_APPROVER`, else `GITHUB_ACTOR`, else the user name.
- `status` prints every video with its check result and approval, the review command, MP4, guide and privacy of each
  pending version, and writes the table to the job summary. Exit codes: **0** nothing waits for a person, **2** something
  does (pending, rejected, broken, changed without a version), **3** a video with `blockRelease: true` does, **1** error.
- `publish` exit codes: 0 published or nothing to publish, 2 something waits for a person (pending, privacy, broken), 1
  error. With `--check <folder>`, an approved version from another check run is skipped (approve the newer one, or
  publish without `--check`).
- `check --reshoot` also prints and summarizes the approvals; its own exit code stays 2 whenever a video changed.

Approving does not move the baseline. After a new version is published, take the baseline again on the build it shows
(`glasstake baseline <shot list> --app <build>`, commit `baseline/`), or the next check reports the same change again.

## GitHub Action

`action/action.yml` is a composite action (Windows runners only: it drives and films the app). For now it is used as
`uses: 4mierS/AgentReel/action@<ref>`; later it moves to its own repository (`glasstake/check`). While this repository
is private, other repositories can only use it if the owner allows access to it (Settings → Actions → Access), or the
customer copies `action/` and builds from a checkout.

What it does:

1. Gets glasstake: builds `Glasstake.Cli` from the action's own source with the .NET SDK (`dotnet-version`), or uses
   `glasstake:` (a path to glasstake.exe) or `download-url:` (a zip with glasstake.exe, e.g. a release asset).
2. `glasstake check --reshoot` into `out` (default `runner.temp/glasstake`) with the approval state there; takes go to
   `out/recordings`.
3. `glasstake publish --pending draft` when something changed: approved versions (the auto rule) as pull requests,
   pending ones as draft pull requests. `merge-auto-approved: true` also merges the pull requests of auto-approved
   versions (squash; the token must be allowed to merge).
4. `glasstake status`: the approval table in the job summary (next to check.md and the publish table).
5. Uploads `out` (check.json/md, drift and visual reports, MP4s, guides, glasstake.state.json; takes only with
   `upload-recordings: true`).
6. The release gate: the job **fails only when a video with `blockRelease: true` needs a person** (broken, or changed
   without an approved version). Pending versions, broken videos without `blockRelease` and glasstake's own errors are
   warnings (set `fail-on-error: true` to fail on errors).

Inputs: `registry` (default `.`), `app`, `args`, `videos`, `reshoot` (`true`), `publish` (`pull-request` | `dry-run` |
`none`), `pending` (`draft` | `skip`), `merge-auto-approved` (`false`), `token` (`github.token`), `glasstake`,
`download-url`, `dotnet-version` (`9.0.x`), `out`, `preset` (A1's export presets; `gif-docs` adds `<id>.gif`), `step-delay`, `language` (`en`), `upload` (`true`), `artifact-name`
(`glasstake`), `upload-recordings` (`false`), `fail-on-error` (`false`).

Outputs: `folder`, `check-exit-code`, `status-exit-code`, `changed`, `pending` (comma-separated ids),
`blocks-release` (`true`/`false`).

### Sample workflow for a customer repository

The app repository holds `glasstake.json`, the shot list folders (`shotlist.json`, `edits.json`, `baseline/` from the
published build) and the docs (same repository here; see docs/publish.md for a separate docs repository).

```yaml
name: Release docs

on:
  release:
    types: [published]
  workflow_dispatch:

permissions:
  contents: write        # push glasstake/<video> branches
  pull-requests: write   # open the pull requests

jobs:
  docs:
    runs-on: windows-latest   # or a self-hosted Windows runner in an interactive session
    steps:
      - uses: actions/checkout@v4
        with:
          fetch-depth: 0      # publish compares with the docs' base branch

      - name: Build the app
        run: dotnet build src/MyApp.csproj -c Release -o build

      - uses: 4mierS/AgentReel/action@main
        id: glasstake
        with:
          registry: docs/glasstake.json
          app: build/MyApp.exe
        env:   # secrets for "setup" steps and password fields come from the environment
          APP_TEST_PASSWORD: ${{ secrets.APP_TEST_PASSWORD }}

      - if: steps.glasstake.outputs.pending != ''
        run: echo "Waiting for approval: ${{ steps.glasstake.outputs.pending }} (see the draft pull requests)"
```

With docs in another repository, check that repository out too (with a token that can push to it), point each video's
`publish.repo` at the checkout and pass that token as `token:`.

### Limits

- Windows only, with an interactive desktop (windows-latest has one). Self-hosted runners must run in a user session,
  not as a service.
- Nothing else may use the keyboard or mouse during the run.
- The approval state does not travel between CI runs: each run proposes its versions afresh (the pull request is the
  place to approve). A local `glasstake approve` applies to the local state only.

## Secrets in shot lists

Secrets come only from environment variables, as `${env:NAME}` (B5). Since B4 they are allowed **only**:

- in the `setup`: every field of setup commands (`run`, `arguments`, `workingDirectory`, `delete`) and the `text` of
  setup steps (not filmed);
- in the `text` of a filmed `type` step whose target is a **password field**: its automation id, name or class name (or
  those of its baseline snapshot) contains `password`, `passwort`, `kennwort`, `passphrase`, `passcode` or `pwd`
  (`PasswordBox`, `txtPwd`, "Kennwort:").

Anywhere else (other filmed steps, `keys`/`select` steps, captions, targets, expectations, the app's path, arguments or
window title, the list's name or description) the shot list is refused when it is loaded, with every place listed:

```
Secrets (${env:NAME}) are only allowed in "setup" (commands and the text of setup steps) and in the text a filmed
"type" step types into a password field. Refused: step 'customer' text (a filmed step may type a secret only into a
password field; its target does not look like one). Move the sign-in into the setup, or type the secret into the
password field only.
```

When it plays, the player checks the live element too: a filmed step types a secret only into an element that UI
Automation reports as a password field (`IsPassword`), else the step fails with "Refused to type a secret into …" and
nothing is typed. Token, API key and PIN fields are often plain text boxes that would show the value: type those in the
setup.
