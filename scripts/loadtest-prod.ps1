#Requires -Version 7.4
<#
.SYNOPSIS
    Load-tests production: seeds load-test schools, runs k6 against skoleoverblikket.dk, deletes the
    schools again (task 80). Dry run unless you pass -Apply.

.DESCRIPTION
    The seed tool (api/tools/Skoleoverblikket.LoadSeed) runs on the VPS in the API's own image and
    network, with the API's settings read from its container. Prod's database password and Keycloak
    secret never leave the server. Every run picks a new random password for the generated logins,
    and loadtest/.logins-prod/ (gitignored) is the only place it is written.

      1. Seed:  Storskolen (800 students, every login) and -TypicalSchools typical schools.
      2. Load:  scripts/loadtest.ps1 -Prod. k6 stops by itself once errors or latency would hurt real
                schools; log in yourself meanwhile with the logins in loadtest/.logins-prod/.
      3. Reset: deletes every generated school, its logins and files. Runs even when 1 or 2 fail.

    Refuses weekdays 06–18 Danish time, when schools use the app. The tool refuses when prod runs other
    migrations than this checkout, so run it from the commit prod runs. Generated addresses end in
    .test, which the API never emails.

        pwsh scripts/loadtest-prod.ps1 -Prod ubuntu@<vps>            # checks only
        pwsh scripts/loadtest-prod.ps1 -Prod ubuntu@<vps> -Apply
        pwsh scripts/loadtest-prod.ps1 -Prod ubuntu@<vps> -ResetOnly -Apply   # after a crashed run

.PARAMETER Prod
    SSH target of the VPS, e.g. ubuntu@203.0.113.10 or a Host alias from ~/.ssh/config.
#>
param(
    [Parameter(Mandatory)]
    [string]$Prod,
    [int]$TypicalSchools = 5,
    # Passed to scripts/loadtest.ps1.
    [string]$School = 'storskolen',
    [string]$Duration = '10m',
    [double]$Intensity = 1,
    # Only delete the generated schools, e.g. after a run that stopped before its reset.
    [switch]$ResetOnly,
    # Run anyway on a weekday between 06 and 18, while schools use the app.
    [switch]$DuringSchoolHours,
    [switch]$Apply
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$logins = Join-Path $root 'loadtest/.logins-prod'
# Windows' own tar: Git's GNU tar reads "C:\..." as a remote host.
$tar = $IsWindows ? (Join-Path $env:SystemRoot 'System32/tar.exe') : 'tar'

function Invoke-Vps([string]$Script, [switch]$Capture) {
    $psi = [System.Diagnostics.ProcessStartInfo]::new('ssh')
    foreach ($a in '-o', 'BatchMode=yes', '-o', 'ConnectTimeout=15', $Prod, 'bash -s') { $psi.ArgumentList.Add($a) }
    $psi.RedirectStandardInput = $true
    $psi.RedirectStandardOutput = [bool]$Capture
    $psi.StandardInputEncoding = [Text.UTF8Encoding]::new($false)
    $p = [System.Diagnostics.Process]::Start($psi)
    $p.StandardInput.Write(("set -euo pipefail`n" + $Script).Replace("`r`n", "`n"))
    $p.StandardInput.Close()
    $out = if ($Capture) { $p.StandardOutput.ReadToEnd() } else { $null }
    $p.WaitForExit()
    if ($p.ExitCode -eq 255) { throw "Can't SSH to $Prod. Check that this works: ssh $Prod" }
    if ($p.ExitCode -ne 0) { throw "A command on the VPS failed (exit $($p.ExitCode)). See the output above." }
    if ($Capture) { return $out.TrimEnd() }
}

$now = [TimeZoneInfo]::ConvertTime([DateTimeOffset]::UtcNow, [TimeZoneInfo]::FindSystemTimeZoneById('Europe/Copenhagen'))
if (-not $DuringSchoolHours -and $now.DayOfWeek -notin 'Saturday', 'Sunday' -and $now.Hour -ge 6 -and $now.Hour -lt 18) {
    throw "It is $($now.ToString('dddd HH:mm')) in Denmark: schools are using prod. Run after 18:00 or at the weekend, or pass -DuringSchoolHours."
}

# Exactly one running API container of ours: its image runs the tool, its settings and network are prod's.
$api = Invoke-Vps @'
docker ps --filter label=com.docker.compose.service=api --format '{{.ID}} {{.Image}}' | grep 'skoleoverblikket-api' || true
'@ -Capture
$rows = @($api -split "`n" | Where-Object { $_ })
if ($rows.Count -ne 1) { throw "Expected one running skoleoverblikket-api container on $Prod, found $($rows.Count)." }
$apiId, $image = $rows[0] -split ' ', 2
Write-Host "API container $apiId ($image)"

if (-not $Apply) {
    Write-Host "Dry run. With -Apply: $($ResetOnly ? 'delete the generated schools' : "seed Storskolen and $TypicalSchools typical schools, run k6 on '$School' for $Duration (intensity $Intensity), delete the schools") in PRODUCTION."
    return
}

$out = Join-Path ([IO.Path]::GetTempPath()) "loadseed-$([guid]::NewGuid().ToString('N'))"
dotnet publish (Join-Path $root 'api/tools/Skoleoverblikket.LoadSeed') -c Release -o "$out/seed" --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish of the seed tool failed.' }
New-Item -ItemType Directory -Force "$out/seed/logins", $logins | Out-Null
Copy-Item "$logins/*.json" "$out/seed/logins" -ErrorAction SilentlyContinue
& $tar -czf "$out/seed.tgz" -C "$out/seed" .
if ($LASTEXITCODE -ne 0) { throw 'Packing the seed tool failed.' }

$remote = Invoke-Vps 'mktemp -d /tmp/loadseed.XXXXXX' -Capture
function Invoke-Seed([string]$Arguments) {
    # --network container: shares the API's network, so the database resolves as it does for the API.
    # Only the settings the tool needs are copied from the API, straight into docker, never to disk.
    # The container is looked up again each time: a deploy during the run replaces it.
    Invoke-Vps @"
read -r api image < <(docker ps --filter label=com.docker.compose.service=api --format '{{.ID}} {{.Image}}' | grep 'skoleoverblikket-api' | head -n 1)
docker run --rm --network container:`$api --user "`$(id -u):`$(id -g)" -e HOME=/tmp \
  --env-file <(docker exec `$api env | grep -E '^(ConnectionStrings__|Keycloak__|ObjectStorage__|Stripe__)') \
  -e DOTNET_ENVIRONMENT=Production -e LoadSeed__LoginsDir=/seed/logins \
  -v ${remote}:/seed --entrypoint dotnet `$image /seed/Skoleoverblikket.LoadSeed.dll $Arguments
"@
}
function Receive-Logins {
    Invoke-Vps "tar -czf $remote/logins.tgz -C $remote/logins ."
    scp -q "${Prod}:$remote/logins.tgz" "$out/logins.tgz"
    if ($LASTEXITCODE -ne 0) { throw 'Copying the login files back failed.' }
    Remove-Item "$logins/*.json" -ErrorAction SilentlyContinue
    & $tar -xzf "$out/logins.tgz" -C $logins
}

$k6Exit = 0
try {
    scp -q "$out/seed.tgz" "${Prod}:$remote/seed.tgz"
    if ($LASTEXITCODE -ne 0) { throw 'Copying the seed tool to the VPS failed.' }
    Invoke-Vps "tar -xzf $remote/seed.tgz -C $remote && rm $remote/seed.tgz"

    try {
        if (-not $ResetOnly) {
            try {
                Invoke-Seed "load --large-schools 1 --typical-schools $TypicalSchools --prod"
            } finally {
                Receive-Logins
            }
            & (Join-Path $PSScriptRoot 'loadtest.ps1') -Prod -School $School -Duration $Duration -Intensity $Intensity -DuringSchoolHours:$DuringSchoolHours
            $k6Exit = $LASTEXITCODE
        }
    } finally {
        Write-Host 'Deleting the generated schools from prod…'
        Invoke-Seed 'reset --prod'
        Receive-Logins
    }
} finally {
    Invoke-Vps "rm -rf $remote"
    Remove-Item -Recurse -Force $out -ErrorAction SilentlyContinue
}
exit $k6Exit
