# Installs a built Glasstake setup silently for the current user, checks the installed programs, "Connect to Claude"
# and the uninstall. Meant for a throwaway machine (the release workflow's runner): it writes into this user's
# %USERPROFILE%\.claude.json and %APPDATA%\Claude, which it creates to make Claude Code and Claude Desktop look installed.
#
#   pwsh installer\smoke-test.ps1 -Setup artifacts\installer\Glasstake-Setup-0.1.0-x64.exe
param([Parameter(Mandatory)] [string]$Setup, [string]$Logs = (Join-Path ([IO.Path]::GetTempPath()) 'glasstake-smoke'))

$ErrorActionPreference = 'Stop'
$Setup = (Resolve-Path $Setup).Path
$app = Join-Path $env:LOCALAPPDATA 'Programs\Glasstake'
New-Item -ItemType Directory -Force $Logs | Out-Null
$logs = (Resolve-Path $Logs).Path

function Check([bool]$ok, [string]$what) {
    if (-not $ok) { throw "FAILED: $what" }
    Write-Host "ok   $what"
}

function UserPath { [Environment]::GetEnvironmentVariable('Path', 'User') }

function PathHas([string]$dir) { @((UserPath) -split ';' | Where-Object { $_.TrimEnd('\') -ieq $dir.TrimEnd('\') }).Count -gt 0 }

# The user's data, which the uninstall must leave alone.
$data = Join-Path $env:LOCALAPPDATA 'Glasstake'
New-Item -ItemType Directory -Force $data | Out-Null
$marker = Join-Path $data 'smoke-test-keep.txt'
Set-Content $marker 'user data'

# Claude Code and Claude Desktop "installed", Desktop with a server of its own that must survive.
New-Item -ItemType Directory -Force (Join-Path $env:USERPROFILE '.claude') | Out-Null
$desktopConfig = Join-Path $env:APPDATA 'Claude\claude_desktop_config.json'
New-Item -ItemType Directory -Force (Split-Path $desktopConfig) | Out-Null
Set-Content $desktopConfig '{ "mcpServers": { "other": { "command": "other.exe", "args": [] } } }' -Encoding utf8
$codeConfig = Join-Path $env:USERPROFILE '.claude.json'

# --- Install --------------------------------------------------------------------------------------------------------
$install = Start-Process $Setup -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=$logs\install.log" -Wait -PassThru
Check ($install.ExitCode -eq 0) "setup exits with 0 (was $($install.ExitCode))"

foreach ($exe in 'Glasstake.Studio.exe', 'Glasstake.Mcp.exe', 'glasstake.exe') {
    Check (Test-Path (Join-Path $app $exe)) "$exe is installed in $app"
}
Check (Test-Path (Join-Path $app 'coreclr.dll')) 'the .NET runtime is bundled (self-contained)'
Check (Test-Path (Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Glasstake.lnk')) 'Start menu entry'
Check (PathHas $app) 'program folder is on the user PATH'
$uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{29E98D81-6387-4173-90FB-1CCD2402E815}_is1'
Check (Test-Path $uninstallKey) 'uninstall entry (per user)'
$version = (Get-ItemProperty $uninstallKey).DisplayVersion
Write-Host "     installed version $version"

# --- Command line ---------------------------------------------------------------------------------------------------
$usage = & (Join-Path $app 'glasstake.exe') --help 2>&1 | Out-String
Check ($LASTEXITCODE -eq 0 -and $usage -match 'reshoot') 'glasstake --help prints the usage'

# --- MCP server over stdio ------------------------------------------------------------------------------------------
$info = [Diagnostics.ProcessStartInfo]::new((Join-Path $app 'Glasstake.Mcp.exe'))
$info.UseShellExecute = $false
$info.RedirectStandardInput = $true
$info.RedirectStandardOutput = $true
$info.RedirectStandardError = $true
$info.WorkingDirectory = $env:TEMP
$server = [Diagnostics.Process]::Start($info)
$stderr = $server.StandardError.ReadToEndAsync()

function Request([string]$json) {
    $server.StandardInput.WriteLine($json)
    $server.StandardInput.Flush()
    $line = $server.StandardOutput.ReadLineAsync()
    if (-not $line.Wait(60000)) { throw 'FAILED: the MCP server did not answer within 60 s.' }
    if ($null -eq $line.Result) {
        $server.WaitForExit(10000) | Out-Null
        $code = if ($server.HasExited) { $server.ExitCode } else { 'still running' }
        throw "FAILED: the MCP server closed stdout (exit code $code). stderr:`n$($stderr.Result)"
    }
    return $line.Result | ConvertFrom-Json
}

try {
    $init = Request '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"claude-code","version":"1.0"}}}'
    Check ($init.result.serverInfo.name -eq 'glasstake') "MCP initialize answers as '$($init.result.serverInfo.name)'"
    $server.StandardInput.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}')
    $tools = Request '{"jsonrpc":"2.0","id":2,"method":"tools/list"}'
    $names = @($tools.result.tools | ForEach-Object { $_.name })
    Check ($names -contains 'start_recording' -and $names -contains 'film_shot_list') "MCP tools/list returns $($names.Count) tools"
}
finally {
    $server.StandardInput.Close()
    if (-not $server.WaitForExit(15000)) { $server.Kill() }
    Set-Content "$logs\mcp-stderr.log" $stderr.Result
}

# --- Connect to Claude ----------------------------------------------------------------------------------------------
$connect = Start-Process (Join-Path $app 'Glasstake.Studio.exe') -ArgumentList 'connect', '--quiet' -Wait -PassThru
Check ($connect.ExitCode -eq 0) "Glasstake.Studio connect --quiet exits with 0 (was $($connect.ExitCode))"

$server = Join-Path $app 'Glasstake.Mcp.exe'
$code = Get-Content $codeConfig -Raw | ConvertFrom-Json
Check ($code.mcpServers.glasstake.command -eq $server -and $code.mcpServers.glasstake.type -eq 'stdio') 'Claude Code: glasstake points at the installed server'
$desktop = Get-Content $desktopConfig -Raw | ConvertFrom-Json
Check ($desktop.mcpServers.glasstake.command -eq $server) 'Claude Desktop: glasstake points at the installed server'
Check ($desktop.mcpServers.other.command -eq 'other.exe') 'Claude Desktop: the other server is kept'
Check (@(Get-ChildItem (Split-Path $desktopConfig) -Filter 'claude_desktop_config.json.glasstake-backup-*').Count -eq 1) 'Claude Desktop: a backup was made'

$before = (Get-FileHash $codeConfig).Hash, (Get-FileHash $desktopConfig).Hash
$again = Start-Process (Join-Path $app 'Glasstake.Studio.exe') -ArgumentList 'connect', '--quiet' -Wait -PassThru
$after = (Get-FileHash $codeConfig).Hash, (Get-FileHash $desktopConfig).Hash
Check ($again.ExitCode -eq 0 -and ($before -join '') -eq ($after -join '')) 'connecting again changes nothing'

# --- Studio starts --------------------------------------------------------------------------------------------------
$studio = Start-Process (Join-Path $app 'Glasstake.Studio.exe') -PassThru
Start-Sleep -Seconds 10
Check (-not $studio.HasExited) 'Glasstake Studio starts and keeps running'
Stop-Process -Id $studio.Id -Force
$studio.WaitForExit()

# --- Uninstall ------------------------------------------------------------------------------------------------------
$uninstaller = Join-Path $app 'unins000.exe'
Check (Test-Path $uninstaller) 'uninstaller is installed'
Start-Process $uninstaller -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=$logs\uninstall.log" -Wait | Out-Null

# The uninstaller hands over to a copy of itself in %TEMP%, so wait for the folder to go.
$deadline = (Get-Date).AddSeconds(120)
while ((Test-Path (Join-Path $app 'Glasstake.Studio.exe')) -and (Get-Date) -lt $deadline) { Start-Sleep -Seconds 2 }
while ((Test-Path $uninstallKey) -and (Get-Date) -lt $deadline) { Start-Sleep -Seconds 2 }

Check (-not (Test-Path (Join-Path $app 'Glasstake.Studio.exe'))) 'uninstall removes the programs'
Check (-not (Test-Path $uninstallKey)) 'uninstall removes its entry'
Check (-not (Test-Path (Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Glasstake.lnk'))) 'uninstall removes the Start menu entry'
Check (-not (PathHas $app)) 'uninstall removes the PATH entry'
Check ((Get-Content $marker) -eq 'user data') 'uninstall keeps the user''s data in %LOCALAPPDATA%\Glasstake'
Check ((Get-Content $desktopConfig -Raw | ConvertFrom-Json).mcpServers.other.command -eq 'other.exe') 'uninstall leaves the Claude configuration alone'

Write-Host 'Smoke test passed.'
