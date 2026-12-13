# Moving Glasstake to a fresh, history-free repository

Prepared by task R1 (2026-12-13) for Amir and the attorney. **Nothing here has been done yet**: no repository was
created, today's `LICENSE.txt`, `NOTICE.md` and `README.md` are unchanged. The decision (Amir, 2026-12-13, see
`docs/agents.md`): the fresh repository is **proprietary, all rights reserved**, and an attorney reviews it before the
switch.

## Why

The current repository `4mierS/AgentReel` started on 2026-10-20 as a fork of an open-source screen recorder licensed
under the Microsoft Public License (Ms-PL). Since 2026-10-22 (package 4a) the tree contains no code of that project;
everything was rewritten clean-room. The **git history still contains the Ms-PL code**, and a few files still name
the old project. A fresh repository with a single first commit of today's tree, minus those leftovers, gives Glasstake
an unambiguous proprietary codebase.

## What is in `fresh-repo/`

| File | Purpose |
| --- | --- |
| `LICENSE` | Proprietary license draft (all rights reserved, "Copyright (c) 2026 Amir" as in `Directory.Build.props`), marked DRAFT, with notes for the attorney at the end. |
| `EULA-draft.md` | End-user license agreement draft for the installer (Inno Setup `LicenseFile=`), with TODOs for the attorney. Not copied into the new repository by the script; add it to `installer/` once final. |
| `THIRD-PARTY-NOTICES.md` | Every third-party component that ships (from the real NuGet restore of the shipped programs), plus build/test-only ones; items marked **CHECK** need a decision. Replaces `NOTICE.md`. |
| `README.md` | New README for Glasstake. Replaces today's README. One TODO: a neutral history line only if the attorney wants one. |
| `files/` | New `.gitignore`, `.gitattributes`, `.editorconfig` (today's came with the fork's first commit; the new ones are written from scratch). |
| `migrate.sh` | The migration: export → remove leftovers → add new files → edits → leftover check → `git init` → first commit. Dry run by default. |
| `migrate.ps1` | Windows entry point; runs `migrate.sh` with Git Bash. |
| `list-licenses.py` | Lists the shipped NuGet packages and their nuspec licenses from a restore (source of THIRD-PARTY-NOTICES.md). Copied to `tools/` in the new repository. |

## Inventory of fork leftovers (grep of 2026-12-13, `main` at `c5b86bd`)

Searched with `git grep -i -E "screentogif|nickemanarin|n-tech|ms-pl|microsoft public license"`, plus `fork`,
`upstream`, `AgentReel`, and the origin of the dot files (`git log --diff-filter=A`).

| What | Where | Handling |
| --- | --- | --- |
| README of the old project (its logo, links, text) | `README.upstream.md` | **Removed** by the script. |
| Ms-PL license text | `LICENSE.txt` | **Removed**; replaced by `LICENSE`. |
| Fork attribution | `NOTICE.md` | **Removed**; replaced by `THIRD-PARTY-NOTICES.md`. |
| README that describes the fork | `README.md` | **Replaced** by `fresh-repo/README.md`. |
| Dot files from the fork's first commit (`37b2843`) | `.editorconfig`, `.gitattributes`, `.gitignore` | **Replaced** by new files from `fresh-repo/files/`. |
| Import of old recordings from the fork's temp folder (`%TEMP%\<old name>\Recording`) | `Glasstake.Editing/LegacyImport.cs`, one call each in `Glasstake.Mcp/Program.cs` and `Glasstake.Studio/App.xaml.cs` | **Removed** (the folder name is the old project's; only Amir's own early test builds wrote there). `--keep-legacy-import` keeps it. Verified: the migrated tree builds (see `docs/progress/R1.md`). |
| Comments "New Glasstake code, not derived from &lt;old name&gt;." | 11 `*.csproj` files | **Shortened** to "New Glasstake code." (`--keep-provenance` keeps them). The clean-room statement lives on in the archived old repository and here. |
| Fork history, clean-room rule, `upstream` remote, legacy folder | `CLAUDE.md` lines 20–22, 27, 29, 38, 48, 115 | **Manual**: rewrite CLAUDE.md for the new repository and pass it with `--overlay` (the leftover check fails until then). |
| Task text mentioning `README.upstream.md` | `docs/worklist.md` row R1 | **Manual** (orchestrator): mark R1 done / reword, pass with `--overlay`. |
| Old repository name in the action reference | `docs/approval.md`, `docs/progress/B4.md` (`4mierS/AgentReel/action@`) | **Rewritten** to `--new-repo` by the script. |
| `RepositoryUrl` | `Directory.Build.props` | **Rewritten** to `https://github.com/<new-repo>`. |
| `AgentReel` (Glasstake's *own* former name, not the old project) | `Glasstake.Core/DataFolders.cs`, `RecordingStore.cs`, `Glasstake.Direct/ShotListStore.cs`, `Glasstake.Mcp.Tests/DataFoldersTests.cs` (old data folders and `AGENTREEL_*` env fallbacks), `docs/progress/C2.md` (links to runs/PR #14 in the old repo) | **Kept**: not a fork leftover. The script lists them. Amir may drop the fallbacks later in a normal code change. |
| Test data string "…calling upstream services from the legacy app" | `Glasstake.Mcp.Tests/PrivacyClassifierTests.cs:113` | Kept: unrelated sample commit message. |

Not affected: no source file was ever carried over from the old project after package 4a (the clean-room rule),
no bundled binaries from it, no logo or icon (Glasstake has no icon yet).

## What must NOT be carried over

- **The git history** (it contains the Ms-PL code). Only the files of one commit go over (`git archive`) into a new
  `git init`; never push old commits (also not from a shallow clone, whose commit still names its old parent), and do
  not rewrite the old repository with `git filter-repo` instead.
- The `upstream` remote and anything fetched from it.
- `README.upstream.md`, `LICENSE.txt`, `NOTICE.md`, the old dot files, `LegacyImport` (see above).
- The **`docs-demo` branch** of the old repository: it is a snapshot of `main` at #8 with the full history. Create a
  new `docs-demo` branch from the new `main` instead (see step 8).
- Issues, pull requests, releases, Actions artifacts and run logs of the old repository (they reference the fork and
  old commits). Keep them in the archived old repository.
- Local and personal files: `.claude/`, `settings.local.json`, `glasstake.state.json`, `bin/`, `obj/`, `artifacts/`,
  `node_modules/`, recordings (including the demo takes `2026-10-22 16-05-39` and `16-05-51`), exported videos, any
  downloaded encoder (FFmpeg, Gifski). The script refuses the run if any of these is in the tree.
- Secrets: none are in the tree (checked by the script's file check and the existing privacy scan); repository
  secrets are not copied by any tool and must be re-entered by hand (step 7).

## Steps

### 0. Before

- [ ] Attorney reviewed `LICENSE`, `EULA-draft.md`, `THIRD-PARTY-NOTICES.md` and this plan.
- [ ] All open task branches are merged into `main` (or will be re-created in the new repository), CI on `main` green.
- [ ] Choose the new repository: owner and name (e.g. `4mierS/glasstake` or an organization once one exists; the name
      waits for the trademark clearance of "Glasstake").

### 1. Finalize the files

- `fresh-repo/LICENSE`: remove the DRAFT block at the top and the "Notes for the attorney" at the end; apply the
  attorney's changes (holder's legal name, contact).
- `fresh-repo/THIRD-PARTY-NOTICES.md`: resolve every **CHECK**; add the full license texts (a `licenses/` folder) and
  install them with the setup (`installer/glasstake.iss` `[Files]`).
- `fresh-repo/README.md`: resolve the TODOs (history line yes/no, the action's final location).

### 2. Prepare the overlay

A folder with files that replace the exported ones, same relative paths. At least:

- `CLAUDE.md` for the new repository: drop the "History" paragraph's fork sentences, the `upstream` remote and the
  `LegacyImport` mention; keep the clean-room rule without naming the old project (for example: "Never copy code from
  other projects whose license does not allow it; the earlier fork's code is not part of this repository"); update the
  repository facts (`origin`, `gh -R`).
- `docs/worklist.md`: row R1 done, without the old file name.

### 3. Dry run

Linux, macOS or Git Bash:

```bash
git fetch origin main
fresh-repo/migrate.sh --ref origin/main --new-repo <owner>/<name> --overlay ../glasstake-overlay
```

Windows PowerShell: `pwsh fresh-repo\migrate.ps1 --ref origin/main --new-repo <owner>/<name> --overlay ..\glasstake-overlay`.

Expected end: `no problems.` The run exports, edits, checks, makes the first commit in a temporary folder and deletes
it. It never touches the checkout or any remote.

### 4. Create the new tree

```bash
fresh-repo/migrate.sh --ref origin/main --new-repo <owner>/<name> --overlay ../glasstake-overlay \
  --out ../glasstake --apply
```

Then check by hand:

```bash
cd ../glasstake
git log --oneline            # exactly one commit
git count-objects -v         # small; no old objects
git grep -i -E "screentogif|ms-pl|microsoft public license|nickemanarin"   # nothing
dotnet build Glasstake.sln -c Release && dotnet test Glasstake.Mcp.Tests -c Release --no-build  # on Windows
```

Note the source commit (`git rev-parse origin/main`) in the clean-room record (see below).

### 5. Create the private repository and push

Done by Amir (the script never does this):

```bash
gh repo create <owner>/<name> --private --description "Glasstake" --disable-wiki
git -C ../glasstake remote add origin https://github.com/<owner>/<name>.git
git -C ../glasstake push -u origin main
```

Do not let GitHub add a README or license when creating it (the tree has them).

### 6. CI

- The workflows come along in `.github/workflows/` (`build.yml` on push/PR; `reshoot.yml`, `action-demo.yml`,
  `docs-demo.yml`, `release.yml` by hand). Check that Actions are enabled (Settings → Actions → General).
- Settings → Actions → General → Workflow permissions: turn on **"Allow GitHub Actions to create and approve pull
  requests"** (needed by `docs-demo.yml`, as in the old repository).
- Run `build.yml` (push) and once each `reshoot.yml`, `action-demo.yml` and `release.yml` (workflow_dispatch); all four
  must be green before the old repository is archived.
- The composite action moves with the tree (`action/action.yml`); consumers change `uses:` to
  `<owner>/<name>/action@<ref>`. If other repositories use it while it is private: Settings → Actions → General →
  Access.

### 7. Secrets and variables

The workflows use only the automatic `GITHUB_TOKEN` (checked: no `secrets.*` other than `GITHUB_TOKEN`, no `vars.*`
in `.github/workflows/` or `action/`). The old repository's secret and variable lists could not be read from the cloud
session (the Actions API is blocked there); Amir checks Settings → Secrets and variables → Actions in the old
repository and re-creates any by hand. Never copy secret values through files or chat.

### 8. The docs-demo sample

- Create the base branch from the new `main`: `git push origin main:docs-demo`.
- Run `docs-demo.yml` once: it opens the sample docs pull request `glasstake/export-png → docs-demo` again (old PR #14
  stays in the old repository). A second run must be a no-op.

### 9. Branch protection on `main`

Settings → Branches (or Rules → Rulesets), or:

```bash
gh api -X PUT repos/<owner>/<name>/branches/main/protection --input - <<'JSON'
{
  "required_status_checks": { "strict": true, "contexts": ["build"] },
  "enforce_admins": false,
  "required_pull_request_reviews": { "required_approving_review_count": 0 },
  "restrictions": null,
  "allow_force_pushes": false,
  "allow_deletions": false
}
JSON
```

(`build` is the job name in `build.yml`. Branch protection on private repositories needs a paid GitHub plan; on the
free plan use a ruleset or skip it.) The old repository has no protection on `main` today.

### 10. Switch the tools

- New local checkout (e.g. `C:\src\Glasstake`); rebuild; re-register the MCP server (`glasstake connect --server
  <new Debug build>` or the installer) and reconnect Claude Code (`/mcp`) and Claude Desktop.
- Cloud sessions: add the new repository to the claude.ai environment; the orchestrator's `docs/agents.md` and
  `CLAUDE.md` point to it.
- Update links that live outside the tree (Claude Docs product doc, older plan artifact) to the new repository.

### 11. The old repository

- Keep it **private**, **archive** it (Settings → Archive), never delete it and never make it public: it is the
  record of the clean-room rewrite (see below).
- Remove the `upstream` remote from every local clone that stays around.

## Clean-room evidence (keep)

- The archived old repository with its full history, showing package 4a (removal of all old projects, 2026-10-22) and
  the new `Glasstake.*`/`AgentReel.*` projects written after it.
- The source commit of the export (step 4) and this `MIGRATION.md` with the inventory above.
- The CI runs of the first green build in the new repository.

## Keeping THIRD-PARTY-NOTICES.md current

Before each release (or when `Directory.Packages.props` changes), restore the shipped programs for the installer's
runtime and list the packages with their nuspec license:

```bash
for p in Glasstake.Studio Glasstake.Cli Glasstake.Mcp; do
  dotnet restore $p/$p.csproj -r win-x64 -p:SelfContained=true   # add -p:EnableWindowsTargeting=true on Linux
done
python3 tools/list-licenses.py        # reads obj/project.assets.json and each package's
                                      # .nuspec from the NuGet cache
```

The script is `fresh-repo/list-licenses.py` today (the one used on 2026-12-13); the migration copies it to
`tools/list-licenses.py`.

## Checklist

For **Amir**:
- [ ] Owner and name of the new repository (after the trademark clearance).
- [ ] Copyright holder: natural person "Amir" (as today) or a company; legal name for `LICENSE` and the EULA.
- [ ] Keep or drop the import of old recordings (`LegacyImport`; default: drop) and the `AGENTREEL_*` fallbacks
      (default: keep).
- [ ] Inno Setup: check whether a commercial license is expected for a paid product (jrsoftware.org could not be read
      from the cloud session).
- [ ] Overlay ready (CLAUDE.md, worklist), dry run without problems.
- [ ] New repository created private, pushed, Actions settings, secrets re-created, docs-demo branch, branch protection.
- [ ] All workflows green in the new repository; MCP server and cloud environment switched.
- [ ] Old repository archived (private, not deleted).

For **the attorney**:
- [ ] `LICENSE`: wording, holder, governing law, AI-assisted authorship note, trademark paragraph.
- [ ] `EULA-draft.md`: plans, consumer-law carve-outs (EU/Germany), liability, data/telemetry section.
- [ ] `THIRD-PARTY-NOTICES.md`: obligations of MIT and Apache-2.0 for binaries (license texts, NOTICE files), Windows
      SDK projection DLL, .NET runtime third-party notices, Inno Setup terms.
- [ ] Is it enough that the fresh repository contains no Ms-PL code and no history, i.e. no attribution to the old
      project is needed? Should the README carry a neutral history line?
- [ ] Is keeping the archived old repository (private) the right way to keep the clean-room evidence?
