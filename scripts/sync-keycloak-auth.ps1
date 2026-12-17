#Requires -Version 7.1
<#
.SYNOPSIS
    Brings the live realm's login settings in line with the realm file, so they aren't clicked by hand.

.DESCRIPTION
    Keycloak imports infrastructure/keycloak/realms/Skoleoverblikket-realm.json only into an empty
    database, so a change to it never reaches production by itself. This script reads the file, applies
    the same production change as the Keycloak Dockerfile (the "Superadmin requires two-factor"
    sub-flows are on), compares it with the live realm and fixes what differs:

      - password policy, OTP policy and WebAuthn policy
      - required actions: registered, enabled or disabled, and their config (max_auth_age)
      - event listeners (only adds; never removes one)
      - our own authentication flows (the ones the file has that Keycloak doesn't ship): created when
        missing, rebuilt when they differ
      - which flow is bound as browser flow, direct grant flow and so on
      - SMTP: Scaleway TEM, with the API's SMTP login ($env:Smtp_Username, $env:Smtp_Password)
      - the skoleoverblikket-admin client's secret: the API's value ($env:Keycloak_AdminClientSecret)
      - with -Superadmin: that login exists, has the superadmin role, and a new one must set a password
        and an authenticator app on first login

    SMTP and the client secret are skipped when their variables aren't set. Set them from the password
    manager without typing the value into the command line: $env:Smtp_Password = Read-Host -MaskInput
    Never prints a secret. Keycloak won't show the SMTP password, so a new one is only written when
    another SMTP setting changes too, or with -ResetSmtpPassword.

    Everything else (other clients, other users, themes) is left alone. Existing users keep their
    password; only the superadmin role is checked.

    Without -Apply it only prints what it would change. Run it once without, read the list, then run
    it again with -Apply. A second run should report everything as ok.

    Rebuilding a flow that is in use binds a copy of the live flow ("<flow> sync backup") for a few
    seconds, then binds the new one and deletes the copy. If the run fails in between, the copy stays
    bound, so logins never get weaker than before the run. Run the script again to finish. Flows that
    share a config are rebuilt together, because deleting a flow deletes its configs.

    Pass the VPS and the script opens the SSH tunnel to the admin console for the run
    (docs/DEPLOYMENT.md):
        pwsh scripts/sync-keycloak-auth.ps1 ubuntu@<vps> -AdminUser <your master admin>
        pwsh scripts/sync-keycloak-auth.ps1 ubuntu@<vps> -AdminUser <your master admin> -Apply

.PARAMETER Server
    SSH target of the VPS, e.g. ubuntu@203.0.113.10 or a Host alias from ~/.ssh/config. The script
    tunnels localhost:8180 to it and closes the tunnel when done. Leave it out when a tunnel is
    already open, or with -KeycloakBase for a scratch Keycloak.

.PARAMETER KeycloakBase
    Keycloak's admin address. Default: http://localhost:8180 (the SSH tunnel).

.PARAMETER AdminUser
    Your master realm admin. The script asks for the password and the app code.

.PARAMETER RealmFile
    Default: the realm file in this repo.

.PARAMETER Superadmin
    Email of the person who runs the backoffice. Created if missing (the script asks for a name and a
    temporary password) and given the superadmin role. An existing login without the role is refused,
    not promoted: signup lets anyone create a login with any email.

.PARAMETER ResetSmtpPassword
    Write $env:Smtp_Password even when nothing else in SMTP differs, after rotating it.

.PARAMETER Apply
    Make the changes. Without it, nothing is changed.
#>

param(
    [Parameter(Position = 0)][string]$Server,
    [string]$KeycloakBase = "http://localhost:8180",
    [Parameter(Mandatory)][string]$AdminUser,
    # Asked for when left out. Only for tests against a scratch Keycloak: a password here lands in shell history.
    [string]$Password,
    [string]$Otp,
    [string]$Realm = "Skoleoverblikket",
    [string]$RealmFile = (Join-Path $PSScriptRoot ".." "infrastructure" "keycloak" "realms" "Skoleoverblikket-realm.json"),
    [string]$Superadmin,
    # Asked for when a new superadmin is created. Only for tests against a scratch Keycloak, like -Password.
    [string]$SuperadminName,
    [string]$SuperadminTemporaryPassword,
    # Same values as the API's Smtp settings (appsettings.json); the login comes from the environment.
    [string]$SmtpHost = "smtp.tem.scaleway.com",
    [int]$SmtpPort = 587,
    [switch]$ResetSmtpPassword,
    [switch]$Apply
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

# ── Tunnel ──────────────────────────────────────────────────────────────────────
# With -Server, open the tunnel, run this script again through it, then close it. The port stays 8180,
# because KC_HOSTNAME_ADMIN points the console there. A local Keycloak on 8180 (Aspire) would otherwise
# take the requests, and prod admins don't exist there.

# ssh listens on 127.0.0.1 or ::1, depending on the host's AddressFamily, and localhost:8180 reaches
# either. Probe both, so a tunnel on ::1 counts as up and a local Keycloak on either counts as in use.
function Test-LocalPort([int]$Port) {
    foreach ($address in "127.0.0.1", "::1") {
        try { [System.Net.Sockets.TcpClient]::new($address, $Port).Dispose(); return $true } catch {}
    }
    $false
}

# Ready when ssh listens on 8180 and nothing else does, so the password and code reach the tunnel, not a
# process that took the port while ssh was connecting. Windows can tell who listens; elsewhere, the probe.
function Test-TunnelReady([System.Diagnostics.Process]$Tunnel) {
    if (-not (Get-Command Get-NetTCPConnection -ErrorAction SilentlyContinue)) { return Test-LocalPort 8180 }
    $listeners = @(Get-NetTCPConnection -LocalPort 8180 -State Listen -ErrorAction SilentlyContinue)
    $listeners.Count -and -not @($listeners | Where-Object OwningProcess -ne $Tunnel.Id).Count
}

if ($Server) {
    if ($PSBoundParameters.ContainsKey("KeycloakBase")) {
        Write-Host "Pass -Server or -KeycloakBase, not both." -ForegroundColor Red
        exit 1
    }
    if (-not (Get-Command ssh -ErrorAction SilentlyContinue)) {
        Write-Host "ssh not found. Install OpenSSH (Windows: Settings > Optional features > OpenSSH Client)." -ForegroundColor Red
        exit 1
    }
    if (Test-LocalPort 8180) {
        Write-Host "Port 8180 is in use, probably by a local Keycloak (Aspire) or an open tunnel. Stop it (docker ps, docker stop <keycloak container>) or close the tunnel, then run again." -ForegroundColor Red
        exit 1
    }

    Write-Host "Opening the tunnel to $Server..."
    $tunnel = Start-Process ssh -PassThru -NoNewWindow -ArgumentList @(
        '-N',
        '-o', 'ConnectTimeout=15',
        '-o', 'ExitOnForwardFailure=yes',
        '-o', 'ServerAliveInterval=30',
        '-L', '8180:127.0.0.1:8180',
        $Server
    )
    try {
        for ($i = 0; $i -lt 40 -and -not $tunnel.HasExited -and -not (Test-TunnelReady $tunnel); $i++) {
            Start-Sleep -Milliseconds 500
        }
        if ($tunnel.HasExited -or -not (Test-TunnelReady $tunnel)) {
            Write-Host "The tunnel didn't come up, or another program also listens on port 8180. Check that this works: ssh $Server" -ForegroundColor Red
            exit 1
        }
        $rest = @{} + $PSBoundParameters
        $rest.Remove("Server")
        $global:LASTEXITCODE = 0
        & $PSCommandPath @rest
    }
    finally {
        if (-not $tunnel.HasExited) { Stop-Process -Id $tunnel.Id -ErrorAction SilentlyContinue }
    }
    # The run through the tunnel exits 1 when it refused something.
    exit $global:LASTEXITCODE
}

$base = $KeycloakBase.TrimEnd('/')
$admin = "$base/admin/realms/$Realm"
$file = Get-Content -Raw -LiteralPath $RealmFile | ConvertFrom-Json -AsHashtable

# Same change as the jq step in infrastructure/keycloak/Dockerfile: the dev realm leaves these off.
foreach ($flow in $file.authenticationFlows) {
    foreach ($execution in $flow.authenticationExecutions) {
        if ($execution['flowAlias'] -and $execution.flowAlias.StartsWith("Superadmin requires two-factor")) {
            $execution.requirement = "CONDITIONAL"
        }
    }
}

# ── Admin token ─────────────────────────────────────────────────────────────────
# Master realm tokens live a minute, so renew with the refresh token instead of asking for a new code
# (an app code works only once).

if (-not $Password) { $Password = Read-Host "Password for $AdminUser" -MaskInput }
if (-not $PSBoundParameters.ContainsKey("Otp")) { $Otp = Read-Host "App code for $AdminUser (empty if none)" }
$body = @{ grant_type = "password"; client_id = "admin-cli"; username = $AdminUser; password = $Password }
if ($Otp) { $body.totp = $Otp }
$tokens = Invoke-RestMethod -Method Post -Uri "$base/realms/master/protocol/openid-connect/token" -Body $body
$Password = $null
$tokenExpires = [DateTime]::UtcNow.AddSeconds([int]$tokens.expires_in - 15)

function Get-Headers {
    if ([DateTime]::UtcNow -ge $script:tokenExpires) {
        $script:tokens = Invoke-RestMethod -Method Post -Uri "$base/realms/master/protocol/openid-connect/token" -Body @{
            grant_type = "refresh_token"; client_id = "admin-cli"; refresh_token = $script:tokens.refresh_token
        }
        $script:tokenExpires = [DateTime]::UtcNow.AddSeconds([int]$script:tokens.expires_in - 15)
    }
    @{ Authorization = "Bearer $($script:tokens.access_token)" }
}

function Invoke-Admin([string]$Method, [string]$Path, $Body = $null) {
    $params = @{ Method = $Method; Uri = "$admin/$Path"; Headers = (Get-Headers) }
    if ($null -ne $Body) {
        $params.Body = ConvertTo-Json -InputObject $Body -Depth 20 -Compress
        $params.ContentType = "application/json; charset=utf-8"
    }
    # Invoke-RestMethod passes a JSON array on as one object; writing it from a variable unrolls it.
    $result = Invoke-RestMethod @params
    $result
}

function Enc([string]$s) { [uri]::EscapeDataString($s) }

# Keycloak leaves authenticationFlow out of an execution that isn't a sub-flow.
function Test-SubFlow($e) { [bool]($e.PSObject.Properties['authenticationFlow'] -and $e.authenticationFlow) }

# ── Report ──────────────────────────────────────────────────────────────────────

$pending = 0
$refused = 0
function Report([string]$State, [string]$What, [string]$Detail = "") {
    if ($State -eq "refused") { $script:refused++ }
    elseif ($State -notin "ok", "skip") { $script:pending++ }
    $color = @{ ok = "DarkGray"; skip = "DarkGray"; change = "Yellow"; create = "Yellow"; rebuild = "Yellow"; register = "Yellow"; refused = "Red" }[$State]
    $line = "  [{0,-8}] {1}" -f $State, $What
    if ($Detail) { $line += " - $Detail" }
    Write-Host $line -ForegroundColor $color
}

function Same($a, $b) {
    (ConvertTo-Json -InputObject $a -Depth 10 -Compress) -eq (ConvertTo-Json -InputObject $b -Depth 10 -Compress)
}

# ── Policies ────────────────────────────────────────────────────────────────────

Write-Host "Policies"
$live = Invoke-Admin GET ""
$policyKeys = $file.Keys | Where-Object { $_ -eq "passwordPolicy" -or $_.StartsWith("otpPolicy") -or $_.StartsWith("webAuthnPolicy") } | Sort-Object
$realmUpdate = @{}
foreach ($key in $policyKeys) {
    $liveValue = if ($live.PSObject.Properties[$key]) { $live.$key } else { $null }
    $want = $file[$key]
    if (Same @($liveValue) @($want)) {
        Report ok $key
    }
    else {
        Report change $key "$(ConvertTo-Json -InputObject $liveValue -Compress) -> $(ConvertTo-Json -InputObject $want -Compress)"
        $realmUpdate[$key] = $want
    }
}
# Keycloak rebuilds a whole OTP or WebAuthn policy from a PUT and skips it without otpPolicyType or the
# WebAuthn entity name, so send each changed group whole: the live values with the file's on top.
function Get-PolicyGroup([string]$key) {
    foreach ($prefix in "webAuthnPolicyPasswordless", "webAuthnPolicy", "otpPolicy") { if ($key.StartsWith($prefix)) { return $prefix } }
    $key
}
foreach ($group in @($realmUpdate.Keys | ForEach-Object { Get-PolicyGroup $_ } | Sort-Object -Unique)) {
    foreach ($p in $live.PSObject.Properties) {
        if ((Get-PolicyGroup $p.Name) -eq $group -and -not $realmUpdate.ContainsKey($p.Name)) { $realmUpdate[$p.Name] = $p.Value }
    }
    foreach ($key in $policyKeys) { if ((Get-PolicyGroup $key) -eq $group) { $realmUpdate[$key] = $file[$key] } }
}
if ($Apply -and $realmUpdate.Count) { Invoke-Admin PUT "" $realmUpdate | Out-Null }

# ── Required actions ────────────────────────────────────────────────────────────

Write-Host "Required actions"
$registered = @(Invoke-Admin GET "authentication/required-actions")
foreach ($action in $file.requiredActions) {
    $alias = $action.alias
    $current = $registered | Where-Object { $_.alias -eq $alias }
    if (-not $current) {
        Report register $alias
        if ($Apply) {
            Invoke-Admin POST "authentication/register-required-action" @{ providerId = $action.providerId; name = $action.name } | Out-Null
            $current = Invoke-Admin GET "authentication/required-actions/$(Enc $alias)"
        }
    }
    elseif ($current.enabled -ne $action.enabled) {
        Report change $alias "enabled $($current.enabled) -> $($action.enabled)"
    }
    else {
        Report ok $alias
    }

    if ($current -and $current.enabled -ne $action.enabled -and $Apply) {
        $current.enabled = $action.enabled
        Invoke-Admin PUT "authentication/required-actions/$(Enc $alias)" $current | Out-Null
    }

    $wantConfig = if ($action['config']) { $action.config } else { @{} }
    if ($wantConfig.Count) {
        $liveConfig = @{}
        if ($current) {
            $cfg = Invoke-Admin GET "authentication/required-actions/$(Enc $alias)/config"
            if ($cfg -and $cfg.PSObject.Properties['config'] -and $cfg.config) {
                $cfg.config.PSObject.Properties | ForEach-Object { $liveConfig[$_.Name] = $_.Value }
            }
        }
        $differs = $wantConfig.Keys | Where-Object { "$($liveConfig[$_])" -ne "$($wantConfig[$_])" }
        if ($differs) {
            Report change "$alias config" (($differs | ForEach-Object { "$_ '$($liveConfig[$_])' -> '$($wantConfig[$_])'" }) -join ", ")
            if ($Apply) {
                # Keycloak rejects a config that leaves out a field, even an optional one (recovery codes'
                # warning_threshold), so missing fields get Keycloak's own default.
                $description = Invoke-Admin GET "authentication/required-actions/$(Enc $alias)/config-description"
                foreach ($p in @($description.properties)) {
                    if (-not $liveConfig.ContainsKey($p.name) -and $null -ne $p.defaultValue) { $liveConfig[$p.name] = "$($p.defaultValue)" }
                }
                foreach ($k in $wantConfig.Keys) { $liveConfig[$k] = $wantConfig[$k] }
                Invoke-Admin PUT "authentication/required-actions/$(Enc $alias)/config" @{ config = $liveConfig } | Out-Null
            }
        }
    }
}

# ── Event listeners ─────────────────────────────────────────────────────────────

Write-Host "Event listeners"
$events = Invoke-Admin GET "events/config"
$missing = @($file.eventsListeners | Where-Object { $_ -notin $events.eventsListeners })
if ($missing.Count) {
    Report change "eventsListeners" "add $($missing -join ', ')"
    if ($Apply) {
        $events.eventsListeners = @($events.eventsListeners) + $missing
        Invoke-Admin PUT "events/config" $events | Out-Null
    }
}
else {
    Report ok "eventsListeners"
}

# ── Flows ───────────────────────────────────────────────────────────────────────

$flowsByAlias = @{}
foreach ($flow in $file.authenticationFlows) { $flowsByAlias[$flow.alias] = $flow }
$configsByAlias = @{}
foreach ($config in $file.authenticatorConfig) { $configsByAlias[$config.alias] = $config.config }

# The file's flow as the flat list Keycloak's executions endpoint returns: depth-first, by priority.
function Get-WantedRows([string]$FlowAlias, [int]$Level = 0) {
    $sorted = $flowsByAlias[$FlowAlias].authenticationExecutions | Sort-Object { [int]$_.priority }
    foreach ($e in $sorted) {
        $config = if ($e['authenticatorConfig']) { $configsByAlias[$e.authenticatorConfig] } else { $null }
        if ($e.authenticatorFlow) {
            [pscustomobject]@{ Level = $Level; Name = "flow:$($e.flowAlias)"; Requirement = $e.requirement; Config = $null }
            Get-WantedRows $e.flowAlias ($Level + 1)
        }
        else {
            [pscustomobject]@{ Level = $Level; Name = $e.authenticator; Requirement = $e.requirement; Config = $config }
        }
    }
}

function Get-LiveRows([string]$FlowAlias) {
    foreach ($e in @(Invoke-Admin GET "authentication/flows/$(Enc $FlowAlias)/executions")) {
        $config = $null
        if ($e.PSObject.Properties['authenticationConfig'] -and $e.authenticationConfig) {
            $c = Invoke-Admin GET "authentication/config/$($e.authenticationConfig)"
            $config = @{}
            $c.config.PSObject.Properties | ForEach-Object { $config[$_.Name] = $_.Value }
        }
        $name = if (Test-SubFlow $e) { "flow:$($e.displayName)" } else { $e.providerId }
        $configId = if ($config) { $e.authenticationConfig } else { $null }
        [pscustomobject]@{ Level = [int]$e.level; Name = $name; Requirement = $e.requirement; Config = $config; ConfigId = $configId }
    }
}

function Format-Row($r) {
    if (-not $r) { return "(nothing)" }
    $s = "$('  ' * $r.Level)$($r.Name) $($r.Requirement)"
    if ($r.Config) { $s += " {" + (($r.Config.Keys | Sort-Object | ForEach-Object { "$_=$($r.Config[$_])" }) -join ", ") + "}" }
    $s
}

function Find-FirstDifference($want, $have) {
    for ($i = 0; $i -lt [Math]::Max($want.Count, $have.Count); $i++) {
        $w = if ($i -lt $want.Count) { $want[$i] } else { $null }
        $h = if ($i -lt $have.Count) { $have[$i] } else { $null }
        if ((Format-Row $w) -cne (Format-Row $h)) { return "row $($i + 1): live '$((Format-Row $h).Trim())', file '$((Format-Row $w).Trim())'" }
    }
    $null
}

$usedConfigAliases = @{}
function Add-Config([string]$ExecutionId, [string]$Alias, $Config) {
    # An alias can only be used once per realm, and the file shares one config between flows.
    for ($n = 1; ; $n++) {
        $candidate = if ($n -eq 1) { $Alias } else { "$Alias-$n" }
        if ($usedConfigAliases[$candidate]) { continue }
        try {
            Invoke-Admin POST "authentication/executions/$ExecutionId/config" @{ alias = $candidate; config = $Config } | Out-Null
            $usedConfigAliases[$candidate] = $true
            return
        }
        catch {
            if ($_.Exception.Response.StatusCode -ne 409 -or $n -ge 10) { throw }
            $usedConfigAliases[$candidate] = $true
        }
    }
}

function Set-Requirement([string]$ParentAlias, [scriptblock]$Match, [string]$Requirement) {
    $row = @(Invoke-Admin GET "authentication/flows/$(Enc $ParentAlias)/executions") | Where-Object { $_.level -eq 0 } | Where-Object $Match | Select-Object -Last 1
    if (-not $row) { throw "Could not find the new execution in '$ParentAlias'" }
    if ($row.requirement -ne $Requirement) {
        $row.requirement = $Requirement
        Invoke-Admin PUT "authentication/flows/$(Enc $ParentAlias)/executions" $row | Out-Null
    }
    $row
}

function Add-Executions([string]$ParentAlias) {
    $sorted = $flowsByAlias[$ParentAlias].authenticationExecutions | Sort-Object { [int]$_.priority }
    foreach ($e in $sorted) {
        if ($e.authenticatorFlow) {
            $sub = $flowsByAlias[$e.flowAlias]
            Invoke-Admin POST "authentication/flows/$(Enc $ParentAlias)/executions/flow" @{
                alias = $sub.alias; description = $sub["description"]; provider = "registration-page-form"; type = $sub.providerId
            } | Out-Null
            Set-Requirement $ParentAlias { (Test-SubFlow $_) -and $_.displayName -eq $sub.alias } $e.requirement | Out-Null
            Add-Executions $sub.alias
        }
        else {
            Invoke-Admin POST "authentication/flows/$(Enc $ParentAlias)/executions/execution" @{ provider = $e.authenticator } | Out-Null
            $row = Set-Requirement $ParentAlias { -not (Test-SubFlow $_) -and $_.providerId -eq $e.authenticator } $e.requirement
            if ($e['authenticatorConfig']) { Add-Config $row.id $e.authenticatorConfig $configsByAlias[$e.authenticatorConfig] }
        }
    }
}

$builtInBinding = @{
    browserFlow = "browser"; registrationFlow = "registration"; directGrantFlow = "direct grant"
    resetCredentialsFlow = "reset credentials"; clientAuthenticationFlow = "clients"
    dockerAuthenticationFlow = "docker auth"; firstBrokerLoginFlow = "first broker login"
}

Write-Host "Flows"
$liveFlows = @(Invoke-Admin GET "authentication/flows")
$ours = @($file.authenticationFlows | Where-Object { $_.topLevel -and -not $_.builtIn })
$configIds = @{}
$rebuild = [ordered]@{}
foreach ($flow in $ours) {
    $alias = $flow.alias
    $existing = $liveFlows | Where-Object { $_.alias -eq $alias }
    if (-not $existing) { Report create $alias; $rebuild[$alias] = $null; continue }
    $have = @(Get-LiveRows $alias)
    $configIds[$alias] = @($have | Where-Object ConfigId | ForEach-Object ConfigId)
    $difference = Find-FirstDifference @(Get-WantedRows $alias) $have
    if ($difference) { Report rebuild $alias $difference; $rebuild[$alias] = $existing }
}

# A realm imported from the file shares one config between flows, and deleting a flow deletes its
# configs, so a flow that shares one with a rebuilt flow is rebuilt too.
do {
    $added = $false
    foreach ($flow in $ours) {
        $alias = $flow.alias
        if ($rebuild.Contains($alias)) { continue }
        $partner = $rebuild.Keys | Where-Object { @($configIds[$_]) | Where-Object { $_ -in @($configIds[$alias]) } } | Select-Object -First 1
        if ($partner) {
            Report rebuild $alias "shares a config with '$partner'"
            $rebuild[$alias] = $liveFlows | Where-Object { $_.alias -eq $alias }
            $added = $true
        }
    }
} while ($added)
foreach ($flow in $ours) { if (-not $rebuild.Contains($flow.alias)) { Report ok $flow.alias } }

if ($Apply) {
    # Keycloak won't delete a bound flow. Bind a copy of the live flow meanwhile ("<flow> sync backup"),
    # not the built-in one: the built-in direct grant lets a superadmin without an app in with a
    # password alone. A copy gets its own configs, so deleting the old flows can't break it. Copy all
    # before deleting any. If a step fails, the copies stay bound and the next run finishes the job.
    $live = Invoke-Admin GET ""
    $backupBinding = @{}
    foreach ($alias in $rebuild.Keys) {
        $keys = @($builtInBinding.Keys | Where-Object { $live.$_ -eq $alias })
        if (-not $rebuild[$alias] -or -not $keys.Count) { continue }
        $backup = "$alias sync backup"
        # A backup still bound from a failed run is what's active, so keep it. An unbound one left by an
        # interrupted run may hold an older policy: replace it with a copy of what is live now.
        $existingBackup = $liveFlows | Where-Object { $_.alias -eq $backup }
        $backupBound = @($builtInBinding.Keys | Where-Object { $live.$_ -eq $backup }).Count -gt 0
        if (-not $backupBound) {
            if ($existingBackup) { Invoke-Admin DELETE "authentication/flows/$($existingBackup.id)" | Out-Null }
            Invoke-Admin POST "authentication/flows/$(Enc $alias)/copy" @{ newName = $backup } | Out-Null
        }
        foreach ($key in $keys) { $backupBinding[$key] = $backup }
    }
    if ($backupBinding.Count) { Invoke-Admin PUT "" $backupBinding | Out-Null }

    foreach ($alias in $rebuild.Keys) {
        if ($rebuild[$alias]) { Invoke-Admin DELETE "authentication/flows/$($rebuild[$alias].id)" | Out-Null }
    }
    foreach ($alias in $rebuild.Keys) {
        $flow = $flowsByAlias[$alias]
        Invoke-Admin POST "authentication/flows" @{
            alias = $alias; description = $flow["description"]; providerId = $flow.providerId; topLevel = $true; builtIn = $false
        } | Out-Null
        Add-Executions $alias
        $difference = Find-FirstDifference @(Get-WantedRows $alias) @(Get-LiveRows $alias)
        if ($difference) { throw "Built '$alias', but it still differs from the file: $difference. Its backup stays bound; run the script again." }
    }

    # Move bindings from the backups (this run's or a failed run's) back, then delete the backups.
    $live = Invoke-Admin GET ""
    $restore = @{}
    foreach ($flow in $ours) {
        foreach ($key in $builtInBinding.Keys) { if ($live.$key -eq "$($flow.alias) sync backup") { $restore[$key] = $flow.alias } }
    }
    if ($restore.Count) { Invoke-Admin PUT "" $restore | Out-Null }
    foreach ($stale in @(Invoke-Admin GET "authentication/flows")) {
        if ($ours | Where-Object { "$($_.alias) sync backup" -eq $stale.alias }) {
            Invoke-Admin DELETE "authentication/flows/$($stale.id)" | Out-Null
        }
    }
}

# ── Bindings ────────────────────────────────────────────────────────────────────

Write-Host "Bindings"
$live = Invoke-Admin GET ""
$bind = @{}
foreach ($key in $builtInBinding.Keys | Sort-Object) {
    if (-not $file[$key]) { continue }
    if ($live.$key -eq $file[$key]) { Report ok "$key = $($file[$key])"; continue }
    Report change $key "'$($live.$key)' -> '$($file[$key])'"
    $bind[$key] = $file[$key]
}
if ($Apply -and $bind.Count) { Invoke-Admin PUT "" $bind | Out-Null }

# ── SMTP ────────────────────────────────────────────────────────────────────────
# Login emails (password reset, two-factor changes) go through Scaleway TEM like the API's. The realm
# file points at Mailpit for dev; a fresh prod import keeps that until this runs.

Write-Host "SMTP"
if (-not $env:Smtp_Username -or -not $env:Smtp_Password) {
    Report skip "smtpServer" "set `$env:Smtp_Username and `$env:Smtp_Password to check it"
}
else {
    $wantSmtp = [ordered]@{
        host = $SmtpHost; port = "$SmtpPort"; from = $file.smtpServer.from; fromDisplayName = $file.smtpServer.fromDisplayName
        auth = "true"; starttls = "true"; ssl = "false"; user = $env:Smtp_Username
    }
    $liveSmtp = @{}
    $live = Invoke-Admin GET ""
    if ($live.PSObject.Properties['smtpServer'] -and $live.smtpServer) {
        $live.smtpServer.PSObject.Properties | ForEach-Object { $liveSmtp[$_.Name] = "$($_.Value)" }
    }
    $differs = @($wantSmtp.Keys | Where-Object { $liveSmtp[$_] -cne $wantSmtp[$_] })
    $noPassword = -not $liveSmtp['password']
    if ($differs.Count -or $noPassword -or $ResetSmtpPassword) {
        $details = @($differs | ForEach-Object { if ($_ -eq "user") { "user differs" } else { "$_ '$($liveSmtp[$_])' -> '$($wantSmtp[$_])'" } })
        if ($noPassword) { $details += "no password set" } elseif ($ResetSmtpPassword) { $details += "password reset" }
        Report change "smtpServer" ($details -join ", ")
        if ($Apply) {
            $smtp = @{} + $wantSmtp
            $smtp.password = $env:Smtp_Password
            Invoke-Admin PUT "" @{ smtpServer = $smtp } | Out-Null
        }
    }
    else {
        Report ok "smtpServer"
    }
}

# ── Admin client secret ─────────────────────────────────────────────────────────
# A fresh import generates a new secret, so the API's calls (signup, invitations) fail until it matches.

Write-Host "Clients"
if (-not $env:Keycloak_AdminClientSecret) {
    Report skip "skoleoverblikket-admin secret" "set `$env:Keycloak_AdminClientSecret to check it"
}
else {
    $client = @(Invoke-Admin GET "clients?clientId=skoleoverblikket-admin") | Select-Object -First 1
    if (-not $client) { throw "The skoleoverblikket-admin client is missing. It comes from the realm file on import." }
    $secret = Invoke-Admin GET "clients/$($client.id)/client-secret"
    if ($secret.value -ceq $env:Keycloak_AdminClientSecret) {
        Report ok "skoleoverblikket-admin secret"
    }
    else {
        Report change "skoleoverblikket-admin secret" "differs from `$env:Keycloak_AdminClientSecret"
        if ($Apply) {
            $client.secret = $env:Keycloak_AdminClientSecret
            Invoke-Admin PUT "clients/$($client.id)" $client | Out-Null
        }
    }
}

# ── Superadmin ──────────────────────────────────────────────────────────────────
# Never resets an existing user's password: that would lock out whoever uses it.

Write-Host "Logins"
if (-not $Superadmin) {
    Report skip "superadmin" "pass -Superadmin <email> to check it"
}
else {
    $user = @(Invoke-Admin GET "users?email=$(Enc $Superadmin)&exact=true") | Select-Object -First 1
    $created = $false
    if (-not $user) {
        Report create "superadmin $Superadmin" "temporary password, authenticator app on first login"
        if ($Apply) {
            $name = if ($SuperadminName) { $SuperadminName } else { Read-Host "Full name for $Superadmin" }
            $first, $last = $name.Trim() -split '\s+', 2
            $temporary = if ($SuperadminTemporaryPassword) { $SuperadminTemporaryPassword } else { Read-Host "Temporary password for $Superadmin" -MaskInput }
            Invoke-Admin POST "users" @{
                username = $Superadmin; email = $Superadmin; firstName = $first; lastName = "$last"
                enabled = $true; emailVerified = $true; requiredActions = @("UPDATE_PASSWORD", "CONFIGURE_TOTP")
                credentials = @(@{ type = "password"; value = $temporary; temporary = $true })
            } | Out-Null
            $temporary = $null
            $created = $true
            $user = @(Invoke-Admin GET "users?email=$(Enc $Superadmin)&exact=true") | Select-Object -First 1
        }
    }
    if ($user) {
        $roles = @(Invoke-Admin GET "users/$($user.id)/role-mappings/realm")
        if ($roles | Where-Object { $_.name -eq "superadmin" }) {
            Report ok "superadmin $Superadmin"
        }
        elseif (-not $created) {
            # Anyone can sign up a school with this email, and signup marks it verified. Promoting that
            # login would hand the backoffice to whoever chose its password, so a person decides.
            Report refused "superadmin $Superadmin" "a login with this email exists without the role. If it's yours, add the role in the admin console; if not, delete it and run again"
        }
        else {
            if ($Apply) {
                $role = Invoke-Admin GET "roles/superadmin"
                Invoke-Admin POST "users/$($user.id)/role-mappings/realm" @(@{ id = $role.id; name = $role.name }) | Out-Null
            }
        }
    }
}

Write-Host ""
if ($pending -eq 0) {
    if (-not $refused) { Write-Host "Everything matches the realm file." -ForegroundColor Green }
}
elseif ($Apply) {
    Write-Host "Applied $pending change(s). Run again without -Apply to check: it should report everything as ok." -ForegroundColor Green
}
else {
    Write-Host "$pending change(s) to make. Nothing was changed; run again with -Apply." -ForegroundColor Yellow
}
if ($refused) {
    Write-Host "$refused item(s) refused, see the red lines above." -ForegroundColor Red
    exit 1
}
