#Requires -Version 7.1
<#
.SYNOPSIS
    Creates "Smoketest Friskole", the school the CD smoke test logs in to, through the public API.

.DESCRIPTION
    Production seeds nothing (AGENTS.md, Security), so after a rebuild without the app or Keycloak
    database the smoke school has to come back from outside, like any other client of the API:

      - the school and its admin login (SMOKE_USER, SMOKE_PASSWORD) through the signup endpoint
      - with -Superadmin: free access, so no Stripe subscription is needed after the trial
      - a time slot template, two lokaler, two lærere, two klasser and one schema with lektioner,
        enough for web/tests/smoke/smoke.spec.ts

    Only fake data. Lærere get no email, so nobody is invited. Idempotent by name: a second run finds
    what exists and changes nothing. Without -Apply it only prints what it would do.

        $env:SMOKE_USER = "<the GitHub secret's value>"
        $env:SMOKE_PASSWORD = Read-Host -MaskInput
        pwsh scripts/seed-smoke-school.ps1 -Superadmin <your superadmin email>
        pwsh scripts/seed-smoke-school.ps1 -Superadmin <your superadmin email> -Apply

.PARAMETER AppBase
    The app, which also serves the API under /api. Default: https://app.skoleoverblikket.dk

.PARAMETER KeycloakBase
    Keycloak's public address. Default: https://auth.skoleoverblikket.dk

.PARAMETER Superadmin
    Your superadmin login. The script asks for its password and app code, to give the school free
    access. Without it the school runs on its 30-day trial, and the smoke test fails after that.

.PARAMETER Apply
    Make the changes. Without it, nothing is changed.
#>

param(
    [string]$AppBase = "https://app.skoleoverblikket.dk",
    [string]$KeycloakBase = "https://auth.skoleoverblikket.dk",
    [string]$SchoolName = "Smoketest Friskole",
    [string]$Superadmin,
    # Asked for when left out. Only for tests against a local stack: a password here lands in shell history.
    [string]$SuperadminPassword,
    [string]$SuperadminOtp,
    [switch]$Apply
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$user = $env:SMOKE_USER
$password = $env:SMOKE_PASSWORD
if (-not $user -or -not $password) {
    Write-Host "Set `$env:SMOKE_USER and `$env:SMOKE_PASSWORD to the smoke login (the GitHub secrets' values)." -ForegroundColor Red
    exit 1
}

$app = $AppBase.TrimEnd('/')
$tokenUrl = "$($KeycloakBase.TrimEnd('/'))/realms/Skoleoverblikket/protocol/openid-connect/token"

# ── Report ──────────────────────────────────────────────────────────────────────

$pending = 0
function Report([string]$State, [string]$What, [string]$Detail = "") {
    if ($State -notin "ok", "skip") { $script:pending++ }
    $color = @{ ok = "DarkGray"; skip = "DarkGray"; create = "Yellow"; change = "Yellow" }[$State]
    $line = "  [{0,-6}] {1}" -f $State, $What
    if ($Detail) { $line += " - $Detail" }
    Write-Host $line -ForegroundColor $color
}

# ── API ─────────────────────────────────────────────────────────────────────────

# Null when Keycloak refuses the login (a wrong password and a missing user look the same).
function Get-Token([string]$Username, [string]$Secret, [string]$Otp) {
    $body = @{ grant_type = "password"; client_id = "skoleoverblikket-web"; username = $Username; password = $Secret; scope = "openid profile roles tenant" }
    if ($Otp) { $body.totp = $Otp }
    try { (Invoke-RestMethod -Method Post -Uri $tokenUrl -Body $body).access_token }
    catch {
        if ($_.Exception.Response.StatusCode -in 400, 401) { return $null }
        throw
    }
}

function Invoke-Api([string]$Token, [string]$Method, [string]$Path, $Body = $null) {
    $params = @{ Method = $Method; Uri = "$app/api/v1/$Path"; Headers = @{ Authorization = "Bearer $Token" } }
    if ($null -ne $Body) {
        $params.Body = ConvertTo-Json -InputObject $Body -Depth 10 -Compress
        $params.ContentType = "application/json; charset=utf-8"
    }
    try {
        # Invoke-RestMethod passes a JSON array on as one object; writing it from a variable unrolls it.
        $result = Invoke-RestMethod @params
        $result
    }
    catch {
        $detail = if ($_.ErrorDetails) { $_.ErrorDetails.Message } else { $_.Exception.Message }
        throw "$Method $Path failed ($($_.Exception.Response.StatusCode)): $detail"
    }
}

# The school a login belongs to, from its token. Null when the login has none.
function Get-TenantId([string]$Token) {
    $payload = $Token.Split('.')[1].Replace('-', '+').Replace('_', '/')
    $payload += '=' * ((4 - $payload.Length % 4) % 4)
    $claims = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($payload)) | ConvertFrom-Json
    if ($claims.PSObject.Properties['tenant_id']) { $claims.tenant_id } else { $null }
}

# ── School and smoke login ──────────────────────────────────────────────────────

# An app code works once and a token lives a few minutes, so log in now and use the token throughout.
$superToken = $null
if ($Superadmin) {
    if (-not $SuperadminPassword) { $SuperadminPassword = Read-Host "Password for $Superadmin" -MaskInput }
    if (-not $PSBoundParameters.ContainsKey("SuperadminOtp")) { $SuperadminOtp = Read-Host "App code for $Superadmin" }
    $superToken = Get-Token $Superadmin $SuperadminPassword $SuperadminOtp
    $SuperadminPassword = $null
    if (-not $superToken) {
        Write-Host "Keycloak refused $Superadmin (password, app code, or a required action still pending: log in once in the browser)." -ForegroundColor Red
        exit 1
    }
}
function Find-School {
    @(Invoke-Api $superToken GET "admin/tenants" | Where-Object { $_.name -ceq $SchoolName })
}

Write-Host "School"
$token = Get-Token $user $password
if ($token) {
    $tenantId = Get-TenantId $token
    try { $settings = Invoke-Api $token GET "schools/settings" }
    catch {
        if ("$_" -notmatch '\((Unauthorized|Forbidden|NotFound)\)') { throw }
        # Signup creates the login before it saves the school, so a signup that stopped halfway leaves one.
        Write-Host "  Keycloak accepts $user, but the app gives it no school (tenant_id '$tenantId'). Check it's orphaned before deleting it: DEPLOYMENT.md, 'A smoke login without a school'." -ForegroundColor Red
        exit 1
    }
    if ($settings.name -cne $SchoolName) {
        Write-Host "  $user logs in to '$($settings.name)', not '$SchoolName'. Use another smoke login." -ForegroundColor Red
        exit 1
    }
    Report ok "$SchoolName, admin $user"
}
else {
    # The app database came back without Keycloak's: signup would make a second school by that name.
    if ($superToken -and @(Find-School).Count) {
        Write-Host "  $SchoolName exists, but $user can't log in to it. See DEPLOYMENT.md, 'The smoke school exists but its login doesn't'." -ForegroundColor Red
        exit 1
    }
    Report create "$SchoolName, admin $user" "through signup"
    if (-not $Apply) {
        Write-Host ""
        Write-Host "The rest is created after signup. Nothing was changed; run again with -Apply." -ForegroundColor Yellow
        exit 0
    }
    try {
        $created = Invoke-RestMethod -Method Post -Uri "$app/api/v1/tenants" -ContentType "application/json; charset=utf-8" -Body (ConvertTo-Json -Compress @{
                name = $SchoolName; adminEmail = $user; adminFirstName = "Smoke"; adminLastName = "Test"
                adminPassword = $password; acceptDataProcessingAgreement = $true
            })
    }
    catch {
        if ($_.Exception.Response.StatusCode -eq 409) {
            Write-Host "  The login $user exists, but SMOKE_PASSWORD doesn't match it. Fix the password in Keycloak or the variable." -ForegroundColor Red
            exit 1
        }
        throw
    }
    $token = $created.accessToken
    $tenantId = $created.id
    # The backoffice lists only schools with a subscription, and signup starts none. Starting it now lets a
    # later run that has lost the login still find this school, instead of signing up a second one.
    Invoke-Api $token GET "billing/subscription" | Out-Null
}

# ── Free access ─────────────────────────────────────────────────────────────────

Write-Host "Free access"
if (-not $Superadmin) {
    Report skip "free access" "pass -Superadmin; without it the smoke test fails when the trial ends"
}
else {
    # By the smoke login's own school, not by name: another school could carry the name.
    if (-not $tenantId) { throw "Found no school id for $user." }
    # Not found also means the school has no subscription yet; the grant starts one.
    $school = $null
    try { $school = Invoke-Api $superToken GET "admin/tenants/$tenantId" }
    catch { if ("$_" -notmatch '\(NotFound\)') { throw } }
    if ($school -and $school.freeAccessGrantedAt -and -not $school.freeAccessLastDay) {
        Report ok "free access, no end date"
    }
    else {
        Report change "free access" $(if ($school) { "grant, no end date" } else { "start the subscription and grant, no end date" })
        if ($Apply) {
            try { Invoke-Api $superToken PUT "admin/tenants/$tenantId/free-access" @{ lastDay = $null } | Out-Null }
            catch {
                if ("$_" -match '\(Conflict\)') { Write-Host "  The school has a Stripe subscription. Cancel it first, or leave it." -ForegroundColor Red; exit 1 }
                throw
            }
        }
    }
}

# ── Data ────────────────────────────────────────────────────────────────────────
# Each step lists first and creates only what's missing, so a second run changes nothing.

function Sync-Named([string]$Label, [string]$Path, [object[]]$Wanted) {
    $existing = @(Invoke-Api $token GET $Path)
    $byName = @{}
    foreach ($item in $existing) { $byName[$item.name] = $item }
    foreach ($w in $Wanted) {
        if ($byName.ContainsKey($w.name)) { Report ok "$Label $($w.name)"; continue }
        Report create "$Label $($w.name)"
        if ($Apply) { $byName[$w.name] = Invoke-Api $token POST $Path $w }
    }
    $byName
}

Write-Host "Data"
$slots = @(Invoke-Api $token GET "time-slots" | Where-Object { -not $_.isBreak } | Sort-Object startTime)
if ($slots.Count) {
    Report ok "time slot template"
}
else {
    Report create "time slot template" "08:00-14:00, 45 min"
    if ($Apply) {
        Invoke-Api $token PUT "time-slot-template" @{
            lessonDurationMinutes = 45; dayStartTime = "08:00:00"; dayEndTime = "14:00:00"
            activeDays = "Monday,Tuesday,Wednesday,Thursday,Friday"
            breaks = @(@{ startTime = "09:30:00"; durationMinutes = 15 }, @{ startTime = "12:00:00"; durationMinutes = 30 })
        } | Out-Null
    }
}

$rooms = Sync-Named "lokale" "rooms" @(@{ name = "Lokale 1"; capacity = 28 }, @{ name = "Gymnastiksalen"; capacity = 60 })
# No email: nobody gets an invitation.
$staff = Sync-Named "lærer" "staff" @(@{ name = "Anna Test"; role = "Teacher" }, @{ name = "Bo Test"; role = "Teacher" })
$classes = Sync-Named "klasse" "classes" @(@{ name = "1.a"; gradeLevel = 1 }, @{ name = "2.a"; gradeLevel = 2 })

$class = $classes["1.a"]
$schema = if ($class) { @(Invoke-Api $token GET "classes/$($class.id)/schemas") | Where-Object { $_.name -eq "Skema" } | Select-Object -First 1 }
if ($schema) {
    Report ok "skema for 1.a"
}
else {
    Report create "skema for 1.a"
    if ($Apply) { $schema = Invoke-Api $token POST "classes/$($class.id)/schemas" @{ name = "Skema" } }
}

# The first three lessons Monday to Friday. Compared pair by pair, so a run that stopped halfway is finished
# by the next one, and lessons already there are left as they are.
$days = "Monday", "Tuesday", "Wednesday", "Thursday", "Friday"
$wantedCount = $days.Count * 3
# The skema's own lessons per day: a klasse or skema can override the school's, and the grid shows only those.
$lessonSlots = @(if ($schema) {
        Invoke-Api $token GET "classes/$($class.id)/schemas/$($schema.id)/time-slots" | Where-Object { -not $_.isBreak } | Sort-Object sortOrder
    })
$lessons = @(if ($schema) { Invoke-Api $token GET "classes/$($class.id)/schemas/$($schema.id)/slots" })
$have = @{}
foreach ($l in $lessons) { $have["$($l.weekday)|$($l.timeSlotId)"] = $true }
$missing = @(
    $i = 0
    foreach ($day in $days) {
        foreach ($slot in @($lessonSlots | Select-Object -First 3)) {
            if (-not $have.ContainsKey("$day|$($slot.id)")) { [pscustomobject]@{ Index = $i; Day = $day; Slot = $slot } }
            $i++
        }
    }
)
# Before -Apply there may be no skema or time slots yet, so nothing to compare against.
$missingCount = if ($schema -and $lessonSlots.Count -ge 3) { $missing.Count } else { $wantedCount }
if ($missingCount -eq 0) {
    Report ok "lektioner in 1.a's skema" "$wantedCount"
}
else {
    Report create "lektioner in 1.a's skema" "$missingCount of the first three lessons Monday to Friday"
    if ($Apply) {
        if ($lessonSlots.Count -lt 3) { throw "1.a's skema has $($lessonSlots.Count) lessons a day, not three." }
        $courses = @(Invoke-Api $token GET "courses")
        $pick = @("Dansk", "Matematik", "Engelsk" | ForEach-Object { $n = $_; $courses | Where-Object { $_.name -eq $n } | Select-Object -First 1 })
        if ($pick.Count -lt 3) { $pick = @($courses | Select-Object -First 3) }
        $teachers = @($staff["Anna Test"], $staff["Bo Test"])
        foreach ($m in $missing) {
            $course = $pick[$m.Index % $pick.Count]
            $room = if ($course.name -eq "Idræt") { $rooms["Gymnastiksalen"] } else { $rooms["Lokale 1"] }
            Invoke-Api $token PUT "classes/$($class.id)/schemas/$($schema.id)/slots" @{
                timeSlotId = $m.Slot.id; weekday = $m.Day; courseId = $course.id; teacherId = $teachers[$m.Index % 2].id; roomId = $room.id
            } | Out-Null
        }
    }
}

Write-Host ""
if ($pending -eq 0) {
    Write-Host "$SchoolName is ready for the smoke test." -ForegroundColor Green
}
elseif ($Apply) {
    Write-Host "Made $pending change(s). Run again without -Apply to check: it should report everything as ok." -ForegroundColor Green
}
else {
    Write-Host "$pending change(s) to make. Nothing was changed; run again with -Apply." -ForegroundColor Yellow
}
