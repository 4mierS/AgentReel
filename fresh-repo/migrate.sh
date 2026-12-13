#!/usr/bin/env bash
# Creates the history-free Glasstake repository from the current tree (see fresh-repo/MIGRATION.md).
#
#   fresh-repo/migrate.sh [--ref origin/main] [--new-repo owner/name] [--overlay <dir>] [--out <dir> --apply]
#
# Default is a dry run: everything happens in a temporary folder (export, removals, edits, leftover check, git init and
# the first commit), the result is reported and the folder is deleted. With --apply --out <dir> the new repository is
# left in <dir>. The script never creates a remote repository, never pushes and never changes the source checkout.
#
# Options:
#   --source <dir>        The current checkout (default: the repository that contains this script).
#   --ref <ref>           What to export (default: HEAD). Use the reviewed main, e.g. origin/main.
#   --new-repo <o/n>      The new GitHub repository, for RepositoryUrl and links in docs/action (default: TODO/glasstake).
#   --overlay <dir>       Files copied over the tree last, same relative paths (e.g. a rewritten CLAUDE.md and
#                         docs/worklist.md without the fork history). Needed for the leftover check to pass.
#   --keep-legacy-import  Keep LegacyImport (copies recordings from the old fork's temp folder). Default: removed.
#   --keep-provenance     Keep the "not derived from <old project>" comments in the .csproj files. Default: removed
#                         (the same statement is kept, without the name, in MIGRATION.md / the clean-room evidence).
#   --allow-draft         Let --apply continue although LICENSE still carries the DRAFT block (for rehearsals only).
#   --out <dir>           Where the new repository goes (must not exist). Required with --apply.
#   --apply               Keep the result in --out instead of deleting it.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
source_dir="$(cd "$here/.." && pwd)"
ref="HEAD"
new_repo="TODO/glasstake"
overlay=""
out=""
apply=0
keep_legacy=0
keep_provenance=0
allow_draft=0

while [ $# -gt 0 ]; do
  case "$1" in
    --source) source_dir="$(cd "$2" && pwd)"; shift 2 ;;
    --ref) ref="$2"; shift 2 ;;
    --new-repo) new_repo="$2"; shift 2 ;;
    --overlay) overlay="$(cd "$2" && pwd)"; shift 2 ;;
    --out) out="$2"; shift 2 ;;
    --apply) apply=1; shift ;;
    --keep-legacy-import) keep_legacy=1; shift ;;
    --keep-provenance) keep_provenance=1; shift ;;
    --allow-draft) allow_draft=1; shift ;;
    -h|--help) sed -n '2,25p' "$0" | sed 's/^# \{0,1\}//'; exit 0 ;;
    *) echo "Unknown option: $1" >&2; exit 64 ;;
  esac
done

problems=0
problem() { echo "  PROBLEM: $*"; problems=$((problems + 1)); }
step() { echo; echo "== $*"; }

if [ $apply -eq 1 ]; then
  [ -n "$out" ] || { echo "--apply needs --out <dir>." >&2; exit 64; }
  [ ! -e "$out" ] || { echo "$out exists; choose a new folder." >&2; exit 64; }
  mkdir -p "$out"
  tree="$(cd "$out" && pwd)"
else
  tree="$(mktemp -d)"
  trap 'rm -rf "$tree"' EXIT
fi

echo "Glasstake fresh repository - $([ $apply -eq 1 ] && echo APPLY || echo DRY RUN)"
echo "  source:   $source_dir"
echo "  ref:      $ref ($(git -C "$source_dir" rev-parse --short "$ref"))"
echo "  new repo: $new_repo"
echo "  tree:     $tree$([ $apply -eq 1 ] || echo ' (temporary, deleted at the end)')"

step "1. Export the tree without history (git archive)"
git -C "$source_dir" archive --format=tar "$ref" | tar -x -C "$tree"
echo "  $(find "$tree" -type f | wc -l) files exported from $ref."
if [ -n "$(git -C "$source_dir" status --porcelain --untracked-files=no)" ]; then
  echo "  Note: the source checkout has uncommitted changes; they are NOT exported (only $ref is)."
fi

step "2. Remove fork leftovers and files that are replaced"
remove() {
  local path="$1" why="$2"
  if [ -e "$tree/$path" ]; then rm -rf "${tree:?}/$path"; echo "  removed  $path  ($why)"; else echo "  absent   $path"; fi
}
remove README.upstream.md "README of the old open-source project"
remove LICENSE.txt "Ms-PL license of the fork; replaced by LICENSE"
remove NOTICE.md "fork attribution; replaced by THIRD-PARTY-NOTICES.md"
remove README.md "describes the fork; replaced"
remove .editorconfig "came with the fork's first commit; replaced by a new one"
remove .gitattributes "came with the fork's first commit; replaced by a new one"
remove .gitignore "came with the fork's first commit; replaced by a new one"
remove fresh-repo "this preparation folder itself"

step "3. Add the new LICENSE, THIRD-PARTY-NOTICES.md, README.md and repository files"
cp "$here/LICENSE" "$tree/LICENSE"
cp "$here/THIRD-PARTY-NOTICES.md" "$tree/THIRD-PARTY-NOTICES.md"
cp "$here/README.md" "$tree/README.md"
cp "$here/files/gitignore" "$tree/.gitignore"
cp "$here/files/gitattributes" "$tree/.gitattributes"
cp "$here/files/editorconfig" "$tree/.editorconfig"
mkdir -p "$tree/tools" && cp "$here/list-licenses.py" "$tree/tools/list-licenses.py"
echo "  added LICENSE, THIRD-PARTY-NOTICES.md, README.md, .gitignore, .gitattributes, .editorconfig, tools/list-licenses.py"
if grep -q "DRAFT - FOR ATTORNEY REVIEW" "$tree/LICENSE"; then
  if [ $apply -eq 1 ] && [ $allow_draft -eq 0 ]; then
    problem "LICENSE is still the draft (remove the DRAFT block and the attorney notes, or pass --allow-draft for a rehearsal)."
  else
    echo "  note: LICENSE is still the draft (fine for a dry run)."
  fi
fi

step "4. Code and docs that name the old project or the old repository"
if [ $keep_legacy -eq 0 ]; then
  if [ -f "$tree/Glasstake.Editing/LegacyImport.cs" ]; then
    rm "$tree/Glasstake.Editing/LegacyImport.cs"
    for f in Glasstake.Mcp/Program.cs Glasstake.Studio/App.xaml.cs; do
      if [ -f "$tree/$f" ]; then
        before=$(wc -l < "$tree/$f")
        sed -i '/LegacyImport\.RunOnce();/d' "$tree/$f"
        echo "  $f: removed $((before - $(wc -l < "$tree/$f"))) LegacyImport.RunOnce() call(s)"
      fi
    done
    echo "  removed  Glasstake.Editing/LegacyImport.cs (imported recordings from the old fork's temp folder)"
    left=$(grep -rl "LegacyImport" "$tree" --include=*.cs --include=*.xaml --include=*.csproj || true)
    [ -z "$left" ] || problem "LegacyImport still referenced in: $left"
  fi
else
  echo "  kept LegacyImport (--keep-legacy-import)"
fi

if [ $keep_provenance -eq 0 ]; then
  n=0
  while IFS= read -r f; do
    sed -i -E 's/,? ?not derived from ScreenToGif\.?/./; s/\.\. -->/. -->/; s/ \. -->/. -->/' "$f"
    n=$((n + 1))
  done < <(grep -rl --include=*.csproj "not derived from ScreenToGif" "$tree" || true)
  echo "  provenance comments shortened in $n project file(s)"
fi

if grep -q "github.com/4mierS/AgentReel" "$tree/Directory.Build.props" 2>/dev/null; then
  sed -i "s#https://github.com/4mierS/AgentReel#https://github.com/$new_repo#" "$tree/Directory.Build.props"
  echo "  Directory.Build.props: RepositoryUrl -> https://github.com/$new_repo"
fi
n=0
while IFS= read -r f; do
  sed -i "s#4mierS/AgentReel/action@#$new_repo/action@#g" "$f"
  n=$((n + 1))
done < <(grep -rl "4mierS/AgentReel/action@" "$tree" || true)
echo "  action references (4mierS/AgentReel/action@) -> $new_repo/action@ in $n file(s)"

step "5. Overlay"
if [ -n "$overlay" ]; then
  (cd "$overlay" && find . -type f) | while IFS= read -r f; do
    mkdir -p "$tree/$(dirname "$f")"; cp "$overlay/$f" "$tree/$f"; echo "  overlay  ${f#./}"
  done
else
  echo "  none (pass --overlay with a rewritten CLAUDE.md etc. for the real run)"
fi

step "6. Leftover check (names of the old project, its license, its README)"
pattern='screentogif|nickemanarin|n-tech|ms-pl|microsoft public license|readme\.upstream'
hits=$(grep -rniE "$pattern" "$tree" --exclude-dir=.git || true)
if [ -n "$hits" ]; then
  echo "$hits" | sed "s#^$tree/#  #" | cut -c1-200
  problem "$(echo "$hits" | wc -l) line(s) still name the old project (files: $(echo "$hits" | cut -d: -f1 | sort -u | sed "s#^$tree/##" | tr '\n' ' '))"
else
  echo "  none"
fi
other=$(grep -rliE "AgentReel" "$tree" --exclude-dir=.git || true)
if [ -n "$other" ]; then
  echo "  'AgentReel' (Glasstake's own former name, not the fork) still appears in:"
  echo "$other" | sed "s#^$tree/#    #"
  echo "  (expected: data folder and env variable fallbacks, links to runs in the old repository in docs/progress)"
fi

step "7. Files that must not be carried over"
bad=$(cd "$tree" && find . \( -name .claude -o -name '.env*' -o -name '*.pfx' -o -name '*.p12' -o -name '*.snk' \
  -o -name 'settings.local.json' -o -name 'glasstake.state.json' -o -name bin -o -name obj -o -name node_modules \
  -o -name artifacts -o -iname 'ffmpeg*' -o -iname 'gifski*' \) -print | sed 's#^\./##' || true)
if [ -n "$bad" ]; then echo "$bad" | sed 's/^/  /'; problem "files above must not go into the new repository"; else echo "  none"; fi
big=$(cd "$tree" && find . -type f -size +5M -printf '%s %P\n' | sort -rn || true)
if [ -n "$big" ]; then echo "  large files (> 5 MB), consider Git LFS:"; echo "$big" | sed 's/^/    /'; else echo "  no file larger than 5 MB"; fi

step "8. git init and first commit"
git -C "$tree" init -q -b main
git -C "$tree" add -A
if ! git -C "$tree" config user.name >/dev/null; then git -C "$tree" config user.name "Glasstake migration (dry run)"; fi
if ! git -C "$tree" config user.email >/dev/null; then git -C "$tree" config user.email "migration@invalid"; fi
git -C "$tree" commit -q -m "Glasstake $(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$tree/Directory.Build.props" | head -1)

Initial commit of the independent Glasstake repository (tree of $(git -C "$source_dir" rev-parse --short "$ref"), no history)."
echo "  $(git -C "$tree" rev-list --count HEAD) commit, $(git -C "$tree" ls-files | wc -l) files, $(du -sh --exclude=.git "$tree" | cut -f1) tree"
echo "  history: $(git -C "$tree" log --oneline | head -1)"

step "Result"
if [ $problems -gt 0 ]; then
  echo "  $problems problem(s); fix them before the real run."
else
  echo "  no problems."
fi
if [ $apply -eq 1 ]; then
  echo "  New repository in $tree. Next (by hand, see MIGRATION.md): create the private GitHub repository, push, CI, secrets."
else
  echo "  Dry run: nothing was kept."
fi
[ $problems -eq 0 ] || exit 1
