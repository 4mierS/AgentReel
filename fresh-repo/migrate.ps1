# Windows entry point for migrate.sh: runs it with the Git Bash that comes with Git for Windows.
#
#   pwsh fresh-repo\migrate.ps1 [--ref origin/main] [--new-repo owner/name] [--overlay <dir>] [--out <dir> --apply]
#
# All arguments go to migrate.sh unchanged (see MIGRATION.md). Default is a dry run that keeps nothing.
$ErrorActionPreference = 'Stop'
$git = (Get-Command git -ErrorAction Stop).Source
$bash = @(
    (Join-Path (Split-Path (Split-Path $git)) 'bin\bash.exe'),
    "$env:ProgramFiles\Git\bin\bash.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $bash) { throw 'Git Bash (bash.exe from Git for Windows) not found.' }
# A Windows checkout may have turned migrate.sh's line endings into CRLF (today's .gitattributes has no rule for .sh),
# which bash cannot run: give it an LF copy next to the original (the script finds its files by its own folder).
$script = Join-Path $PSScriptRoot 'migrate.lf.sh'
[IO.File]::WriteAllText($script, ([IO.File]::ReadAllText((Join-Path $PSScriptRoot 'migrate.sh')) -replace "`r`n", "`n"))
try {
    & $bash $script @args
    exit $LASTEXITCODE
}
finally {
    Remove-Item $script -ErrorAction SilentlyContinue
}
