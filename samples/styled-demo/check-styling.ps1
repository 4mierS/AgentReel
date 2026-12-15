# FIX1 proof for .github/workflows/styled-demo.yml: the version of label <Label> (v1 or v2) got its look, brand
# overlays, cursor and zooms from the shot list folder in the "docs repository" ($env:SL), not from the shot list store
# ($env:GLASSTAKE_SHOTLISTS, kept empty). Reads <out>/<label>/facts.json written by DemoReport's stills command.
param([Parameter(Mandatory = $true)][string] $Label)

$ErrorActionPreference = 'Stop'

$factsFile = Join-Path $env:OUT "$Label\facts.json"
if (-not (Test-Path $factsFile)) { throw "no $factsFile" }
$facts = Get-Content $factsFile -Raw | ConvertFrom-Json

$expected = [System.IO.Path]::GetFullPath($env:SL).TrimEnd('\')
$actual = [System.IO.Path]::GetFullPath($facts.styleFolder).TrimEnd('\')
$problems = @()

if ($actual -ne $expected) { $problems += "styling read from '$actual', expected the docs folder '$expected'" }
if ($null -eq $facts.look) { $problems += 'no look (style.json) in effect' }
if ($null -eq $facts.brandOverlays) { $problems += 'no brand overlays in effect' }
if ($null -eq $facts.cursor) { $problems += 'no cursor (cursor.json) in effect' }
if (-not ($facts.zooms | Where-Object { $null -ne $_.startMs })) { $problems += 'no zoom plays' }
if ($facts.exportSize -eq $facts.recordingSize) { $problems += "the export has the recording's size ($($facts.exportSize)): no look applied" }

# Nothing may sit in the shot list store under the shot list's name.
$store = Join-Path $env:GLASSTAKE_SHOTLISTS 'styled-demo'
if (Test-Path $store) { $problems += "the shot list store has a folder '$store'" }

Write-Host "${Label}: styling from $actual; brand $($facts.brand); export $($facts.recordingSize) -> $($facts.exportSize); zooms $(@($facts.zooms).Count)."
if ($problems.Count -gt 0) { throw "${Label}: " + ($problems -join '; ') }
Write-Host "${Label}: look, brand overlays, cursor and zooms came from the docs folder."
