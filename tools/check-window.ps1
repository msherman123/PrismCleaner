# Works through the real app window on a made-up PC (tools\make-test-pc.ps1) and saves a picture of each page.
# Needs a Debug build: the released app ignores PRISM_FAKE_ROOT, so this must never be pointed at one.
param([Parameter(Mandatory)][string]$Root, [Parameter(Mandatory)][string]$Out)
$Exe = "$PSScriptRoot\..\src\PrismCleaner.App\bin\Debug\net10.0-windows\PrismCleaner.exe"
if (-not (Test-Path "$Root\apps.txt")) { throw 'That is not a made-up PC.' }
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class Win { [StructLayout(LayoutKind.Sequential)] public struct R { public int L, T, Rt, B; }
 [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr dc, uint f);
 [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out R r);
 [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
 [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int w, int t, uint f); }
'@
[void][Win]::SetProcessDPIAware(); [void](New-Item -ItemType Directory -Force $Out)
$env:PRISM_FAKE_ROOT = $Root
$p = Start-Process $Exe -PassThru
$AE = [Windows.Automation.AutomationElement]; $Tree = [Windows.Automation.TreeScope]; $CT = [Windows.Automation.ControlType]
for ($i = 0; $i -lt 60 -and $p.MainWindowHandle -eq [IntPtr]::Zero; $i++) { Start-Sleep -Milliseconds 200; $p.Refresh() }
$h = $p.MainWindowHandle; $w = $AE::FromHandle($h); $script:bad = 0; $script:shot = 0
function Find-Named($n, $type) {
    $c = New-Object Windows.Automation.AndCondition (New-Object Windows.Automation.PropertyCondition $AE::NameProperty, $n), (New-Object Windows.Automation.PropertyCondition $AE::ControlTypeProperty, $type), (New-Object Windows.Automation.PropertyCondition $AE::IsOffscreenProperty, $false)
    $w.FindFirst($Tree::Descendants, $c)
}
function Wait-Named($n, $type, $sec = 15) { $t = [Diagnostics.Stopwatch]::StartNew(); while ($t.Elapsed.TotalSeconds -lt $sec) { $e = Find-Named $n $type; if ($e) { return $e }; if ($p.HasExited) { throw "The app closed by itself while waiting for '$n'" }; Start-Sleep -Milliseconds 100 } }
function Save-Shot($n) {
    Start-Sleep -Milliseconds 350; $script:shot++; $r = New-Object Win+R; [void][Win]::GetWindowRect($h, [ref]$r)
    $b = New-Object Drawing.Bitmap ($r.Rt - $r.L), ($r.B - $r.T); $g = [Drawing.Graphics]::FromImage($b); $dc = $g.GetHdc(); [void][Win]::PrintWindow($h, $dc, 2); $g.ReleaseHdc($dc); $b.Save(("$Out\{0:00}-$n.png" -f $script:shot)); $g.Dispose(); $b.Dispose()
}
function Check($what, $ok) { if ($ok) { "ok    $what" } else { "WRONG $what"; $script:bad++ } }
function Open-Item($n) { $e = Wait-Named $n $CT::ListItem 5; if (-not $e) { Check "'$n' can be opened" $false; return }; $e.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select(); Start-Sleep -Milliseconds 250 }
function Push-Button($n, $sec = 15) { $b = Wait-Named $n $CT::Button $sec; if (-not $b) { Check "button '$n'" $false; Save-Shot "missing"; return }; $b.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep -Milliseconds 150 }
function Set-Tick($n) { $b = Wait-Named $n $CT::CheckBox 5; if (-not $b) { Check "tick box '$n'" $false; Save-Shot "missing"; return }; $b.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle(); Start-Sleep -Milliseconds 150 }
function Get-Tick($n) { $b = Wait-Named $n $CT::CheckBox 5; if ($b) { "$($b.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Current.ToggleState)" } }
function On-Pc($path) { Test-Path -LiteralPath "$Root\$path" }
$dl = 'Users\me\Downloads'
try {
    Push-Button 'Scan'; Check 'scan finishes' (Wait-Named 'Scan again' $CT::Button 60); Save-Shot 'smart'
    # Cleanup
    Open-Item 'Cleanup'; Save-Shot 'cleanup'
    Push-Button 'Check Windows files too'; Start-Sleep 1; Save-Shot 'cleanup-windows'
    Push-Button 'Clean'; Save-Shot 'clean-ask'; Push-Button 'Cancel'; Check 'Cancel removes nothing' (On-Pc 'Users\me\AppData\Local\Temp\setup-1.tmp')
    Push-Button 'Clean'; Start-Sleep -Milliseconds 300; $yes = $w.FindAll($Tree::Descendants, (New-Object Windows.Automation.PropertyCondition $AE::NameProperty, 'Clean')) | Where-Object { -not $_.Current.IsOffscreen -and $_.Current.ControlType -eq $CT::Button } | Select-Object -Last 1
    $yes.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke(); $done = Wait-Named 'Done' $CT::Button; Save-Shot 'clean-done'; if ($done) { Push-Button 'Done' }
    Check 'old temp files are gone' (-not (On-Pc 'Users\me\AppData\Local\Temp\setup-1.tmp')); Check 'new temp file stays' (On-Pc 'Users\me\AppData\Local\Temp\just-now.tmp')
    Check 'mail attachment stays, it was not ticked' (On-Pc 'Users\me\AppData\Local\Microsoft\Olk\Attachments\invoice.pdf'); Check 'Windows temp is clean' (-not (On-Pc 'Windows\Temp\service.log'))
    Open-Item 'My Files'; Open-Item 'Downloads'; Check 'cleaned files leave the other lists' (-not (Find-Named 'film.mkv.crdownload' $CT::CheckBox)); Open-Item 'Large files'
    # Files
    Open-Item 'My Files'; Save-Shot 'large'; Check 'large file starts unticked' ((Get-Tick 'holiday-raw.mp4') -eq 'Off')
    Set-Tick 'holiday-raw.mp4'; Push-Button 'Remove'; Save-Shot 'too-big'; Push-Button 'Cancel'; Check 'Cancel keeps the large file' (On-Pc 'Users\me\Videos\holiday-raw.mp4')
    Open-Item 'Downloads'; Set-Tick 'printer-setup.exe'; Push-Button 'Remove'; Save-Shot 'bin-ask'; Push-Button 'Move to Recycle Bin'; Push-Button 'Done'
    Check 'download went to the bin' (-not (On-Pc "$dl\printer-setup.exe")); Check 'its neighbour stays' (On-Pc "$dl\notes.zip")
    Open-Item 'Duplicates'; Push-Button 'Find duplicates'; [void](Wait-Named 'Remove' $CT::Button); Save-Shot 'duplicates'
    Open-Item 'Similar photos'; Push-Button 'Find similar photos'; [void](Wait-Named 'Remove' $CT::Button); Save-Shot 'photos'
    foreach ($t in 'Screenshots', 'AI models', 'Cloud') { Open-Item $t; Save-Shot $t }
    # Apps
    Open-Item 'Applications'; Save-Shot 'unused'; Open-Item 'All apps'; Push-Button 'Uninstall: Old Player'; Push-Button 'Uninstall'; $r = Wait-Named 'Review leftovers' $CT::Button; Save-Shot 'uninstalled'; if ($r) { Push-Button 'Review leftovers' }
    Save-Shot 'leftovers'; Check 'leftover starts unticked' ((Get-Tick 'Old Player') -eq 'Off'); Open-Item 'Updates'; Push-Button 'Check for updates'; [void](Wait-Named 'Update' $CT::Button); Save-Shot 'updates'
    # Map, protection, performance
    Open-Item 'Storage Map'; Save-Shot 'map'; Push-Button 'Open: Users'; Push-Button 'Open: me'; Save-Shot 'map-inside'; Push-Button 'Up one folder'
    Open-Item 'Protection'; [void](Wait-Named 'Scan now: Quick scan' $CT::Button); Save-Shot 'protection'; Open-Item 'Browser extensions'; Save-Shot 'extensions'
    Open-Item 'Performance'; Save-Shot 'startup'; Push-Button 'Turn off: Chat'; Check 'startup app turned off' (Wait-Named 'Turn on: Chat' $CT::Button 5); Open-Item 'Memory'; Save-Shot 'memory'; Open-Item 'Maintenance'; Save-Shot 'maintenance'
    # History
    Open-Item 'History'; Save-Shot 'history'; Push-Button 'Show files: Cleanup'; Save-Shot 'show-files'; Push-Button 'Close'; Push-Button 'Restore: Downloads'; Push-Button 'Done'; Check 'restore brings it back' (On-Pc "$dl\printer-setup.exe")
    # A copy that changed after the search must be left alone
    Open-Item 'My Files'; Open-Item 'Duplicates'; Set-Tick 'report (1).pdf'; [IO.File]::AppendAllText("$Root\Users\me\Documents\report.pdf", 'edited'); Push-Button 'Remove'; Save-Shot 'duplicate-changed'; Push-Button 'Done'; Check 'duplicate stays when its twin changed' (On-Pc 'Users\me\Documents\Copies\report (1).pdf'); Open-Item 'History'
    foreach ($t in 'Tracked', 'Apps', 'Scans') { Open-Item $t; Save-Shot "history-$t" }
    Open-Item 'Settings'; Save-Shot 'settings'
    Open-Item 'Smart Scan'; Push-Button 'Scan again'; Check 'second scan finishes' (Wait-Named 'Scan again' $CT::Button 60); Save-Shot 'smart-again'
    [void][Win]::SetWindowPos($h, 0, 0, 0, 760, 620, 0x16); Open-Item 'My Files'; Save-Shot 'narrow'
} catch { "WRONG $_"; $script:bad++ }
finally {
    if ($p.HasExited) { "WRONG the app closed by itself, exit code $($p.ExitCode)"; $script:bad++ } else { [void]$p.CloseMainWindow(); if ($p.WaitForExit(5000)) { "ok    closes cleanly" } else { Stop-Process -Id $p.Id; 'WRONG had to force close'; $script:bad++ } }
    "$script:bad problems, $script:shot pictures"
}
