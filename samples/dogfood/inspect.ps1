<#
  Dogfooding helper (D3, D4): dumps the app's UI Automation tree with `glasstake inspect`, the same walk and matcher a
  shot list run uses, with the locator it suggests for every element (P3; replaces D2's PowerShell dump, F11), and
  since D4 the element masks it suggests for changing values (`--masks`, I3 P16).

  For each click path (";" between dumps, "-" for none) it writes <OUT>\inspect\<release>\<n>-<path>.txt (also printed)
  and .json. A dialog in a helper process (7-Zip's benchmark in 7zG.exe) is clicked open with the app kept running,
  then inspected by attaching to the helper: helper-<name>.txt/.json.
  Uses the environment of dogfood.yml: GT (the CLI wrapper), APP_EXE, APP_ARGS, DOGFOOD_APP_DIR, OUT.
#>
param(
  [Parameter(Mandatory)] [string] $Release,
  [Parameter(Mandatory)] [string] $Clicks,
  [string] $Reset,
  [string] $Helper,
  [string] $HelperClick
)

$out = Join-Path $env:OUT "inspect\$Release"
New-Item -ItemType Directory -Force $out | Out-Null

function Stop-AppProcesses {
  Get-Process | Where-Object { $_.Path -and $_.Path.StartsWith($env:DOGFOOD_APP_DIR, [StringComparison]::OrdinalIgnoreCase) } | Stop-Process -Force -ErrorAction SilentlyContinue
  Start-Sleep -Milliseconds 500
}

# The app's state before a dump, as the shot lists' setup makes it (KeePassXC: the throwaway database must exist).
if ($Reset) { & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $Reset; if ($LASTEXITCODE -ne 0) { Write-Host "::warning::$Reset failed ($LASTEXITCODE)." } }

$n = 0
foreach ($path in $Clicks.Split(';')) {
  $n++
  $name = "$n-" + ($(if ($path -eq '-') { 'start' } else { $path }) -replace '[^A-Za-z0-9]+', '-').Trim('-')
  $click = if ($path -eq '-') { @() } else { @('--click', $path) }
  Write-Host "################ inspect $(if ($path -eq '-') { '(no clicks)' } else { $path })"
  $watch = [Diagnostics.Stopwatch]::StartNew()
  & $env:GT inspect $env:APP_EXE --args $env:APP_ARGS @click --masks --out "$out\$name.txt"
  $code = $LASTEXITCODE
  Write-Host "inspect exit $code after $([int]$watch.Elapsed.TotalMilliseconds) ms"
  if (Test-Path "$out\$name.txt") { Get-Content "$out\$name.txt" | Write-Host }
  & $env:GT inspect $env:APP_EXE --args $env:APP_ARGS @click --masks --json --out "$out\$name.json" | Out-Null
  Stop-AppProcesses
}

if ($Helper) {
  Write-Host "################ inspect the $Helper helper after $HelperClick"
  & $env:GT inspect $env:APP_EXE --args $env:APP_ARGS --click $HelperClick --keep-open --out "$out\helper-click.txt"
  Write-Host "inspect exit $LASTEXITCODE (main window after the click, app kept open)"
  if (Test-Path "$out\helper-click.txt") { Get-Content "$out\helper-click.txt" | Write-Host }
  Start-Sleep -Seconds 3
  Get-Process | Where-Object { $_.Path -and $_.Path.StartsWith($env:DOGFOOD_APP_DIR, [StringComparison]::OrdinalIgnoreCase) } |
    Format-Table Id, ProcessName, MainWindowTitle, StartTime -AutoSize | Out-String | Write-Host
  & $env:GT inspect --attach $Helper --masks --out "$out\helper-$Helper.txt"
  Write-Host "inspect --attach $Helper exit $LASTEXITCODE"
  if (Test-Path "$out\helper-$Helper.txt") { Get-Content "$out\helper-$Helper.txt" | Write-Host }
  & $env:GT inspect --attach $Helper --masks --json --out "$out\helper-$Helper.json" | Out-Null
  Stop-AppProcesses
}

# Leftovers would lock the app folder for the update (D2 F10).
Stop-AppProcesses
exit 0
