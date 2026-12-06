param(
    [switch]$Run,   # run the eval tests first
    [switch]$Show,  # open the report when it's built
    [string]$ResultsDir = "EvalResults"   # "CalibrationResults" for the judge calibration runs
)

# Builds a standalone HTML report from the evaluation results that tests/CarvedRock.EvalTests
# writes to EvalResults/. Every run is kept as its own "execution", so the report can compare them.
# (test-with-coverage.ps1 deletes TestResults/ on purpose; this folder is separate so history survives.)
#
#   ./eval-report.ps1            build the report from the results already on disk
#   ./eval-report.ps1 -Run -Show run the evals, build the report, open it
#   ./eval-report.ps1 -ResultsDir CalibrationResults -Show   report on the judge calibration runs

$resultsDir = Join-Path $PSScriptRoot $ResultsDir
$report = Join-Path $resultsDir "report.html"

if ($Run) {
    dotnet run --project (Join-Path $PSScriptRoot "tests/CarvedRock.EvalTests")

    # A failing eval is a result, not a reason to stop: the report is how you look at the failure.
    if ($LASTEXITCODE -ne 0) {
        Write-Warning "The eval tests exited with code $LASTEXITCODE. Building the report anyway."
    }
}

if (-not (Test-Path $resultsDir)) {
    Write-Error "No results found at $resultsDir. Run the evals first: ./eval-report.ps1 -Run"
    exit 1
}

dotnet tool restore | Out-Null
# aieval logs one "Execution: ... Scenario: ... Iteration: ..." line per saved result (about a hundred
# for a calibration run) and has no switch to turn that off, so filter those lines out.
# The "Report: <path>" line and any warnings or errors still come through.
dotnet aieval report --path $resultsDir --output $report 2>&1 |
    ForEach-Object { "$_" } |
    Where-Object { $_ -notmatch '^info: aieval\[0\] Execution: ' }

# The report has no token totals, so print the latest run's usage (saved by the eval tests).
$usageFile = Get-ChildItem (Join-Path $resultsDir "usage") -Filter *.json -ErrorAction SilentlyContinue |
    Sort-Object Name | Select-Object -Last 1
if ($usageFile) {
    Write-Host "`nToken usage for execution $($usageFile.BaseName):"
    (Get-Content $usageFile.FullName -Raw | ConvertFrom-Json).usage |
        Format-Table role, model, calls, inputTokens, outputTokens, totalTokens -AutoSize
}

if ($Show) {
    Invoke-Item $report
}
