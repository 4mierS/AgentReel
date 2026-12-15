<#
  Dogfooding helper (D3, D4, D5): dumps the app's UI Automation tree with `glasstake inspect`, the same walk and matcher
  a shot list run uses, with the locator it suggests for every element (P3; replaces D2's PowerShell dump, F11), and
  since D4 the element masks it suggests for changing values (`--masks`, I3 P16).

  Since D5 (wave 7) every dump also goes into a summary (inspect-summary.csv and the step summary): how inspect started
  the app (I4 P17: as a normal user like a run, no "[Administrator]" in the titles), the element count, and the mask
  suggestions (all / optional / with a locator that finds them; I4 P21).

  -Unlocked (KeePassXC only): click paths dumped on an unlocked database (P19: the entry editor behind
  Entries > New Entry… was never inspected, F36). Inspect itself cannot type a password, so the app is started here
  with KeePassXC's `--pw-stdin` (the throwaway password from KPXC_PASSWORD on its standard input, never on the command
  line) and inspect attaches to it. This start is the runner's own (elevated); its titles are listed but not counted
  against P17.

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
  [string] $HelperClick,
  [string] $Unlocked
)

$out = Join-Path $env:OUT "inspect\$Release"
New-Item -ItemType Directory -Force $out | Out-Null

function Stop-AppProcesses {
  Get-Process | Where-Object { $_.Path -and $_.Path.StartsWith($env:DOGFOOD_APP_DIR, [StringComparison]::OrdinalIgnoreCase) } | Stop-Process -Force -ErrorAction SilentlyContinue
  Start-Sleep -Milliseconds 500
}

$summary = [System.Collections.ArrayList]@()

# One summary row per JSON dump: launch line, titles with "[Administrator]", elements, mask suggestions.
function Add-Summary([string] $Name, [string] $Json, [int] $Code, [string] $How) {
  $row = [ordered]@{ release = $Release; dump = $Name; exit = $Code; how = $How; launch = ''; admin = ''; windows = ''; elements = ''; masks = ''; optional = ''; finds = '' }
  if (Test-Path $Json) {
    try {
      $report = Get-Content $Json -Raw | ConvertFrom-Json
      $titles = @($report.windows)
      $row.launch = "$($report.launch)"
      $row.admin = @($titles | Where-Object { "$_" -like '*`[Administrator`]*' }).Count
      $row.windows = ($titles | Select-Object -First 4) -join ' | '
      $row.elements = @($report.elements).Count
      if ($null -ne $report.masks) {
        $masks = @($report.masks)
        $row.masks = $masks.Count
        $row.optional = @($masks | Where-Object { $_.optional }).Count
        $row.finds = @($masks | Where-Object { $_.finds }).Count
      }
    } catch { $row.launch = "unreadable: $($_.Exception.Message)" }
  }
  if ($row.admin -and [int]$row.admin -gt 0 -and $How -ne 'attached (runner-started)') { Write-Host "::warning::inspect $Name ($Release): $($row.admin) title(s) with [Administrator]." }
  [void]$summary.Add([pscustomobject]$row)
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
  Add-Summary $name "$out\$name.json" $LASTEXITCODE 'launched'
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
  Add-Summary "helper-$Helper" "$out\helper-$Helper.json" $LASTEXITCODE 'attached to the helper'
  Stop-AppProcesses
}

# Starts KeePassXC with --pw-stdin (the password on its standard input) and waits up to 30 s for an unlocked main
# window. Returns the process, its main window title and whether it unlocked.
function Start-Unlocked {
  $info = [Diagnostics.ProcessStartInfo]::new($env:APP_EXE, "--pw-stdin $env:APP_ARGS")
  $info.UseShellExecute = $false
  $info.RedirectStandardInput = $true
  $info.WorkingDirectory = $env:DOGFOOD_APP_DIR
  $app = [Diagnostics.Process]::Start($info)
  $app.StandardInput.WriteLine($env:KPXC_PASSWORD)
  $app.StandardInput.Close()
  $open = $false
  $title = ''
  foreach ($i in 1..60) {
    Start-Sleep -Milliseconds 500
    $app.Refresh()
    $title = $app.MainWindowTitle
    if ($title -and $title -notlike '*Locked*') { $open = $true; break }
  }
  return $app, $title, $open
}

if ($Unlocked) {
  $process = [IO.Path]::GetFileNameWithoutExtension($env:APP_EXE)
  $first = $true
  foreach ($path in $Unlocked.Split(';')) {
    # KeePassXC is single-instance: let the previous one be gone before the next start (Run 4: the second start on
    # 2.7.10 showed no window within 15 s).
    Stop-AppProcesses
    Start-Sleep -Seconds 1
    if ($Reset) { & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $Reset | Out-Null }
    $name = 'unlocked-' + ($(if ($path -eq '-') { 'start' } else { $path }) -replace '[^A-Za-z0-9]+', '-').Trim('-')
    Write-Host "################ inspect on the unlocked database: $(if ($path -eq '-') { '(no clicks)' } else { $path })"
    $app, $title, $open = Start-Unlocked
    # The first --pw-stdin start after the update can show no window at all (D6 F65, 2.7.10: title "" after 30 s, the
    # next start unlocked at once): retry that one start once (P31).
    if ($first -and -not $title) {
      Write-Host "KeePassXC pid $($app.Id) showed no window within 30 s; starting it once more."
      Stop-AppProcesses
      Start-Sleep -Seconds 1
      $app, $title, $open = Start-Unlocked
    }
    $first = $false
    Write-Host "KeePassXC pid $($app.Id), title `"$title`", unlocked: $open"
    if (-not $open) { Write-Host "::warning::KeePassXC did not unlock with --pw-stdin (title `"$title`"); the dump shows what is there." }
    $click = if ($path -eq '-') { @() } else { @('--click', $path) }
    & $env:GT inspect --attach $process @click --masks --keep-open --out "$out\$name.txt"
    $code = $LASTEXITCODE
    Write-Host "inspect --attach $process exit $code"
    if (Test-Path "$out\$name.txt") { Get-Content "$out\$name.txt" | Write-Host }
    # The JSON dump reads the same state again (the editor stays open: --keep-open, no new clicks).
    & $env:GT inspect --attach $process --masks --json --out "$out\$name.json" | Out-Null
    Add-Summary $name "$out\$name.json" $code 'attached (runner-started)'
    Stop-AppProcesses
  }
}

if ($summary.Count -gt 0) {
  $summary | Export-Csv (Join-Path $out 'inspect-summary.csv') -NoTypeInformation -Encoding utf8
  $summary | Format-Table dump, exit, how, admin, elements, masks, optional, finds, launch -AutoSize -Wrap | Out-String -Width 250 | Write-Host
  if ($env:GITHUB_STEP_SUMMARY) {
    "### inspect, $Release release`n" >> $env:GITHUB_STEP_SUMMARY
    "| dump | exit | started | [Administrator] titles | elements | masks (optional, finds) | launch |`n|---|---|---|---|---|---|---|" >> $env:GITHUB_STEP_SUMMARY
    foreach ($r in $summary) { "| $($r.dump) | $($r.exit) | $($r.how) | $($r.admin) | $($r.elements) | $($r.masks) ($($r.optional), $($r.finds)) | $($r.launch -replace '\|', '/') |" >> $env:GITHUB_STEP_SUMMARY }
  }
}

# Leftovers would lock the app folder for the update (D2 F10).
Stop-AppProcesses
exit 0
