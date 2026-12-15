# Windows only: converts the workbook's logos (EMF/JPEG/PNG) to PNG files named by producer id in data/catalog/logos.
Add-Type -AssemblyName System.Drawing
$map = Get-Content (Join-Path $PSScriptRoot "logos-map.json") -Raw -Encoding UTF8 | ConvertFrom-Json
$out = Join-Path $PSScriptRoot "..\..\data\catalog\logos"; New-Item -ItemType Directory -Force $out | Out-Null
foreach ($m in $map) {
  $src = Join-Path $PSScriptRoot ("raw\" + $m.raw); $img = [System.Drawing.Image]::FromFile($src)
  $scale = 480.0 / [Math]::Max($img.Width, $img.Height); if ($src -notmatch "\.emf$" -and $scale -gt 1) { $scale = 1 }
  $w = [int][Math]::Max(1, $img.Width * $scale); $h = [int][Math]::Max(1, $img.Height * $scale)
  $bmp = New-Object System.Drawing.Bitmap $w, $h, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
  $g = [System.Drawing.Graphics]::FromImage($bmp); $g.SmoothingMode = 'HighQuality'; $g.InterpolationMode = 'HighQualityBicubic'; $g.TextRenderingHint = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'
  $g.Clear([System.Drawing.Color]::Transparent); $g.DrawImage($img, 0, 0, $w, $h)
  $bmp.Save((Join-Path $out $m.out), [System.Drawing.Imaging.ImageFormat]::Png); $g.Dispose(); $bmp.Dispose(); $img.Dispose()
  "{0} -> {1}" -f $m.raw, $m.out
}
