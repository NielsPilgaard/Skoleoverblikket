<#
.SYNOPSIS
    Runs a k6 load scenario from loadtest/ against the local Aspire stack, or with -Prod against
    skoleoverblikket.dk (task 80).
.DESCRIPTION
    Needs k6 (winget install --id GrafanaLabs.k6 -e), a running Aspire stack, and a seeded school
    (seed-load or seed-demo in the Aspire dashboard). Opens k6's live dashboard and saves an HTML
    report in loadtest/results/. With loadtest/.env it also sends the metrics to Grafana Cloud,
    tagged with a test id, for the "Skoleoverblikket – Load test" dashboard.

    -Prod uses the logins scripts/loadtest-prod.ps1 seeded (loadtest/.logins-prod/), refuses school
    hours, and k6 stops by itself once errors or latency would hurt real schools.
.EXAMPLE
    pwsh scripts/loadtest.ps1 -Scenario morning
    pwsh scripts/loadtest.ps1 -Scenario morning -School hyldebakkeskolen -Duration 5m -Intensity 5
#>
param(
    [ValidateSet('morning')]
    [string]$Scenario = 'morning',
    # File name in loadtest/.logins/ without .json: storskolen, hyldebakkeskolen, laerkely-friskole …
    [string]$School = 'storskolen',
    # How long the full load holds, after a 2-minute ramp.
    [string]$Duration = '10m',
    # Divides think time: 10 makes every person ten times as busy.
    [double]$Intensity = 1,
    # Keep metrics local even when loadtest/.env exists.
    [switch]$NoGrafana,
    # Against skoleoverblikket.dk instead of the local stack.
    [switch]$Prod,
    # With -Prod: run anyway on a weekday between 06 and 18, while schools use the app.
    [switch]$DuringSchoolHours
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$loadtest = Join-Path $root 'loadtest'

if (-not (Get-Command k6 -ErrorAction SilentlyContinue)) {
    throw 'k6 is not installed. Run: winget install --id GrafanaLabs.k6 -e (then open a new terminal).'
}
$logins = if ($Prod) { '.logins-prod' } else { '.logins' }
if (-not (Test-Path (Join-Path $loadtest "$logins/$School.json"))) {
    throw ($Prod ? "No prod logins for '$School' in loadtest/$logins/. Run scripts/loadtest-prod.ps1, which seeds first."
        : "No logins for '$School' in loadtest/$logins/. Start seed-load (or seed-demo) in the Aspire dashboard first.")
}

$targetEnv = @()
if ($Prod) {
    $now = [TimeZoneInfo]::ConvertTime([DateTimeOffset]::UtcNow, [TimeZoneInfo]::FindSystemTimeZoneById('Europe/Copenhagen'))
    if (-not $DuringSchoolHours -and $now.DayOfWeek -notin 'Saturday', 'Sunday' -and $now.Hour -ge 6 -and $now.Hour -lt 18) {
        throw "It is $($now.ToString('dddd HH:mm')) in Denmark: schools are using prod. Run after 18:00 or at the weekend, or pass -DuringSchoolHours."
    }
    $targetEnv = @('-e', 'PROD=1', '-e', 'API_URL=https://skoleoverblikket.dk', '-e', 'KEYCLOAK_URL=https://auth.skoleoverblikket.dk/realms/Skoleoverblikket')
} else {
    try {
        Invoke-WebRequest -Uri 'http://localhost:5000/health' -TimeoutSec 5 -SkipHttpErrorCheck | Out-Null
    } catch {
        throw 'The API is not answering on http://localhost:5000. Start the Aspire stack first.'
    }
}

$testId = "$($Prod ? 'prod-' : '')$Scenario-$School-$(Get-Date -Format 'yyyyMMdd-HHmm')"
$results = Join-Path $loadtest 'results'
New-Item -ItemType Directory -Force $results | Out-Null

$env:K6_WEB_DASHBOARD = 'true'
$env:K6_WEB_DASHBOARD_OPEN = 'true'
$env:K6_WEB_DASHBOARD_EXPORT = Join-Path $results "$testId.html"

$outputs = @()
$envFile = Join-Path $loadtest '.env'
if (-not $NoGrafana -and (Test-Path $envFile)) {
    foreach ($line in Get-Content $envFile) {
        if ($line -match '^\s*([A-Z0-9_]+)\s*=\s*(.+?)\s*$') {
            Set-Item "env:$($Matches[1])" $Matches[2]
        }
    }
    # Native histograms keep percentiles exact per time window in Grafana.
    $env:K6_PROMETHEUS_RW_TREND_AS_NATIVE_HISTOGRAM = 'true'
    $outputs = @('-o', 'experimental-prometheus-rw')
    Write-Host "Grafana: https://minimoeder.grafana.net/d/skoleoverblikket-loadtest?var-testid=$testId&from=now-30m&to=now"
} elseif (-not $NoGrafana) {
    Write-Warning 'No loadtest/.env, so metrics stay local (live dashboard and HTML report). See the load-test skill.'
}

Write-Host "Test id: $testId. Live dashboard: http://127.0.0.1:5665. Report: loadtest/results/$testId.html"
k6 run @outputs --tag "testid=$testId" @targetEnv -e "LOGINS_DIR=$logins" -e "SCHOOL=$School" -e "DURATION=$Duration" -e "INTENSITY=$Intensity" (Join-Path $loadtest "$Scenario.js")
exit $LASTEXITCODE
