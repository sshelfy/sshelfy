<#
    Builds the sshelfy app icon from the logo image (tools/sshelfy-logo.webp).
    Output: src/Sshelfy.App/Assets/sshelfy.ico (16-256 px) and sshelfy.png (256 px), and the icons of the
    Microsoft Store package in packaging/msix/Assets.

    Any format Windows can decode works as the source (WebP, PNG, JPEG); use a square image of at
    least 256 px with a transparent background around the rounded square.

    Usage (Windows PowerShell): powershell -ExecutionPolicy Bypass -File tools/gen_app_icon.ps1
#>
param(
    [string]$Source = (Join-Path $PSScriptRoot "sshelfy-logo.webp"),
    [string]$OutDir = (Join-Path $PSScriptRoot "..\src\Sshelfy.App\Assets"),
    [string]$StoreDir = (Join-Path $PSScriptRoot "..\packaging\msix\Assets")
)

Add-Type -AssemblyName PresentationCore, WindowsBase
$ErrorActionPreference = "Stop"
New-Item -ItemType Directory -Force $OutDir, $StoreDir | Out-Null

$stream = [System.IO.File]::OpenRead((Resolve-Path $Source))
try {
    $decoder = [System.Windows.Media.Imaging.BitmapDecoder]::Create(
        $stream, [System.Windows.Media.Imaging.BitmapCreateOptions]::PreservePixelFormat,
        [System.Windows.Media.Imaging.BitmapCacheOption]::OnLoad)
    # The WebP decoder reports an unspecified pixel format, which drawing treats as opaque;
    # an explicit BGRA copy keeps the transparent corners.
    $logo = New-Object System.Windows.Media.Imaging.FormatConvertedBitmap(
        $decoder.Frames[0], [System.Windows.Media.PixelFormats]::Bgra32, $null, 0)
    $logo.Freeze()
} finally {
    $stream.Dispose()
}
if ($logo.PixelWidth -ne $logo.PixelHeight -or $logo.PixelWidth -lt 256) {
    throw "The logo must be square and at least 256 px (got $($logo.PixelWidth)x$($logo.PixelHeight))."
}

# $share: how much of the picture the logo fills; the rest is a transparent margin.
function Render([int]$size, [double]$share = 1) {
    # High-quality (Fant) downscaling keeps small sizes smooth instead of aliased.
    $visual = New-Object System.Windows.Media.DrawingVisual
    [System.Windows.Media.RenderOptions]::SetBitmapScalingMode($visual, [System.Windows.Media.BitmapScalingMode]::HighQuality)
    $dc = $visual.RenderOpen()
    $side = [math]::Round($size * $share)
    $margin = ($size - $side) / 2
    $dc.DrawImage($logo, (New-Object System.Windows.Rect($margin, $margin, $side, $side)))
    $dc.Close()
    $bitmap = New-Object System.Windows.Media.Imaging.RenderTargetBitmap($size, $size, 96, 96, [System.Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)

    $encoder = New-Object System.Windows.Media.Imaging.PngBitmapEncoder
    $encoder.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $ms = New-Object System.IO.MemoryStream
    $encoder.Save($ms)
    , $ms.ToArray()
}

# ICO with PNG-compressed entries (supported since Windows Vista).
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$images = New-Object 'System.Collections.Generic.List[byte[]]'
foreach ($size in $sizes) { $images.Add([byte[]](Render $size)) }

$ico = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter $ico
$w.Write([UInt16]0); $w.Write([UInt16]1); $w.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $dim = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([UInt16]1); $w.Write([UInt16]32)
    $w.Write([UInt32]$images[$i].Length); $w.Write([UInt32]$offset)
    $offset += $images[$i].Length
}
foreach ($img in $images) { $w.Write($img, 0, $img.Length) }
$w.Flush()
[System.IO.File]::WriteAllBytes((Join-Path $OutDir "sshelfy.ico"), $ico.ToArray())
[System.IO.File]::WriteAllBytes((Join-Path $OutDir "sshelfy.png"), $images[$images.Count - 1])

# Store package: names with scale-* and targetsize-* are how Windows finds the size it needs. The unplated versions
# are drawn on the taskbar without a coloured square behind them.
function Save-StoreIcon([string]$name, [int]$size, [double]$share = 1) {
    [System.IO.File]::WriteAllBytes((Join-Path (Resolve-Path $StoreDir) $name), [byte[]](Render $size $share))
}
foreach ($scale in 100, 200, 400) {
    Save-StoreIcon "StoreLogo.scale-$scale.png" (50 * $scale / 100)
    Save-StoreIcon "Square44x44Logo.scale-$scale.png" (44 * $scale / 100)
    Save-StoreIcon "Square150x150Logo.scale-$scale.png" (150 * $scale / 100) 0.66
}
foreach ($size in 16, 24, 32, 48, 256) {
    foreach ($form in '', '_altform-unplated', '_altform-lightunplated') {
        Save-StoreIcon "Square44x44Logo.targetsize-$size$form.png" $size
    }
}
"icons written to $OutDir and $StoreDir"
