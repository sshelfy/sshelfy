# Turns each failed test in the .trx files under a folder into an error annotation, so the test's name and message
# show on the run's page without opening the log (which needs a signed-in account).
param([Parameter(Mandatory)][string]$Folder)

function Format-Message([string]$Text) { $Text.Replace('%', '%25').Replace("`r", '%0D').Replace("`n", '%0A') }
function Format-Title([string]$Text) { (Format-Message $Text).Replace(':', '%3A').Replace(',', '%2C') }

foreach ($file in Get-ChildItem -Path $Folder -Filter *.trx -Recurse -ErrorAction SilentlyContinue) {
    [xml]$trx = Get-Content -Raw -LiteralPath $file.FullName
    foreach ($result in @($trx.TestRun.Results.UnitTestResult) | Where-Object { $_.outcome -eq 'Failed' }) {
        $info = $result.Output.ErrorInfo
        $text = @($info.Message, $info.StackTrace) | Where-Object { $_ } | ForEach-Object { $_.Trim() }
        Write-Output "::error title=$(Format-Title $result.testName)::$(Format-Message ($text -join "`n"))"
    }
}
