<#
  Dogfooding helper (D2): prints a glasstake check.json per video (status, every reason, warnings, the re-shoot) into
  the job log, so findings can be read without downloading the artifact.

  Since D5 also the look per step from visual.json: status, score, the changed areas (x,y w×h in frame pixels) and
  what was masked, with the text caret (V2 P22) counted separately. One line per video goes to the step summary, so
  F39's areas (KeePassXC unlock: a 1×15 px caret line, an 11×12 px area at 750,78; P24) can be judged at a glance.

  Since D6 also each step's `via` from run.json (M3: how a click was done, e.g. "SelectionItem, then mouse (nothing in
  the window changed)"), in the table and as one line per video in the step summary.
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
    $steps | Select-Object stepId, status, drift, match, score, via, @{ n = 'ms'; e = { $_.endMs - $_.startMs } }, error | Format-Table -AutoSize -Wrap | Out-String -Width 250 | Write-Host
    # D6 (M3 P25): how each click was done ("SelectionItem, then mouse (nothing in the window changed)", …).
    $vias = @($steps | Where-Object { $_.via } | ForEach-Object { "$($_.stepId)=$($_.via)" })
    $failed = @($steps | Where-Object { $_.status -ne 'Done' } | ForEach-Object { "$($_.stepId) $($_.status)" })
    if ($env:GITHUB_STEP_SUMMARY -and ($vias -or $failed)) {
      "- $($video.id) clicks: $(if ($vias) { $vias -join '; ' } else { 'no via recorded' })$(if ($failed) { "; not done: $($failed -join ', ')" })" >> $env:GITHUB_STEP_SUMMARY
    }
  }

  $visual = Join-Path $folder "$($video.id)\visual.json"
  if (Test-Path $visual) {
    $look = Get-Content $visual -Raw | ConvertFrom-Json
    $rows = foreach ($step in $look.steps) {
      $masked = @($step.masked)
      $carets = @($masked | Where-Object { $_.mask -eq 'text caret' })
      [pscustomobject]@{
        step = $step.stepId; status = $step.status; score = [math]::Round([double]$step.score, 1); pixels = $step.changedPixels
        areas = (@($step.regions) | ForEach-Object { "$($_.x),$($_.y) $($_.width)x$($_.height)" }) -join '; '
        caret = $carets.Count
        masked = (@($masked | Where-Object { $_.mask -ne 'text caret' } | ForEach-Object { $_.mask } | Sort-Object -Unique)) -join ', '
        warnings = (@($step.warnings)) -join '; '
      }
    }
    Write-Host "look ($($video.id)):"
    $rows | Format-Table -AutoSize -Wrap | Out-String -Width 250 | Write-Host
    if ($env:GITHUB_STEP_SUMMARY) {
      $changed = @($rows | Where-Object { $_.status -ne 'unchanged' } | ForEach-Object { "$($_.step) $($_.status) $($_.score) [$($_.areas)]" })
      $caretSteps = @($rows | Where-Object { $_.caret -gt 0 } | ForEach-Object { $_.step })
      "- $($video.id): $($video.status); look: $(if ($changed) { $changed -join '; ' } else { 'all steps unchanged' }); caret masked in: $(if ($caretSteps) { $caretSteps -join ', ' } else { 'none' })" >> $env:GITHUB_STEP_SUMMARY
    }
  }
}
Write-Host "summary: $($result.summary)"
