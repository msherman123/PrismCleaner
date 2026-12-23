# Builds a made-up PC inside one new folder, for trying the app window without touching the real computer.
param([Parameter(Mandatory)][string]$Root)
$ErrorActionPreference = 'Stop'
if (Test-Path $Root) { throw "$Root already exists. Choose a new folder." }
$old = (Get-Date).AddDays(-400); $me = "$Root\Users\me"
function Add-File($path, $kb, $when = $old, [byte]$seed = 0) {
    $p = "$Root\$path"; [void](New-Item -ItemType Directory -Force (Split-Path $p))
    $s = [IO.File]::Create($p); $s.SetLength($kb * 1KB); $s.WriteByte($seed); $s.Dispose()
    [IO.File]::SetCreationTime($p, $when); [IO.File]::SetLastWriteTime($p, $when); [IO.File]::SetLastAccessTime($p, $when)
}
foreach ($d in 'Windows', 'Program Files', 'Program Files (x86)', 'ProgramData', 'bin', 'Users\me\Desktop', 'Users\me\Documents', 'Users\me\Pictures', 'Users\me\Videos', 'Users\me\OneDrive') { [void](New-Item -ItemType Directory -Force "$Root\$d") }
# Junk
1..40 | ForEach-Object { Add-File "Users\me\AppData\Local\Temp\setup-$_.tmp" 300 }
Add-File 'Users\me\AppData\Local\Temp\just-now.tmp' 300 (Get-Date)
Add-File 'Users\me\AppData\Local\CrashDumps\old.dmp' 4000
Add-File 'Users\me\AppData\Local\D3DSCache\a\cache.bin' 9000
Add-File 'Users\me\Downloads\film.mkv.crdownload' 7000
Add-File 'Users\me\AppData\Local\Microsoft\Olk\Attachments\invoice.pdf' 2000
Add-File 'Windows\Temp\service.log' 3000
# Apps and leftovers
Add-File 'Program Files\Photo Tool\photo.exe' 30000
Add-File 'Program Files\Old Player\player.exe' 25000
Add-File 'Users\me\AppData\Roaming\Old Player\library.db' 6000
Add-File 'Users\me\AppData\Roaming\Zephyrnote\cache.db' 8000
[IO.File]::WriteAllLines("$Root\apps.txt", @('Photo Tool|Acme|Program Files\Photo Tool|30720000', 'Old Player|Initech|Program Files\Old Player|25600000', 'Weather Fun|Contoso||9000000|store', 'Shopping Toolbar|Adco||2000000'))
# Own files
Add-File 'Users\me\Videos\holiday-raw.mp4' 614400
Add-File 'Users\me\Downloads\linux.iso' 112640
Add-File 'Users\me\Downloads\printer-setup.exe' 30000
Add-File 'Users\me\Downloads\notes.zip' 5000
Add-File 'Users\me\Documents\report.pdf' 12000 $old 7
Add-File 'Users\me\Documents\Copies\report (1).pdf' 12000 $old 7
Add-File 'Users\me\Pictures\Screenshots\Screenshot 2024-01-02 101010.png' 900
# Like any real Windows folder, more than 1 GB, so the next scan has something to compare with
[void](New-Item -ItemType Directory -Force "$Root\Windows\WinSxS"); $f = [IO.File]::Create("$Root\Windows\WinSxS\parts.dat"); $f.SetLength(1200MB); $f.Close()
# Things that point nowhere, browser traces and app settings
$shell = New-Object -ComObject WScript.Shell; $menu = "$me\AppData\Roaming\Microsoft\Windows\Start Menu\Programs"; [void](New-Item -ItemType Directory -Force $menu, "$Root\Windows\System32\Tasks", "$Root\Windows\System32\drivers\etc")
foreach ($s in @('Gone App', "$Root\Program Files\Gone\app.exe"), @('Photo Tool', "$Root\Program Files\Photo Tool\photo.exe")) { $l = $shell.CreateShortcut("$menu\$($s[0]).lnk"); $l.TargetPath = $s[1]; $l.Save() }
[IO.File]::WriteAllText("$Root\Windows\System32\Tasks\Gone Updater", "<Task><Command>$Root\Program Files\Gone\update.exe</Command></Task>")
[IO.File]::WriteAllText("$Root\Windows\System32\drivers\etc\hosts", "# comment`r`n10.1.2.3 www.example-bank.test")
Add-File 'Users\me\AppData\Local\Google\Chrome\User Data\Default\History' 800
Add-File 'Users\me\AppData\Local\Google\Chrome\User Data\Default\Login Data' 100
Add-File 'Users\me\AppData\Local\Google\Chrome\User Data\Default\Network\Cookies' 400
Add-File 'Users\me\AppData\Roaming\Photo Tool\settings.json' 20
[void](New-Item -ItemType Directory -Force "$me\AppData\Roaming\Mozilla\Firefox\Profiles\a.default")
[IO.File]::WriteAllText("$me\AppData\Roaming\Mozilla\Firefox\Profiles\a.default\extensions.json", '{"addons":[{"type":"extension","location":"app-profile","version":"2.0","path":"","defaultLocale":{"name":"Page Blocker"},"userPermissions":{"origins":["<all_urls>"]}}]}')
Add-Type -AssemblyName System.Drawing
function Add-Photo($name, $size, $flip) {
    $b = New-Object Drawing.Bitmap $size, ([int]($size * .75)); $g = [Drawing.Graphics]::FromImage($b); $r = New-Object Drawing.Rectangle 0, 0, $b.Width, $b.Height
    $f = New-Object Drawing.Drawing2D.LinearGradientBrush $r, ([Drawing.Color]::Navy), ([Drawing.Color]::Gold), $(if ($flip) { 100 } else { 20 }); $g.FillRectangle($f, $r)
    $g.FillEllipse([Drawing.Brushes]::White, [int]($size * .15), [int]($size * .1), [int]($size * .3), [int]($size * .3)); $g.FillRectangle([Drawing.Brushes]::DarkGreen, [int]($size * .5), [int]($size * .4), [int]($size * .35), [int]($size * .3))
    if ($flip) { $b.RotateFlip('Rotate90FlipX') }
    $p = "$me\Pictures\Trip\$name"; [void](New-Item -ItemType Directory -Force (Split-Path $p)); $b.Save($p, [Drawing.Imaging.ImageFormat]::Jpeg); $g.Dispose(); $b.Dispose(); [IO.File]::SetLastWriteTime($p, $old); [IO.File]::SetCreationTime($p, $old)
}
Add-Photo 'beach.jpg' 1600 $false; Add-Photo 'beach-small.jpg' 1200 $false; Add-Photo 'tower.jpg' 1400 $true
