<#
  Dogfooding helper (D6): the wave 8 evidence of one app's job, read from what the job already wrote, into the job log
  and the step summary. Nothing is run here.

    - I5 P26, launch way: the CLI's standard-error lines "glasstake: Started the app through …; earlier ways did not
      work: …" (baseline, film, check; $OUT\cli.log, written by glasstake.ps1) next to the launch line of every
      launched inspect dump ($OUT\inspect\<release>\*.json, "launch"). No CLI line means the first way (ShellToken)
      worked. The window watcher's reading (watch-apps.ps1) is in the step summary of the filming steps.
    - M3 P27, Qt popup copies: the lines "MenuItem … kept outside the open popup: copy …, twin …, popup window …" from
      cli.log (inspect and the player), and per inspect dump the MenuItems listed more than once (name and id equal),
      with their bounds.
    - M3 P25, how clicks were done: every "clicked by" step line in cli.log, per shot list command (baseline, film,
      check, reshoot), counted by way. report.ps1 adds run.json's `via` per checked video.
    - I5 P28 is in the generator step's summary (masks-from-inspect.ps1 -Compare).

  Uses OUT from dogfood.yml.
#>
param([string] $App = '')

$out = $env:OUT
$log = Join-Path $out 'cli.log'
$lines = if (Test-Path $log) { @(Get-Content $log -Encoding utf8) } else { @() }
$summary = [System.Collections.ArrayList]@()
function Say([string] $Text) { Write-Host $Text; [void]$summary.Add($Text) }

Say "### $App`: wave 8 evidence (D6)`n"
if (-not $lines) { Say "No $log (glasstake.ps1 did not run or OUT was not set)." }

# Which command a line belongs to: the last "#### hh:mm:ss glasstake <args>" header above it.
$command = ''
$launches = [System.Collections.ArrayList]@()
$kept = [System.Collections.ArrayList]@()
$clicks = [System.Collections.ArrayList]@()
foreach ($line in $lines) {
  if ($line -match '^#### \d\d:\d\d:\d\d glasstake (\S+)\s*(\S*)') {
    $target = if ($Matches[2]) { Split-Path $Matches[2] -Leaf } else { '' }
    $command = "$($Matches[1]) $target".Trim()
    continue
  }
  if ($line -match 'Started the app through (\w+)') { [void]$launches.Add([pscustomobject]@{ command = $command; mode = $Matches[1]; line = $line.Trim() }) }
  elseif ($line -match 'kept outside the open popup') { [void]$kept.Add([pscustomobject]@{ command = $command; line = $line.Trim() }) }
  if ($line -match '^\s+(\S+) \((\w+)\): (\w+).*, clicked by (.+?)( – .*)?$') {
    [void]$clicks.Add([pscustomobject]@{ command = $command; step = $Matches[1]; status = $Matches[3]; via = $Matches[4] })
  }
}

Say "**Launch way (P26).** CLI fallback lines: $($launches.Count) in $(@($lines | Where-Object { $_ -like '#### *glasstake *' }).Count) CLI calls."
foreach ($group in ($launches | Group-Object { $_.line -replace '\d+', 'N' })) {
  Say "- $($group.Count)× ($(@($group.Group.command | Select-Object -Unique) -join ', ' | ForEach-Object { if ($_.Length -gt 160) { $_.Substring(0, 160) + '…' } else { $_ } })): ``$($group.Group[0].line)``"
}
if (-not $launches) { Say '- none: every launch took the first way (ShellToken), or no app was launched.' }
$dumps = @(Get-ChildItem (Join-Path $out 'inspect') -Recurse -Filter *.json -ErrorAction SilentlyContinue | Where-Object { $_.Name -notlike '*-masks.json' })
$inspectLaunch = foreach ($dump in $dumps) {
  try { $report = Get-Content $dump.FullName -Raw | ConvertFrom-Json } catch { continue }
  if ($report.launch) { [pscustomobject]@{ dump = "$(Split-Path $dump.DirectoryName -Leaf)/$($dump.BaseName)"; launch = "$($report.launch)" } }
}
Say "Inspect launch lines ($(@($inspectLaunch).Count) launched dumps):"
foreach ($group in (@($inspectLaunch) | Group-Object launch)) { Say "- $($group.Count)×: ``$($group.Name)``" }

Say "`n**Qt popup copies (P27).** Lines about copies kept outside an open popup: $($kept.Count)."
foreach ($group in ($kept | Group-Object line | Select-Object -First 12)) { Say "- $($group.Count)× ($(@($group.Group.command | Select-Object -Unique) -join ', ')): ``$($group.Name)``" }
foreach ($dump in $dumps) {
  try { $report = Get-Content $dump.FullName -Raw | ConvertFrom-Json } catch { continue }
  $items = @($report.elements | Where-Object { $_.controlType -eq 'MenuItem' -and $_.name })
  $twins = @($items | Group-Object { "$($_.name)|$($_.automationId)" } | Where-Object { $_.Count -gt 1 })
  if ($twins) {
    $text = ($twins | Select-Object -First 4 | ForEach-Object {
        "`"$($_.Group[0].name)`" " + (($_.Group | ForEach-Object { "[$($_.bounds.x),$($_.bounds.y) $($_.bounds.width)x$($_.bounds.height) in `"$($_.window)`"]" }) -join ' ')
      }) -join '; '
    Say "- $(Split-Path $dump.DirectoryName -Leaf)/$($dump.BaseName): $($twins.Count) MenuItem(s) listed more than once: $text"
  }
}
if ($dumps) { Say "- inspect dumps read: $($dumps.Count); dumps with MenuItems listed twice are named above (none named = no stray copies)." }

Say "`n**How clicks were done (P25).** $($clicks.Count) click steps with a way."
foreach ($group in ($clicks | Group-Object { "$($_.step): $($_.via)" })) {
  $statuses = ($group.Group | Group-Object status | ForEach-Object { "$($_.Name) $($_.Count)" }) -join ', '
  Say "- ``$($group.Name)`` ($statuses; $(@($group.Group.command | Select-Object -Unique) -join ', '))"
}

if ($env:GITHUB_STEP_SUMMARY) { ($summary -join "`n") + "`n" >> $env:GITHUB_STEP_SUMMARY }
exit 0
