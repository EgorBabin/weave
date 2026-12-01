# Generates the Windows icons (weave.ico, weave-off.ico, weave-512.png) for Weave.App.
# Motif: a laptop with a phone in front of it. Run with Windows PowerShell 5.1:  powershell -File tools\make-icon.ps1
Add-Type -AssemblyName System.Drawing
$root = Split-Path -Parent $PSScriptRoot
$outDir = Join-Path $root 'windows\src\Weave.App\Assets'
New-Item -ItemType Directory -Force $outDir | Out-Null

function New-RoundRect([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = 2 * $r
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

function New-WeaveBitmap([int]$size, [System.Drawing.Color]$from, [System.Drawing.Color]$to) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)
    $s = [single]$size

    # Background tile
    $bg = New-RoundRect 0 0 ($s - 1) ($s - 1) ($s * 0.23)
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.PointF 0, 0), (New-Object System.Drawing.PointF $s, $s), $from, $to
    $g.FillPath($brush, $bg)

    $white = [System.Drawing.Color]::White
    $stroke = [single]([Math]::Max(1.2, $s * 0.055))
    $pen = New-Object System.Drawing.Pen $white, $stroke
    $pen.LineJoin = 'Round'

    # Laptop: screen outline + base bar
    $lx = $s * 0.14; $ly = $s * 0.24; $lw = $s * 0.56; $lh = $s * 0.38
    $screen = New-RoundRect $lx $ly $lw $lh ($s * 0.05)
    $g.DrawPath($pen, $screen)
    $baseY = $ly + $lh + $s * 0.06
    $base = New-RoundRect ($lx - $s * 0.06) $baseY ($lw + $s * 0.12) ($s * 0.07) ($s * 0.035)
    $g.FillPath((New-Object System.Drawing.SolidBrush $white), $base)

    # Phone in front, right side: solid white body with a tinted screen and a gap ring to separate it
    $pw = $s * 0.24; $ph = $s * 0.44; $px = $s * 0.62; $py = $s * 0.34
    $gap = New-RoundRect ($px - $s * 0.035) ($py - $s * 0.035) ($pw + $s * 0.07) ($ph + $s * 0.07) ($s * 0.075)
    $g.FillPath($brush, $gap)
    $phone = New-RoundRect $px $py $pw $ph ($s * 0.05)
    $g.FillPath((New-Object System.Drawing.SolidBrush $white), $phone)
    if ($size -ge 32) {
        $inner = New-RoundRect ($px + $s * 0.03) ($py + $s * 0.05) ($pw - $s * 0.06) ($ph - $s * 0.12) ($s * 0.02)
        $tint = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(70, $to))
        $g.FillPath($tint, $inner)
    }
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

$tangerine = [System.Drawing.Color]::FromArgb(255, 255, 138, 61)   # #FF8A3D
$coral = [System.Drawing.Color]::FromArgb(255, 240, 68, 56)        # #F04438
Write-Ico 'weave.ico' $tangerine $coral
# Tray icon when no phone is connected: same shape, neutral graphite.
Write-Ico 'weave-off.ico' ([System.Drawing.Color]::FromArgb(255, 120, 120, 128)) ([System.Drawing.Color]::FromArgb(255, 82, 82, 90))

$big = New-WeaveBitmap 512 $tangerine $coral
$big.Save((Join-Path $outDir 'weave-512.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$big.Dispose()
Write-Output "Icons written to $outDir"
