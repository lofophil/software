# Generates src\SubtitleDisplay\Assets\app.ico (PNG-compressed multi-size ICO)
Add-Type -AssemblyName System.Drawing
$out = "$PSScriptRoot\..\src\SubtitleDisplay\Assets\app.ico"
New-Item -ItemType Directory -Force (Split-Path $out) | Out-Null
$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = @()
foreach ($s in $sizes) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.TextRenderingHint = 'AntiAliasGridFit'
    $g.Clear([System.Drawing.Color]::Transparent)
    # screen
    $r = [single]($s * 0.06)
    $rect = New-Object System.Drawing.RectangleF $r, ($s*0.08), ($s - 2*$r), ($s*0.84)
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $rad = [single]($s * 0.16)
    $path.AddArc($rect.X, $rect.Y, $rad, $rad, 180, 90)
    $path.AddArc($rect.Right - $rad, $rect.Y, $rad, $rad, 270, 90)
    $path.AddArc($rect.Right - $rad, $rect.Bottom - $rad, $rad, $rad, 0, 90)
    $path.AddArc($rect.X, $rect.Bottom - $rad, $rad, $rad, 90, 90)
    $path.CloseFigure()
    $g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 34, 40, 49))), $path)
    # two subtitle bars
    $bar = [System.Drawing.Color]::FromArgb(255, 255, 196, 0)
    $g.FillRectangle((New-Object System.Drawing.SolidBrush $bar), [single]($s*0.18), [single]($s*0.56), [single]($s*0.64), [single]([Math]::Max(1, $s*0.09)))
    $g.FillRectangle((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::White)), [single]($s*0.26), [single]($s*0.71), [single]($s*0.48), [single]([Math]::Max(1, $s*0.09)))
    # play-ish dot
    $g.FillEllipse((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 255, 196, 0))), [single]($s*0.40), [single]($s*0.20), [single]($s*0.20), [single]($s*0.20))
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngs += ,($ms.ToArray())
    $bmp.Dispose()
}
$fs = [System.IO.File]::Create($out)
$bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $len = $pngs[$i].Length
    $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
    $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
    $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([UInt16]1); $bw.Write([UInt16]32)
    $bw.Write([UInt32]$len); $bw.Write([UInt32]$offset)
    $offset += $len
}
foreach ($p in $pngs) { $bw.Write($p) }
$bw.Close()
"icon written: $out"
