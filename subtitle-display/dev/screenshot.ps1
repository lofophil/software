# Capture a region of the virtual desktop to a PNG (for visual testing)
param([int]$X = 0, [int]$Y = 0, [int]$W = 1920, [int]$H = 1080, [string]$Out = "$PSScriptRoot\shots\shot.png")
Add-Type -AssemblyName System.Drawing
New-Item -ItemType Directory -Force (Split-Path $Out) | Out-Null
$bmp = New-Object System.Drawing.Bitmap $W, $H
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.CopyFromScreen($X, $Y, 0, 0, (New-Object System.Drawing.Size $W, $H))
$bmp.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png)
$g.Dispose(); $bmp.Dispose()
$Out
