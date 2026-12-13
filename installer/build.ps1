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
# The server goes last: its packages (Microsoft.Extensions.*) can be newer than the runtime's copies, and a newer
# assembly satisfies the others, an older one would not.
foreach ($project in 'Glasstake.Studio', 'Glasstake.Cli', 'Glasstake.Mcp') {
    dotnet publish (Join-Path $root "$project\$project.csproj") -c $Configuration -r $Runtime --self-contained true `
        -o $publish -p:DebugType=none -p:SatelliteResourceLanguages=de
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish $project failed." }
}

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
