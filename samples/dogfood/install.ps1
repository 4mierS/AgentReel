<#
  Dogfooding helper (D2): downloads a pinned release of a third-party app, checks its SHA-256 and unpacks it into one
  folder, replacing what was there (an update in place: the same path for the old and the new release, as on a
  user's machine). zip: a portable zip. 7z: an installer that is a 7-Zip archive, unpacked with the runner's 7-Zip.
#>
param(
  [Parameter(Mandatory)] [string] $Url,
  [Parameter(Mandatory)] [string] $Sha256,
  [Parameter(Mandatory)] [ValidateSet('zip', '7z')] [string] $Kind,
  [Parameter(Mandatory)] [string] $Downloads,
  [Parameter(Mandatory)] [string] $Destination
)

$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force $Downloads | Out-Null
$file = Join-Path $Downloads ([IO.Path]::GetFileName(([Uri]$Url).AbsolutePath))

for ($try = 1; -not (Test-Path $file); $try++) {
  try { Invoke-WebRequest -Uri $Url -OutFile $file -UseBasicParsing }
  catch { if ($try -ge 4) { throw }; Remove-Item $file -ErrorAction SilentlyContinue; Start-Sleep -Seconds (5 * $try) }
}

$hash = (Get-FileHash $file -Algorithm SHA256).Hash
if ($hash -ne $Sha256.ToUpperInvariant()) { throw "SHA-256 of $file is $hash, expected $Sha256" }
Write-Host "$file : SHA-256 ok"

# Programs still running from the folder lock their files (an app a run left open is a finding: log it).
$left = Get-Process | Where-Object { $_.Path -and $_.Path.StartsWith($Destination, [StringComparison]::OrdinalIgnoreCase) }
foreach ($process in $left) { Write-Host "::warning::Still running from the app folder: $($process.Path) (pid $($process.Id), started $($process.StartTime)); stopping it."; Stop-Process $process -Force }
if ($left) { Start-Sleep -Seconds 2 }
for ($try = 1; Test-Path $Destination; $try++) {
  try { Remove-Item $Destination -Recurse -Force }
  catch { if ($try -ge 5) { throw }; Write-Host "Removing the old release failed ($($_.Exception.Message)); retrying."; Start-Sleep -Seconds 2 }
}
New-Item -ItemType Directory -Force $Destination | Out-Null

if ($Kind -eq 'zip') { Expand-Archive $file -DestinationPath $Destination -Force }
else {
  $sevenZip = (Get-Command 7z -ErrorAction SilentlyContinue).Source
  if (-not $sevenZip) { $sevenZip = "$env:ProgramFiles\7-Zip\7z.exe" }
  & $sevenZip x $file "-o$Destination" -y | Out-Null
  if ($LASTEXITCODE -ne 0) { throw "7-Zip could not unpack $file ($LASTEXITCODE)" }
}

# A zip with one top folder (KeePassXC-2.7.9-Win64\…): its content goes straight into the app folder, so the exe has
# the same path for the old and the new release.
$top = @(Get-ChildItem $Destination -Force)
if ($top.Count -eq 1 -and $top[0].PSIsContainer) {
  Get-ChildItem $top[0].FullName -Force | Move-Item -Destination $Destination
  Remove-Item $top[0].FullName -Recurse -Force
}

Get-ChildItem $Destination | Format-Table Name, Length -AutoSize | Out-String | Write-Host
