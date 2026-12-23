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
# Long lists only build what is on screen, so this also scrolls to look for something
function Get-Scrollers { $w.FindAll($Tree::Descendants, (New-Object Windows.Automation.PropertyCondition ([Windows.Automation.ScrollPattern]::VerticallyScrollableProperty), $true)) | Where-Object { -not $_.Current.IsOffscreen } | ForEach-Object { $_.GetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern) } }
function Find-Down($n, $type, $sec = 15) {
    $t2 = [Diagnostics.Stopwatch]::StartNew()
    do {
        $e = Wait-Named $n $type 1.5; if ($e) { return $e }
        foreach ($s in @(Get-Scrollers)) { $step = [Math]::Max(3, $s.Current.VerticalViewSize * .6); for ($v = 0; $v -lt 100 + $step; $v += $step) { try { $s.SetScrollPercent(-1, [Math]::Min(100, $v)) } catch { break }; Start-Sleep -Milliseconds 80; $e = Find-Named $n $type; if ($e) { return $e } } }
    } while ($t2.Elapsed.TotalSeconds -lt $sec)
}
function Save-Shot($n) {
    Start-Sleep -Milliseconds 350; $script:shot++; $r = New-Object Win+R; [void][Win]::GetWindowRect($h, [ref]$r)
    $b = New-Object Drawing.Bitmap ($r.Rt - $r.L), ($r.B - $r.T); $g = [Drawing.Graphics]::FromImage($b); $dc = $g.GetHdc(); [void][Win]::PrintWindow($h, $dc, 2); $g.ReleaseHdc($dc); $b.Save(("$Out\{0:00}-$n.png" -f $script:shot)); $g.Dispose(); $b.Dispose()
}
function Check($what, $ok) { if ($ok) { "ok    $what" } else { "WRONG $what"; $script:bad++ } }
function Open-Item($n) { $e = Wait-Named $n $CT::ListItem 5; if (-not $e) { Check "'$n' can be opened" $false; return }; $e.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select(); Start-Sleep -Milliseconds 250 }
function Push-Button($n, $sec = 15) { $b = Find-Down $n $CT::Button $sec; if (-not $b) { Check "button '$n'" $false; Save-Shot "missing"; return }; Test-Mouse $n $b; $b.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep -Milliseconds 150 }
# Pressing through accessibility skips the mouse, so this checks that nothing invisible lies on top of the button
function Test-Mouse($n, $b) {
    [void][Win]::SetWindowPos($h, [IntPtr](-1), 0, 0, 0, 0, 0x13)
    for ($try = 0; $try -lt 10; $try++) {
        $r = $b.Current.BoundingRectangle; $e = $AE::FromPoint((New-Object Windows.Point ($r.X + $r.Width / 2), ($r.Y + $r.Height / 2)))
        for ($i = 0; $e -and $i -lt 4; $i++) { if ($AE::Equals($e, $b)) { return }; $e = [Windows.Automation.TreeWalker]::RawViewWalker.GetParent($e) }
        # It may still be drawing, or be half hidden at the edge of a list
        Start-Sleep -Milliseconds 100; if ($try -gt 2) { foreach ($s in @(Get-Scrollers)) { try { $s.Scroll([Windows.Automation.ScrollAmount]::NoAmount, [Windows.Automation.ScrollAmount]::SmallIncrement) } catch { } } }
    }
    Check "the mouse reaches '$n'" $false
}
function Set-Tick($n) { $b = Find-Down $n $CT::CheckBox 5; if (-not $b) { Check "tick box '$n'" $false; Save-Shot "missing"; return }; $b.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle(); Start-Sleep -Milliseconds 150 }
function Get-Tick($n) { $b = Find-Down $n $CT::CheckBox 5; if ($b) { "$($b.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Current.ToggleState)" } }
function On-Pc($path) { Test-Path -LiteralPath "$Root\$path" }
function Press-Dialog($n) { $all = $w.FindAll($Tree::Descendants, (New-Object Windows.Automation.PropertyCondition $AE::NameProperty, $n)) | Where-Object { -not $_.Current.IsOffscreen -and $_.Current.ControlType -eq $CT::Button }; ($all | Select-Object -Last 1).GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep -Milliseconds 150 }
function Push-Menu($button, $item) { Push-Button $button; $c = New-Object Windows.Automation.AndCondition (New-Object Windows.Automation.PropertyCondition $AE::NameProperty, $item), (New-Object Windows.Automation.PropertyCondition $AE::ProcessIdProperty, $p.Id); $m = $AE::RootElement.FindFirst($Tree::Children, (New-Object Windows.Automation.PropertyCondition $AE::ProcessIdProperty, $p.Id)); for ($i = 0; $i -lt 20; $i++) { $x = $w.FindFirst($Tree::Descendants, $c); if (-not $x) { $x = $AE::RootElement.FindFirst($Tree::Children, (New-Object Windows.Automation.AndCondition (New-Object Windows.Automation.PropertyCondition $AE::ProcessIdProperty, $p.Id), (New-Object Windows.Automation.PropertyCondition $AE::ClassNameProperty, 'Popup'))); if ($x) { $x = $x.FindFirst($Tree::Descendants, $c) } }; if ($x) { break }; Start-Sleep -Milliseconds 100 }; if (-not $x) { Check "menu '$item'" $false; return }; $x.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep -Milliseconds 200 }
$dl = 'Users\me\Downloads'; $start = 'Users\me\AppData\Roaming\Microsoft\Windows\Start Menu\Programs'
try {
    [IO.File]::WriteAllText("$Root\hold-scan.txt", ''); Push-Button 'Scan'; Save-Shot 'scanning'; Check 'the picture is really taken during a scan' (-not (Find-Named 'Scan again' $CT::Button)); Remove-Item "$Root\hold-scan.txt"; $b = [Drawing.Bitmap]::FromFile((Get-ChildItem $Out -Filter '*-scanning.png').FullName); $c = $b.GetPixel(12, [int]($b.Height * .75)); $b.Dispose(); Check 'menu stays dark during a scan' ($c.GetBrightness() -lt .4); Check 'scan finishes' (Wait-Named 'Scan again' $CT::Button 60); Save-Shot 'smart'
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
    Open-Item 'Drivers'; Push-Button 'Check for drivers'; [void](Wait-Named 'Install' $CT::Button); Save-Shot 'drivers'
    Open-Item 'Broken entries'; Save-Shot 'broken'
    foreach ($x in 'Gone App', 'Gone Helper', 'GoneSync service', 'Gone Updater') { Set-Tick $x }
    Push-Button 'Remove'; Save-Shot 'broken-ask'; Press-Dialog 'Remove'; Push-Button 'Done'
    Check 'dead shortcut is gone, the good one stays' (-not (On-Pc "$start\Gone App.lnk") -and (On-Pc "$start\Photo Tool.lnk")); Check 'dead task is gone' (-not (On-Pc 'Windows\System32\Tasks\Gone Updater'))
    # Moving an app: uninstall, install elsewhere, settings kept
    Open-Item 'All apps'; Save-Shot 'all-apps'; Push-Menu 'More for Photo Tool' 'Move to another drive'; [void](Wait-Named 'Back up and reinstall' $CT::Button); Save-Shot 'move-ask'; Push-Button 'Back up and reinstall'; [void](Wait-Named 'Done' $CT::Button); Save-Shot 'move-done'; Push-Button 'Done'
    Check 'app is in the new place' (On-Pc 'D\Photo Tool\photo.exe'); Check 'settings are still there' (On-Pc 'Users\me\AppData\Roaming\Photo Tool\settings.json'); Check 'settings backup was made' (Get-ChildItem "$Root\Users\me\AppData\Local\PrismCleaner\backups" -Recurse -Filter settings.json)
    # Old drivers and Windows
    Open-Item 'Cleanup'; Open-Item 'Drivers and old Windows'; Push-Button 'Check, with permission'; Set-Tick 'sound.inf'; Save-Shot 'system'; Push-Button 'Remove'; Save-Shot 'system-ask'; Push-Button 'Delete for good'; Push-Button 'Done'
    # Map, protection, performance
    Open-Item 'Storage Map'; Save-Shot 'map'; Push-Button 'Open: Users'; Push-Button 'Open: me'; Save-Shot 'map-inside'; Push-Button 'Up one folder'
    Open-Item 'Protection'; [void](Wait-Named 'Scan now: Quick scan' $CT::Button); Save-Shot 'protection'; Open-Item 'Takeover checks'; Save-Shot 'checks'; Open-Item 'App permissions'; Save-Shot 'permissions'; Open-Item 'Browser extensions'; Save-Shot 'extensions'
    Open-Item 'Performance'; Save-Shot 'startup'; Push-Button 'Turn off: Chat'; Check 'startup app turned off' (Wait-Named 'Turn on: Chat' $CT::Button 5); Open-Item 'Services'; Save-Shot 'services'; Push-Button 'Start only when needed: PhotoSync service'; Push-Button 'Change it'; Check 'service switched' (Wait-Named 'Start with Windows: PhotoSync service' $CT::Button 5); Open-Item 'Memory'; Save-Shot 'memory'; Open-Item 'Maintenance'; Save-Shot 'maintenance'
    # History
    Open-Item 'History'; Save-Shot 'history'; Push-Button 'Show files: Cleanup'; Save-Shot 'show-files'; Push-Button 'Close'; Push-Button 'Put back: Shortcut: Gone App'; Push-Button 'Done'; Check 'shortcut can be put back' (On-Pc "$start\Gone App.lnk"); Push-Button 'Restore: Downloads'; Push-Button 'Done'; Check 'restore brings it back' (On-Pc "$dl\printer-setup.exe")
    # A copy that changed after the search must be left alone
    Open-Item 'My Files'; Open-Item 'Duplicates'; Set-Tick 'report (1).pdf'; [IO.File]::AppendAllText("$Root\Users\me\Documents\report.pdf", 'edited'); Push-Button 'Remove'; Save-Shot 'duplicate-changed'; Push-Button 'Done'; Check 'duplicate stays when its twin changed' (On-Pc 'Users\me\Documents\Copies\report (1).pdf'); Open-Item 'History'
    foreach ($t in 'Tracked', 'Apps', 'Scans') { Open-Item $t; Save-Shot "history-$t" }
    Open-Item 'Settings'; Save-Shot 'settings'; Check 'automatic scans start off' ((Get-Tick 'Automatic scans') -eq 'Off'); Set-Tick 'Automatic scans'; Set-Tick 'Low space alert'; Save-Shot 'settings-on'
    Check 'starts with Windows once on' ((Get-Content "$Root\starts-with-windows.txt") -eq 'on'); $t = [Diagnostics.Stopwatch]::StartNew(); while (-not (On-Pc 'notices.txt') -and $t.Elapsed.TotalSeconds -lt 12) { Start-Sleep -Milliseconds 200 }; Check 'low space alert arrives' ((Get-Content "$Root\notices.txt" -ErrorAction SilentlyContinue) -like 'X: is low on space*')
    [void]$p.CloseMainWindow(); Start-Sleep -Milliseconds 800; Check 'keeps running by the clock when closed' (-not $p.HasExited)
    # An automatic scan with no window: it tells about growth and removes nothing
    [void](New-Item -ItemType Directory -Force "$Root\Users\me\Videos\Trip"); $f = [IO.File]::Create("$Root\Users\me\Videos\Trip\film.mp4"); $f.SetLength(2GB); $f.Close(); $before = @(Get-ChildItem "$Root\Users\me\AppData\Local\Temp", "$Root\Users\me\Downloads" -Recurse -File).Count
    [IO.File]::WriteAllText("$Root\scan-now.txt", ''); $t = [Diagnostics.Stopwatch]::StartNew(); while (-not ((Get-Content "$Root\notices.txt") -like '*grew by*') -and $t.Elapsed.TotalSeconds -lt 40) { Start-Sleep -Milliseconds 200 }
    Check 'automatic scan tells about growth' ((Get-Content "$Root\notices.txt") -like '*grew by 2*'); Check 'automatic scan removes nothing' ($before -eq @(Get-ChildItem "$Root\Users\me\AppData\Local\Temp", "$Root\Users\me\Downloads" -Recurse -File).Count)
    $again = Start-Process $Exe -PassThru; [void]$again.WaitForExit(8000); $p.Refresh(); for ($i = 0; $i -lt 40 -and $p.MainWindowHandle -eq [IntPtr]::Zero; $i++) { Start-Sleep -Milliseconds 200; $p.Refresh() }
    Check 'starting it again opens the same copy' ($again.HasExited -and $p.MainWindowHandle -ne [IntPtr]::Zero); $script:h = $p.MainWindowHandle; $script:w = $AE::FromHandle($h)
    Check 'the window opens with the automatic scan' (Wait-Named 'Scan again' $CT::Button 5); Save-Shot 'after-automatic'
    Open-Item 'Settings'; Set-Tick 'Automatic scans'; Set-Tick 'Low space alert'; Check 'stops starting with Windows once off' ((Get-Content "$Root\starts-with-windows.txt") -eq 'off')
    Open-Item 'Smart Scan'; Check 'a tool opens straight from Settings' (Wait-Named 'Scan again' $CT::Button 5); Push-Button 'Scan again'; Check 'second scan finishes' (Wait-Named 'Scan again' $CT::Button 60); Save-Shot 'smart-again'
    [void][Win]::SetWindowPos($h, 0, 0, 0, 760, 620, 0x16); Open-Item 'My Files'; Save-Shot 'narrow'; Check 'no error at the end' (-not (Find-Named 'Done' $CT::Button))
} catch { "WRONG $_"; $script:bad++ }
finally {
    if ($p.HasExited) { "WRONG the app closed by itself, exit code $($p.ExitCode)"; $script:bad++ } else { [void]$p.CloseMainWindow(); if ($p.WaitForExit(5000)) { "ok    closes cleanly" } else { Stop-Process -Id $p.Id; 'WRONG had to force close'; $script:bad++ } }
    Remove-Item 'HKCU:\Software\PrismCleanerFake' -Recurse -ErrorAction SilentlyContinue
    "$script:bad problems, $script:shot pictures"
}
