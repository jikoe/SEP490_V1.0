param(
    [string]$Results = (Join-Path $env:TEMP ("XumReview-" + (Get-Date -Format "yyyyMMdd-HHmmss"))),
    [string]$TestSqlServer,
    [switch]$BrowserOnly
)
$ErrorActionPreference = "Stop"
New-Item -ItemType Directory -Path $Results -Force | Out-Null
$Results = (Resolve-Path $Results).Path
$originalNode = $env:NODE_PATH
$originalChrome = $env:CHROME_PATH
$originalServer = $env:AGRISUSTAIN_TEST_SQL_SERVER
$originalConnection = $env:AGRISUSTAIN_TEST_SQL_CONNECTION
Push-Location $PSScriptRoot
try {
    $runtime = Join-Path $HOME '.cache\codex-runtimes\codex-primary-runtime\dependencies\node\node_modules'
    if (Test-Path "$runtime\playwright") { $env:NODE_PATH = "$runtime;$originalNode" }
    if (!$originalChrome -and (Test-Path "$env:ProgramFiles\Google\Chrome\Application\chrome.exe")) {
        $env:CHROME_PATH = "$env:ProgramFiles\Google\Chrome\Application\chrome.exe"
    }
    node UT3X/FarmReviewBrowser.cjs | Tee-Object "$Results\browser.log"
    if ($LASTEXITCODE) { throw "Browser checks failed. See $Results" }
    node UT3X/ReviewExtra.cjs | Tee-Object "$Results\extra.log"
    if ($LASTEXITCODE) { throw "Additional browser checks failed. See $Results" }
    node UT2X/ReviewForms.cjs | Tee-Object "$Results\forms.log"
    if ($LASTEXITCODE) { throw "Form checks failed. See $Results" }
    node UT1X/ReviewCart.cjs | Tee-Object "$Results\cart.log"
    if ($LASTEXITCODE) { throw "Cart checks failed. See $Results" }
    if ($BrowserOnly) { return }
    # Use the current application project. Do not use a stale assembly or a production connection.
    $env:AGRISUSTAIN_TEST_SQL_CONNECTION = $null
    $env:AGRISUSTAIN_TEST_SQL_SERVER = $TestSqlServer
    if (!$TestSqlServer) { Write-Warning 'SQL tests skipped. Use -TestSqlServer with an isolated test instance.' }
    $names = @('AgriSustain.UT2X.Integration.', '.CommerceApiTests.', '.CommerceSqlTests.',
        '.AdditionalCommerceSqlTests.', '.FarmerRevenuePayoutIntegrationTests.', '.FarmReviewRevenueTests.', '.FarmReviewErrorMessages.')
    $filter = ($names | ForEach-Object { "FullyQualifiedName~$_" }) -join '|'
    dotnet test AgriSustain.IntegrationTests.csproj -c Release --filter $filter --results-directory $Results --logger 'trx;LogFileName=Xum.trx'
    if ($LASTEXITCODE) { throw "Build or tests failed. See $Results" }
} finally {
    Pop-Location
    $env:NODE_PATH = $originalNode
    $env:CHROME_PATH = $originalChrome
    $env:AGRISUSTAIN_TEST_SQL_SERVER = $originalServer
    $env:AGRISUSTAIN_TEST_SQL_CONNECTION = $originalConnection
    Write-Output "Results: $Results"
}
