# Generates windows/src/Weave.App/Assets/weave.ico (PNG-compressed entries) and a 512px PNG.
# Run with Windows PowerShell 5.1 (System.Drawing):  powershell -File tools\make-icon.ps1
Add-Type -AssemblyName System.Drawing
$root = Split-Path -Parent $PSScriptRoot
$outDir = Join-Path $root 'windows\src\Weave.App\Assets'
New-Item -ItemType Directory -Force $outDir | Out-Null

function New-WeaveBitmap([int]$size, [System.Drawing.Color]$from, [System.Drawing.Color]$to) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)
    $r = [single]($size * 0.22)
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $s = [single]($size - 1)
    $path.AddArc(0, 0, 2 * $r, 2 * $r, 180, 90)
    $path.AddArc($s - 2 * $r, 0, 2 * $r, 2 * $r, 270, 90)
    $path.AddArc($s - 2 * $r, $s - 2 * $r, 2 * $r, 2 * $r, 0, 90)
    $path.AddArc(0, $s - 2 * $r, 2 * $r, 2 * $r, 90, 90)
    $path.CloseFigure()
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.Point 0, 0), (New-Object System.Drawing.Point $size, $size), $from, $to
    if ($from.R -ne $from.G) {
        # Aurora: violet -> magenta -> coral
        $blend = New-Object System.Drawing.Drawing2D.ColorBlend 3
        $blend.Colors = @($from, [System.Drawing.Color]::FromArgb(255, 192, 76, 253), $to)
        $blend.Positions = @([single]0, [single]0.55, [single]1)
        $brush.InterpolationColors = $blend
    }
    $g.FillPath($brush, $path)
    # Two interlocking rings = two devices woven together.
    $w = [single]([Math]::Max(1.5, $size * 0.085))
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), $w
    $d = [single]($size * 0.40)
    $cy = [single](($size - $d) / 2)
    $g.DrawEllipse($pen, [single]($size * 0.17), $cy, $d, $d)
    $g.DrawEllipse($pen, [single]($size * 0.43), $cy, $d, $d)
    $g.Dispose()
    return $bmp
}

function Write-Ico([string]$name, [System.Drawing.Color]$from, [System.Drawing.Color]$to) {
    $sizes = 16, 24, 32, 48, 64, 256
    $pngs = foreach ($sz in $sizes) {
        $b = New-WeaveBitmap $sz $from $to
        $ms = New-Object System.IO.MemoryStream
        $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $b.Dispose()
        , $ms.ToArray()
    }
    $ico = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter $ico
    $bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $sz = $sizes[$i]; $len = $pngs[$i].Length
        $dim = if ($sz -ge 256) { 0 } else { $sz }
        $bw.Write([byte]$dim); $bw.Write([byte]$dim)
        $bw.Write([byte]0); $bw.Write([byte]0); $bw.Write([uint16]1); $bw.Write([uint16]32)
        $bw.Write([uint32]$len); $bw.Write([uint32]$offset)
        $offset += $len
    }
    foreach ($p in $pngs) { $bw.Write($p) }
    $bw.Flush()
    [IO.File]::WriteAllBytes((Join-Path $outDir $name), $ico.ToArray())
}

$indigo = [System.Drawing.Color]::FromArgb(255, 108, 77, 255)
$teal = [System.Drawing.Color]::FromArgb(255, 255, 106, 136)
Write-Ico 'weave.ico' $indigo $teal
# Tray icon when no phone is connected: same shape, neutral gray.
Write-Ico 'weave-off.ico' ([System.Drawing.Color]::FromArgb(255, 128, 128, 136)) ([System.Drawing.Color]::FromArgb(255, 168, 168, 176))

$big = New-WeaveBitmap 512 $indigo $teal
$big.Save((Join-Path $outDir 'weave-512.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$big.Dispose()
Write-Output "Icons written to $outDir"