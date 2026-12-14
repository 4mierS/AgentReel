<#
  Dogfooding helper (D3, D4): runs the Glasstake CLI and passes its output and exit code back.

  GitHub's windows-latest runner runs every step as an administrator, so Glasstake runs elevated. Since wave 6 (E1,
  P13) an elevated Glasstake starts the shot list's app as a normal user by itself (the shell's token, the shell as
  parent, or its own token lowered to Medium), so the app's title no longer says "[Administrator]". D3's
  `runas /trustlevel:0x20000` wrapper is gone: it kept the High integrity label (F25).

    glasstake.ps1 -Elevation      prints the evidence: is this shell elevated, the shell (explorer) process and its
                                  integrity level, and whether the apps are kept elevated (GLASSTAKE_ELEVATED).
    glasstake.ps1 <cli args>      runs glasstake.exe (env CLI) with these arguments.
#>
# No param block on purpose: an advanced script would try to bind the CLI's "--app", "--json"… as its own parameters.
$CliArgs = @($args)

if ($CliArgs.Count -eq 1 -and $CliArgs[0] -eq '-Elevation') {
  $lua = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System' -ErrorAction SilentlyContinue).EnableLUA
  $elevated = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
  Write-Host "User: $env:USERNAME, UAC (EnableLUA): $lua, this shell is elevated: $elevated"
  Write-Host "Integrity of this shell: $((whoami /groups /fo csv | ConvertFrom-Csv | Where-Object { $_.'Group Name' -like 'Mandatory Label\*' }).'Group Name')"
  $explorer = Get-Process explorer -ErrorAction SilentlyContinue
  if ($explorer) { $explorer | Format-Table Id, ProcessName, SessionId, StartTime -AutoSize | Out-String | Write-Host }
  else { Write-Host '::warning::No explorer process: an elevated Glasstake can only lower its own token (RestrictedToken).' }
  Write-Host "GLASSTAKE_ELEVATED=$env:GLASSTAKE_ELEVATED ($(if ($env:GLASSTAKE_ELEVATED -in '1', 'true', 'yes') { 'apps stay elevated' } else { 'apps are started as a normal user' }))"
  exit 0
}

$cli = $env:CLI
if (-not $cli) { throw 'Set CLI to glasstake.exe.' }
& $cli @CliArgs
exit $LASTEXITCODE
