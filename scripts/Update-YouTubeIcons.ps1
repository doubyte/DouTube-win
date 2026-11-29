$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$assetRoot = Join-Path (Split-Path $PSScriptRoot -Parent) 'src\DouTube\Assets'
$sourcePath = Join-Path $assetRoot 'YouTubePwa.png'
if (!(Test-Path -LiteralPath $sourcePath)) { throw 'Download the official YouTube PWA PNG first.' }
$source = [System.Drawing.Bitmap]::new($sourcePath)
function Resize-OfficialIcon([int]$Size) {
    $bitmap = [System.Drawing.Bitmap]::new($Size,$Size,[System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    try {
        $graphics.Clear([System.Drawing.Color]::Transparent)
        $graphics.CompositingMode = [System.Drawing.Drawing2D.CompositingMode]::SourceCopy
        $graphics.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $graphics.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $graphics.DrawImage($source,[System.Drawing.Rectangle]::new(0,0,$Size,$Size))
    }
    finally { $graphics.Dispose() }
    return ,$bitmap
}
try {
    foreach ($size in 44,50,150,256) {
        $bitmap = Resize-OfficialIcon $size
        try { $bitmap.Save((Join-Path $assetRoot ('Logo'+$size+'.png')),[System.Drawing.Imaging.ImageFormat]::Png) }
        finally { $bitmap.Dispose() }
    }
    foreach ($size in 16,20,24,30,32,36,40,44,48,60,64,72,80,96,256) {
        $bitmap = Resize-OfficialIcon $size
        try { $bitmap.Save((Join-Path $assetRoot ('Logo44.targetsize-'+$size+'_altform-unplated.png')),[System.Drawing.Imaging.ImageFormat]::Png) }
        finally { $bitmap.Dispose() }
    }
    $frames = [System.Collections.Generic.List[byte[]]]::new()
    $sizes = @(16,20,24,32,40,48,64,96,128,192,256)
    foreach ($size in $sizes) {
        $bitmap = Resize-OfficialIcon $size
        $stream = [System.IO.MemoryStream]::new()
        try { $bitmap.Save($stream,[System.Drawing.Imaging.ImageFormat]::Png); $frames.Add($stream.ToArray()) }
        finally { $bitmap.Dispose(); $stream.Dispose() }
    }
    $iconStream = [System.IO.File]::Create((Join-Path $assetRoot 'App.ico'))
    $writer = [System.IO.BinaryWriter]::new($iconStream)
    try {
        $writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
        $offset = 6 + 16 * $sizes.Count
        for ($index = 0; $index -lt $sizes.Count; $index++) {
            $dimension = if ($sizes[$index] -eq 256) { 0 } else { $sizes[$index] }
            $writer.Write([byte]$dimension); $writer.Write([byte]$dimension)
            $writer.Write([byte]0); $writer.Write([byte]0)
            $writer.Write([uint16]1); $writer.Write([uint16]32)
            $writer.Write([uint32]$frames[$index].Length); $writer.Write([uint32]$offset)
            $offset += $frames[$index].Length
        }
        foreach ($frame in $frames) { $writer.Write([byte[]]$frame) }
    }
    finally { $writer.Dispose() }
    Write-Output ('Generated official YouTube icon assets with '+$sizes.Count+' ICO resolutions.')
}
finally { $source.Dispose() }
