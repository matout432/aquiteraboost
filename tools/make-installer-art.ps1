# Generates the WiX UI bitmaps in Aquitera's colours: installer/Assets/banner.bmp (493x58) and dialog.bmp (493x312).
# The right-hand part stays light because WiX draws black text over it.
param([string]$OutDir = (Join-Path $PSScriptRoot '..\installer\Assets'))
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

function Draw-Logo($g, [float]$x, [float]$y, [float]$size) {
    $g.SmoothingMode = 'AntiAlias'
    $top = $y + $size * 0.12; $bottom = $y + $size * 0.88; $cx = $x + $size / 2; $half = $size * 0.34; $stroke = $size * 0.15
    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.PointF 0, ($top - $stroke)), (New-Object System.Drawing.PointF 0, ($bottom + $stroke)), ([System.Drawing.Color]::FromArgb(255, 0x22, 0xD3, 0xEE)), ([System.Drawing.Color]::FromArgb(255, 0x2F, 0x7B, 0xFF))
    $pen = New-Object System.Drawing.Pen $grad, $stroke
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'; $pen.LineJoin = 'Round'
    $g.DrawLines($pen, [System.Drawing.PointF[]]@((New-Object System.Drawing.PointF ($cx - $half), $bottom), (New-Object System.Drawing.PointF $cx, $top), (New-Object System.Drawing.PointF ($cx + $half), $bottom)))
    $bar = New-Object System.Drawing.Pen $grad, ($stroke * 0.8)
    $bar.StartCap = 'Round'; $bar.EndCap = 'Round'
    $by = $top + ($bottom - $top) * 0.62
    $g.DrawLine($bar, ($cx - $half * 0.55), $by, ($cx + $half * 0.55), $by)
}

# Dialog (welcome / finish): dark band on the left 164 px, white elsewhere.
$d = New-Object System.Drawing.Bitmap 493, 312
$g = [System.Drawing.Graphics]::FromImage($d)
$g.Clear([System.Drawing.Color]::White)
$band = New-Object System.Drawing.Rectangle 0, 0, 164, 312
$bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush $band, ([System.Drawing.Color]::FromArgb(255, 0x1A, 0x20, 0x2E)), ([System.Drawing.Color]::FromArgb(255, 0x0B, 0x0D, 0x12)), 90
$g.FillRectangle($bg, $band)
$g.FillRectangle((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 0x22, 0xD3, 0xEE))), 162, 0, 2, 312)
Draw-Logo $g 42 56 80
$g.TextRenderingHint = 'AntiAliasGridFit'
$fmt = New-Object System.Drawing.StringFormat; $fmt.Alignment = 'Center'
$g.DrawString('AQUITERA', (New-Object System.Drawing.Font 'Segoe UI', 14, ([System.Drawing.FontStyle]::Bold)), (New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 0x22, 0xD3, 0xEE))), (New-Object System.Drawing.RectangleF 0, 150, 162, 30), $fmt)
$g.DrawString("Game Booster`nUltimate", (New-Object System.Drawing.Font 'Segoe UI', 9), (New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 0xC8, 0xCE, 0xDA))), (New-Object System.Drawing.RectangleF 0, 178, 162, 40), $fmt)
$g.Dispose()
$d.Save((Join-Path $OutDir 'dialog.bmp'), [System.Drawing.Imaging.ImageFormat]::Bmp); $d.Dispose()

# Banner (inner pages): white with the logo on the right.
$b = New-Object System.Drawing.Bitmap 493, 58
$g = [System.Drawing.Graphics]::FromImage($b)
$g.Clear([System.Drawing.Color]::White)
$tile = New-Object System.Drawing.Rectangle 437, 7, 44, 44
$g.SmoothingMode = 'AntiAlias'
$g.FillRectangle((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 0x12, 0x16, 0x20))), $tile)
Draw-Logo $g 441 11 36
$g.Dispose()
$b.Save((Join-Path $OutDir 'banner.bmp'), [System.Drawing.Imaging.ImageFormat]::Bmp); $b.Dispose()
Write-Host "Installer art written to $OutDir"
