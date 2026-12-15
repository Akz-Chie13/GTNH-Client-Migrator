param([string]$Output)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function Add-IconPolygon([Drawing.Graphics]$Canvas, [string]$Color, [int[]]$Coords) {
    $brush = [Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml($Color))
    try {
        [Drawing.Point[]]$points = for ($i = 0; $i -lt $Coords.Count; $i += 2) {
            [Drawing.Point]::new($Coords[$i], $Coords[$i+1])
        }
        $Canvas.FillPolygon($brush, $points)
    } finally { $brush.Dispose() }
}

# Draw at each target size to keep the icon crisp on the taskbar and in Explorer.
$sizes = @(16, 24, 32, 48, 64, 128, 256)
$writer = [IO.BinaryWriter]::new([IO.File]::Create($Output))
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    $images = [Collections.Generic.List[byte[]]]::new()
    foreach ($size in $sizes) {
        $bitmap = [Drawing.Bitmap]::new($size, $size)
        $g = [Drawing.Graphics]::FromImage($bitmap)
        $stream = [IO.MemoryStream]::new()
        try {
            $g.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
            $g.ScaleTransform(($size / 64.0), ($size / 64.0))
            Add-IconPolygon $g '#123D43' @(32,1,60,16,60,48,32,63,4,48,4,16)
            Add-IconPolygon $g '#63E2C0' @(32,1,60,16,32,31,4,16)
            Add-IconPolygon $g '#0C867C' @(4,16,32,31,32,63,4,48)
            Add-IconPolygon $g '#14515A' @(32,31,60,16,60,48,32,63)
            Add-IconPolygon $g '#FFFFFF' @(12,27,24,34,24,40,12,33)
            Add-IconPolygon $g '#FFFFFF' @(12,38,24,45,24,51,12,44)
            Add-IconPolygon $g '#FFD485' @(45,30,56,33,45,49,45,43,36,48,36,41,45,36)
            $bitmap.Save($stream, [Drawing.Imaging.ImageFormat]::Png)
            $images.Add($stream.ToArray())
            $writer.Write([byte]($size % 256))
            $writer.Write([byte]($size % 256))
            $writer.Write([uint16]0)
            $writer.Write([uint16]1)
            $writer.Write([uint16]32)
            $writer.Write([int]$stream.Length)
            $writer.Write([int]$offset)
            $offset += $stream.Length
        }
        finally { $stream.Dispose(); $g.Dispose(); $bitmap.Dispose() }
    }
    foreach ($image in $images) { $writer.Write($image) }
}
finally { $writer.Dispose() }
