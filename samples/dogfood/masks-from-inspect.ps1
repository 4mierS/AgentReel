<#
  Dogfooding helper (D3, I3): adds element masks for changing values to a shot list, as suggested by
  `glasstake inspect --masks` (P16) for a saved `glasstake inspect --json` report.

  7-Zip's benchmark dialog (in 7zG.exe) shows speeds, ratings and times that change all the time, and CPU/OS lines
  that differ between runners. `glasstake inspect --report <json> --masks` reads the saved report again (no app runs)
  and suggests a mask for every value that looks like a clock, date, measurement or machine line. Labels and version
  strings ("7-Zip 24.08 (x64)") are left out: the old pattern here (any text with a digit) masked them too and hid a
  true change between releases (F21). An author would confirm each suggestion; this script stands in for that by taking
  the suggestions whose locator finds the element and printing them, so the run's log shows what was masked.

  -Compare (D5, KeePassXC generator): nothing is written. The suggestions for the window are set against the masks the
  shot list already has (made by hand after Run 3, F38): which suggestions a hand mask covers, which it does not, and
  which hand masks inspect did not suggest. Counts go to the step summary either way (I4 P21: suggestions vs. useful).

  Uses the environment of dogfood.yml: GT (the CLI wrapper). The masks are written into the shot list of this checkout
  before the baseline (and uploaded with it).
#>
param(
  [Parameter(Mandatory)] [string] $Inspect,
  [Parameter(Mandatory)] [string] $ShotList,
  [Parameter(Mandatory)] [string] $Window,
  [Parameter(Mandatory)] [string[]] $Steps,
  [switch] $Compare
)

$ErrorActionPreference = 'Stop'
$Steps = @($Steps | ForEach-Object { $_.Split(',') } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
if (-not (Test-Path $Inspect)) { Write-Host "::warning::No inspect report $Inspect; no masks added."; return }

$suggested = Join-Path ([IO.Path]::GetDirectoryName((Resolve-Path $Inspect))) (([IO.Path]::GetFileNameWithoutExtension($Inspect)) + '-masks.json')
& $env:GT inspect --report $Inspect --masks --json --out $suggested
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $suggested)) { Write-Host "::warning::glasstake inspect --report $Inspect --masks failed ($LASTEXITCODE); no masks added."; return }

$report = Get-Content $suggested -Raw | ConvertFrom-Json
$all = @($report.masks)
$picked = @($all | Where-Object { $_.finds -and $_.window -like "*$Window*" })
$skipped = @($all | Where-Object { -not ($_.finds -and $_.window -like "*$Window*") })
Write-Host "Windows in the report: $($report.windows -join ' | '); $($all.Count) masks suggested, $($picked.Count) in `"$Window`" with a locator that finds them."
foreach ($mask in $skipped) { Write-Host ("not taken: {0} `"{1}`" in `"{2}`" ({3}; finds: {4})" -f $mask.controlType, $mask.value, $mask.window, $mask.reason, $mask.finds) }
$optional = @($picked | Where-Object { $_.optional })
$kinds = ($picked | Group-Object kind | ForEach-Object { "$($_.Name) $($_.Count)" }) -join ', '
$allKinds = ($all | Group-Object { if ($_.optional) { "$($_.kind) (optional)" } else { $_.kind } } | ForEach-Object { "$($_.Name) $($_.Count)" }) -join ', '
$line = "$(Split-Path (Split-Path $ShotList) -Leaf): $($all.Count) masks suggested ($allKinds), $($picked.Count) in `"$Window`" that find their element ($($optional.Count) optional; $kinds)"
Write-Host $line
if ($env:GITHUB_STEP_SUMMARY) { "`nMask suggestions, $line`n" >> $env:GITHUB_STEP_SUMMARY }

if ($Compare) {
  $list = Get-Content $ShotList -Raw | ConvertFrom-Json
  $hand = @($list.masks | Where-Object { $_.element -and $_.step -in $Steps })
  $handIds = @($hand | ForEach-Object { $_.element.automationId } | Where-Object { $_ } | Sort-Object -Unique)
  $suggestedIds = @($picked | ForEach-Object { $_.mask.element.automationId } | Where-Object { $_ } | Sort-Object -Unique)
  foreach ($mask in $picked) {
    $covered = $mask.mask.element.automationId -and ($handIds -contains $mask.mask.element.automationId)
    $text = "suggested {0,-11} {1,-20} `"{2}`" #{3}: {4}" -f $mask.controlType, "$($mask.kind)$(if ($mask.optional) { ', optional' })", $mask.value, $mask.automationId, $(if ($covered) { 'a hand mask covers it' } else { 'NOT in the shot list' })
    Write-Host $text
    # D6 (I5 P28): every suggestion with its kind in the step summary (the generated password should be one).
    if ($env:GITHUB_STEP_SUMMARY) { "- $($text.Trim())`n" >> $env:GITHUB_STEP_SUMMARY }
  }
  $missed = @($handIds | Where-Object { $suggestedIds -notcontains $_ })
  foreach ($id in $missed) { Write-Host "hand mask not suggested: #$id" }
  $both = @($handIds | Where-Object { $suggestedIds -contains $_ }).Count
  $compareLine = "compare with the shot list: $($handIds.Count) hand-masked elements, $both of them suggested, $($missed.Count) not suggested; $(@($suggestedIds | Where-Object { $handIds -notcontains $_ }).Count) suggestions without a hand mask"
  Write-Host $compareLine
  if ($env:GITHUB_STEP_SUMMARY) { "$compareLine`n" >> $env:GITHUB_STEP_SUMMARY }
  return
}

if ($picked.Count -eq 0) { Write-Host "::warning::No changing values suggested in `"$Window`"; no masks added."; return }

$list = Get-Content $ShotList -Raw | ConvertFrom-Json
$masks = [System.Collections.ArrayList]@()
if ($list.masks) { $masks.AddRange(@($list.masks)) }

foreach ($mask in $picked) {
  Write-Host ("mask {0,-6} #{1,-6} {2,-12} `"{3}`"" -f $mask.controlType, $mask.automationId, $mask.kind, $mask.value)
  # In the attached helper the dialog is its process's main window, so the suggestion may leave the window out; in the
  # shot list it is a dialog of the app, so name it.
  $element = [ordered]@{}
  foreach ($p in $mask.mask.element.PSObject.Properties) { $element[$p.Name] = $p.Value }
  if (-not $element.Contains('window')) { $element['window'] = $Window }
  foreach ($step in $Steps) {
    [void]$masks.Add([ordered]@{ element = $element; padding = $mask.mask.padding; step = $step; name = $mask.mask.name })
  }
}

$list | Add-Member -NotePropertyName masks -NotePropertyValue $masks -Force
$list | ConvertTo-Json -Depth 20 | Set-Content $ShotList -Encoding utf8
Write-Host "$($picked.Count) values masked on steps $($Steps -join ', ') in $ShotList."
