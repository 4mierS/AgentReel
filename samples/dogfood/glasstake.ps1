<#
  Dogfooding helper (D3): runs the Glasstake CLI, elevated as the runner is, or without administrator rights (F9).

  GitHub's windows-latest runner runs every step as an administrator, so the apps Glasstake starts are elevated too and
  some show it (Notepad++ adds "[Administrator]" to its title). A customer's machine films them as a normal user.

    glasstake.ps1 -Probe          checks once whether a limited run works here and prints the evidence (whoami /groups
                                  of a process started that way). Writes DOGFOOD_LIMITED=true|false to GITHUB_ENV.
    glasstake.ps1 <cli args>      runs glasstake.exe with these arguments. With DOGFOOD_LIMITED=true it runs through
                                  `runas /trustlevel:0x20000` (a basic-user token of the same account: the
                                  Administrators group is deny-only), so the app it launches is not elevated either.
                                  Output and exit code come back as if it ran directly.

  The limited process does not inherit this shell's environment, so the variables a run needs are written into a
  temporary .cmd file (KPXC_PASSWORD is a throwaway password made for this job; the file is deleted afterwards).
#>
# No param block on purpose: an advanced script would try to bind the CLI's "--app", "--json"… as its own parameters.
$Probe = $args.Count -eq 1 -and $args[0] -eq '-Probe'
$CliArgs = @($args)

$ErrorActionPreference = 'Stop'
$work = Join-Path ($env:RUNNER_TEMP ?? $env:TEMP) 'glasstake-limited'
New-Item -ItemType Directory -Force $work | Out-Null

# Variables a limited run needs (the CLI's own, the shot lists' %VARS% and secrets, .NET).
$passOn = 'GLASSTAKE_RECORDINGS', 'GLASSTAKE_SHOTLISTS', 'GLASSTAKE_APP_VERSION', 'DOGFOOD_APP_DIR', 'DOGFOOD_FILES', 'KPXC_PASSWORD', 'DOTNET_ROOT', 'PATH', 'TEMP', 'TMP'

function Quote([string] $arg) {
  # Windows command line rules (CommandLineToArgvW): quote, double the backslashes before a quote, escape quotes.
  # Anything but plain characters is quoted, also because the line goes into a .cmd file, where an unquoted > & | < ^
  # or ( ) would be cmd syntax ("Tools>Benchmark" would redirect).
  if ($arg -match '^[\w\-.:\\/=,+@]+$') { return $arg }
  '"' + ($arg -replace '(\\*)"', '$1$1\"' -replace '(\\+)$', '$1$1') + '"'
}

# Runs a command line through runas /trustlevel and waits for it. Returns the exit code; output lands in $log.
function Invoke-Limited([string] $commandLine, [string] $log, [int] $timeoutSeconds = 1800) {
  $id = [guid]::NewGuid().ToString('N')
  $cmd = Join-Path $work "$id.cmd"
  $exit = Join-Path $work "$id.exit"
  $lines = @('@echo off')
  foreach ($name in $passOn) {
    $value = [Environment]::GetEnvironmentVariable($name)
    if ($null -ne $value) { $lines += "set `"$name=$($value -replace '%', '%%')`"" }
  }
  $lines += "cd /d `"$PWD`""
  $lines += "$($commandLine -replace '%', '%%') > `"$log`" 2>&1"
  # In parentheses: "echo 2> file" would redirect the error stream instead of writing the 2.
  $lines += "(echo %ERRORLEVEL%)> `"$exit`""
  Set-Content $cmd $lines -Encoding OEM
  try {
    # runas takes the command as one argument; the .cmd path has no spaces (RUNNER_TEMP), so it needs no quotes.
    if ($cmd -match '\s') { throw "The work folder $work has a space in its path." }
    $runas = & runas.exe /trustlevel:0x20000 "cmd.exe /d /c $cmd" 2>&1
    if ($LASTEXITCODE -ne 0) { throw "runas /trustlevel failed ($LASTEXITCODE): $runas" }
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while (-not (Test-Path $exit)) {
      if ($watch.Elapsed.TotalSeconds -gt $timeoutSeconds) { throw "The limited run did not finish within $timeoutSeconds s." }
      Start-Sleep -Milliseconds 500
    }
    Start-Sleep -Milliseconds 200
    [int](Get-Content $exit -Raw).Trim()
  }
  finally {
    Remove-Item $cmd, $exit -ErrorAction SilentlyContinue
  }
}

if ($Probe) {
  $limited = $false
  try {
    $lua = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System' -ErrorAction SilentlyContinue).EnableLUA
    Write-Host "User: $env:USERNAME, UAC (EnableLUA): $lua"
    Write-Host "This shell is elevated: $(([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator))"
    $log = Join-Path $work 'probe.txt'
    $code = Invoke-Limited 'whoami /groups /fo csv' $log 60
    $groups = Get-Content $log -Raw
    Write-Host "whoami /groups of a process started with runas /trustlevel:0x20000 (exit $code):"
    Write-Host $groups
    $admins = ($groups -split "`r?`n") | Where-Object { $_ -match 'S-1-5-32-544' }
    $limited = $code -eq 0 -and $admins -and ($admins -match 'deny only') -and ($groups -notmatch 'S-1-16-12288')
    Write-Host "Administrators: $admins"
  }
  catch { Write-Host "::warning::A limited run is not possible here: $($_.Exception.Message)" }
  Write-Host "Limited runs: $limited"
  if ($env:GITHUB_ENV) { "DOGFOOD_LIMITED=$($limited.ToString().ToLowerInvariant())" >> $env:GITHUB_ENV }
  exit 0
}

$cli = $env:CLI
if (-not $cli) { throw 'Set CLI to glasstake.exe.' }

if ($env:DOGFOOD_LIMITED -ne 'true') {
  & $cli @CliArgs
  exit $LASTEXITCODE
}

$log = Join-Path $work "$([guid]::NewGuid().ToString('N')).log"
try {
  $code = Invoke-Limited ((@($cli) + $CliArgs | ForEach-Object { Quote $_ }) -join ' ') $log
  if (Test-Path $log) { Get-Content $log | Write-Host }
  exit $code
}
finally { Remove-Item $log -ErrorAction SilentlyContinue }
