# Publishing to a docs repository (`glasstake publish`, MCP `publish`)

After a release, `glasstake check --reshoot` re-shoots the videos that changed. `glasstake publish` takes those new
versions (MP4, GIF, text guide) and proposes them to the customer's docs repository as a **pull request per video**.
Merging the pull request is the approval: nothing reaches the docs' main branch before a person merged it.

Code: `Glasstake.Publish/` (plain .NET, no desktop: `IPublishTarget`, `DocsRepoTarget`, `PublishPlanner`,
`Publisher`, `GitHubPullRequests`), CLI `Glasstake.Cli/PublishCommand.cs`, MCP `Glasstake.Mcp/PublishTools.cs`.
Tests: `Glasstake.Publish.Tests` (any OS) and `Glasstake.Direct.Tests/PublishCliTests.cs`.

## Registry: the `publish` entry

Each video that should be published gets a `publish` entry in `glasstake.json` (schema in docs/registry.md). Paths in
the docs repository are relative to its root and use `/`; `repo` is relative to the registry.

```json
"publish": {
  "target": "docs-repo",
  "path": "docs/videos/invoice-export.mp4",
  "gif": "docs/videos/invoice-export.gif",
  "guide": "docs/guides/invoice-export",
  "repo": "../docs",
  "base": "main",
  "github": "acme/docs"
}
```

| Key | Default | Meaning |
|---|---|---|
| `target` | required | `docs-repo` (the only target today; others later through `IPublishTarget`). |
| `path` | – | Where the MP4 goes. |
| `gif` | – | Where the GIF goes, if the run made one. |
| `guide` | – | Folder for `guide.md` and `images/`. Glasstake owns `<guide>/images`: screenshots of dropped steps are removed there. Other files in `<guide>` stay. |
| `repo` | the git repository that holds the registry | Local checkout of the docs repository. Glasstake never switches or edits it; it works in a temporary `git worktree` next to it. |
| `remote` | `origin` | The remote to push to. |
| `base` | the remote's default branch | The branch the pull request goes into. |
| `branch` | `glasstake/<video id>` | The branch Glasstake commits to. |
| `github` | from the remote URL | `owner/name` for the pull request API. |
| `apiUrl` | `GITHUB_API_URL`, else `https://api.github.com` | GitHub Enterprise: `https://host/api/v3`. |
| `tokenVariable` | `GLASSTAKE_GITHUB_TOKEN`, `GITHUB_TOKEN`, `GH_TOKEN` | Name of the environment variable that holds the token. |
| `draft` | `false` | Open the pull request as a draft. |

At least one of `path`, `gif`, `guide` is required. Unknown keys are errors (typos). **Tokens never go into the
registry**: a `token`, `secret` or `password` key is refused; the token is read from the environment only.

## What gets published

`glasstake publish` reads `check.json` of a check run (`--check <folder>`, default: the newest run in
`<registry folder>/glasstake-runs`). Per video:

| Check result | Publish |
|---|---|
| `unchanged` | nothing (the published video still matches). |
| `broken`, or `changed` without a re-shoot, or `reshoot.state = failed` | nothing; a person has to act (exit code 2). |
| `changed`, `reshoot.state = pending-approval`, privacy clean | the re-shot files go into a pull request. |
| privacy findings (medium/high) or not scanned | nothing unless `--accept-privacy` (exit code 2). |

The files come from the check folder: `reshoot.export` (else `<id>/<id>.mp4`), `<id>/<id>.gif`, and the guide at
`reshoot.guide.path` (B3 writes `<id>/guide/guide.md`; else `<id>/guide/` or `<id>/guide.md`). A guide with a
`privacyWarning` counts as not clean (needs `--accept-privacy`); a guide with an `error` is left out with a warning
and the video is still published. `--file`, `--gif`, `--guide` give them by hand instead (one video only); files
given by hand were never scanned by Glasstake, so they always need `--accept-privacy`.

## Idempotent and quiet when nothing changed

1. The files are copied into a worktree of the base branch (or of `glasstake/<id>` when that branch exists) and
   staged. git compares bytes, so an identical MP4 and an unchanged guide (`GuideResult.Changed` empty) give no
   change.
2. No difference to the base branch: **nothing happens** (no branch, no commit, no pull request).
3. Otherwise a commit is added on `glasstake/<id>` only when the files differ from that branch; it is pushed without
   force, so commits a reviewer added to the branch stay.
4. The open pull request from that branch is reused (description refreshed when it changed); a new one is opened only
   when none is open. Running publish twice with the same files changes nothing.
5. **Same build, new take.** Filming again never gives the same bytes (frame timing in the MP4; the 1-px window frame
   shows the desktop behind it in every screenshot). So each commit carries a `Glasstake-Build: <build>` trailer, with
   the build from `GLASSTAKE_BUILD`, else `GITHUB_SHA`. When the newest Glasstake commit on `glasstake/<id>` names
   the same build, the take waiting there is kept: no commit, the pull request is opened if a failed run left none,
   its description is not touched; if that branch is already in the base, nothing happens. A new build replaces the
   pending take as usual. Without a build (local runs) only bytes are compared.

Without a token, or for a remote that is not on GitHub, the branch is pushed and the result says to open the pull
request by hand (state `pushed`).

## The pull request

Title `Glasstake: update "<title>"`. The first line names the app version: the checked build's (`appVersion` in
check.json) as "1.0.0 → 1.1.0" next to the registry's `appVersion` when they differ; by hand, the registry's. The body
lists:
- what changed: the check's grouped changes (`moved (step export): …`, `looks-different (steps open, save and saved): …`;
  older check.json files without `changes` give one line per reason) and the re-shoot summary (which edits carried over);
- every file with its change (added, changed, removed) and links to **before** (the base commit) and **after** (the
  branch commit), plus a link to the new guide;
- the Privacy Shield result (✅ clean, ⚠️ findings accepted or not scanned);
- the CI run that made it (`GITHUB_SERVER_URL/GITHUB_REPOSITORY/actions/runs/GITHUB_RUN_ID`), when run in Actions.

## Command line

```
glasstake publish [<registry>] [--check <folder>] [--video <id>]... [--file <mp4>] [--gif <file>] [--guide <folder>]
                  [--accept-privacy] [--dry-run]
```

Prints one line per video (`opened`, `updated`, `unchanged`, `pushed`, `dryrun`, `skipped`, `failed`), writes
`publish.json` into the check folder and a table into the GitHub job summary. Exit codes: `0` published or nothing to
publish, `1` an error (git, API, settings), `2` a video needs a person.

## GitHub Actions

```yaml
permissions:
  contents: write
  pull-requests: write
steps:
  - run: glasstake check --reshoot --out ${{ runner.temp }}/check
  - run: glasstake publish --check ${{ runner.temp }}/check
    env:
      GITHUB_TOKEN: ${{ secrets.GITHUB_TOKEN }}   # docs in the same repository
      # GLASSTAKE_GITHUB_TOKEN: ${{ secrets.DOCS_TOKEN }}   # docs in another repository
```

When the docs live in another repository, check it out (with a token that can push) and point `publish.repo` at it.
If the checkout already carries credentials (actions/checkout does), those are used; otherwise the token is handed to
git through `GIT_CONFIG_*` environment variables for the push (never written to `.git/config`).

## MCP tool `publish`

Same path as the CLI. `dryRun` is **on by default**: the agent shows the user what would change and publishes with
`dryRun: false` only after the user agrees. `acceptPrivacy` only after the user looked at the video. Parameters:
`registry`, `videoIds`, `checkFolder`, `videoFile`, `gifFile`, `guideFolder`, `acceptPrivacy`, `dryRun`. The result
lists per video the state, the changed paths, the branch and the pull request link.

## Adding a target

Implement `IPublishTarget` (`Name` = the registry's `target` value, `PublishAsync(PublishRequest)` →
`PublishResult`), keep it idempotent and quiet when nothing changed, and add it to `PublishPlanner.Target`.
`PublishRequest` carries the files (source → destination), the folders Glasstake owns, and the notes for the reviewer
(changes, privacy, app version, run link).
