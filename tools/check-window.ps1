# Drives the real app through its accessibility names and saves a picture of each page. Uses its own data folder.
param([string]$Exe, [string]$Out, [string]$Data)
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class Win { [StructLayout(LayoutKind.Sequential)] public struct R { public int L, T, Rt, B; }
 [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr dc, uint f);
 [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out R r);
 [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
 [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int w, int t, uint f); }
'@
[void][Win]::SetProcessDPIAware()
$env:PRISM_DATA_DIR = $Data
$p = Start-Process $Exe -PassThru
$AE = [Windows.Automation.AutomationElement]; $Tree = [Windows.Automation.TreeScope]
for ($i = 0; $i -lt 60 -and $p.MainWindowHandle -eq [IntPtr]::Zero; $i++) { Start-Sleep -Milliseconds 200; $p.Refresh() }
$h = $p.MainWindowHandle; $w = $AE::FromHandle($h)
function Find-Named($n, $type) {
    $c = New-Object Windows.Automation.AndCondition (New-Object Windows.Automation.PropertyCondition $AE::NameProperty, $n), (New-Object Windows.Automation.PropertyCondition $AE::ControlTypeProperty, $type), (New-Object Windows.Automation.PropertyCondition $AE::IsOffscreenProperty, $false)
    $w.FindFirst($Tree::Descendants, $c)
}
function Save-Shot($n) {
    Start-Sleep -Milliseconds 450; $r = New-Object Win+R; [void][Win]::GetWindowRect($h, [ref]$r)
    $b = New-Object Drawing.Bitmap ($r.Rt - $r.L), ($r.B - $r.T); $g = [Drawing.Graphics]::FromImage($b); $dc = $g.GetHdc(); [void][Win]::PrintWindow($h, $dc, 2); $g.ReleaseHdc($dc); $b.Save("$Out\$n.png"); $g.Dispose(); $b.Dispose()
}
function Open-Section($n) { (Find-Named $n ([Windows.Automation.ControlType]::ListItem)).GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select() }
function Push-Button($n) { $b = Find-Named $n ([Windows.Automation.ControlType]::Button); if (-not $b) { "MISSING button: $n"; return }; $b.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke() }
try {
    Save-Shot '1-start'
    Push-Button 'Scan'; Start-Sleep -Milliseconds 1500; Save-Shot '2-scanning'
    Push-Button 'Stop'; Start-Sleep -Milliseconds 800
    if (Find-Named 'Scan' ([Windows.Automation.ControlType]::Button)) { 'Stop works' } else { 'STOP FAILED' }
    Push-Button 'Scan'; $t = [Diagnostics.Stopwatch]::StartNew()
    while ($t.Elapsed.TotalSeconds -lt 60 -and -not (Find-Named 'Scan again' ([Windows.Automation.ControlType]::Button))) { Start-Sleep -Milliseconds 500 }
    "Scan in window: $([int]$t.Elapsed.TotalSeconds) s, memory $([int]((Get-Process -Id $p.Id).WorkingSet64/1MB)) MB"
    Save-Shot '3-smart'
    Push-Button 'Review'; Save-Shot '4-cleanup'
    $c = Find-Named 'Clean' ([Windows.Automation.ControlType]::Button); "Clean button enabled: $($c.Current.IsEnabled)"
    Push-Button 'Show files in Graphics and shader caches'; Save-Shot '5-files'; Push-Button 'Close'
    foreach ($s in 'Applications', 'History', 'Settings') { Open-Section $s; Save-Shot "6-$s" }
    [void][Win]::SetWindowPos($h, 0, 0, 0, 760, 620, 0x16); Open-Section 'Cleanup'; Save-Shot '7-narrow'
    if ($p.HasExited) { 'APP CLOSED BY ITSELF' }
} finally { if (-not $p.HasExited) { [void]$p.CloseMainWindow(); if (-not $p.WaitForExit(5000)) { Stop-Process -Id $p.Id; 'Had to force close' } else { "Closed cleanly, exit code $($p.ExitCode)" } } }
