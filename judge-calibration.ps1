param(
    [switch]$ShowReports   # open the reports when the run is done
)

# Runs ONLY the judge calibration tests (tests/CarvedRock.EvalTests/JudgeCalibrationTests.cs): the tests
# that check each judge and judge model against answers a human scored by hand. They are paid (judge
# calls) but need no agent calls. No coverage, and no other project or eval is run.
#
# At the end of the run the tests print a summary table: for each judge model, is it within the agreement
# thresholds on every judge, and how does it compare with the current one (plus cost per call).
#
# Two reports come out of a run:
#   - the TUnit report: the human-vs-judge agreement tables and the repeat-scoring lines (test output)
#   - the AI evaluation report (CalibrationResults/report.html): each judge's score, reason and
#     step-by-step thinking per answer, grouped by judge model, with the human score as a tag
# CalibrationResults/ is not cleaned: like EvalResults/, every run is kept as its own execution.
#
#   ./judge-calibration.ps1                 run the tests and build the AI evaluation report
#   ./judge-calibration.ps1 -ShowReports    ... and open both reports

# TUnit report aggregation (https://tunit.dev/docs/guides/report-aggregation): point the test process at
# one folder so it leaves a merged-report.html. Start that folder fresh so the report covers only this run.
# (Other results in TestResults/ are left alone.)
$aggregateDir = Join-Path $PSScriptRoot "TestResults/aggregate"
Remove-Item -Recurse -Force -ErrorAction SilentlyContinue $aggregateDir
$env:TUNIT_AGGREGATE_DIR = $aggregateDir

dotnet run --project (Join-Path $PSScriptRoot "tests/CarvedRock.EvalTests") `
    --treenode-filter "/*/*/JudgeCalibrationTests/*"
$exitCode = $LASTEXITCODE

# A failing calibration test is a finding (a judge you shouldn't trust yet), not a reason to
# skip the report: the report is where you read the human-vs-judge tables.
if ($exitCode -ne 0) {
    Write-Warning "Some calibration tests failed (exit code $exitCode). Read the report for the details."
}

# The AI evaluation report over everything in CalibrationResults/ (opens it with -ShowReports).
if (Test-Path (Join-Path $PSScriptRoot "CalibrationResults")) {
    & (Join-Path $PSScriptRoot "eval-report.ps1") -ResultsDir "CalibrationResults" -Show:$ShowReports
}
else {
    Write-Warning "No CalibrationResults/ folder: the tests did not get as far as scoring anything."
}

if ($ShowReports) {
    $mergedReport = Join-Path $aggregateDir "merged-report.html"
    if (Test-Path $mergedReport) {
        Invoke-Item $mergedReport
    }
    else {
        Write-Warning "Aggregated TUnit report not found at $mergedReport"
    }
}

exit $exitCode
