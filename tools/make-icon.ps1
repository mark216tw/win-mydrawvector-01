$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$root = Split-Path -Parent $PSScriptRoot
$assets = Join-Path $root 'src\MyDrawVector\Assets'
New-Item -ItemType Directory -Force -Path $assets | Out-Null

function New-RoundedRectPath {
    param(
        [single]$X,
        [single]$Y,
        [single]$Width,
        [single]$Height,
        [single]$Radius
    )

    $r = [Math]::Min($Radius, [Math]::Min($Width / 2.0, $Height / 2.0))
    $d = $r * 2.0
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    if ($r -le 0.5) {
        $p.AddRectangle((New-Object System.Drawing.RectangleF($X, $Y, $Width, $Height)))
    } else {
        $p.AddArc($X, $Y, $d, $d, 180, 90)
        $p.AddArc($X + $Width - $d, $Y, $d, $d, 270, 90)
        $p.AddArc($X + $Width - $d, $Y + $Height - $d, $d, $d, 0, 90)
        $p.AddArc($X, $Y + $Height - $d, $d, $d, 90, 90)
        $p.CloseFigure()
    }

    return $p
}

$sizes = @(16, 24, 32, 48, 64, 128, 256)
$frames = @()

foreach ($size in $sizes) {
    $scale = $size / 1024.0
    $bmp = New-Object System.Drawing.Bitmap($size, $size)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $rect = New-Object System.Drawing.Rectangle(0, 0, $size, $size)
    $bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        $rect,
        [System.Drawing.Color]::FromArgb(255, 30, 64, 175),
        [System.Drawing.Color]::FromArgb(255, 14, 165, 233),
        45.0)
    $bgRadius = [Math]::Max(3.5, [single]($size * 0.22))
    $bgPath = New-RoundedRectPath -X 0 -Y 0 -Width $size -Height $size -Radius $bgRadius
    $g.FillPath($bg, $bgPath)

    $pt = {
        param([double]$x, [double]$y)
        New-Object System.Drawing.PointF([single]($x * $scale), [single]($y * $scale))
    }

    $nibPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $nibPath.AddBezier((& $pt 512 148), (& $pt 586 250), (& $pt 734 372), (& $pt 752 468))
    $nibPath.AddBezier((& $pt 752 468), (& $pt 736 558), (& $pt 684 636), (& $pt 652 692))
    $nibPath.AddLine((& $pt 652 692), (& $pt 372 692))
    $nibPath.AddBezier((& $pt 372 692), (& $pt 340 636), (& $pt 288 558), (& $pt 272 468))
    $nibPath.AddBezier((& $pt 272 468), (& $pt 290 372), (& $pt 438 250), (& $pt 512 148))
    $nibPath.CloseFigure()

    $collarPath = New-RoundedRectPath `
        -X ([single](332 * $scale)) `
        -Y ([single](736 * $scale)) `
        -Width ([single](360 * $scale)) `
        -Height ([single](128 * $scale)) `
        -Radius ([Math]::Max(1.0, [single](34 * $scale)))

    $shadowMatrix = New-Object System.Drawing.Drawing2D.Matrix
    $shadowMatrix.Translate([single](12 * $scale), [single](20 * $scale))
    $shadowBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(97, 5, 20, 55))

    $nibShadow = $nibPath.Clone()
    $nibShadow.Transform($shadowMatrix)
    $g.FillPath($shadowBrush, $nibShadow)

    $collarShadow = $collarPath.Clone()
    $collarShadow.Transform($shadowMatrix)
    $g.FillPath($shadowBrush, $collarShadow)

    $nibBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        $rect,
        [System.Drawing.Color]::FromArgb(255, 255, 255, 255),
        [System.Drawing.Color]::FromArgb(255, 219, 234, 254),
        45.0)
    $outlineWidth = [Math]::Max(0.9, [single](28 * $scale))
    $outlinePen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 15, 23, 42), $outlineWidth)
    $outlinePen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round

    $g.FillPath($nibBrush, $nibPath)

    $slitWidth = [Math]::Max(1.1, [single](30 * $scale))
    $slitPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 30, 58, 138), $slitWidth)
    $slitPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $slitPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $g.DrawLine($slitPen, (& $pt 512 164), (& $pt 512 476))

    $holeRadius = [Math]::Max(1.1, [single](58 * $scale))
    $holeBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 30, 58, 138))
    $g.FillEllipse(
        $holeBrush,
        [single]((512 * $scale) - $holeRadius),
        [single]((476 * $scale) - $holeRadius),
        [single]($holeRadius * 2),
        [single]($holeRadius * 2))

    $g.DrawPath($outlinePen, $nibPath)

    $collarBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.RectangleF([single](332 * $scale), [single](736 * $scale), [single](360 * $scale), [single](128 * $scale))),
        [System.Drawing.Color]::FromArgb(255, 255, 241, 87),
        [System.Drawing.Color]::FromArgb(255, 245, 158, 11),
        90.0)
    $g.FillPath($collarBrush, $collarPath)
    $g.DrawPath($outlinePen, $collarPath)

    $g.Dispose()
    $collarBrush.Dispose()
    $holeBrush.Dispose()
    $slitPen.Dispose()
    $outlinePen.Dispose()
    $nibBrush.Dispose()
    $collarShadow.Dispose()
    $nibShadow.Dispose()
    $shadowBrush.Dispose()
    $shadowMatrix.Dispose()
    $collarPath.Dispose()
    $nibPath.Dispose()
    $bg.Dispose()
    $bgPath.Dispose()

    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    $frames += [pscustomobject]@{ Size = $size; Data = $ms.ToArray() }
    $ms.Dispose()
}

$icoPath = Join-Path $assets 'app.ico'
$fs = [System.IO.File]::Create($icoPath)
$bw = New-Object System.IO.BinaryWriter($fs)
$bw.Write([UInt16]0)
$bw.Write([UInt16]1)
$bw.Write([UInt16]$frames.Count)

$offset = 6 + (16 * $frames.Count)
foreach ($frame in $frames) {
    $dimension = if ($frame.Size -ge 256) { 0 } else { $frame.Size }
    $bw.Write([Byte]$dimension)
    $bw.Write([Byte]$dimension)
    $bw.Write([Byte]0)
    $bw.Write([Byte]0)
    $bw.Write([UInt16]1)
    $bw.Write([UInt16]32)
    $bw.Write([UInt32]$frame.Data.Length)
    $bw.Write([UInt32]$offset)
    $offset += $frame.Data.Length
}

foreach ($frame in $frames) {
    $bw.Write($frame.Data)
}

$bw.Flush()
$bw.Dispose()
$fs.Dispose()

Write-Output "Created $icoPath"
