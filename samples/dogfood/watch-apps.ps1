<#
  Dogfooding helper (D4): watches the windows of every program running from the app folder while Glasstake films it,
  and reports them afterwards. Evidence for wave 6 without reading Glasstake's own logs:

    - E1 (P13): the window titles ("[Administrator]" or not) and each process's integrity level, and which way the app
      was started. The way is inferred from the token: its logon session (AuthenticationId) equals the shell's when
      Glasstake used the shell's token (ShellToken) or the shell as parent (ShellParent, parent process = explorer);
      it equals the elevated session of this (elevated) watcher when Glasstake lowered its own token (RestrictedToken);
      a High process was not lowered.
      D6 (I5 P26): when the shell itself runs at High integrity, AppLauncher never uses it (neither ShellToken nor
      ShellParent), and the shell's logon session can be the watcher's own; Run 4 then called a RestrictedToken app
      "ShellToken". The rule now checks the shell's integrity first: a lowered app under a High shell is
      RestrictedToken. Every row also carries the shell's integrity, and the summary names it. The CLI's own line
      ("Started the app through …", in $OUT\cli.log) is the evidence; evidence.ps1 sets both side by side.
    - X1 (P15): each window's display affinity (0 none, 1 WDA_MONITOR, 0x11 WDA_EXCLUDEFROMCAPTURE).

    watch-apps.ps1 -Start <name>     starts the watcher as a background job (one per name)
    watch-apps.ps1 -Stop <name>      stops it, prints every window seen and a summary (also to the step summary)

  Uses DOGFOOD_APP_DIR and OUT from dogfood.yml. Writes $OUT\windows-<name>.csv.
#>
param(
  [string] $Start,
  [string] $Stop
)

$ErrorActionPreference = 'Stop'
$work = Join-Path ($env:RUNNER_TEMP ?? $env:TEMP) 'glasstake-watch'
New-Item -ItemType Directory -Force $work | Out-Null

$native = @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public static class DogfoodWindows
{
    private delegate bool EnumProc(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder text, int count);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder text, int count);
    [DllImport("user32.dll")] private static extern bool GetWindowDisplayAffinity(IntPtr window, out uint affinity);
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int processId);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool GetTokenInformation(IntPtr token, int infoClass, IntPtr info, int length, out int returned);
    [DllImport("advapi32.dll")] private static extern IntPtr GetSidSubAuthority(IntPtr sid, uint index);
    [DllImport("advapi32.dll")] private static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);

    /// <summary>Visible top-level windows of these processes: pid, class, title, display affinity (hex).</summary>
    public static List<string[]> Windows(HashSet<int> processIds)
    {
        var found = new List<string[]>();
        EnumWindows((window, _) =>
        {
            uint pid;
            GetWindowThreadProcessId(window, out pid);
            if (!processIds.Contains((int)pid) || !IsWindowVisible(window))
                return true;
            var title = new StringBuilder(512);
            GetWindowText(window, title, title.Capacity);
            var type = new StringBuilder(256);
            GetClassName(window, type, type.Capacity);
            uint affinity;
            var affinityText = GetWindowDisplayAffinity(window, out affinity) ? "0x" + affinity.ToString("X") : "?";
            found.Add(new[] { pid.ToString(), type.ToString(), title.ToString(), affinityText });
            return true;
        }, IntPtr.Zero);
        return found;
    }

    public static int ShellProcessId()
    {
        uint pid = 0;
        var shell = GetShellWindow();
        if (shell != IntPtr.Zero)
            GetWindowThreadProcessId(shell, out pid);
        return (int)pid;
    }

    /// <summary>Integrity level name of a process ("?" when it cannot be read).</summary>
    public static string Integrity(int processId)
    {
        var rid = Token(processId, 25, buffer =>
        {
            var sid = Marshal.ReadIntPtr(buffer);
            int count = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
            return (long)Marshal.ReadInt32(GetSidSubAuthority(sid, (uint)(count - 1)));
        });
        if (rid < 0) return "?";
        return rid >= 0x4000 ? "System" : rid >= 0x3000 ? "High" : rid >= 0x2000 ? "Medium" : rid >= 0x1000 ? "Low" : "Untrusted";
    }

    /// <summary>The token's logon session (TOKEN_STATISTICS.AuthenticationId), -1 when it cannot be read.</summary>
    public static long LogonSession(int processId)
    {
        return Token(processId, 10, buffer => Marshal.ReadInt64(buffer, 8));
    }

    private static long Token(int processId, int infoClass, Func<IntPtr, long> read)
    {
        var process = OpenProcess(0x1000, false, processId); // PROCESS_QUERY_LIMITED_INFORMATION
        if (process == IntPtr.Zero) return -1;
        try
        {
            IntPtr token;
            if (!OpenProcessToken(process, 0x8, out token)) return -1; // TOKEN_QUERY
            try
            {
                int length;
                GetTokenInformation(token, infoClass, IntPtr.Zero, 0, out length);
                if (length <= 0) return -1;
                var buffer = Marshal.AllocHGlobal(length);
                try
                {
                    if (!GetTokenInformation(token, infoClass, buffer, length, out length)) return -1;
                    return read(buffer);
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            finally { CloseHandle(token); }
        }
        finally { CloseHandle(process); }
    }
}
'@

if ($Start) {
  $stopFile = Join-Path $work "$Start.stop"
  $csv = Join-Path $work "$Start.csv"
  Remove-Item $stopFile, "$stopFile.ready", $csv -ErrorAction SilentlyContinue
  $job = Start-Job -Name "watch-$Start" -ArgumentList $env:DOGFOOD_APP_DIR, $stopFile, $csv, $native -ScriptBlock {
    param($dir, $stopFile, $csv, $native)
    Add-Type -TypeDefinition $native
    New-Item -ItemType File -Force "$stopFile.ready" | Out-Null
    $self = [DogfoodWindows]::LogonSession($PID)
    $processes = @{}
    $seen = @{}
    while (-not (Test-Path $stopFile)) {
      try {
        $shell = [DogfoodWindows]::ShellProcessId()
        $shellSession = if ($shell) { [DogfoodWindows]::LogonSession($shell) } else { -2 }
        $shellIntegrity = if ($shell) { [DogfoodWindows]::Integrity($shell) } else { 'none' }
        $shellHigh = $shellIntegrity -eq 'High' -or $shellIntegrity -eq 'System'
        $running = @(Get-Process | Where-Object { $_.Path -and $_.Path.StartsWith($dir, [StringComparison]::OrdinalIgnoreCase) })
        foreach ($p in $running) {
          if ($processes.ContainsKey($p.Id)) { continue }
          $parentId = (Get-CimInstance Win32_Process -Filter "ProcessId=$($p.Id)" -ErrorAction SilentlyContinue).ParentProcessId
          $parent = if ($parentId) { (Get-Process -Id $parentId -ErrorAction SilentlyContinue).ProcessName } else { $null }
          $parentPath = if ($parentId) { (Get-Process -Id $parentId -ErrorAction SilentlyContinue).Path } else { $null }
          $integrity = [DogfoodWindows]::Integrity($p.Id)
          $session = [DogfoodWindows]::LogonSession($p.Id)
          $way =
            if ($parentPath -and $parentPath.StartsWith($dir, [StringComparison]::OrdinalIgnoreCase)) { "child of $parent" }
            elseif ($integrity -eq 'High' -or $integrity -eq 'System') { 'elevated (not lowered)' }
            elseif ($shellHigh -and $session -ge 0 -and $session -eq $self) { 'RestrictedToken (shell at High)' }
            elseif ($shellHigh) { 'unknown (shell at High)' }
            elseif ($session -ge 0 -and $session -eq $shellSession -and $parent -eq 'explorer') { 'ShellParent' }
            elseif ($session -ge 0 -and $session -eq $shellSession) { 'ShellToken' }
            elseif ($session -ge 0 -and $session -eq $self) { 'RestrictedToken' }
            else { 'unknown' }
          $processes[$p.Id] = [pscustomobject]@{ name = $p.ProcessName; integrity = $integrity; parent = "$parent ($parentId)"; way = $way; shell = "explorer $shell $shellIntegrity" }
        }
        if ($running) {
          $ids = [Collections.Generic.HashSet[int]]::new()
          foreach ($p in $running) { [void]$ids.Add($p.Id) }
          foreach ($w in [DogfoodWindows]::Windows($ids)) {
            $key = $w -join '|'
            if ($seen.ContainsKey($key)) { continue }
            $seen[$key] = $true
            $info = $processes[[int]$w[0]]
            [pscustomobject]@{
              time = (Get-Date).ToString('HH:mm:ss.fff'); process = $info.name; pid = $w[0]; integrity = $info.integrity
              way = $info.way; shell = $info.shell; parent = $info.parent; class = $w[1]; title = $w[2]; affinity = $w[3]
            } | Export-Csv $csv -Append -NoTypeInformation -Encoding utf8
          }
        }
      }
      catch { "error: $($_.Exception.Message)" | Out-File (Join-Path (Split-Path $csv) 'watch-errors.txt') -Append }
      Start-Sleep -Milliseconds 250
    }
  }
  # Compiling the native helper takes a moment: wait until the job watches, or a short app run is missed (Run 3).
  $watch = [Diagnostics.Stopwatch]::StartNew()
  while (-not (Test-Path "$stopFile.ready") -and $job.State -eq 'Running' -and $watch.Elapsed.TotalSeconds -lt 30) { Start-Sleep -Milliseconds 200 }
  if (-not (Test-Path "$stopFile.ready")) { Write-Host "::warning::The window watcher is not ready after $([int]$watch.Elapsed.TotalSeconds) s (job $($job.State))." }
  Write-Host "Watching the windows of $env:DOGFOOD_APP_DIR (job $($job.Id))."
  exit 0
}

if ($Stop) {
  $stopFile = Join-Path $work "$Stop.stop"
  $csv = Join-Path $work "$Stop.csv"
  New-Item -ItemType File -Force $stopFile | Out-Null
  $job = Get-Job -Name "watch-$Stop" -ErrorAction SilentlyContinue
  if ($job) { Wait-Job $job -Timeout 10 | Out-Null; Receive-Job $job -ErrorAction SilentlyContinue | Write-Host; Remove-Job $job -Force }
  $errors = Join-Path $work 'watch-errors.txt'
  if (Test-Path $errors) { Write-Host "Watcher errors:"; Get-Content $errors | Select-Object -Unique | Write-Host }
  if (-not (Test-Path $csv)) { Write-Host "No app windows were seen ($Stop)."; exit 0 }

  $rows = @(Import-Csv $csv)
  if ($env:OUT) { Copy-Item $csv (Join-Path $env:OUT "windows-$Stop.csv") -Force }
  Write-Host "Windows of the app folder seen during $Stop ($($rows.Count)):"
  $rows | Format-Table time, process, pid, integrity, way, shell, parent, affinity, class, title -AutoSize -Wrap | Out-String -Width 250 | Write-Host

  $admin = @($rows | Where-Object { $_.title -match '\[Administrator\]' })
  $titled = @($rows | Where-Object { $_.title })
  $ways = ($rows | ForEach-Object { "$($_.process): $($_.way), $($_.integrity)" } | Select-Object -Unique) -join '; '
  $affinities = ($rows | Where-Object { $_.affinity -ne '0x0' } | ForEach-Object { "$($_.process) `"$($_.title)`" $($_.affinity)" } | Select-Object -Unique) -join '; '
  $shells = ($rows | ForEach-Object { $_.shell } | Where-Object { $_ } | Select-Object -Unique) -join ', '
  $summary = "$Stop`: $($titled.Count) titled windows, $($admin.Count) with `"[Administrator]`". Launch (watcher's reading): $ways; shell: $(if ($shells) { $shells } else { 'not recorded' }). Display affinity set: $(if ($affinities) { $affinities } else { 'none' })."
  Write-Host $summary
  if ($admin) { Write-Host "::warning::$($admin.Count) window title(s) say [Administrator] during $Stop`: $(($admin.title | Select-Object -Unique) -join ' | ')" }
  if ($env:GITHUB_STEP_SUMMARY) { "`n$summary`n" >> $env:GITHUB_STEP_SUMMARY }
  exit 0
}

throw 'Use -Start <name> or -Stop <name>.'
