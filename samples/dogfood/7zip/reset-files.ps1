<#
  Dogfooding setup (D3) for the 7-Zip shot lists: puts the folder 7-Zip shows into the same state for every run.
  - Removes the folders the create-folder video makes ("Invoices 2026", 7-Zip's default "New Folder"), so the other
    videos never show them (D2 F15: a folder left by one video made the next "changed").
  - Gives the files fixed times, so the Modified and Created columns show the same text in the baseline and in every
    later run, also on another day (a checkout or copy sets them to "now").
#>
$ErrorActionPreference = 'Stop'
$folder = Join-Path $env:DOGFOOD_FILES '7zip'
foreach ($made in 'Invoices 2026', 'New Folder') { Remove-Item (Join-Path $folder $made) -Recurse -Force -ErrorAction SilentlyContinue }
$fixed = [datetime]::new(2026, 1, 15, 9, 30, 0)
foreach ($file in Get-ChildItem $folder -File) {
  $file.CreationTime = $fixed
  $file.LastWriteTime = $fixed
}
Get-ChildItem $folder | Format-Table Name, CreationTime, LastWriteTime -AutoSize | Out-String | Write-Host
