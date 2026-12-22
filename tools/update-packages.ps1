<#
.SYNOPSIS
    Writes a published release into the winget manifest (packaging\winget) and the Scoop manifest (bucket).

.DESCRIPTION
    Run it after the release workflow has published the files. The checksums come from the release's SHA256SUMS.txt.
    Commit bucket\sshelfy.json to main for Scoop; the winget files go to microsoft/winget-pkgs as a pull request,
    into manifests\s\sshelfy\sshelfy\<version>.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\update-packages.ps1 -Version 1.2.0
#>
param(
    # Without it: the latest release.
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version
)

$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
$root = Split-Path $PSScriptRoot -Parent
$api = 'https://api.github.com/repos/sshelfy/sshelfy/releases/'
$release = Invoke-RestMethod ($api + $(if ($Version) { "tags/v$Version" } else { 'latest' }))
$Version = $release.tag_name.TrimStart('v')
# PowerShell 7 already turns the time into a date, Windows PowerShell leaves the text.
$date = ([datetime]$release.published_at).ToUniversalTime().ToString('yyyy-MM-dd')

$sums = (New-Object Net.WebClient).DownloadString("https://github.com/sshelfy/sshelfy/releases/download/v$Version/SHA256SUMS.txt")
function Get-Checksum([string]$name) {
    if ($sums -notmatch "(?m)^([0-9a-f]{64})\s+\*?$([regex]::Escape($name))\s*$") { throw "SHA256SUMS.txt of $Version does not list $name." }
    $Matches[1]
}
$setup = Get-Checksum "sshelfy-$Version-win-x64-setup.exe"
$zip = Get-Checksum "sshelfy-$Version-win-x64.zip"

# Every pattern must be found once, so a renamed field cannot silently keep its old value.
function Update-File([string]$path, [string[][]]$changes) {
    $file = Join-Path $root $path
    $text = [IO.File]::ReadAllText($file)
    foreach ($change in $changes) {
        if ([regex]::Matches($text, $change[0]).Count -ne 1) { throw "$path does not have exactly one match for $($change[0])" }
        $text = [regex]::Replace($text, $change[0], $change[1])
    }
    [IO.File]::WriteAllText($file, $text, (New-Object Text.UTF8Encoding $false))
    "Updated $path"
}

$old = '\d+\.\d+\.\d+'
$packageVersion = "(?m)(?<=^PackageVersion: )$old", $Version
Update-File 'packaging\winget\sshelfy.sshelfy.yaml' @(, $packageVersion)
Update-File 'packaging\winget\sshelfy.sshelfy.installer.yaml' @(
    $packageVersion,
    @('(?<=ReleaseDate: )[\d-]+', $date),
    @("(?<=/download/)v$old/sshelfy-$old(?=-win-x64-setup\.exe)", "v$Version/sshelfy-$Version"),
    @('(?<=InstallerSha256: )[0-9A-Fa-f]{64}', $setup.ToUpperInvariant()))
Update-File 'packaging\winget\sshelfy.sshelfy.locale.en-US.yaml' @(
    $packageVersion,
    @("(?<=/releases/tag/v)$old", $Version))
Update-File 'bucket\sshelfy.json' @(
    @("(?<=`"version`": `")$old", $Version),
    @("(?<=/download/)v$old/sshelfy-$old(?=-win-x64\.zip)", "v$Version/sshelfy-$Version"),
    @('(?<="hash": ")[0-9a-f]{64}', $zip))
"sshelfy $Version, released $date"
