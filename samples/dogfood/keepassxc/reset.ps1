<#
  Dogfooding setup (D3) for the KeePassXC shot lists: a fresh throwaway database and default settings for every run.

  - Settings: the portable zip ships a .portable file, so KeePassXC keeps its settings in config\ next to the exe. The
    folder is replaced by one that only turns off the first-start question about update checks.
  - Database: %DOGFOOD_FILES%\keepassxc\dogfood.kdbx, made with the release's own keepassxc-cli and one made-up entry.
    Its password comes only from the environment (KPXC_PASSWORD, a random value the workflow makes per job and masks
    in the log). It is never written to a file or printed. Nothing in it is a real secret.
#>
$ErrorActionPreference = 'Stop'
$password = $env:KPXC_PASSWORD
if (-not $password) { throw 'KPXC_PASSWORD is not set (the throwaway database password).' }

$app = $env:DOGFOOD_APP_DIR
$config = Join-Path $app 'config'
Remove-Item $config -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $config | Out-Null
Set-Content (Join-Path $config 'keepassxc.ini') "[General]`r`nUpdateCheckMessageShown=true`r`n`r`n[GUI]`r`nCheckForUpdates=false`r`n" -Encoding ascii

$folder = Join-Path $env:DOGFOOD_FILES 'keepassxc'
Remove-Item $folder -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $folder | Out-Null
$database = Join-Path $folder 'dogfood.kdbx'
$cli = Join-Path $app 'keepassxc-cli.exe'

# keepassxc-cli reads the password (twice when it sets one) from standard input when that is not a terminal.
"$password`n$password" | & $cli db-create --set-password $database
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $database)) { throw "keepassxc-cli db-create failed ($LASTEXITCODE)." }
$password | & $cli add --username demo-user --url https://example.com $database 'Example mail'
if ($LASTEXITCODE -ne 0) { throw "keepassxc-cli add failed ($LASTEXITCODE)." }
Get-ChildItem $folder | Format-Table Name, Length -AutoSize | Out-String | Write-Host
