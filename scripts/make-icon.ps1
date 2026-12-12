# Draws CleanDeck's icon (a green rounded square with a white bin, its lid and a sparkle) as icon-256.png
# + a multi-size icon.ico.
param([string]$Out = (Join-Path $PSScriptRoot '..\CleanDeck\Assets'))
Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'

function New-Frame([int]$s) {
  $bmp = New-Object System.Drawing.Bitmap $s, $s
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = 'AntiAlias'; $g.Clear([System.Drawing.Color]::Transparent)
  $f = $s / 256.0
  function RoundRect($x, $y, $w, $h, $r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $p.AddArc([float]$x, [float]$y, [float]($r * 2), [float]($r * 2), 180, 90)
    $p.AddArc([float]($x + $w - $r * 2), [float]$y, [float]($r * 2), [float]($r * 2), 270, 90)
    $p.AddArc([float]($x + $w - $r * 2), [float]($y + $h - $r * 2), [float]($r * 2), [float]($r * 2), 0, 90)
    $p.AddArc([float]$x, [float]($y + $h - $r * 2), [float]($r * 2), [float]($r * 2), 90, 90)
    $p.CloseFigure(); $p
  }
  $back = RoundRect (10 * $f) (10 * $f) (236 * $f) (236 * $f) (48 * $f)
  $p0 = New-Object System.Drawing.PointF 0, 0
  $p1 = New-Object System.Drawing.PointF 0, ([float](256 * $f))
  $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush $p0, $p1, ([System.Drawing.Color]::FromArgb(255, 0x4A, 0xE0, 0x9C)), ([System.Drawing.Color]::FromArgb(255, 0x12, 0x8C, 0x64))
  $g.FillPath($grad, $back)
  $white = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 0xF7, 0xFA, 0xF8))
  $shade = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 0xD9, 0xEE, 0xE4))
  $dark = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 0x0E, 0x6B, 0x4C))
  # the bin: a body narrowing to the bottom, a lid with a handle
  $body = New-Object System.Drawing.Drawing2D.GraphicsPath
  $body.AddPolygon([System.Drawing.PointF[]]@(
    (New-Object System.Drawing.PointF ([float](70 * $f)), ([float](98 * $f))),
    (New-Object System.Drawing.PointF ([float](170 * $f)), ([float](98 * $f))),
    (New-Object System.Drawing.PointF ([float](160 * $f)), ([float](212 * $f))),
    (New-Object System.Drawing.PointF ([float](80 * $f)), ([float](212 * $f)))))
  $g.FillPath($white, $body)
  $g.FillPath($shade, (RoundRect (58 * $f) (74 * $f) (124 * $f) (22 * $f) (8 * $f)))
  $g.FillPath($shade, (RoundRect (100 * $f) (60 * $f) (40 * $f) (18 * $f) (7 * $f)))
  if ($s -ge 32) {
    foreach ($x in 96, 116, 136) { $g.FillPath($dark, (RoundRect ($x * $f) (114 * $f) (9 * $f) (82 * $f) (4 * $f))) }
  }
  # a sparkle at the top right
  if ($s -ge 24) {
    $cx = 196 * $f; $cy = 64 * $f; $r = 30 * $f; $w = 7 * $f
    $star = New-Object System.Drawing.Drawing2D.GraphicsPath
    $star.AddPolygon([System.Drawing.PointF[]]@(
      (New-Object System.Drawing.PointF $cx, ($cy - $r)), (New-Object System.Drawing.PointF ($cx + $w), ($cy - $w)),
      (New-Object System.Drawing.PointF ($cx + $r), $cy), (New-Object System.Drawing.PointF ($cx + $w), ($cy + $w)),
      (New-Object System.Drawing.PointF $cx, ($cy + $r)), (New-Object System.Drawing.PointF ($cx - $w), ($cy + $w)),
      (New-Object System.Drawing.PointF ($cx - $r), $cy), (New-Object System.Drawing.PointF ($cx - $w), ($cy - $w))))
    $g.FillPath($white, $star)
  }
  $g.Dispose(); $bmp
}

$big = New-Frame 256; $big.Save((Join-Path $Out 'icon-256.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = foreach ($s in $sizes) { $ms = New-Object IO.MemoryStream; (New-Frame $s).Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); ,$ms.ToArray() }
$fs = [IO.File]::Create((Join-Path $Out 'icon.ico')); $w = New-Object IO.BinaryWriter $fs
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
  $d = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
  $w.Write([byte]$d); $w.Write([byte]$d); $w.Write([byte]0); $w.Write([byte]0); $w.Write([uint16]1); $w.Write([uint16]32)
  $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$offset); $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $w.Write($p) }
$w.Close()
"icon written to $Out"
