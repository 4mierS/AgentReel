<#
  Dogfooding helper (D3): adds element masks for changing numbers to a shot list, taken from a `glasstake inspect --json`
  report, the way an author would write them after reading the report.

  7-Zip's benchmark dialog (in 7zG.exe) shows speeds, ratings and times that change all the time. Every value is a
  Win32 text control with an automation id of its own (the dialog's control id); its name is the value. So the value
  controls are the Text/Edit elements of that window whose name has a digit and whose id is unique there. Each becomes
  an element mask on the steps that show the dialog. Labels keep being compared.

  The masks are written into the shot list of this checkout before the baseline (and uploaded with it), and printed.
#>
param(
  [Parameter(Mandatory)] [string] $Inspect,
  [Parameter(Mandatory)] [string] $ShotList,
  [Parameter(Mandatory)] [string] $Window,
  [Parameter(Mandatory)] [string[]] $Steps
)

$ErrorActionPreference = 'Stop'
$Steps = @($Steps | ForEach-Object { $_.Split(',') } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
if (-not (Test-Path $Inspect)) { Write-Host "::warning::No inspect report $Inspect; no masks added."; return }

$report = Get-Content $Inspect -Raw | ConvertFrom-Json
$inWindow = @($report.elements | Where-Object { $_.window -like "*$Window*" })
Write-Host "Windows in the report: $($report.windows -join ' | '); $($inWindow.Count) elements in `"$Window`"."

$ids = $inWindow | Where-Object { $_.automationId } | Group-Object automationId
$unique = @{}
foreach ($group in $ids) { if ($group.Count -eq 1) { $unique[$group.Name] = $true } }

$values = @($inWindow | Where-Object {
    $_.controlType -in 'Text', 'Edit' -and $_.name -match '\d' -and $_.automationId -and $unique[$_.automationId] -and $_.automationId -notin '-1', '65535'
  })

if ($values.Count -eq 0) { Write-Host "::warning::No changing values found in `"$Window`"; no masks added."; return }

$list = Get-Content $ShotList -Raw | ConvertFrom-Json
$masks = [System.Collections.ArrayList]@()
if ($list.masks) { $masks.AddRange(@($list.masks)) }

foreach ($value in $values) {
  Write-Host ("mask {0,-6} #{1,-6} `"{2}`"" -f $value.controlType, $value.automationId, $value.name)
  foreach ($step in $Steps) {
    $element = [ordered]@{ automationId = $value.automationId; controlType = $value.controlType; window = $Window }
    [void]$masks.Add([ordered]@{ element = $element; step = $step; name = "$Window value #$($value.automationId)" })
  }
}

$list | Add-Member -NotePropertyName masks -NotePropertyValue $masks -Force
$list | ConvertTo-Json -Depth 20 | Set-Content $ShotList -Encoding utf8
Write-Host "$($values.Count) values masked on steps $($Steps -join ', ') in $ShotList."
