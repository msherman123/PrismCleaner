# Turns assets/prism-cleaner.svg into PNGs and a multi-size .ico. Run again after changing the SVG.
Add-Type -AssemblyName PresentationCore, WindowsBase
$root = Split-Path $PSScriptRoot -Parent
[xml]$svg = Get-Content "$root\assets\prism-cleaner.svg" -Raw
$conv = New-Object Windows.Media.BrushConverter
function New-Png([int]$size) {
    $v = New-Object Windows.Media.DrawingVisual
    $dc = $v.RenderOpen()
    $dc.PushTransform((New-Object Windows.Media.ScaleTransform ($size / 256), ($size / 256)))
    $s = $svg.svg.defs.linearGradient.stop
    $grad = New-Object Windows.Media.LinearGradientBrush ([Windows.Media.ColorConverter]::ConvertFromString($s[0].'stop-color')), ([Windows.Media.ColorConverter]::ConvertFromString($s[1].'stop-color')), (New-Object Windows.Point 0, 0), (New-Object Windows.Point 1, 1)
    # At small sizes the background fills the whole square so the ring stays as large as possible
    if ($size -le 24) { $dc.DrawRoundedRectangle($grad, $null, (New-Object Windows.Rect 0, 0, 256, 256), 58, 58); $dc.PushTransform((New-Object Windows.Media.ScaleTransform 1.1, 1.1, 128, 128)) }
    else { $dc.DrawRoundedRectangle($grad, $null, (New-Object Windows.Rect 8, 8, 240, 240), 58, 58) }
    foreach ($p in $svg.svg.path) {
        $g = [Windows.Media.Geometry]::Parse($p.d)
        if ($p.fill -eq 'none') { $dc.DrawGeometry($null, (New-Object Windows.Media.Pen $conv.ConvertFromString($p.stroke), ([double]$p.'stroke-width')), $g) }
        else { $dc.DrawGeometry($conv.ConvertFromString($p.fill), $null, $g) }
    }
    $dc.Close()
    $b = New-Object Windows.Media.Imaging.RenderTargetBitmap $size, $size, 96, 96, ([Windows.Media.PixelFormats]::Pbgra32)
    $b.Render($v)
    $e = New-Object Windows.Media.Imaging.PngBitmapEncoder
    $e.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($b))
    $m = New-Object IO.MemoryStream; $e.Save($m)
    , $m.ToArray()
}
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$png = @{}; foreach ($z in $sizes) { $png[$z] = New-Png $z }
$out = New-Object IO.MemoryStream; $w = New-Object IO.BinaryWriter $out
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$off = 6 + 16 * $sizes.Count
foreach ($z in $sizes) {
    $d = [byte]($z % 256); $w.Write($d); $w.Write($d); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$png[$z].Length); $w.Write([uint32]$off); $off += $png[$z].Length
}
foreach ($z in $sizes) { $w.Write($png[$z]) }
[IO.File]::WriteAllBytes("$root\assets\prism-cleaner.ico", $out.ToArray())
[IO.File]::WriteAllBytes("$root\assets\prism-cleaner-256.png", $png[256])
"Icon written: $($sizes -join ', ') px, $($out.Length) bytes"
