<#
.SYNOPSIS
    Builds the Microsoft Store package (MSIX) of sshelfy.

.DESCRIPTION
    Publishes sshelfy for win-x64, fills the version into packaging\msix\AppxManifest.xml, indexes the icons and packs
    everything into artifacts\msix\sshelfy-<version>-x64.msix. The package is not signed: Microsoft signs it when the
    Store publishes it, so it cannot be installed by a double click before that.

    Needs the .NET SDK and the Windows SDK (makeappx, makepri).

.PARAMETER Version
    Three numbers, as in a release (1.3.0). The Store reserves the fourth and wants it to be 0.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\build-msix.ps1 -Version 1.3.0
#>
param(
    [Parameter(Mandatory)][ValidatePattern('^[1-9]\d*\.\d+\.\d+$')][string]$Version,
    [string]$OutDir
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (-not $OutDir) { $OutDir = Join-Path $root 'artifacts\msix' }
$layout = Join-Path $OutDir 'layout'
$package = Join-Path $OutDir "sshelfy-$Version-x64.msix"

function Find-SdkTool([string]$name) {
    $kits = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
    $tool = Get-ChildItem $kits -Directory -Filter '10.*' -ErrorAction SilentlyContinue |
        Sort-Object { [version]$_.Name } -Descending |
        ForEach-Object { Join-Path $_.FullName "x64\$name" } |
        Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $tool) { throw "$name not found. Install the Windows SDK." }
    $tool
}
$makeappx = Find-SdkTool 'makeappx.exe'
$makepri = Find-SdkTool 'makepri.exe'

if (Test-Path $layout) { Remove-Item -Recurse -Force $layout }
New-Item -ItemType Directory -Force $layout | Out-Null

# A folder rather than a single file: inside a package nothing has to be unpacked to a temporary folder at start.
$commit = ''
if ((Get-Command git -ErrorAction SilentlyContinue) -and (git -C $root rev-parse --verify --quiet HEAD)) {
    $commit = '+' + (git -C $root rev-parse HEAD).Trim()
}
dotnet publish (Join-Path $root 'src\Sshelfy.App\Sshelfy.App.csproj') -c Release -r win-x64 --self-contained true `
    -p:DebugType=embedded "-p:Version=$Version" "-p:InformationalVersion=$Version$commit" -o $layout
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)." }
Get-ChildItem $layout -Recurse -Filter *.pdb | Remove-Item -Force
Copy-Item (Join-Path $root 'LICENSE'), (Join-Path $root 'THIRD-PARTY-NOTICES.md') $layout
Copy-Item (Join-Path $root 'packaging\msix\Assets') $layout -Recurse

$manifest = New-Object System.Xml.XmlDocument
$manifest.PreserveWhitespace = $true
$manifest.Load((Join-Path $root 'packaging\msix\AppxManifest.xml'))
$manifest.Package.Identity.SetAttribute('Version', "$Version.0")
$manifest.Save((Join-Path $layout 'AppxManifest.xml'))

# resources.pri lets Windows pick the icon size that fits the screen. Only the icons are indexed, and all of them into
# one file: by default makepri splits the larger ones off for a bundle, and a single package would never load those.
$index = Join-Path $OutDir 'index'
if (Test-Path $index) { Remove-Item -Recurse -Force $index }
New-Item -ItemType Directory $index | Out-Null
Copy-Item (Join-Path $layout 'Assets') $index -Recurse
$configPath = Join-Path $OutDir 'priconfig.xml'
& $makepri createconfig /cf $configPath /dq en-US /o | Out-Null
if ($LASTEXITCODE -ne 0) { throw "makepri createconfig failed ($LASTEXITCODE)." }
$config = New-Object System.Xml.XmlDocument
$config.Load($configPath)
foreach ($packaging in @($config.SelectNodes('/resources/packaging'))) { [void]$config.DocumentElement.RemoveChild($packaging) }
$config.Save($configPath)
& $makepri new /pr $index /cf $configPath /mn (Join-Path $layout 'AppxManifest.xml') /of (Join-Path $layout 'resources.pri') /o | Out-Null
if ($LASTEXITCODE -ne 0) { throw "makepri new failed ($LASTEXITCODE)." }
Remove-Item -Recurse $index, $configPath

& $makeappx pack /d $layout /p $package /o | Out-Null
if ($LASTEXITCODE -ne 0) { throw "makeappx failed ($LASTEXITCODE). Run it without | Out-Null to see why." }

Write-Host "Built $package ($([math]::Round((Get-Item $package).Length / 1MB)) MB)" -ForegroundColor Green
if ($manifest.Package.Identity.Publisher -like '*PARTNER-CENTER*') {
    Write-Warning 'The identity in packaging\msix\AppxManifest.xml is still a placeholder; Partner Center will refuse this package.'
}
