#requires -Version 5.1
<#
    Z8Wall brand asset generator (Zyo Studio).
    Draws the original Z8Wall geometric Z8 mark and exports PNG/ICO assets.
    Usage: powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\Generate-BrandAssets.ps1
#>
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$root = Split-Path -Parent $PSScriptRoot
$brandDir = Join-Path $root 'Assets\Brand'
$bgDir = Join-Path $root 'Assets\Backgrounds'
New-Item -ItemType Directory -Force -Path $brandDir, $bgDir | Out-Null

function New-Color {
    param([string]$Hex, [int]$Alpha = 255)
    $c = [System.Drawing.ColorTranslator]::FromHtml($Hex)
    return [System.Drawing.Color]::FromArgb($Alpha, $c.R, $c.G, $c.B)
}

function New-RoundRectPath {
    param([single]$X, [single]$Y, [single]$W, [single]$H, [single]$R)
    $path = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $d = $R * 2
    $path.AddArc($X, $Y, $d, $d, 180, 90)
    $path.AddArc(($X + $W - $d), $Y, $d, $d, 270, 90)
    $path.AddArc(($X + $W - $d), ($Y + $H - $d), $d, $d, 0, 90)
    $path.AddArc($X, ($Y + $H - $d), $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

function New-MultiGradientBrush {
    param(
        [System.Drawing.RectangleF]$Rect,
        [single]$Angle,
        [System.Drawing.Color[]]$Colors,
        [single[]]$Positions
    )
    $b = [System.Drawing.Drawing2D.LinearGradientBrush]::new($Rect, $Colors[0], $Colors[$Colors.Length - 1], $Angle)
    $blend = [System.Drawing.Drawing2D.ColorBlend]::new($Colors.Length)
    $blend.Colors = $Colors
    $blend.Positions = $Positions
    $b.InterpolationColors = $blend
    return $b
}

function New-OctagonPoints {
    param([single]$Cx, [single]$Cy, [single]$Hw, [single]$Hh, [single]$Cut)
    return [System.Drawing.PointF[]]@(
        [System.Drawing.PointF]::new(($Cx - $Hw + $Cut), ($Cy - $Hh)),
        [System.Drawing.PointF]::new(($Cx + $Hw - $Cut), ($Cy - $Hh)),
        [System.Drawing.PointF]::new(($Cx + $Hw), ($Cy - $Hh + $Cut)),
        [System.Drawing.PointF]::new(($Cx + $Hw), ($Cy + $Hh - $Cut)),
        [System.Drawing.PointF]::new(($Cx + $Hw - $Cut), ($Cy + $Hh)),
        [System.Drawing.PointF]::new(($Cx - $Hw + $Cut), ($Cy + $Hh)),
        [System.Drawing.PointF]::new(($Cx - $Hw), ($Cy + $Hh - $Cut)),
        [System.Drawing.PointF]::new(($Cx - $Hw), ($Cy - $Hh + $Cut))
    )
}

function New-ZLoopPath {
    param([single]$Cx, [single]$Cy, [single]$Hw, [single]$Hh, [single]$Cut, [single]$Ihw, [single]$Ihh, [single]$Icut)
    $p = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $p.FillMode = [System.Drawing.Drawing2D.FillMode]::Alternate
    $p.AddPolygon((New-OctagonPoints -Cx $Cx -Cy $Cy -Hw $Hw -Hh $Hh -Cut $Cut))
    $p.AddPolygon((New-OctagonPoints -Cx $Cx -Cy $Cy -Hw $Ihw -Hh $Ihh -Cut $Icut))
    return $p
}

function Invoke-DrawZ8Mark {
    param([System.Drawing.Graphics]$G, [single]$Scale)

    # Original geometric Z8 monogram on a 1024 x 1024 design grid.
    $tile = New-RoundRectPath -X (40 * $Scale) -Y (40 * $Scale) -W (944 * $Scale) -H (944 * $Scale) -R (224 * $Scale)
    $tileRect = [System.Drawing.RectangleF]::new((40 * $Scale), (40 * $Scale), (944 * $Scale), (944 * $Scale))
    $bgColors = [System.Drawing.Color[]]@((New-Color '#123E66'), (New-Color '#0A2340'), (New-Color '#040B17'))
    $bgPos = [single[]]@(0, 0.48, 1)
    $bgBrush = New-MultiGradientBrush -Rect $tileRect -Angle 58 -Colors $bgColors -Positions $bgPos
    $G.FillPath($bgBrush, $tile)

    $state = $G.Save()
    $G.SetClip($tile)

    # Cyan atmosphere glow, top-left.
    $glow1 = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $glow1.AddEllipse((70 * $Scale), (-150 * $Scale), (820 * $Scale), (650 * $Scale))
    $pg1 = [System.Drawing.Drawing2D.PathGradientBrush]::new($glow1)
    $pg1.CenterColor = New-Color '#2AA9F0' 96
    $pg1.SurroundColors = [System.Drawing.Color[]]@((New-Color '#2AA9F0' 0))
    $G.FillPath($pg1, $glow1)

    # Deep sky-blue glow, bottom-right.
    $glow2 = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $glow2.AddEllipse((420 * $Scale), (500 * $Scale), (720 * $Scale), (600 * $Scale))
    $pg2 = [System.Drawing.Drawing2D.PathGradientBrush]::new($glow2)
    $pg2.CenterColor = New-Color '#1B6EF5' 74
    $pg2.SurroundColors = [System.Drawing.Color[]]@((New-Color '#1B6EF5' 0))
    $G.FillPath($pg2, $glow2)

    # Faint orbital arc behind the mark.
    $arcPen = [System.Drawing.Pen]::new((New-Color '#7ADFFF' 46), (6 * $Scale))
    $G.DrawEllipse($arcPen, (120 * $Scale), (318 * $Scale), (800 * $Scale), (520 * $Scale))

    # Diagonal glass highlight across the tile.
    $sheen = [System.Drawing.PointF[]]@(
        [System.Drawing.PointF]::new((40 * $Scale), (120 * $Scale)),
        [System.Drawing.PointF]::new((330 * $Scale), (40 * $Scale)),
        [System.Drawing.PointF]::new((520 * $Scale), (40 * $Scale)),
        [System.Drawing.PointF]::new((40 * $Scale), (430 * $Scale))
    )
    $sheenRect = [System.Drawing.RectangleF]::new((40 * $Scale), (40 * $Scale), (520 * $Scale), (430 * $Scale))
    $sheenColors = [System.Drawing.Color[]]@((New-Color '#B9F1FF' 44), (New-Color '#B9F1FF' 0))
    $sheenBrush = New-MultiGradientBrush -Rect $sheenRect -Angle 65 -Colors $sheenColors -Positions ([single[]]@(0, 1))
    $G.FillPolygon($sheenBrush, $sheen)

    $G.Restore($state)

    # Tile rim.
    $rimPen = [System.Drawing.Pen]::new((New-Color '#6CDBFF' 190), (9 * $Scale))
    $G.DrawPath($rimPen, $tile)
    $innerRim = New-RoundRectPath -X (58 * $Scale) -Y (58 * $Scale) -W (908 * $Scale) -H (908 * $Scale) -R (208 * $Scale)
    $innerRimPen = [System.Drawing.Pen]::new((New-Color '#D7F6FF' 42), (3 * $Scale))
    $G.DrawPath($innerRimPen, $innerRim)

    # Shared metallic glass gradient for the Z8 forms.
    $markRect = [System.Drawing.RectangleF]::new((140 * $Scale), (250 * $Scale), (820 * $Scale), (520 * $Scale))
    $markColors = [System.Drawing.Color[]]@(
        (New-Color '#F2FCFF'), (New-Color '#9BE7FF'), (New-Color '#3FC4FF'), (New-Color '#1A8CFF')
    )
    $markPos = [single[]]@(0, 0.34, 0.7, 1)
    $markBrush = New-MultiGradientBrush -Rect $markRect -Angle 42 -Colors $markColors -Positions $markPos

    # Soft grounded shadow under the mark.
    $shadowPath = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $shadowPath.AddPolygon([System.Drawing.PointF[]]@(
        [System.Drawing.PointF]::new((170 * $Scale), (742 * $Scale)),
        [System.Drawing.PointF]::new((880 * $Scale), (742 * $Scale)),
        [System.Drawing.PointF]::new((840 * $Scale), (790 * $Scale)),
        [System.Drawing.PointF]::new((210 * $Scale), (790 * $Scale))
    ))
    $shadowBrush = [System.Drawing.SolidBrush]::new((New-Color '#02060D' 120))
    $G.FillPath($shadowBrush, $shadowPath)

    # Geometric Z.
    $zPoints = [System.Drawing.PointF[]]@(
        [System.Drawing.PointF]::new((172 * $Scale), (286 * $Scale)),
        [System.Drawing.PointF]::new((574 * $Scale), (286 * $Scale)),
        [System.Drawing.PointF]::new((574 * $Scale), (360 * $Scale)),
        [System.Drawing.PointF]::new((336 * $Scale), (638 * $Scale)),
        [System.Drawing.PointF]::new((574 * $Scale), (638 * $Scale)),
        [System.Drawing.PointF]::new((574 * $Scale), (714 * $Scale)),
        [System.Drawing.PointF]::new((172 * $Scale), (714 * $Scale)),
        [System.Drawing.PointF]::new((172 * $Scale), (640 * $Scale)),
        [System.Drawing.PointF]::new((410 * $Scale), (362 * $Scale)),
        [System.Drawing.PointF]::new((172 * $Scale), (362 * $Scale))
    )
    $zPath = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $zPath.AddPolygon($zPoints)

    # Chamfered double-loop 8.
    $topLoop = New-ZLoopPath -Cx (752 * $Scale) -Cy (430 * $Scale) -Hw (112 * $Scale) -Hh (104 * $Scale) -Cut (44 * $Scale) -Ihw (46 * $Scale) -Ihh (42 * $Scale) -Icut (18 * $Scale)
    $bottomLoop = New-ZLoopPath -Cx (752 * $Scale) -Cy (606 * $Scale) -Hw (132 * $Scale) -Hh (110 * $Scale) -Cut (48 * $Scale) -Ihw (58 * $Scale) -Ihh (48 * $Scale) -Icut (22 * $Scale)

    # Subtle cyan glow outline.
    $glowPen = [System.Drawing.Pen]::new((New-Color '#3DCBFF' 74), (20 * $Scale))
    $glowPen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    $G.DrawPath($glowPen, $zPath)
    $G.DrawPath($glowPen, $topLoop)
    $G.DrawPath($glowPen, $bottomLoop)

    $G.FillPath($markBrush, $bottomLoop)
    $G.FillPath($markBrush, $topLoop)
    $G.FillPath($markBrush, $zPath)

    # Crisp inner highlight lines along top edges.
    $hiPen = [System.Drawing.Pen]::new((New-Color '#FFFFFF' 160), (3 * $Scale))
    $G.DrawLine($hiPen, (190 * $Scale), (300 * $Scale), (556 * $Scale), (300 * $Scale))
    $G.DrawLine($hiPen, (664 * $Scale), (344 * $Scale), (712 * $Scale), (344 * $Scale))
    $G.DrawLine($hiPen, (644 * $Scale), (516 * $Scale), (700 * $Scale), (516 * $Scale))

    # Small motion spark above the Z diagonal.
    $sparkBrush = [System.Drawing.SolidBrush]::new((New-Color '#77E4FF' 220))
    $spark = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $spark.AddPolygon([System.Drawing.PointF[]]@(
        [System.Drawing.PointF]::new((124 * $Scale), (236 * $Scale)),
        [System.Drawing.PointF]::new((148 * $Scale), (268 * $Scale)),
        [System.Drawing.PointF]::new((116 * $Scale), (252 * $Scale)),
        [System.Drawing.PointF]::new((156 * $Scale), (260 * $Scale))
    ))
    $G.FillPath($sparkBrush, $spark)
}

function New-LogoBitmap {
    param([int]$Size)
    $bmp = [System.Drawing.Bitmap]::new($Size, $Size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.Clear([System.Drawing.Color]::Transparent)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    Invoke-DrawZ8Mark -G $g -Scale ([single]$Size / 1024.0)
    $g.Dispose()
    return $bmp
}

function Write-Ico {
    param([string]$Path, [int[]]$Sizes)
    $frames = New-Object System.Collections.ArrayList
    foreach ($s in $Sizes) {
        $bmp = New-LogoBitmap -Size $s
        $ms = [System.IO.MemoryStream]::new()
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        [void]$frames.Add([pscustomobject]@{ Size = $s; Bytes = $ms.ToArray() })
        $ms.Dispose()
        $bmp.Dispose()
    }
    $fs = [System.IO.File]::Create($Path)
    $bw = [System.IO.BinaryWriter]::new($fs)
    $bw.Write([uint16]0)
    $bw.Write([uint16]1)
    $bw.Write([uint16]$frames.Count)
    $offset = 6 + (16 * $frames.Count)
    foreach ($frame in $frames) {
        $s = [int]$frame.Size
        $dim = 0
        if ($s -lt 256) { $dim = $s }
        $bw.Write([byte]$dim)
        $bw.Write([byte]$dim)
        $bw.Write([byte]0)
        $bw.Write([byte]0)
        $bw.Write([uint16]1)
        $bw.Write([uint16]32)
        $bw.Write([uint32]$frame.Bytes.Length)
        $bw.Write([uint32]$offset)
        $offset += $frame.Bytes.Length
    }
    foreach ($frame in $frames) {
        $bw.Write([byte[]]$frame.Bytes)
    }
    $bw.Flush()
    $bw.Dispose()
    $fs.Dispose()
}

# Master logo and PNG exports.
$master = New-LogoBitmap -Size 1024
$master.Save((Join-Path $brandDir 'logo-1024.png'), [System.Drawing.Imaging.ImageFormat]::Png)
foreach ($size in 512, 256, 128, 64, 48, 32, 24, 16) {
    $resized = [System.Drawing.Bitmap]::new($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $rg = [System.Drawing.Graphics]::FromImage($resized)
    $rg.Clear([System.Drawing.Color]::Transparent)
    $rg.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $rg.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
    $rg.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $rg.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    $rg.DrawImage($master, 0, 0, $size, $size)
    $rg.Dispose()
    $resized.Save((Join-Path $brandDir ("logo-{0}.png" -f $size)), [System.Drawing.Imaging.ImageFormat]::Png)
    $resized.Dispose()
}
$master.Dispose()

Write-Ico -Path (Join-Path $brandDir 'z8wall.ico') -Sizes @(16, 24, 32, 48, 64, 128, 256)
Write-Ico -Path (Join-Path $brandDir 'installer.ico') -Sizes @(16, 24, 32, 48, 64, 128, 256)
Write-Ico -Path (Join-Path $brandDir 'tray.ico') -Sizes @(16, 20, 24, 32, 48)

# Brand banner.
$banner = [System.Drawing.Bitmap]::new(1400, 420, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
$bg = [System.Drawing.Graphics]::FromImage($banner)
$bg.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$bg.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit
$fullRect = [System.Drawing.RectangleF]::new(0, 0, 1400, 420)
$bannerColors = [System.Drawing.Color[]]@((New-Color '#0D233D'), (New-Color '#071321'), (New-Color '#03070F'))
$bannerBg = New-MultiGradientBrush -Rect $fullRect -Angle 24 -Colors $bannerColors -Positions ([single[]]@(0, 0.55, 1))
$bg.FillRectangle($bannerBg, $fullRect)

$logoBmp = [System.Drawing.Image]::FromFile((Join-Path $brandDir 'logo-512.png'))
$bg.DrawImage($logoBmp, 76, 68, 284, 284)
$logoBmp.Dispose()

$titleFont = [System.Drawing.Font]::new('Segoe UI', 92, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
$subFont = [System.Drawing.Font]::new('Segoe UI', 28, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
$tagFont = [System.Drawing.Font]::new('Segoe UI', 15, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
$titleRect = [System.Drawing.RectangleF]::new(420, 90, 700, 130)
$titleColors = [System.Drawing.Color[]]@((New-Color '#F2FCFF'), (New-Color '#6EDFFF'))
$titleBrush = New-MultiGradientBrush -Rect $titleRect -Angle 0 -Colors $titleColors -Positions ([single[]]@(0, 1))
$bg.DrawString('Z8Wall', $titleFont, $titleBrush, 412, 80)
$bg.DrawString('Your Desktop. Your Motion. Your Style.', $subFont, ([System.Drawing.SolidBrush]::new((New-Color '#B9D9EE'))), 418, 214)
$bg.DrawString('A  Z Y O   S T U D I O   P R O D U C T', $tagFont, ([System.Drawing.SolidBrush]::new((New-Color '#57CFFF'))), 422, 274)
$linePen = [System.Drawing.Pen]::new((New-Color '#2A9BD8' 160), 2)
$bg.DrawLine($linePen, 422, 320, 1180, 320)
$bg.DrawString('Windows 10 / 11  -  .NET 10  -  WPF', $tagFont, ([System.Drawing.SolidBrush]::new((New-Color '#7E9CB4'))), 422, 336)
$bg.Dispose()
$banner.Save((Join-Path $brandDir 'brand-banner.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$banner.Dispose()

# Soft background graphic used behind premium panels.
$glow = [System.Drawing.Bitmap]::new(1200, 800, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
$gg = [System.Drawing.Graphics]::FromImage($glow)
$gg.Clear([System.Drawing.Color]::Transparent)
$gg.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$p1 = [System.Drawing.Drawing2D.GraphicsPath]::new()
$p1.AddEllipse(-180, -240, 900, 760)
$pg1 = [System.Drawing.Drawing2D.PathGradientBrush]::new($p1)
$pg1.CenterColor = New-Color '#1E9BE0' 92
$pg1.SurroundColors = [System.Drawing.Color[]]@((New-Color '#1E9BE0' 0))
$gg.FillPath($pg1, $p1)
$p2 = [System.Drawing.Drawing2D.GraphicsPath]::new()
$p2.AddEllipse(580, 360, 820, 640)
$pg2 = [System.Drawing.Drawing2D.PathGradientBrush]::new($p2)
$pg2.CenterColor = New-Color '#1C5BFF' 70
$pg2.SurroundColors = [System.Drawing.Color[]]@((New-Color '#1C5BFF' 0))
$gg.FillPath($pg2, $p2)
$gg.Dispose()
$glow.Save((Join-Path $bgDir 'hero-glow.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$glow.Dispose()

Write-Host ("Z8Wall brand assets written to {0}" -f $brandDir)
