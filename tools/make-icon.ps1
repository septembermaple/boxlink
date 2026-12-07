# Generate BoxLink app icon: gradient rounded background + white chain-link capsules (transparent gap)
# Usage: powershell -File tools\make-icon.ps1 [output path]
param(
    [string]$Out = "C:\Users\a\Documents\Trae-CN\temp_20261202_01\src\BoxLink\Assets\app.ico"
)
Add-Type -AssemblyName System.Drawing

function New-Capsule([single]$w, [single]$h, [single]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $p.AddArc(0, 0, $d, $d, 180, 90)              # top-left
    $p.AddArc($w - $d, 0, $d, $d, 270, 90)        # top-right
    $p.AddArc($w - $d, $h - $d, $d, $d, 0, 90)    # bottom-right
    $p.AddArc(0, $h - $d, $d, $d, 90, 90)         # bottom-left
    $p.CloseFigure()
    return $p
}

function New-Master([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $s = $size / 256.0

    # rounded background, blue-cyan gradient (135 deg)
    $radius = 60 * $s
    $bg = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $radius * 2
    $bg.AddArc(0, 0, $d, $d, 180, 90)
    $bg.AddArc($size - $d, 0, $d, $d, 270, 90)
    $bg.AddArc($size - $d, $size - $d, $d, $d, 0, 90)
    $bg.AddArc(0, $size - $d, $d, $d, 90, 90)
    $bg.CloseFigure()
    $rect = New-Object System.Drawing.Rectangle(0, 0, $size, $size)
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        $rect,
        [System.Drawing.Color]::FromArgb(255, 37, 99, 235),
        [System.Drawing.Color]::FromArgb(255, 14, 165, 233),
        45.0)
    $g.FillPath($brush, $bg)

    # two interlocked white outline rings (chain-link), rotated -45 deg
    $stroke = 22 * $s
    $pen = New-Object System.Drawing.Pen([System.Drawing.Brushes]::White, $stroke)
    $pen.LineJoin = 'Round'
    $rw = 150 * $s; $rh = 84 * $s
    foreach ($c in @(@(86, 170), @(170, 86))) {
        $cx = $c[0] * $s; $cy = $c[1] * $s
        $ring = New-Capsule $rw $rh ($rh / 2)
        $g.TranslateTransform($cx, $cy)
        $g.RotateTransform(-45)
        $g.TranslateTransform(-$rw / 2, -$rh / 2)
        $g.DrawPath($pen, $ring)
        $g.ResetTransform()
    }
    $pen.Dispose()
    $g.Dispose()
    return $bmp
}

$sizes = 256, 64, 48, 32, 24, 16
$master = New-Master 256
$pms = @{}
foreach ($sz in $sizes) {
    $b = New-Object System.Drawing.Bitmap($sz, $sz)
    $g = [System.Drawing.Graphics]::FromImage($b)
    $g.InterpolationMode = 'HighQualityBicubic'
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.DrawImage($master, (New-Object System.Drawing.Rectangle(0, 0, $sz, $sz)))
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pms[$sz] = $ms.ToArray()
    $b.Dispose()
}

# ICO container: 6-byte header + 16-byte dir entry per image + PNG payloads
$outDir = Split-Path $Out -Parent
if (-not (Test-Path $outDir)) { New-Item -ItemType Directory -Path $outDir | Out-Null }
$fs = [System.IO.File]::Create($Out)
$bw = New-Object System.IO.BinaryWriter($fs)
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
foreach ($sz in $sizes) {
    $data = $pms[$sz]
    $bw.Write([byte]($(if ($sz -ge 256) { 0 } else { $sz })))
    $bw.Write([byte]($(if ($sz -ge 256) { 0 } else { $sz })))
    $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$data.Length); $bw.Write([uint32]$offset)
    $offset += $data.Length
}
foreach ($sz in $sizes) { $bw.Write($pms[$sz]) }
$bw.Flush(); $bw.Close(); $fs.Close()
$master.Dispose()
Write-Host ("icon OK: {0} ({1:N0} bytes)" -f $Out, (Get-Item $Out).Length)
