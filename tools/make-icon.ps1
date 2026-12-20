# Generates src/Aquitera.GameBooster.UI/Assets/aquitera.ico (16..256 px, PNG-compressed entries).
# Usage: powershell -NoProfile -File tools\make-icon.ps1
param([string]$Out = (Join-Path $PSScriptRoot '..\src\Aquitera.GameBooster.UI\Assets\aquitera.ico'))
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function New-IconPng([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.TextRenderingHint = 'AntiAliasGridFit'; $g.InterpolationMode = 'HighQualityBicubic'
    $g.Clear([System.Drawing.Color]::Transparent)

    # Rounded dark tile
    $r = [Math]::Max(2, $size * 0.22); $pad = [Math]::Max(0.5, $size * 0.03)
    $rect = New-Object System.Drawing.RectangleF $pad, $pad, ($size - 2 * $pad), ($size - 2 * $pad)
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $path.AddArc($rect.X, $rect.Y, $d, $d, 180, 90)
    $path.AddArc($rect.Right - $d, $rect.Y, $d, $d, 270, 90)
    $path.AddArc($rect.Right - $d, $rect.Bottom - $d, $d, $d, 0, 90)
    $path.AddArc($rect.X, $rect.Bottom - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    $bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255, 0x1A, 0x20, 0x2E)), ([System.Drawing.Color]::FromArgb(255, 0x0B, 0x0D, 0x12)), 90
    $g.FillPath($bg, $path)
    if ($size -ge 32) {
        $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(140, 0x22, 0xD3, 0xEE)), ([Math]::Max(1, $size / 64))
        $g.DrawPath($pen, $path)
    }

    # Stylised "A": two legs and a bar, blue-to-cyan gradient
    $w = $size; $top = $w * 0.20; $bottom = $w * 0.80; $cx = $w / 2; $half = $w * 0.30; $stroke = $w * 0.13
    # Gradient spans past the round caps so it never wraps around.
    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.PointF 0, ($top - $stroke)), (New-Object System.Drawing.PointF 0, ($bottom + $stroke)),([System.Drawing.Color]::FromArgb(255, 0x22, 0xD3, 0xEE)), ([System.Drawing.Color]::FromArgb(255, 0x2F, 0x7B, 0xFF))
    $legPen = New-Object System.Drawing.Pen $grad, $stroke
    $legPen.StartCap = 'Round'; $legPen.EndCap = 'Round'; $legPen.LineJoin = 'Round'
    $g.DrawLines($legPen, [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF ($cx - $half), $bottom),
        (New-Object System.Drawing.PointF $cx, $top),
        (New-Object System.Drawing.PointF ($cx + $half), $bottom)))
    if ($size -ge 24) {
        $barPen = New-Object System.Drawing.Pen $grad, ($stroke * 0.8)
        $barPen.StartCap = 'Round'; $barPen.EndCap = 'Round'
        $by = $top + ($bottom - $top) * 0.62
        $g.DrawLine($barPen, ($cx - $half * 0.55), $by, ($cx + $half * 0.55), $by)
    }
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    return ,$ms.ToArray()
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$images = foreach ($s in $sizes) { ,(New-IconPng $s) }

New-Item -ItemType Directory -Force -Path (Split-Path $Out) | Out-Null
$fs = [System.IO.File]::Create($Out)
$bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)   # ICONDIR
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {                                       # ICONDIRENTRY
    $s = $sizes[$i]; $len = $images[$i].Length
    $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s }))); $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
    $bw.Write([byte]0); $bw.Write([byte]0); $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$len); $bw.Write([uint32]$offset); $offset += $len
}
foreach ($img in $images) { $bw.Write($img) }
$bw.Close()
Write-Host "Icon written: $Out ($((Get-Item $Out).Length) bytes, sizes $($sizes -join ', '))"

# Preview PNG for review
$preview = [System.IO.Path]::ChangeExtension($Out, '.preview.png')
[System.IO.File]::WriteAllBytes($preview, $images[-1])
