<#
  Dogfooding setup (D5) for `glasstake inspect` on Notepad++: the same state the shot lists' setup makes before a run
  (their `clean-settings` and `no-updater` commands), so the inspect dumps show what the player sees.

  - config.xml: deleted, so Notepad++ starts with default settings (it writes a new one next to the exe, portable zip).
  - updater\GUP.exe: deleted. Run as a normal user (E1, I4's inspect too), Notepad++ starts its updater, whose
    "Notepad++ Update Available" dialog takes the foreground and closes the open menu (Run 3 F32).
#>
$ErrorActionPreference = 'Stop'
$app = $env:DOGFOOD_APP_DIR
if (-not $app) { throw 'DOGFOOD_APP_DIR is not set.' }
foreach ($file in (Join-Path $app 'config.xml'), (Join-Path $app 'updater\GUP.exe')) {
  if (Test-Path $file) { Remove-Item $file -Force; Write-Host "Deleted $file" } else { Write-Host "Not there: $file" }
}
