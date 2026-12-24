# Dibuja el icono de PlayTV (un televisor con el simbolo de reproducir) y lo guarda
# en src\PlayTV.ico en varios tamanos.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function New-Logo([int]$size) {
    $bmp = New-Object Drawing.Bitmap $size, $size, ([Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.ScaleTransform($size / 256.0, $size / 256.0)   # se dibuja siempre en 256x256

    function Get-RoundRect($x, $y, $w, $h, $r) {
        $p = New-Object Drawing.Drawing2D.GraphicsPath
        $d = 2 * $r
        $p.AddArc($x, $y, $d, $d, 180, 90); $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
        $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90); $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
        $p.CloseFigure()
        return $p
    }

    $area = New-Object Drawing.Rectangle 0, 0, 256, 256
    $blue = New-Object Drawing.Drawing2D.LinearGradientBrush $area, ([Drawing.Color]::FromArgb(64, 156, 255)), ([Drawing.Color]::FromArgb(92, 52, 214)), 55.0
    $g.FillPath($blue, (Get-RoundRect 8 8 240 240 52))

    $white = New-Object Drawing.SolidBrush ([Drawing.Color]::White)
    $pen = New-Object Drawing.Pen ([Drawing.Color]::White), 16
    $pen.LineJoin = 'Round'
    $g.DrawPath($pen, (Get-RoundRect 44 58 168 116 18))      # pantalla
    $g.FillPath($white, (Get-RoundRect 84 196 88 16 8))      # peana
    $triangle = [Drawing.PointF[]]@(
        (New-Object Drawing.PointF 106, 86), (New-Object Drawing.PointF 164, 116), (New-Object Drawing.PointF 106, 146))
    $g.FillPolygon($white, $triangle)
    $g.Dispose()
    return $bmp
}

# Formato de cada imagen dentro del .ico: PNG para 256 y mapa de bits para el resto.
function Get-ImageBytes($bmp) {
    $ms = New-Object IO.MemoryStream
    if ($bmp.Width -ge 256) { $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png); return , $ms.ToArray() }
    $n = $bmp.Width
    $w = New-Object IO.BinaryWriter $ms
    $w.Write([int]40); $w.Write([int]$n); $w.Write([int]($n * 2)); $w.Write([int16]1); $w.Write([int16]32)
    foreach ($i in 1..6) { $w.Write([int]0) }
    for ($y = $n - 1; $y -ge 0; $y--) { for ($x = 0; $x -lt $n; $x++) { $w.Write([int]$bmp.GetPixel($x, $y).ToArgb()) } }
    $w.Write((New-Object byte[] ([int]([Math]::Floor(($n + 31) / 32)) * 4 * $n)))  # mascara
    $w.Flush()
    return , $ms.ToArray()
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$images = foreach ($s in $sizes) { $b = New-Logo $s; , (Get-ImageBytes $b); $b.Dispose() }

$out = New-Object IO.MemoryStream
$w = New-Object IO.BinaryWriter $out
$w.Write([int16]0); $w.Write([int16]1); $w.Write([int16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $dim = [byte]($sizes[$i] % 256)
    $w.Write($dim); $w.Write($dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([int16]1); $w.Write([int16]32); $w.Write([int]$images[$i].Length); $w.Write([int]$offset)
    $offset += $images[$i].Length
}
foreach ($img in $images) { $w.Write([byte[]]$img) }
$w.Flush()
[IO.File]::WriteAllBytes((Join-Path $PSScriptRoot 'src\PlayTV.ico'), $out.ToArray())
"Icono creado: src\PlayTV.ico"
