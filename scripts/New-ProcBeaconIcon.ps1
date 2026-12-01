[CmdletBinding()]
param([Parameter(Mandatory)][string]$OutputPath)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
[xml]$asset = Get-Content -LiteralPath (Join-Path $PSScriptRoot '../branding/procbeacon.svg') -Raw
$frames = [System.Collections.Generic.List[byte[]]]::new()
$sizes = @(16,20,24,32,40,48,64,128,256)
foreach ($size in $sizes) {
    $bitmap = [Drawing.Bitmap]::new($size, $size, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    $stream = [IO.MemoryStream]::new()
    try {
        $graphics.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $graphics.ScaleTransform(($size / 32.0), ($size / 32.0))
        foreach ($rect in $asset.svg.rect) {
            $brush = [Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml($rect.fill))
            try {
                $x = [single]$rect.x; $y = [single]$rect.y
                $w = [single]$rect.width; $h = [single]$rect.height
                $d = 2 * [single]$rect.rx
                if ($d -eq 0) { $graphics.FillRectangle($brush, $x, $y, $w, $h); continue }
                $path = [Drawing.Drawing2D.GraphicsPath]::new()
                try {
                    $path.AddArc($x, $y, $d, $d, 180, 90)
                    $path.AddArc(($x + $w - $d), $y, $d, $d, 270, 90)
                    $path.AddArc(($x + $w - $d), ($y + $h - $d), $d, $d, 0, 90)
                    $path.AddArc($x, ($y + $h - $d), $d, $d, 90, 90)
                    $path.CloseFigure()
                    $graphics.FillPath($brush, $path)
                } finally { $path.Dispose() }
            } finally { $brush.Dispose() }
        }
        $bitmap.Save($stream, [Drawing.Imaging.ImageFormat]::Png)
        $frames.Add($stream.ToArray())
    } finally { $stream.Dispose(); $graphics.Dispose(); $bitmap.Dispose() }
}

$destination = [IO.Path]::GetFullPath($OutputPath)
[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination)) | Out-Null
$writer = [IO.BinaryWriter]::new([IO.File]::Create($destination))
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$frames.Count)
    $offset = 6 + 16 * $frames.Count
    for ($index = 0; $index -lt $frames.Count; $index++) {
        $side = [byte]($sizes[$index] % 256)
        $writer.Write($side); $writer.Write($side)
        $writer.Write([uint16]0)
        $writer.Write([uint16]1); $writer.Write([uint16]32)
        $writer.Write([uint32]($frames[$index].Length)); $writer.Write([uint32]$offset)
        $offset += $frames[$index].Length
    }
    foreach ($bytes in $frames) { $writer.Write([byte[]]$bytes) }
} finally { $writer.Dispose() }
