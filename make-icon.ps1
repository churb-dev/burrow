# Draws src\app.ico: a burrow entrance in a blue hill. Only needed when changing the icon.
Add-Type -AssemblyName System.Drawing
$images = foreach ($n in 16, 20, 24, 32, 48, 64, 256) {
    $bmp = New-Object Drawing.Bitmap $n, $n
    $g = [Drawing.Graphics]::FromImage($bmp); $g.SmoothingMode = 'AntiAlias'; $g.ScaleTransform($n / 64, $n / 64)
    $hill = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(0x33, 0x8C, 0xED))
    $hole = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(0x10, 0x2A, 0x4A))
    $p = New-Object Drawing.Drawing2D.GraphicsPath
    $p.AddArc(2, 8, 60, 92, 180, 180); $p.CloseFigure(); $g.FillPath($hill, $p)
    $q = New-Object Drawing.Drawing2D.GraphicsPath
    $q.AddArc(18, 26, 28, 56, 180, 180); $q.CloseFigure(); $g.FillPath($hole, $q)
    $g.Dispose(); $ms = New-Object IO.MemoryStream; $bmp.Save($ms, 'Png'); $bmp.Dispose()
    , @($n, $ms.ToArray())
}
$w = New-Object IO.BinaryWriter ([IO.File]::Create("$PSScriptRoot\src\app.ico"))
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$images.Count); $at = 6 + 16 * $images.Count
foreach ($i in $images) { $w.Write([byte]($i[0] % 256)); $w.Write([byte]($i[0] % 256)); $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$i[1].Length); $w.Write([uint32]$at); $at += $i[1].Length }
foreach ($i in $images) { $w.Write([byte[]]$i[1]) }
$w.Close()
