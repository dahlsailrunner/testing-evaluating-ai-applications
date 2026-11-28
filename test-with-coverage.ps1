param(
    [switch]$ShowReports,
    [switch]$IncludeEvals,  # also run the (slow, paid, LLM-judged) eval project and build its report
    [switch]$Dashboard      # send traces to a standalone Aspire dashboard and leave it running afterwards
)

Remove-Item -Recurse -Force -ErrorAction SilentlyContinue TestResults, coveragereport, "tests/CarvedRock.AppTests/bin/Debug/net11.0/playwright-artifacts"

# TUnit report aggregation (https://tunit.dev/docs/guides/report-aggregation):
# outside GitHub Actions there is no shared directory by default, so point every
# test process at one. Each process drops its JSON sidecar there and regenerates
# merged-report.html, so the last one to finish leaves a report covering all projects.
$aggregateDir = Join-Path $PSScriptRoot "TestResults/aggregate"
$env:TUNIT_AGGREGATE_DIR = $aggregateDir

# Standalone Aspire dashboard (https://aspire.dev/dashboard/standalone/): the dashboard the AppHost
# starts for itself disappears when a test run ends. This one outlives the run, so you can browse the
# traces afterwards. TUnit (and, through TUnit.Aspire, the app's services) export to the standard
# OTEL_EXPORTER_OTLP_ENDPOINT. Telemetry is held in memory only, so stopping the dashboard discards it.
$dashboardUrl = "http://localhost:18888"
if ($Dashboard) {
    $listening = Get-NetTCPConnection -LocalPort 18888 -State Listen -ErrorAction SilentlyContinue
    if ($listening) {
        Write-Host "An Aspire dashboard is already running at $dashboardUrl; sending this run's traces to it."
    }
    else {
        Start-Process aspire -WindowStyle Minimized -ArgumentList @(
            "dashboard", "run", "--nologo", "--non-interactive", "--allow-anonymous",
            "--frontend-url", $dashboardUrl,
            "--otlp-grpc-url", "http://localhost:4317",
            "--otlp-http-url", "http://localhost:4318") | Out-Null

        # Wait until it accepts connections so the first spans are not lost.
        for ($i = 0; $i -lt 30 -and -not (Get-NetTCPConnection -LocalPort 4317 -State Listen -ErrorAction SilentlyContinue); $i++) {
            Start-Sleep -Seconds 1
        }
    }
    $env:OTEL_EXPORTER_OTLP_ENDPOINT = "http://localhost:4317"

    # TUnit keeps at most 100 spans from the app under test per test (default), then prints
    # "External span cap of 100 reached" and drops the rest. One eval case touches the agent, MCP
    # server, API and database, so raise the cap well above what any case needs.
    $env:TUNIT_OTEL_MAX_EXTERNAL_SPANS = "5000"
}

# The eval tests are slow, cost money (LLM judge calls) and aren't deterministic, so a normal run leaves
# them out. They're tagged [Category("Evals")]; this filter excludes that tag from every project
# (dotnet test --project can't take several projects, so a filter is how a single command skips one).
$filter = @()
if (-not $IncludeEvals) {
    $filter = @("--treenode-filter", "/*/*/*/*[Category!=Evals]")
}

dotnet test @filter --coverage --coverage-output-format cobertura --coverage-settings testconfig.json

reportgenerator -reports:TestResults/*.cobertura.xml -targetdir:coveragereport -reporttypes:"Html;TextSummary;"

if ($IncludeEvals) {
    # The evals already ran above, so only build the report (and open it with -ShowReports).
    # EvalResults/ is not cleaned at the top of this script: eval history is kept between runs.
    & (Join-Path $PSScriptRoot "eval-report.ps1") -Show:$ShowReports
}

if ($Dashboard) {
    # Each test in the TUnit report carries its traceId, and the dashboard opens a trace by id, so
    # every failure gets a direct link to "why did this happen?". (The dashboard's search box
    # doesn't reliably find a trace by id.)
    $failed = Get-ChildItem (Join-Path $aggregateDir "*.tunit-report.json") -ErrorAction SilentlyContinue |
        ForEach-Object {
            $report = Get-Content $_.FullName -Raw | ConvertFrom-Json
            foreach ($group in $report.groups) {
                $group.tests | Where-Object { $_.status -notin "passed", "skipped" } |
                    ForEach-Object { [pscustomobject]@{ Project = $report.assemblyName; Test = $_.displayName; Trace = "$dashboardUrl/traces/detail/$($_.traceId)" } }
            }
        }
    if ($failed) {
        Write-Host "`nFailed tests and their traces:"
        $failed | Format-List
    }

    Write-Host "`nAspire dashboard (left running): $dashboardUrl"
    Write-Host "Stop it (and discard its telemetry) with:"
    Write-Host "  Get-NetTCPConnection -LocalPort 18888,4317,4318 -State Listen | Select-Object -ExpandProperty OwningProcess -Unique | Stop-Process -ErrorAction SilentlyContinue"
    if ($ShowReports) { Start-Process $dashboardUrl }   # a URL, not a path, so not Invoke-Item
}

if ($ShowReports) {
    Invoke-Item ./coveragereport/index.html

    $mergedReport = Join-Path $aggregateDir "merged-report.html"
    if (Test-Path $mergedReport) {
        Invoke-Item $mergedReport
    }
    else {
        Write-Warning "Aggregated TUnit report not found at $mergedReport"
    }
}