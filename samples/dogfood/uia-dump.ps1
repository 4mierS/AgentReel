<#
  Dogfooding helper (D2): starts an app, optionally clicks a path of elements by name (menus, buttons), and prints the
  UI Automation tree of every window of its process after each click, so a CI log shows what Glasstake's locators see.
  Windows PowerShell 5.1 (UIAutomationClient). Runs third-party binaries only; reads nothing of their source.

  .\uia-dump.ps1 -Exe C:\apps\npp\notepad++.exe -Arguments '-nosession' -Clicks 'View','Word wrap' -Depth 12
#>
param(
  [Parameter(Mandatory)] [string] $Exe,
  [string] $Arguments = '',
  [string[]] $Clicks = @(),
  [int] $Depth = 14,
  [int] $MaxLines = 700,
  [int] $StartupMs = 4000
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

$source = @"
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
public static class DumpNative {
  public delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc proc, IntPtr lParam);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder name, int count);
  public static List<IntPtr> Windows(uint pid) {
    var list = new List<IntPtr>();
    EnumWindows((h, l) => { uint p; GetWindowThreadProcessId(h, out p); if (p == pid && IsWindowVisible(h)) list.Add(h); return true; }, IntPtr.Zero);
    return list;
  }
  public static string Class(IntPtr hwnd) { var b = new System.Text.StringBuilder(256); GetClassName(hwnd, b, 256); return b.ToString(); }
}
"@
Add-Type -TypeDefinition $source

$walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
$script:lines = 0

function Describe($element) {
  $c = $element.Current
  $type = $c.ControlType.ProgrammaticName -replace 'ControlType\.', ''
  $r = $c.BoundingRectangle
  $rect = if ($r.IsEmpty) { 'empty' } else { '{0},{1} {2}x{3}' -f [int]$r.X, [int]$r.Y, [int]$r.Width, [int]$r.Height }
  $patterns = ($element.GetSupportedPatterns() | ForEach-Object { $_.ProgrammaticName -replace 'PatternIdentifiers\.Pattern', '' }) -join ','
  return '{0} "{1}" #{2} ({3}) [{4}] {{{5}}}{6}' -f $type, $c.Name, $c.AutomationId, $c.ClassName, $rect, $patterns, $(if ($c.IsOffscreen) { ' offscreen' } else { '' })
}

function Walk($element, [int] $level) {
  if ($level -gt $Depth -or $script:lines -ge $MaxLines) { return }
  $child = $null
  try { $child = $walker.GetFirstChild($element) } catch { return }
  while ($child -ne $null -and $script:lines -lt $MaxLines) {
    try { Write-Host ((' ' * (2 * $level)) + (Describe $child)) } catch { Write-Host ((' ' * (2 * $level)) + '(gone)') }
    $script:lines++
    Walk $child ($level + 1)
    try { $child = $walker.GetNextSibling($child) } catch { $child = $null }
  }
}

function Dump([string] $label) {
  $script:lines = 0
  Write-Host "===== UIA tree $label ====="
  foreach ($hwnd in [DumpNative]::Windows([uint32]$process.Id)) {
    try {
      $window = [System.Windows.Automation.AutomationElement]::FromHandle($hwnd)
      $parent = $walker.GetParent($window)
      $underRoot = $parent -ne $null -and $parent.Equals([System.Windows.Automation.AutomationElement]::RootElement)
      Write-Host ("TOP hwnd=0x{0:X} class={1} underDesktop={2}: {3}" -f $hwnd.ToInt64(), [DumpNative]::Class($hwnd), $underRoot, (Describe $window))
      Walk $window 1
    } catch { Write-Host "TOP hwnd=$hwnd failed: $($_.Exception.Message)" }
  }
}

function Find([string] $name) {
  $condition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $name)
  foreach ($hwnd in [DumpNative]::Windows([uint32]$process.Id)) {
    $window = [System.Windows.Automation.AutomationElement]::FromHandle($hwnd)
    $found = $window.FindFirst([System.Windows.Automation.TreeScope]::Subtree, $condition)
    if ($found -ne $null) { return $found }
  }
  return $null
}

$watch = [System.Diagnostics.Stopwatch]::StartNew()
$process = Start-Process -FilePath $Exe -ArgumentList $Arguments -WorkingDirectory (Split-Path $Exe) -PassThru
while ([DumpNative]::Windows([uint32]$process.Id).Count -eq 0 -and $watch.ElapsedMilliseconds -lt 20000) { Start-Sleep -Milliseconds 100 }
Write-Host "First window after $($watch.ElapsedMilliseconds) ms"
Start-Sleep -Milliseconds $StartupMs

try {
  Dump 'after start'

  foreach ($name in $Clicks) {
    $element = Find $name
    if ($element -eq $null) { Write-Host "CLICK '$name': not found"; break }
    Write-Host "CLICK '$name': $(Describe $element)"
    $pattern = $null
    if ($element.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$pattern)) {
      $pattern.Invoke()
    } elseif ($element.TryGetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern, [ref]$pattern)) {
      $pattern.Expand()
    } elseif ($element.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$pattern)) {
      $pattern.Select()
    } else { Write-Host "  no pattern to click with" }
    Start-Sleep -Milliseconds 1200
    Dump "after clicking '$name'"
  }
}
finally {
  Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
}
