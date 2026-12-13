# иконка приложения и ярлыка: тёмный круг + неоновое кольцо питания.
# запуск: powershell -ExecutionPolicy Bypass -File make-icon.ps1
# кадры пишем как 32-бит BMP (DIB), а не PNG: так ico понимают и Windows,
# и System.Drawing (ExtractAssociatedIcon для трея).
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Add-Type -AssemblyName System.Drawing

$bg = [System.Drawing.Color]::FromArgb(255, 8, 12, 20)
$neon = [System.Drawing.Color]::FromArgb(255, 78, 205, 196)
$sizes = @(16, 24, 32, 48, 64, 128, 256)

function New-IconBitmap([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)

    $pad = [Math]::Max(1, [int]($size * 0.03))
    $r = New-Object System.Drawing.Rectangle $pad, $pad, ($size - 2 * $pad), ($size - 2 * $pad)

    $bgBrush = New-Object System.Drawing.SolidBrush $bg
    $g.FillEllipse($bgBrush, $r)
    $edge = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(90, 78, 205, 196)), ([Math]::Max(1.0, $size * 0.012))
    $g.DrawEllipse($edge, $r)

    # кольцо питания: разрыв сверху, как у кнопки в приложении
    $ringR = New-Object System.Drawing.Rectangle ([int]($size * 0.22)), ([int]($size * 0.22)), ([int]($size * 0.56)), ([int]($size * 0.56))
    $glow = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(70, 78, 205, 196)), ([Math]::Max(2.0, $size * 0.10))
    $g.DrawArc($glow, $ringR, -55, 290)
    $ring = New-Object System.Drawing.Pen $neon, ([Math]::Max(1.6, $size * 0.055))
    $g.DrawArc($ring, $ringR, -55, 290)

    # вертикальная черта в центре
    $w = [Math]::Max(1.6, $size * 0.06)
    $pen = New-Object System.Drawing.Pen $neon, $w
    $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $g.DrawLine($pen, [float]($size / 2), [float]($size * 0.30), [float]($size / 2), [float]($size * 0.50))

    $glow.Dispose(); $ring.Dispose(); $pen.Dispose(); $edge.Dispose(); $bgBrush.Dispose()
    $g.Dispose()
    return $bmp
}

function Get-DibBytes([System.Drawing.Bitmap]$bmp) {
    $w = $bmp.Width
    $h = $bmp.Height
    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter $ms

    # BITMAPINFOHEADER: высота вдвое больше — вторая половина AND-маска
    $bw.Write([UInt32]40)
    $bw.Write([Int32]$w)
    $bw.Write([Int32]($h * 2))
    $bw.Write([UInt16]1)
    $bw.Write([UInt16]32)
    $bw.Write([UInt32]0)
    $bw.Write([UInt32]($w * $h * 4))
    $bw.Write([Int32]0); $bw.Write([Int32]0)
    $bw.Write([UInt32]0); $bw.Write([UInt32]0)

    # пиксели снизу вверх, BGRA
    for ($y = $h - 1; $y -ge 0; $y--) {
        for ($x = 0; $x -lt $w; $x++) {
            $c = $bmp.GetPixel($x, $y)
            $bw.Write([byte]$c.B); $bw.Write([byte]$c.G); $bw.Write([byte]$c.R); $bw.Write([byte]$c.A)
        }
    }

    # AND-маска: 1 = прозрачный, строки выровнены по 4 байта
    $rowBytes = [int]([Math]::Ceiling($w / 32.0) * 4)
    $mask = New-Object byte[] ($rowBytes * $h)
    for ($y = 0; $y -lt $h; $y++) {
        for ($x = 0; $x -lt $w; $x++) {
            if ($bmp.GetPixel($x, $y).A -lt 128) {
                $mask[$y * $rowBytes + [int][Math]::Floor($x / 8)] = $mask[$y * $rowBytes + [int][Math]::Floor($x / 8)] -bor (0x80 -shr ($x % 8))
            }
        }
    }
    $bw.Write($mask)
    $bw.Flush()
    $data = $ms.ToArray()
    $bw.Dispose(); $ms.Dispose()
    return $data
}

$frames = @()
foreach ($s in $sizes) {
    $bmp = New-IconBitmap $s
    $dib = [byte[]](Get-DibBytes $bmp)
    Write-Host ("кадр {0}: {1} байт ({2})" -f $s, $dib.Length, $dib.GetType().Name)
    $frames += [pscustomobject]@{ Size = $s; Data = $dib }
    $bmp.Dispose()
}

$ico = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter $ico
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$frames.Count)
$offset = 6 + 16 * $frames.Count
foreach ($f in $frames) {
    $dim = if ($f.Size -ge 256) { 0 } else { $f.Size }
    $bw.Write([byte]$dim); $bw.Write([byte]$dim)
    $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([UInt16]1); $bw.Write([UInt16]32)
    $bw.Write([UInt32]$f.Data.Length); $bw.Write([UInt32]$offset)
    $offset += $f.Data.Length
}
foreach ($f in $frames) { $bw.Write($f.Data) }
$bw.Flush()
[System.IO.File]::WriteAllBytes((Join-Path $root "app.ico"), $ico.ToArray())
$bw.Dispose(); $ico.Dispose()

Write-Host ("готово: app.ico ({0} байт, кадры {1})" -f (Get-Item (Join-Path $root "app.ico")).Length, ($sizes -join ","))
