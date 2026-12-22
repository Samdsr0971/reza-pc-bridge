# Draws app.ico (a simple bridge mark) so the EXE has its own icon.
Add-Type -AssemblyName System.Drawing

$bmp = New-Object System.Drawing.Bitmap 256, 256
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$g.Clear([System.Drawing.Color]::Transparent)

$bg = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(11, 11, 16))
$g.FillEllipse($bg, 8, 8, 240, 240)

$pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(212, 175, 55)), 20
$g.DrawArc($pen, 48, 72, 160, 136, 180, 180)
$g.DrawLine($pen, 48, 176, 208, 176)

$ring = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(212, 175, 55)), 10
$g.DrawEllipse($ring, 12, 12, 232, 232)
$dot = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(57, 255, 136))
$g.FillEllipse($dot, 36, 164, 26, 26)
$g.FillEllipse($dot, 194, 164, 26, 26)
$gold = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(212, 175, 55))
$g.FillEllipse($gold, 113, 58, 30, 30)
$g.Dispose()

$ms = New-Object System.IO.MemoryStream
$bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
$png = $ms.ToArray()

# Wrap the PNG in a one-image ICO container.
$out = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter $out
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]1)
$bw.Write([byte]0); $bw.Write([byte]0); $bw.Write([byte]0); $bw.Write([byte]0)
$bw.Write([uint16]1); $bw.Write([uint16]32)
$bw.Write([uint32]$png.Length); $bw.Write([uint32]22)
$bw.Write($png)
$bw.Flush()
[System.IO.File]::WriteAllBytes((Join-Path $PSScriptRoot '..\app.ico'), $out.ToArray())
Write-Host "app.ico written"
