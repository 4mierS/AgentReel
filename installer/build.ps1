# Builds the Glasstake setup: a self-contained publish (the .NET runtime is inside) of Studio, the glasstake command
# line and the MCP server into one folder, then the per-user setup with Inno Setup 6.
#
#   pwsh installer\build.ps1 [-Output artifacts] [-Runtime win-x64]
#
# Output: <Output>\publish (the program folder as installed) and <Output>\installer\Glasstake-Setup-<version>-x64.exe.
# The version comes from Directory.Build.props. Needs the .NET 9 SDK and Inno Setup 6 (ISCC.exe); set ISCC to its
# full path if it is not in a standard place.
param(
    [string]$Output = (Join-Path $PSScriptRoot '..\artifacts'),
    [string]$Runtime = 'win-x64',
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$Output = [IO.Path]::GetFullPath($Output)

[xml]$props = Get-Content (Join-Path $root 'Directory.Build.props')
$version = @($props.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ })[0]
if (-not $version) { throw 'No <Version> in Directory.Build.props.' }
Write-Host "Glasstake $version ($Runtime)"

$publish = Join-Path $Output 'publish'
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }

# One folder for all three programs: they share the runtime, and the MCP server finds Studio next to it.
# Each is published into its own folder first (publishing into one folder keeps an older copy of a shared assembly:
# the server needs System.Text.Json 10 from its packages, Studio brings the runtime's 9), then merged: of two copies
# of a file the one with the higher file version wins; files that are not versioned must be identical.
$parts = Join-Path $Output 'publish-parts'
if (Test-Path $parts) { Remove-Item $parts -Recurse -Force }

foreach ($project in 'Glasstake.Studio', 'Glasstake.Cli', 'Glasstake.Mcp') {
    dotnet publish (Join-Path $root "$project\$project.csproj") -c $Configuration -r $Runtime --self-contained true `
        -o (Join-Path $parts $project) -p:DebugType=none -p:SatelliteResourceLanguages=de
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish $project failed." }
}

function Get-Version([string]$file) {
    $info = [Diagnostics.FileVersionInfo]::GetVersionInfo($file)
    if ($info.FileMajorPart -eq 0 -and $info.FileMinorPart -eq 0 -and $info.FileBuildPart -eq 0 -and $info.FilePrivatePart -eq 0) { return $null }
    [version]::new($info.FileMajorPart, $info.FileMinorPart, $info.FileBuildPart, $info.FilePrivatePart)
}

New-Item -ItemType Directory $publish | Out-Null
$from = @{}        # relative path -> the part whose copy is in the merged folder
$unversioned = @() # differing files without a version, decided after the versioned ones
foreach ($part in Get-ChildItem $parts -Directory) {
    foreach ($file in Get-ChildItem $part.FullName -Recurse -File) {
        $relative = [IO.Path]::GetRelativePath($part.FullName, $file.FullName)
        $target = Join-Path $publish $relative
        if (-not (Test-Path $target)) {
            New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
            Copy-Item $file.FullName $target
            $from[$relative] = $part.Name
            continue
        }
        if ((Get-FileHash $file.FullName).Hash -eq (Get-FileHash $target).Hash) { continue }

        $new = Get-Version $file.FullName
        $old = Get-Version $target
        if (-not $new -or -not $old) {
            $unversioned += [pscustomobject]@{ Relative = $relative; Part = $part.Name; File = $file.FullName }
            continue
        }
        if ($new -gt $old) {
            Write-Host "  $relative`: $old -> $new ($($part.Name))"
            Copy-Item $file.FullName $target -Force
            $from[$relative] = $part.Name
        }
    }
}

# A resource-only DLL (System.Diagnostics.EventLog.Messages.dll) goes with the assembly it belongs to.
foreach ($item in $unversioned) {
    $companion = $item.Relative -replace '\.Messages\.dll$', '.dll'
    if ($companion -eq $item.Relative -or -not $from.ContainsKey($companion)) {
        throw "$($item.Relative) differs between the programs and has no version to choose by."
    }
    if ($from[$companion] -eq $item.Part) {
        Write-Host "  $($item.Relative): from $($item.Part), like $companion"
        Copy-Item $item.File (Join-Path $publish $item.Relative) -Force
        $from[$item.Relative] = $item.Part
    }
}
Remove-Item $parts -Recurse -Force }

foreach ($project in 'Glasstake.Studio', 'Glasstake.Cli', 'Glasstake.Mcp') {
    dotnet publish (Join-Path $root "$project\$project.csproj") -c $Configuration -r $Runtime --self-contained true `
        -o (Join-Path $parts $project) -p:DebugType=none -p:SatelliteResourceLanguages=de
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish $project failed." }
}

function Get-Version([string]$file) {
    $info = [Diagnostics.FileVersionInfo]::GetVersionInfo($file)
    if ($info.FileMajorPart -eq 0 -and $info.FileMinorPart -eq 0 -and $info.FileBuildPart -eq 0 -and $info.FilePrivatePart -eq 0) { return $null }
    [version]::new($info.FileMajorPart, $info.FileMinorPart, $info.FileBuildPart, $info.FilePrivatePart)
}

New-Item -ItemType Directory $publish | Out-Null
foreach ($part in Get-ChildItem $parts -Directory) {
    foreach ($file in Get-ChildItem $part.FullName -Recurse -File) {
        $relative = [IO.Path]::GetRelativePath($part.FullName, $file.FullName)
        $target = Join-Path $publish $relative
        if (-not (Test-Path $target)) {
            New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
            Copy-Item $file.FullName $target
            continue
        }
        if ((Get-FileHash $file.FullName).Hash -eq (Get-FileHash $target).Hash) { continue }

        $new = Get-Version $file.FullName
        $old = Get-Version $target
        if (-not $new -or -not $old) { throw "$relative differs between the programs and has no version to choose by." }
        if ($new -gt $old) {
            Write-Host "  $relative`: $old -> $new ($($part.Name))"
            Copy-Item $file.FullName $target -Force
        }
    }
}
Remove-Item $parts -Recurse -Force

foreach ($exe in 'Glasstake.Studio.exe', 'Glasstake.Mcp.exe', 'glasstake.exe') {
    if (-not (Test-Path (Join-Path $publish $exe))) { throw "$exe is missing in $publish." }
}

$iscc = $env:ISCC
if (-not $iscc) {
    $iscc = @(
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
    ) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
}
if (-not $iscc) { $iscc = (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source }
if (-not $iscc) { throw 'Inno Setup 6 (ISCC.exe) was not found. Install it (https://jrsoftware.org/isinfo.php) or set ISCC.' }

$installer = Join-Path $Output 'installer'
& $iscc "/DAppVersion=$version" "/DSourceDir=$publish" "/DOutputDir=$installer" (Join-Path $PSScriptRoot 'glasstake.iss')
if ($LASTEXITCODE -ne 0) { throw 'ISCC failed.' }

$setup = Join-Path $installer "Glasstake-Setup-$version-x64.exe"
if (-not (Test-Path $setup)) { throw "$setup was not built." }
Write-Host "Built $setup ($([math]::Round((Get-Item $setup).Length / 1MB, 1)) MB)"
