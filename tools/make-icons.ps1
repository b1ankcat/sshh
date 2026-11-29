# Generates multi-size application & tray icons (PNG-compressed ICO frames).
# Design: dark rounded square, bright portal ring and a white forwarding arrow.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$assets = Join-Path $PSScriptRoot '..\src\SshTunnels\Assets'
$assets = [IO.Path]::GetFullPath($assets)
New-Item -ItemType Directory -Force -Path $assets | Out-Null

function New-RoundedPath([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
    $path = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $d = $r * 2
    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $path.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

function New-MasterBitmap([System.Drawing.Color]$accent) {
    $bmp = [System.Drawing.Bitmap]::new(1024, 1024, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.Clear([System.Drawing.Color]::Transparent)

    # Background tile
    $tile = New-RoundedPath 36 36 952 952 220
    $bgBrush = [System.Drawing.Drawing2D.LinearGradientBrush]::new(
        [System.Drawing.PointF]::new(0, 0),
        [System.Drawing.PointF]::new(1024, 1024),
        [System.Drawing.Color]::FromArgb(255, 9, 15, 32),
        [System.Drawing.Color]::FromArgb(255, 30, 58, 138))
    $g.FillPath($bgBrush, $tile)

    # Soft highlight at top-left
    $glow = [System.Drawing.Drawing2D.LinearGradientBrush]::new(
        [System.Drawing.PointF]::new(0, 0),
        [System.Drawing.PointF]::new(0, 620),
        [System.Drawing.Color]::FromArgb(46, 125, 211, 252),
        [System.Drawing.Color]::FromArgb(0, 125, 211, 252))
    $g.FillPath($glow, $tile)

    # Accent ring (portal)
    $ringPen = [System.Drawing.Pen]::new([System.Drawing.Color]::FromArgb(255, $accent.R, $accent.G, $accent.B), 92)
    $ringPen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    $g.DrawEllipse($ringPen, 286, 286, 452, 452)

    # Small tick marks on the ring (four "ports")
    $spokePen = [System.Drawing.Pen]::new([System.Drawing.Color]::FromArgb(235, 255, 255, 255), 34)
    $spokePen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $spokePen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    foreach ($a in 0, 90, 180, 270) {
        $rad = $a * [Math]::PI / 180
        $x1 = 512 + [Math]::Cos($rad) * 168
        $y1 = 512 + [Math]::Sin($rad) * 168
        $x2 = 512 + [Math]::Cos($rad) * 274
        $y2 = 512 + [Math]::Sin($rad) * 274
        $g.DrawLine($spokePen, [single]$x1, [single]$y1, [single]$x2, [single]$y2)
    }

    # Forwarding arrow (points right through the portal)
    $arrow = [System.Drawing.PointF[]]@(
        [System.Drawing.PointF]::new(330, 472),
        [System.Drawing.PointF]::new(626, 472),
        [System.Drawing.PointF]::new(626, 398),
        [System.Drawing.PointF]::new(790, 512),
        [System.Drawing.PointF]::new(626, 626),
        [System.Drawing.PointF]::new(626, 552),
        [System.Drawing.PointF]::new(330, 552)
    )
    $arrowBrush = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(255, 255, 255, 255))
    $g.FillPolygon($arrowBrush, $arrow)

    $g.Dispose()
    $tile.Dispose(); $bgBrush.Dispose(); $glow.Dispose(); $ringPen.Dispose(); $spokePen.Dispose(); $arrowBrush.Dispose()
    return $bmp
}

function New-ScaledBitmap([System.Drawing.Bitmap]$master, [int]$size) {
    $bmp = [System.Drawing.Bitmap]::new($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.DrawImage($master, 0, 0, $size, $size)
    $g.Dispose()
    return $bmp
}

function Save-Ico([string]$path, [System.Drawing.Bitmap]$master, [int[]]$sizes) {
    $frames = @()
    foreach ($s in $sizes) { $frames += , (New-ScaledBitmap $master $s) }

    $ms = [System.IO.MemoryStream]::new()
    $bw = [System.IO.BinaryWriter]::new($ms)
    $bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$frames.Count)
    $offset = 6 + 16 * $frames.Count
    $datas = @()
    foreach ($b in $frames) {
        $tmp = [System.IO.MemoryStream]::new()
        $b.Save($tmp, [System.Drawing.Imaging.ImageFormat]::Png)
        $bytes = $tmp.ToArray()
        $datas += , $bytes
        $w = if ($b.Width -ge 256) { 0 } else { $b.Width }
        $h = if ($b.Height -ge 256) { 0 } else { $b.Height }
        $bw.Write([byte]$w); $bw.Write([byte]$h)
        $bw.Write([byte]0); $bw.Write([byte]0)
        $bw.Write([uint16]1); $bw.Write([uint16]32)
        $bw.Write([uint32]$bytes.Length); $bw.Write([uint32]$offset)
        $offset += $bytes.Length
        $tmp.Dispose()
    }
    foreach ($d in $datas) { $bw.Write($d) }
    $bw.Flush()
    [System.IO.File]::WriteAllBytes($path, $ms.ToArray())
    $bw.Dispose(); $ms.Dispose()
    foreach ($f in $frames) { $f.Dispose() }
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256

# Application icon (cyan portal)
$app = New-MasterBitmap ([System.Drawing.Color]::FromArgb(56, 189, 248))
Save-Ico (Join-Path $assets 'app.ico') $app $sizes
$png = New-ScaledBitmap $app 256
$png.Save((Join-Path $assets 'app-256.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$png.Dispose(); $app.Dispose()

# Tray state icons
$idle = New-MasterBitmap ([System.Drawing.Color]::FromArgb(148, 163, 184))
Save-Ico (Join-Path $assets 'tray-idle.ico') $idle $sizes
$idle.Dispose()

$connected = New-MasterBitmap ([System.Drawing.Color]::FromArgb(52, 211, 153))
Save-Ico (Join-Path $assets 'tray-connected.ico') $connected $sizes
$connected.Dispose()

$partial = New-MasterBitmap ([System.Drawing.Color]::FromArgb(251, 191, 36))
Save-Ico (Join-Path $assets 'tray-partial.ico') $partial $sizes
$partial.Dispose()

Get-ChildItem $assets | Select-Object Name, Length | Format-Table -AutoSize
