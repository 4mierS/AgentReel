<#
  Dogfooding helper (D2): prints a glasstake check.json per video (status, every reason, warnings, the re-shoot) into
  the job log, so findings can be read without downloading the artifact.
#>
param([Parameter(Mandatory)] [string] $Check)

if (-not (Test-Path $Check)) { Write-Host "No $Check (the check did not get that far)."; return }
$result = Get-Content $Check -Raw | ConvertFrom-Json
$folder = Split-Path $Check

foreach ($video in $result.videos) {
  Write-Host "=== $($video.id): $($video.status)"
  $video.reasons | Format-Table source, effect, kind, stepId, note -AutoSize -Wrap | Out-String -Width 250 | Write-Host
  if ($video.warnings) { $video.warnings | ForEach-Object { Write-Host "warning: $_" } }
  if ($video.reshoot) { Write-Host "reshoot: $($video.reshoot.state) $($video.reshoot.summary)"; Write-Host "guide: $($video.reshoot.guide | ConvertTo-Json -Compress)"; Write-Host "privacy: $($video.reshoot.privacy | ConvertTo-Json -Compress -Depth 4)" }

  # Step results with errors, timings and match kinds from the structural run.
  $run = Join-Path $folder "$($video.id)\run.json"
  if (Test-Path $run) {
    $steps = (Get-Content $run -Raw | ConvertFrom-Json).steps
    $steps | Select-Object stepId, status, drift, match, score, @{ n = 'ms'; e = { $_.endMs - $_.startMs } }, error | Format-Table -AutoSize -Wrap | Out-String -Width 250 | Write-Host
  }
}
Write-Host "summary: $($result.summary)"
