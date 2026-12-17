# Makes smp.ico (16 to 256 pixels) from icon-source.png: the empty edges are cut off, then it is padded to a square.
param([string]$From = "$PSScriptRoot\icon-source.png", [string]$To = "$PSScriptRoot\smp.ico")
Add-Type -AssemblyName System.Drawing
$all = New-Object Drawing.Bitmap $From; $l = $all.Width; $t = $all.Height; $r = 0; $b = 0
for ($y = 0; $y -lt $all.Height; $y++) { for ($x = 0; $x -lt $all.Width; $x++) { if ($all.GetPixel($x, $y).A -gt 12) { if ($x -lt $l) { $l = $x }; if ($x -gt $r) { $r = $x }; if ($y -lt $t) { $t = $y }; if ($y -gt $b) { $b = $y } } } }
$src = $all.Clone([Drawing.Rectangle]::new($l, $t, $r - $l + 1, $b - $t + 1), [Drawing.Imaging.PixelFormat]::Format32bppArgb); $all.Dispose()
$side = [Math]::Max($src.Width, $src.Height)
$sizes = 16, 24, 32, 48, 64, 128, 256; $pictures = @()
foreach ($s in $sizes) {
  $b = New-Object Drawing.Bitmap $s, $s, ([Drawing.Imaging.PixelFormat]::Format32bppArgb); $g = [Drawing.Graphics]::FromImage($b)
  $g.InterpolationMode = 'HighQualityBicubic'; $g.PixelOffsetMode = 'HighQuality'; $g.CompositingQuality = 'HighQuality'
  $w = $src.Width * $s / $side; $h = $src.Height * $s / $side
  $g.DrawImage($src, [Drawing.RectangleF]::new(($s - $w) / 2, ($s - $h) / 2, $w, $h)); $g.Dispose()
  $m = New-Object IO.MemoryStream; $b.Save($m, [Drawing.Imaging.ImageFormat]::Png); $pictures += , $m.ToArray(); $b.Dispose()
}
$src.Dispose(); $out = New-Object IO.BinaryWriter ([IO.File]::Create($To))
$out.Write([uint16]0); $out.Write([uint16]1); $out.Write([uint16]$sizes.Count); $at = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
  $out.Write([byte]($sizes[$i] % 256)); $out.Write([byte]($sizes[$i] % 256)); $out.Write([uint16]0); $out.Write([uint16]1); $out.Write([uint16]32)
  $out.Write([uint32]$pictures[$i].Length); $out.Write([uint32]$at); $at += $pictures[$i].Length
}
foreach ($p in $pictures) { $out.Write([byte[]]$p) }
$out.Close()
