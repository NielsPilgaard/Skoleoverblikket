#Requires -Version 7.4
<#
.SYNOPSIS
    Moves production Postgres from the two Dokploy databases into the compose Postgres with the backup
    agent (task 54), one step at a time. Dry run unless you pass -Apply.

.DESCRIPTION
    Run the steps in this order. Each one checks first and can be run again; a step that was already done
    says so and changes nothing.

      status     Read-only. What is done, what is missing, and the next step.
      prepare    Saves the current Dokploy env, generates the new database passwords and backup cipher,
                 checks backup.env, creates the volumes, sets COMPOSE_PROFILES and deploys. The new Postgres
                 and the backup agent start empty next to the old databases. The app stays on the old ones.
      rehearse   Copies the old databases into scratch databases on the new Postgres, compares every table
                 but Keycloak's jgroups_ping (row count and checksum), times it and drops the copies. The app
                 isn't touched. jgroups_ping is still copied; Keycloak rewrites it while running.
      cutover    Stops api and keycloak, copies both databases, compares every table but jgroups_ping, grants the backup
                 agent, rotates the passwords, points the app at the new Postgres, deploys, checks health,
                 stops the old databases (kept for rollback) and takes a full backup.
      rollback   Points the app back at the old databases. Only before schools have written new data:
                 everything written since the cutover is left behind in the new Postgres.
      keycloak   Runs scripts/sync-keycloak-auth.ps1 through the tunnel.

    Targets:

      (default)     A throwaway fake prod in Docker on this PC, built from this checkout: two postgres:18
                    "Dokploy databases" with seeded data, and the real docker-compose.prod.yml with
                    scripts/prod-db/local.override.yml (other names and ports, Silo instead of OVH).
                    local-up builds it, local-down removes it. Nothing is shared with the Aspire stack.
      -Prod <ssh>   The VPS: commands over SSH, Dokploy's API at DOKPLOY_URL (the panel's HTTPS domain),
                    or through a tunnel to the server's port 3000 without it. Needs DOKPLOY_API_KEY (or
                    asks for it).

    Rehearse everything locally first:
        pwsh scripts/prod-db.ps1 local-up
        pwsh scripts/prod-db.ps1 prepare -Apply
        pwsh scripts/prod-db.ps1 rehearse -Apply
        pwsh scripts/prod-db.ps1 cutover -Apply
        pwsh scripts/prod-db.ps1 rollback -Apply
        pwsh scripts/prod-db.ps1 local-down

    Secrets (generated passwords, env backups, rollback values) are written to -SecretsDir, never the
    repo. Move them into the password manager.

.PARAMETER Step
    status, prepare, rehearse, cutover, rollback, keycloak, local-up or local-down.

.PARAMETER Prod
    SSH target of the VPS, e.g. ubuntu@203.0.113.10 or a Host alias from ~/.ssh/config. Leave it out for
    the local fake prod.

.PARAMETER Apply
    Make the changes. Without it, every step only checks and prints what it would do.

.PARAMETER SecretsDir
    Where generated secrets and backups go. Default: ~/.skoleoverblikket/prod (or the local fake prod's
    work folder).

.PARAMETER AdminUser
    keycloak step: your Keycloak master admin.

.PARAMETER Yes
    Skip the typed confirmation of cutover and rollback. For the local fake prod's tests only.
#>
param(
    [Parameter(Mandatory, Position = 0)]
    [ValidateSet("status", "prepare", "rehearse", "cutover", "rollback", "keycloak", "local-up", "local-down")]
    [string]$Step,
    [string]$Prod,
    [switch]$Apply,
    [string]$SecretsDir,
    [string]$AdminUser,
    [string]$ImageTag,
    [switch]$Yes
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repo = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$composeFile = Join-Path $repo "infrastructure/docker/docker-compose.prod.yml"
$overrideFile = Join-Path $PSScriptRoot "prod-db/local.override.yml"
$work = Join-Path ([IO.Path]::GetTempPath()) "skoleoverblikket-prodtest"
$local = -not $Prod
if (-not $SecretsDir) { $SecretsDir = if ($local) { Join-Path $work "secrets" } else { Join-Path $HOME ".skoleoverblikket/prod" } }

# Names in the new cluster, from infrastructure/postgres/initdb/10-roles.sh.
$newHost = "postgres"
$appRole = "skoleoverblikket"
$keycloakRole = "keycloak"
$stanza = "main"

# ── Output ──────────────────────────────────────────────────────────────────────

$script:todo = 0
function Write-Section([string]$Text) { Write-Host ""; Write-Host $Text -ForegroundColor Cyan }
function Report([ValidateSet("ok", "todo", "warn", "info", "fail")][string]$Kind, [string]$Text) {
    $color = @{ ok = "Green"; todo = "Yellow"; warn = "Magenta"; info = "Gray"; fail = "Red" }[$Kind]
    if ($Kind -in "todo", "fail") { $script:todo++ }
    Write-Host ("  {0,-5} {1}" -f $Kind, $Text) -ForegroundColor $color
}
function Stop-Run([string]$Text) { Write-Host ""; Write-Host $Text -ForegroundColor Red; exit 1 }

# Runs $Action with -Apply, otherwise only says what it would do.
function Invoke-Change([string]$Text, [scriptblock]$Action) {
    if (-not $Apply) { Write-Host "  would $Text" -ForegroundColor Yellow; return }
    Write-Host "  -> $Text" -ForegroundColor White
    & $Action
}

function Confirm-Danger([string]$Word, [string]$Text) {
    if (-not $Apply -or $Yes) { return }
    Write-Host ""
    Write-Host $Text -ForegroundColor Yellow
    if ((Read-Host "Type $Word to go on") -cne $Word) { Stop-Run "Stopped. Nothing was changed by this step." }
}

# ── Shell on the Docker host ────────────────────────────────────────────────────
# Scripts go over stdin, so secrets in them never show up in a process list or the shell history.

if ($local) {
    $git = (Get-Command git -ErrorAction SilentlyContinue)?.Source
    $bash = if ($IsWindows -and $git) { Join-Path (Split-Path (Split-Path $git)) "bin/bash.exe" } else { (Get-Command bash -ErrorAction SilentlyContinue)?.Source }
    if (-not $bash -or -not (Test-Path $bash)) { Stop-Run "bash not found. On Windows it comes with Git for Windows." }
}

function Invoke-Sh([string]$Script, [switch]$Capture, [switch]$AllowFail) {
    $psi = [System.Diagnostics.ProcessStartInfo]::new()
    if ($local) {
        $psi.FileName = $bash
        $psi.ArgumentList.Add("-s")
        $psi.Environment["MSYS_NO_PATHCONV"] = "1"
    }
    else {
        $psi.FileName = "ssh"
        foreach ($a in "-o", "BatchMode=yes", "-o", "ConnectTimeout=15", $Prod, "bash -s") { $psi.ArgumentList.Add($a) }
    }
    $psi.UseShellExecute = $false
    $psi.RedirectStandardInput = $true
    $psi.RedirectStandardOutput = [bool]$Capture
    $psi.StandardInputEncoding = [Text.UTF8Encoding]::new($false)
    if ($Capture) { $psi.StandardOutputEncoding = [Text.UTF8Encoding]::new($false) }
    $p = [System.Diagnostics.Process]::Start($psi)
    $p.StandardInput.Write(("set -euo pipefail`n" + $Script).Replace("`r`n", "`n"))
    $p.StandardInput.Close()
    $out = if ($Capture) { $p.StandardOutput.ReadToEnd() } else { $null }
    $p.WaitForExit()
    if ($p.ExitCode -ne 0 -and -not $AllowFail) {
        if (-not $local -and $p.ExitCode -eq 255) { Stop-Run "Can't SSH to $Prod. Check that this works: ssh $Prod" }
        throw "A command on the Docker host failed (exit $($p.ExitCode)). See the output above."
    }
    if ($Capture) { return $out.TrimEnd() }
}

# Single-quotes a value for bash.
function Q([string]$Value) { "'" + $Value.Replace("'", "'\''") + "'" }

# ── Env text (Dokploy's env block: KEY=VALUE lines) ─────────────────────────────

function ConvertFrom-EnvText([string]$Text) {
    $map = [ordered]@{}
    foreach ($line in ($Text ?? "") -split "`n") {
        $line = $line.TrimEnd("`r")
        if ($line -match '^\s*#' -or $line -notmatch '=') { continue }
        $eq = $line.IndexOf("=")
        $map[$line.Substring(0, $eq).Trim()] = $line.Substring($eq + 1)
    }
    $map
}

# Replaces lines in place (keeps order and comments), appends new keys, removes keys set to $null.
function Update-EnvText([string]$Text, [System.Collections.IDictionary]$Changes) {
    $seen = @{}
    $lines = foreach ($line in ($Text ?? "") -split "`n") {
        $eq = $line.IndexOf("=")
        if ($eq -gt 0 -and $line -notmatch '^\s*#') {
            $key = $line.Substring(0, $eq).Trim()
            if ($Changes.Contains($key)) {
                $seen[$key] = $true
                if ($null -ne $Changes[$key]) { "$key=$($Changes[$key])" }
                continue
            }
        }
        $line
    }
    $lines = @($lines | Where-Object { $_ -ne $null })
    while ($lines.Count -and $lines[-1] -eq "") { $lines = @($lines | Select-Object -SkipLast 1) }
    foreach ($key in $Changes.Keys) {
        if (-not $seen[$key] -and $null -ne $Changes[$key]) { $lines += "$key=$($Changes[$key])" }
    }
    ($lines -join "`n") + "`n"
}

function Read-EnvFile([string]$Path) { if (Test-Path $Path) { ConvertFrom-EnvText (Get-Content -Raw $Path) } else { [ordered]@{} } }

function Write-SecretFile([string]$Path, [string]$Text) {
    New-Item -ItemType Directory -Force (Split-Path $Path) | Out-Null
    Set-Content -LiteralPath $Path -Value $Text -NoNewline -Encoding utf8NoBOM
    if (-not $IsWindows) { chmod 600 $Path }
}

# Npgsql: Host=...;Port=...;Username=...;Password=...;Database=...
function ConvertFrom-Npgsql([string]$ConnectionString) {
    $parts = @{ port = "5432" }
    foreach ($pair in ($ConnectionString ?? "") -split ";") {
        $eq = $pair.IndexOf("=")
        if ($eq -le 0) { continue }
        $key = $pair.Substring(0, $eq).Trim().ToLowerInvariant() -replace " ", ""
        $value = $pair.Substring($eq + 1)
        switch ($key) {
            { $_ -in "host", "server" } { $parts.host = $value }
            "port" { $parts.port = $value }
            { $_ -in "username", "userid", "user" } { $parts.user = $value }
            "password" { $parts.password = $value }
            "database" { $parts.database = $value }
        }
    }
    $parts
}

# The old databases, from the connection values the app uses (or used, before the cutover).
function Get-OldConnections([System.Collections.IDictionary]$EnvMap) {
    $source = $EnvMap
    $rollback = Read-EnvFile (Join-Path $SecretsDir "rollback.env")
    if ((ConvertFrom-Npgsql $EnvMap["DATABASE_URL"]).host -eq $newHost -and $rollback.Count) { $source = $rollback }
    $app = ConvertFrom-Npgsql $source["DATABASE_URL"]
    if (($source["KEYCLOAK_DB_URL"] ?? "") -notmatch '^jdbc:postgresql://([^:/]+)(?::(\d+))?/([^?]+)') {
        Stop-Run "KEYCLOAK_DB_URL isn't jdbc:postgresql://host:port/database: '$($source["KEYCLOAK_DB_URL"])'"
    }
    $kc = @{ host = $Matches[1]; port = ($Matches[2] ? $Matches[2] : "5432"); database = $Matches[3]
        user = $source["KEYCLOAK_DB_USERNAME"]; password = $source["KEYCLOAK_DB_PASSWORD"] }
    [pscustomobject]@{ App = $app; Keycloak = $kc; FromRollbackFile = ($source -ne $EnvMap) }
}

# ── Target: Dokploy on the VPS, or the local fake ───────────────────────────────

$script:tunnel = $null
$script:dokploy = $null

# ssh listens on 127.0.0.1 or ::1, depending on the host's AddressFamily. Either counts.
function Test-Loopback([int]$Port) {
    foreach ($address in "127.0.0.1", "::1") {
        try { [System.Net.Sockets.TcpClient]::new($address, $Port).Dispose(); return $true } catch {}
    }
    $false
}

function Open-Prod {
    if (-not (Get-Command ssh -ErrorAction SilentlyContinue)) { Stop-Run "ssh not found. Install OpenSSH (Windows: Settings > Optional features > OpenSSH Client)." }
    $key = $env:DOKPLOY_API_KEY
    if (-not $key) { $key = Read-Host "Dokploy API key (Dokploy > Settings > Profile > API)" -MaskInput }
    if (-not $key) { Stop-Run "No Dokploy API key." }
    if ($env:DOKPLOY_URL) {
        # The panel's HTTPS domain, like CD uses. Works with "Disable access via ip:port" on.
        $base = $env:DOKPLOY_URL.TrimEnd("/")
        if ($base -notlike "https://*") { Stop-Run "DOKPLOY_URL must be https://..., not '$base'." }
    }
    else {
        # No domain given: tunnel to the panel's port 3000 on the server.
        $port = 13000
        if (Test-Loopback $port) { Stop-Run "Port $port is in use. Close what uses it and run again." }
        $script:tunnel = Start-Process ssh -PassThru -NoNewWindow -ArgumentList @(
            "-N", "-o", "ConnectTimeout=15", "-o", "ExitOnForwardFailure=yes", "-o", "ServerAliveInterval=30",
            "-L", "${port}:127.0.0.1:3000", $Prod)
        for ($i = 0; $i -lt 40; $i++) {
            if ($script:tunnel.HasExited) { Stop-Run "The tunnel to Dokploy didn't come up (is ip:port access off? then set DOKPLOY_URL). Check: ssh $Prod" }
            if (Test-Loopback $port) { break }
            Start-Sleep -Milliseconds 500
        }
        $base = "http://localhost:$port"
    }
    $script:dokploy = @{ Base = "$base/api"; Headers = @{ "x-api-key" = $key } }

    # The compose app whose compose file is docker-compose.prod.yml, and the Postgres resources.
    # project.all lists only their ids (Dokploy trimmed it), so each is read with its own .one call.
    $all = Invoke-Dokploy GET "project.all"
    $ids = @{ compose = [System.Collections.Generic.HashSet[string]]::new(); postgres = [System.Collections.Generic.HashSet[string]]::new() }
    function Find-Ids($node) {
        if ($node -is [System.Collections.IEnumerable] -and $node -isnot [string]) { foreach ($n in $node) { Find-Ids $n }; return }
        if ($node -isnot [pscustomobject]) { return }
        $names = $node.PSObject.Properties.Name
        if ($names -contains "composeId" -and $node.composeId) { $null = $ids.compose.Add($node.composeId) }
        if ($names -contains "postgresId" -and $node.postgresId) { $null = $ids.postgres.Add($node.postgresId) }
        foreach ($p in $node.PSObject.Properties) { if ($p.Value -is [System.Collections.IEnumerable] -and $p.Value -isnot [string]) { Find-Ids $p.Value } }
    }
    Find-Ids $all
    $composes = @($ids.compose | ForEach-Object { Invoke-Dokploy GET "compose.one" @{ composeId = $_ } } | Where-Object { "$($_.composePath)" -like "*docker-compose.prod.yml" })
    if ($composes.Count -ne 1) { Stop-Run "Expected one Dokploy compose app with docker-compose.prod.yml, found $($composes.Count)." }
    $script:composeId = $composes[0].composeId
    $script:postgresResources = @($ids.postgres | ForEach-Object { Invoke-Dokploy GET "postgres.one" @{ postgresId = $_ } })
    $compose = Get-Compose
    $script:project = $compose.appName
}

function Invoke-Dokploy([string]$Method, [string]$Path, $Body) {
    $params = @{ Method = $Method; Uri = "$($script:dokploy.Base)/$Path"; Headers = $script:dokploy.Headers }
    if ($Method -eq "GET" -and $Body) { $params.Uri += "?" + (($Body.GetEnumerator() | ForEach-Object { "$($_.Key)=$([uri]::EscapeDataString($_.Value))" }) -join "&") }
    elseif ($Body) { $params.Body = ConvertTo-Json $Body -Depth 10 -Compress; $params.ContentType = "application/json" }
    Invoke-RestMethod @params
}

function Get-Compose { Invoke-Dokploy GET "compose.one" @{ composeId = $script:composeId } }

function Open-Local {
    $script:project = "prodtest"
    $script:statePath = Join-Path $work "state.env"
}

function Get-ComposeEnv {
    if ($local) { if (Test-Path $script:statePath) { return Get-Content -Raw $script:statePath } else { return $null } }
    (Get-Compose).env
}

function Set-ComposeEnv([string]$Text) {
    if ($local) { Write-SecretFile $script:statePath $Text; return }
    Invoke-Dokploy POST "compose.saveEnvironment" @{ composeId = $script:composeId; env = $Text } | Out-Null
}

# Locally: what Dokploy runs. The env file is the state file; the checkout is this repo.
function Invoke-LocalCompose([string]$Arguments) {
    $envMap = ConvertFrom-EnvText (Get-ComposeEnv)
    $profiles = ($envMap["COMPOSE_PROFILES"] ?? "") -split "," | Where-Object { $_ } | ForEach-Object { "--profile $_" }
    Invoke-Sh "docker compose -p $($script:project) --env-file $(Q $script:statePath) -f $(Q $composeFile) -f $(Q $overrideFile) $($profiles -join ' ') $Arguments"
}

# The compose app's deployments. Skips entries without a deploymentId: under strict mode one would stop
# the run while the deploy it is waiting for keeps going.
function Get-Deployments {
    @(Invoke-Dokploy GET "deployment.allByCompose" @{ composeId = $script:composeId }) |
        ForEach-Object { $_ } | Where-Object { $_ -is [pscustomobject] -and $_.PSObject.Properties.Name -contains "deploymentId" }
}

# Dokploy's Deploy (pulls the branch, then docker compose up). Waits for it and for the containers.
function Invoke-Deploy([string]$Title) {
    if ($local) {
        Invoke-LocalCompose "up -d --remove-orphans --quiet-pull"
    }
    else {
        $before = @(Get-Deployments | ForEach-Object deploymentId)
        Invoke-Dokploy POST "compose.deploy" @{ composeId = $script:composeId; title = $Title } | Out-Null
        $deployment = $null
        for ($i = 0; $i -lt 60 -and -not $deployment; $i++) {
            Start-Sleep 2
            $deployment = Get-Deployments | Where-Object { $_.deploymentId -notin $before } | Select-Object -First 1
        }
        if (-not $deployment) { Stop-Run "Dokploy didn't start the deployment within 2 minutes." }
        Write-Host "     Dokploy deployment $($deployment.deploymentId) running..." -ForegroundColor Gray
        $deadline = (Get-Date).AddMinutes(25)
        while ($deployment.status -notin "done", "error") {
            if ((Get-Date) -gt $deadline) { Stop-Run "The deployment didn't finish in 25 minutes. Check Dokploy." }
            Start-Sleep 5
            $deployment = Get-Deployments | Where-Object deploymentId -eq $deployment.deploymentId
        }
        if ($deployment.status -eq "error") { Stop-Run "The deployment failed: $($deployment.errorMessage). The log is in Dokploy." }
    }
}

# Waits until the services' containers report healthy (or, without a healthcheck, are running).
function Wait-Healthy([string[]]$Services, [int]$Seconds = 300) {
    $list = $Services -join " "
    Invoke-Sh @"
deadline=`$((`$(date +%s) + $Seconds))
for s in $list; do
  while :; do
    id=`$(docker ps -aq -f label=com.docker.compose.project=$($script:project) -f label=com.docker.compose.service=`$s | head -1)
    state=`$( [ -n "`$id" ] && docker inspect -f '{{.State.Status}} {{if .State.Health}}{{.State.Health.Status}}{{else}}none{{end}}' "`$id" || echo "missing missing")
    case "`$state" in
      "running healthy"|"running none") echo "     `$s is up"; break ;;
    esac
    if [ `$(date +%s) -gt `$deadline ]; then echo "`$s is not healthy: `$state" >&2; docker logs --tail 40 "`$id" >&2 || true; exit 1; fi
    sleep 3
  done
done
"@
}

function Get-ContainerId([string]$Service) {
    Invoke-Sh "docker ps -q -f label=com.docker.compose.project=$($script:project) -f label=com.docker.compose.service=$Service | head -1" -Capture
}

function Stop-Services([string[]]$Services) {
    Invoke-Sh "for s in $($Services -join ' '); do ids=`$(docker ps -q -f label=com.docker.compose.project=$($script:project) -f label=com.docker.compose.service=`$s); [ -z `"`$ids`" ] || docker stop -t 60 `$ids >/dev/null; echo `"     `$s stopped`"; done"
}

# Old database state: running, public port, backup schedules.
function Get-OldDb([string]$HostName) {
    $running = [bool](Invoke-Sh "docker ps --format '{{.Names}}' | grep -E '^$HostName(\.|$)' || true" -Capture)
    $info = [pscustomobject]@{ Name = $HostName; Running = $running; ExternalPort = $null; Id = $null; Backups = @() }
    if (-not $local) {
        $resource = $script:postgresResources | Where-Object appName -eq $HostName | Select-Object -First 1
        if ($resource) {
            $one = Invoke-Dokploy GET "postgres.one" @{ postgresId = $resource.postgresId }
            $info.Id = $one.postgresId
            $info.ExternalPort = $one.externalPort
            $info.Backups = @($one.backups | Where-Object { $_ })
        }
    }
    $info
}

function Stop-OldDb($Db) {
    if ($local) { Invoke-Sh "docker stop $($Db.Name) >/dev/null" ; return }
    Invoke-Dokploy POST "postgres.stop" @{ postgresId = $Db.Id } | Out-Null
}

function Start-OldDb($Db) {
    if ($local) { Invoke-Sh "docker start $($Db.Name) >/dev/null"; return }
    Invoke-Dokploy POST "postgres.start" @{ postgresId = $Db.Id } | Out-Null
}

# Turns off Dokploy's daily pg_dump of an old database, so it doesn't run against a stopped one.
function Disable-OldBackups($Db) {
    foreach ($b in $Db.Backups | Where-Object enabled) {
        try {
            $body = [ordered]@{}
            foreach ($p in $b.PSObject.Properties) { if ($p.Value -isnot [pscustomobject] -and $p.Value -isnot [array]) { $body[$p.Name] = $p.Value } }
            $body.enabled = $false
            Invoke-Dokploy POST "backup.update" $body | Out-Null
            Write-Host "     backup schedule $($b.schedule) of $($Db.Name) turned off"
        }
        catch { Report warn "Couldn't turn off the backup schedule of $($Db.Name) ($($_.Exception.Message)). Turn it off in Dokploy." }
    }
}

# ── Volumes and secrets ─────────────────────────────────────────────────────────

# External volumes of docker-compose.prod.yml, as named on this target.
function Get-VolumeNames {
    $names = @(); $inVolumes = $false; $current = $null
    foreach ($line in Get-Content $composeFile) {
        if ($line -match '^\S') { $inVolumes = $line -match '^volumes:\s*$'; $current = $null }
        elseif ($inVolumes -and $line -match '^  ([A-Za-z0-9_.-]+):\s*$') { $current = $Matches[1] }
        elseif ($inVolumes -and $current -and $line -match '^    external:\s*true\s*$') { $names += $current }
    }
    if ($local) { $names = $names -replace '^skoleoverblikket-', 'prodtest-' }
    $names
}

function New-Secret([int]$Bytes = 32) { [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes($Bytes)).ToLowerInvariant() }

$generatedPath = Join-Path $SecretsDir "generated.env"
$backupEnvPath = Join-Path $SecretsDir "backup.env"

$backupKeys = @(
    "PGBACKREST_REPO1_S3_ENDPOINT", "PGBACKREST_REPO1_S3_REGION", "PGBACKREST_REPO1_S3_BUCKET",
    "PGBACKREST_REPO1_S3_KEY", "PGBACKREST_REPO1_S3_KEY_SECRET",
    "OpsBucket_ServiceUrl", "OpsBucket_AccessKey", "OpsBucket_SecretKey",
    "BackupStatus_AccessKey", "BackupStatus_SecretKey",
    "Heartbeats_Wal", "Heartbeats_Backup", "Heartbeats_Drill", "Heartbeats_Verify",
    "Heartbeats_ElmahIo_ApiKey", "Heartbeats_ElmahIo_LogId")
# Locally Silo stands in for the buckets and nothing sends heartbeats.
$localBackupEnv = [ordered]@{
    PGBACKREST_REPO1_S3_ENDPOINT = "http://silo"; PGBACKREST_REPO1_S3_REGION = "us-east-1"; PGBACKREST_REPO1_S3_BUCKET = "pgbackrest"
    PGBACKREST_REPO1_S3_KEY = "minioadmin"; PGBACKREST_REPO1_S3_KEY_SECRET = "minioadmin"
    OpsBucket_ServiceUrl = "http://silo:9000"; OpsBucket_AccessKey = "minioadmin"; OpsBucket_SecretKey = "minioadmin"
}
$optionalBackupKeys = @("Heartbeats_Provider", "Heartbeats_Ping_FailSuffix", "BACKUP_CONSOLE_SSH",
    "POSTGRES_MEMORY", "PG_SHARED_BUFFERS", "PG_EFFECTIVE_CACHE_SIZE", "BACKUP_AGENT_MEMORY")

# Heartbeats are optional: the agent skips one without a target, so backups run without them, but
# nothing alerts when a backup, drill or verify fails (task 83).
function Get-MissingBackupKeys([System.Collections.IDictionary]$Values) {
    $required = if ($local) { @($localBackupEnv.Keys) } else { @($backupKeys | Where-Object { $_ -notlike "Heartbeats_*" }) }
    @($required | Where-Object { -not $Values[$_] })
}

function Get-MissingHeartbeatKeys([System.Collections.IDictionary]$Values) {
    if ($local) { return @() }
    $keys = [System.Collections.Generic.List[string]]@($backupKeys | Where-Object { $_ -like "Heartbeats_*" })
    if (($Values["Heartbeats_Provider"] ?? "ElmahIo") -eq "Ping") { [void]$keys.Remove("Heartbeats_ElmahIo_ApiKey"); [void]$keys.Remove("Heartbeats_ElmahIo_LogId") }
    @($keys | Where-Object { -not $Values[$_] })
}

function Write-BackupTemplate {
    $lines = @(
        "# Backup settings for scripts/prod-db.ps1 prepare. Secrets: keep this file out of the repo and",
        "# move it into the password manager afterwards. What each one is: docs/DEPLOYMENT.md, 'Self-hosted",
        "# Postgres and the backup agent'. Leave optional ones empty for their defaults.",
        "")
    $lines += $backupKeys | ForEach-Object { "$_=" }
    $lines += "", "# Optional"
    $lines += "Heartbeats_Provider=ElmahIo"
    $lines += $optionalBackupKeys | Where-Object { $_ -ne "Heartbeats_Provider" } | ForEach-Object { "$_=" }
    Write-SecretFile $backupEnvPath (($lines -join "`n") + "`n")
}

# ── SQL in the new Postgres container ───────────────────────────────────────────
# Copies and comparisons run inside the new Postgres container: it reaches the old databases over
# dokploy-network, so no data passes through this PC, GitHub or a file on the server.

function Invoke-InPostgres([string]$Inner, [hashtable]$Vars = @{}, [switch]$Capture) {
    $pg = Get-ContainerId "postgres"
    if (-not $pg) { Stop-Run "The new Postgres isn't running. Run prepare first." }
    $exports = ($Vars.GetEnumerator() | ForEach-Object { "export $($_.Key)=$(Q $_.Value)" }) -join "`n"
    $names = ($Vars.Keys | ForEach-Object { "-e $_" }) -join " "
    Invoke-Sh -Capture:$Capture @"
$exports
docker exec -i $names -u postgres $pg bash -s <<'INNER'
set -euo pipefail
export PGPASSWORD="`$POSTGRES_PASSWORD"
export PGOPTIONS='-c client_min_messages=warning'
NEW="psql -X -v ON_ERROR_STOP=1 -h /var/run/postgresql -U postgres"
$Inner
INNER
"@
}

# One line per table: "schema.table|rows|md5 of all rows". Same text on both sides means same data.
# Skips Keycloak's jgroups_ping: cluster discovery state a running Keycloak rewrites (so rehearse always
# differs) and rebuilds at startup.
$fingerprintSql = @'
SELECT format('SELECT %L || ''|'' || count(*) || ''|'' || coalesce(md5(string_agg(t::text, E''\n'' ORDER BY t::text)), ''-'') FROM %I.%I t;',
              n.nspname || '.' || c.relname, n.nspname, c.relname)
FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
WHERE c.relkind IN ('r', 'p') AND n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname NOT LIKE 'pg\_toast%'
  AND c.relname <> 'jgroups_ping'
ORDER BY 1;
'@

function Get-Fingerprint([string]$Side, $Conn, [string]$Database) {
    $vars = @{ FP_SQL = $fingerprintSql }
    if ($Side -eq "old") {
        $vars.OLD_HOST = $Conn.host; $vars.OLD_PORT = $Conn.port; $vars.OLD_USER = $Conn.user; $vars.OLD_PASS = $Conn.password; $vars.OLD_DB = $Conn.database
        $cmd = 'PGPASSWORD="$OLD_PASS" psql -X -At -v ON_ERROR_STOP=1 -h "$OLD_HOST" -p "$OLD_PORT" -U "$OLD_USER" -d "$OLD_DB"'
    }
    else { $vars.DB = $Database; $cmd = '$NEW -At -d "$DB"' }
    $text = Invoke-InPostgres -Capture -Vars $vars "$cmd -c `"`$FP_SQL`" | $cmd"
    @($text -split "`n" | Where-Object { $_ })
}

function Compare-Fingerprints([string]$Label, [string[]]$Old, [string[]]$New) {
    $diff = @(Compare-Object $Old $New)
    $rows = ($Old | ForEach-Object { [long]($_.Split("|")[1]) } | Measure-Object -Sum).Sum
    if ($diff.Count -eq 0 -and $Old.Count -gt 0) { Report ok "$Label`: $($Old.Count) tables, $rows rows, identical (jgroups_ping not compared)"; return $true }
    if ($Old.Count -eq 0) { Report fail "$Label`: the old database has no tables. Wrong connection?"; return $false }
    Report fail "$Label`: differs in $($diff.Count) line(s):"
    $diff | Select-Object -First 20 | ForEach-Object { Write-Host "        $(if ($_.SideIndicator -eq '<=') { 'old' } else { 'new' }) $($_.InputObject.Split('|')[0,1] -join ' rows=')" -ForegroundColor Red }
    $false
}

# Drops and recreates $Database owned by $Role, then streams pg_dump of the old database into it.
function Copy-Database($Conn, [string]$Database, [string]$Role) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    Invoke-InPostgres -Vars @{ OLD_HOST = $Conn.host; OLD_PORT = $Conn.port; OLD_USER = $Conn.user; OLD_PASS = $Conn.password; OLD_DB = $Conn.database; DB = $Database; ROLE = $Role } @'
$NEW -d postgres -q -c "DROP DATABASE IF EXISTS \"$DB\" WITH (FORCE)" -c "CREATE DATABASE \"$DB\" OWNER \"$ROLE\""
PGPASSWORD="$OLD_PASS" pg_dump -h "$OLD_HOST" -p "$OLD_PORT" -U "$OLD_USER" -d "$OLD_DB" -Fc --no-owner --no-acl \
  | pg_restore -h /var/run/postgresql -U postgres -d "$DB" --no-owner --no-acl --role="$ROLE" --exit-on-error
$NEW -d "$DB" -q -c "ANALYZE"
'@
    Write-Host ("     {0} copied in {1:n1} s" -f $Database, $watch.Elapsed.TotalSeconds)
}

# Copies both databases into $AppDb/$KeycloakDb and compares them table by table.
function Copy-AndCompare($Old, [string]$AppDb, [string]$KeycloakDb) {
    Copy-Database $Old.App $AppDb $appRole
    Copy-Database $Old.Keycloak $KeycloakDb $keycloakRole
    $ok = Compare-Fingerprints "app database" (Get-Fingerprint old $Old.App) (Get-Fingerprint new $null $AppDb)
    $ok = (Compare-Fingerprints "Keycloak database" (Get-Fingerprint old $Old.Keycloak) (Get-Fingerprint new $null $KeycloakDb)) -and $ok
    $ok
}

# ── Checks shared by the steps ──────────────────────────────────────────────────

function Get-State {
    $envText = Get-ComposeEnv
    if ($null -eq $envText) { Stop-Run "The local fake prod doesn't exist. Run: pwsh scripts/prod-db.ps1 local-up" }
    $envMap = ConvertFrom-EnvText $envText
    $old = Get-OldConnections $envMap
    $pg = Get-ContainerId "postgres"
    $pgVersion = $null; $pgHealthy = $false
    if ($pg) {
        $pgHealthy = (Invoke-Sh "docker inspect -f '{{.State.Health.Status}}' $pg" -Capture) -eq "healthy"
        if ($pgHealthy) { $pgVersion = Invoke-InPostgres -Capture '$NEW -At -d postgres -c "SHOW server_version"' }
    }
    $volumes = Get-VolumeNames
    $existing = @(Invoke-Sh "docker volume ls --format '{{.Name}}'" -Capture) -split "`n"
    [pscustomobject]@{
        EnvText = $envText; Env = $envMap; Old = $old
        CutoverDone = (ConvertFrom-Npgsql $envMap["DATABASE_URL"]).host -eq $newHost
        ProfileOn = (($envMap["COMPOSE_PROFILES"] ?? "") -split ",") -contains "selfhosted-db"
        MissingVolumes = @($volumes | Where-Object { $_ -notin $existing })
        Postgres = $pg; PostgresHealthy = $pgHealthy; PostgresVersion = $pgVersion
        Agent = Get-ContainerId "backup-agent"
        ApiHealthy = [bool](Invoke-Sh "docker ps -q -f label=com.docker.compose.project=$($script:project) -f label=com.docker.compose.service=api -f health=healthy" -Capture)
    }
}

function Test-NewPostgres($State) {
    if (-not $State.Postgres) { Report todo "new Postgres isn't running (prepare)"; return $false }
    if (-not $State.PostgresHealthy) { Report fail "new Postgres isn't healthy. Logs: docker logs $($State.Postgres)"; return $false }
    if ($State.PostgresVersion -notmatch '^18\.') { Report fail "new Postgres is $($State.PostgresVersion); the old databases are 18. A dump from 18 needs 18."; return $false }
    Report ok "new Postgres healthy, PostgreSQL $($State.PostgresVersion)"
    $true
}

# pg_dump output of a server only restores safely into the same or a newer server.
function Test-Versions($State) {
    $new = [int](Invoke-InPostgres -Capture '$NEW -At -d postgres -c "SHOW server_version_num"')
    foreach ($c in $State.Old.App, $State.Old.Keycloak) {
        $old = [int](Invoke-InPostgres -Capture -Vars @{ H = $c.host; P = $c.port; U = $c.user; W = $c.password; D = $c.database } 'PGPASSWORD="$W" psql -X -At -h "$H" -p "$P" -U "$U" -d "$D" -c "SHOW server_version_num"')
        if ($new -lt $old) { Report fail "$($c.host) runs $old, the new Postgres $new. Rebuild the Postgres image from a current postgres:18 first."; return $false }
    }
    Report ok "new Postgres ($new) is at least as new as the old databases"
    $true
}

function Test-OldDatabases($State) {
    $all = $true
    foreach ($c in $State.Old.App, $State.Old.Keycloak) {
        $db = Get-OldDb $c.host
        $text = "$($c.host) ($($c.database))"
        if ($db.Running) { Report ok "$text running" } else { Report info "$text stopped"; $all = $false }
        if ($db.ExternalPort) { Report fail "$text has public port $($db.ExternalPort). Clear External port in Dokploy." }
        foreach ($b in $db.Backups | Where-Object enabled) { Report info "$text has a Dokploy backup schedule ($($b.schedule)); cutover turns it off" }
    }
    $all
}

# A deploy checks out the branch head, and its migrate service applies that commit's migrations before
# the api image in the env starts. Same rule as deploy.mjs: they must match.
function Test-MigrationsMatch([System.Collections.IDictionary]$EnvMap) {
    if ($local) { return }
    $tag = ($EnvMap["API_IMAGE"] ?? "") -replace '^.*:', ''
    $branch = (Get-Compose).branch
    if (-not $branch) { $branch = "main" }
    git -C $repo fetch -q origin $branch
    if ($LASTEXITCODE -ne 0) { Stop-Run "Couldn't fetch $branch from origin, so the migrations can't be compared." }
    git -C $repo diff --quiet ($tag -replace '^sha-', '') FETCH_HEAD -- api/Skoleoverblikket.Api/Data/Migrations/
    if ($LASTEXITCODE -eq 1) { Stop-Run "$branch has migrations that the running image $tag doesn't. Let CD deploy $branch's head first." }
    if ($LASTEXITCODE -ne 0) { Stop-Run "Couldn't compare the migrations of $tag and $branch." }
    Report ok "migrations of the running image ($tag) match $branch"
}

# A deploy during the cutover would start api against the old database. CD deploys after Staging.
function Test-NoDeployRunning {
    if ($local -or -not (Get-Command gh -ErrorAction SilentlyContinue)) { return }
    # Staging runs CD after e2e; cd.yml also runs on its own from workflow_dispatch (manual deploys, rollbacks).
    foreach ($workflow in "staging.yml", "cd.yml") {
        $running = gh run list --workflow $workflow --status in_progress --json databaseId --jq "length" 2>$null
        if ($LASTEXITCODE -ne 0) { Stop-Run "Couldn't ask GitHub whether $workflow is running (gh auth status?)." }
        if ($running -and [int]$running -gt 0) { Stop-Run "A $workflow run is in progress and may deploy. Wait for it, and don't merge to main until this step is done." }
    }
    Report ok "no staging.yml or cd.yml run in progress (don't merge to main or deploy until this step is done)"
}

# docker compose config with the compose file Dokploy will deploy and the env it will get. Catches a
# variable the new compose needs that the env doesn't have, before anything is deployed. Names only:
# compose prints no values with --quiet. Then checks that the postgres and backup-agent images it would
# start are Postgres 18: a 17 image would initialise the new volume with data 18 can't start on.
function Test-ComposeConfig([string]$EnvText) {
    if ($local) { $composeText = Get-Content -Raw $composeFile; $extra = "-f $(Q $overrideFile)" }
    else {
        git -C $repo fetch -q origin main
        if ($LASTEXITCODE -ne 0) { Stop-Run "Couldn't fetch main from origin." }
        $composeText = (git -C $repo show "origin/main:infrastructure/docker/docker-compose.prod.yml") -join "`n"
        $extra = ""
    }
    if ($composeText -match '(?m)^PRODDB_EOF$') { Stop-Run "The compose file contains the heredoc marker." }
    $envText = $EnvText.TrimEnd("`n")
    $out = Invoke-Sh -Capture -AllowFail @"
umask 077
d=`$(mktemp -d $(if ($local) { "-p " + (Q $work) }))
trap 'rm -rf "`$d"' EXIT
cat > "`$d/docker-compose.prod.yml" <<'PRODDB_EOF'
$composeText
PRODDB_EOF
cat > "`$d/.env" <<'PRODDB_EOF'
$envText
PRODDB_EOF
dc() { COMPOSE_PROFILES=selfhosted-db docker compose -p prodcheck --env-file "`$d/.env" -f "`$d/docker-compose.prod.yml" $extra "`$@"; }
dc config --quiet 2>&1 | grep -v 'update_config only applies' || true
echo PRODDB_IMAGES
for s in postgres backup-agent; do
  img=`$(dc config --images "`$s" 2>/dev/null | head -1)
  echo "`$s `$img `$(docker run --rm --pull missing --entrypoint postgres "`$img" --version 2>&1 | tail -1)"
done
"@
    $configOut, $imagesOut = $out -split 'PRODDB_IMAGES', 2
    $unset = @([regex]::Matches($configOut, 'The \W*([A-Za-z0-9_]+)\W* variable is not set') | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique)
    $errors = @($configOut -split "`n" | Where-Object { $_.Trim() -and $_ -notmatch 'variable is not set' })
    if ($errors) { $errors | ForEach-Object { Write-Host "        $_" -ForegroundColor Red }; Stop-Run "docker compose config fails for the compose file that would be deployed." }
    if ($unset) { Stop-Run "The compose file that would be deployed needs variables the env doesn't have: $($unset -join ', '). Add them in Dokploy first." }
    Report ok "docker compose config passes with the env it will get$(if (-not $local) { ' (origin/main)' })"
    $imageLines = @($imagesOut -split "`n" | Where-Object { $_.Trim() })
    if ($imageLines.Count -ne 2) { Stop-Run "Couldn't read the postgres and backup-agent images from the compose file." }
    foreach ($line in $imageLines) {
        $service, $image, $version = $line.Trim() -split ' ', 3
        if ($version -notmatch '\(PostgreSQL\) 18\.') { Stop-Run "The $service image $image is not Postgres 18 ('$version'). Move its pin in docker-compose.prod.yml to a Postgres 18 build first." }
        Report ok "$service image is $version"
    }
}

# ── Steps ───────────────────────────────────────────────────────────────────────

function Step-Status {
    $s = Get-State
    Write-Section "Compose app ($(if ($local) { 'local fake prod' } else { $Prod }), project $($script:project))"
    if (-not $local) {
        $c = Get-Compose
        if ($c.composeType -ne "docker-compose") { Report fail "compose type is '$($c.composeType)'. Stack ignores profiles: switch it to Docker Compose." } else { Report ok "compose type docker-compose" }
        $checkout = Invoke-Sh "d=/etc/dokploy/compose/$($script:project)/code; git -c safe.directory=`$d -C `$d rev-parse HEAD 2>/dev/null || true" -Capture
        git -C $repo fetch -q origin main 2>$null
        $main = git -C $repo rev-parse origin/main
        if ($checkout -eq $main) { Report ok "server checkout is origin/main ($($main.Substring(0, 7)))" }
        else { Report todo "server checkout is $(if ($checkout) { $checkout.Substring(0, 7) } else { '?' }), origin/main is $($main.Substring(0, 7)). prepare deploys with a pull." }
        $master = try { (Invoke-WebRequest "https://auth.skoleoverblikket.dk/realms/master" -SkipHttpErrorCheck -TimeoutSec 15).StatusCode } catch { "error" }
        if ($master -eq 403) { Report ok "master realm blocked on the public host (403)" } else { Report todo "master realm answers $master on the public host; the current compose blocks it (prepare deploys it)" }
    }
    Report info "api image $($s.Env['API_IMAGE'])"

    Write-Section "Old Dokploy databases"
    if ($s.Old.FromRollbackFile) { Report info "the app uses the new Postgres; these are the old ones from rollback.env" }
    $null = Test-OldDatabases $s

    Write-Section "New Postgres and backup agent"
    if ($s.ProfileOn) { Report ok "COMPOSE_PROFILES=selfhosted-db" } else { Report todo "COMPOSE_PROFILES=selfhosted-db (prepare)" }
    if ($s.MissingVolumes.Count) { Report todo "volumes missing: $($s.MissingVolumes -join ', ') (prepare)" } else { Report ok "all $((Get-VolumeNames).Count) volumes exist" }
    $missingSecrets = @("POSTGRES_PASSWORD", "APP_DB_PASSWORD", "PGBACKREST_REPO1_CIPHER_PASS") | Where-Object { -not $s.Env[$_] }
    if ($missingSecrets) { Report todo "env missing: $($missingSecrets -join ', ') (prepare generates them)" } else { Report ok "database passwords and backup cipher set" }
    $missingBackup = Get-MissingBackupKeys $s.Env
    if ($missingBackup) { Report todo "backup settings missing in env: $($missingBackup -join ', ') (backup.env, then prepare)" } else { Report ok "backup settings set" }
    $missingHeartbeats = Get-MissingHeartbeatKeys $s.Env
    if ($missingHeartbeats) { Report warn "heartbeats not set ($($missingHeartbeats -join ', ')): a failed backup, drill or verify alerts nobody (task 83)" }
    $null = Test-NewPostgres $s
    if ($s.Agent) { Report ok "backup agent running" } elseif ($s.ProfileOn) { Report fail "backup agent isn't running" } else { Report todo "backup agent isn't running (prepare)" }

    Write-Section "App"
    if ($s.CutoverDone -and $s.ApiHealthy) { Report ok "api and Keycloak use the new Postgres (cutover done)" }
    elseif ($s.CutoverDone) { Report fail "the env points at the new Postgres, but api isn't healthy: the cutover stopped half-way. Run cutover again to finish it, or rollback." }
    else { Report todo "api and Keycloak use the old databases ($($s.Old.App.host), $($s.Old.Keycloak.host)) (cutover)" }
    if (-not $local) {
        $res = Invoke-Sh "free -m | awk '/^Mem:/ {print `$7}'; df -BG --output=avail / | tail -1 | tr -d ' G'" -Capture
        $mem, $disk = $res -split "`n"
        Report info "host: $mem MB RAM available, $disk GB disk free (task 54: room for three copies of the database plus 4 GB)"
    }

    Write-Host ""
    $next = if (-not $s.ProfileOn -or $s.MissingVolumes.Count -or $missingSecrets -or $missingBackup -or -not $s.PostgresHealthy) { "prepare" }
            elseif (-not $s.CutoverDone -or -not $s.ApiHealthy) { if ($s.CutoverDone) { "cutover (to finish it) or rollback" } else { "rehearse, then cutover" } } else { "none: check the backup console, then the follow-ups in tasks/completed/54-move-vps.md" }
    Write-Host "Next step: $next" -ForegroundColor Cyan
}

function Step-Prepare {
    $s = Get-State
    if ($s.CutoverDone) { Report ok "cutover already done; nothing to prepare"; return }

    Write-Section "Back up the current env"
    $backupPath = Join-Path $SecretsDir ("env-backup-{0:yyyyMMdd-HHmmss}.env" -f (Get-Date))
    Invoke-Change "save the current Dokploy env to $backupPath" { Write-SecretFile $backupPath $s.EnvText }

    Write-Section "Secrets"
    $generated = Read-EnvFile $generatedPath
    $newSecrets = [ordered]@{}
    foreach ($key in "POSTGRES_PASSWORD", "APP_DB_PASSWORD", "KEYCLOAK_DB_PASSWORD_NEW") {
        if ($s.Env[$key -replace '_NEW$', ''] -and $key -ne "KEYCLOAK_DB_PASSWORD_NEW" -and -not $generated[$key]) { $generated[$key] = $s.Env[$key] }
        if (-not $generated[$key]) { $newSecrets[$key] = New-Secret }
    }
    if (-not $generated["PGBACKREST_REPO1_CIPHER_PASS"]) {
        $newSecrets["PGBACKREST_REPO1_CIPHER_PASS"] = if ($s.Env["PGBACKREST_REPO1_CIPHER_PASS"]) { $s.Env["PGBACKREST_REPO1_CIPHER_PASS"] } else { [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(48)) }
    }
    if ($newSecrets.Count) {
        Invoke-Change "generate $($newSecrets.Keys -join ', ') into $generatedPath" {
            foreach ($k in $newSecrets.Keys) { $generated[$k] = $newSecrets[$k] }
            Write-SecretFile $generatedPath ((($generated.GetEnumerator() | ForEach-Object { "$($_.Key)=$($_.Value)" }) -join "`n") + "`n")
        }
        foreach ($k in $newSecrets.Keys) { $generated[$k] = $newSecrets[$k] }
    }
    else { Report ok "secrets exist in $generatedPath" }

    Write-Section "Backup settings"
    $backup = if ($local) { $localBackupEnv } else { Read-EnvFile $backupEnvPath }
    if (-not $local -and -not (Test-Path $backupEnvPath)) {
        Invoke-Change "write a template to $backupEnvPath" { Write-BackupTemplate }
        Stop-Run "Fill in $backupEnvPath (scripts/ovh-backup-buckets.ps1 does the buckets and keys; heartbeats are optional), then run prepare again."
    }
    $missing = Get-MissingBackupKeys $backup
    if ($missing) { Stop-Run "Missing in $backupEnvPath`: $($missing -join ', ')" }
    Report ok "backup settings complete"
    $missingHeartbeats = Get-MissingHeartbeatKeys $backup
    if ($missingHeartbeats) { Report warn "no heartbeats ($($missingHeartbeats -join ', ')): backups run, but a failure alerts nobody (task 83)" }

    Write-Section "Volumes"
    if ($s.MissingVolumes.Count) {
        Invoke-Change "create volumes $($s.MissingVolumes -join ', ')" {
            Invoke-Sh "for v in $($s.MissingVolumes -join ' '); do docker volume inspect `"`$v`" >/dev/null 2>&1 || docker volume create `"`$v`" >/dev/null; echo `"     created `$v`"; done"
        }
    }
    else { Report ok "all volumes exist" }

    Write-Section "Env"
    # KEYCLOAK_DB_PASSWORD keeps the old database's value: Keycloak still uses it, and the init script gives
    # the new keycloak role the same one. cutover rotates it.
    $changes = [ordered]@{
        COMPOSE_PROFILES = "selfhosted-db"
        POSTGRES_PASSWORD = $generated["POSTGRES_PASSWORD"]
        APP_DB_PASSWORD = $generated["APP_DB_PASSWORD"]
        PGBACKREST_REPO1_CIPHER_PASS = $generated["PGBACKREST_REPO1_CIPHER_PASS"]
    }
    foreach ($k in $backup.Keys) { if ($backup[$k]) { $changes[$k] = $backup[$k] } }
    $changed = @($changes.Keys | Where-Object { $s.Env[$_] -ne $changes[$_] })
    if ($s.PostgresHealthy -and ($changed | Where-Object { $_ -in "POSTGRES_PASSWORD", "APP_DB_PASSWORD" })) {
        Stop-Run "The new Postgres already exists, but POSTGRES_PASSWORD or APP_DB_PASSWORD differ from $generatedPath. The roles keep the passwords from their first start. Put the env's values back in that file."
    }
    Test-ComposeConfig (Update-EnvText $s.EnvText $changes)
    if ($changed) { Invoke-Change "set $($changed -join ', ') in the Dokploy env" { Set-ComposeEnv (Update-EnvText $s.EnvText $changes) } }
    else { Report ok "env has the profile, secrets and backup settings" }

    Write-Section "Deploy"
    Test-MigrationsMatch $s.Env
    Invoke-Change "deploy (pulls main; starts postgres and backup-agent next to the app)" {
        Invoke-Deploy "prod-db prepare"
        Wait-Healthy @("postgres", "api", "keycloak") 600
    }
    if (-not $Apply) { return }

    Write-Section "Check"
    $s = Get-State
    if (-not (Test-NewPostgres $s)) { Stop-Run "Fix the new Postgres before going on." }
    $roles = Invoke-InPostgres -Capture '$NEW -At -d postgres -c "SELECT string_agg(rolname, '','' ORDER BY rolname) FROM pg_roles WHERE rolname IN (''skoleoverblikket'',''keycloak'',''backup_agent'')"'
    if ($roles -eq "backup_agent,keycloak,skoleoverblikket") { Report ok "roles skoleoverblikket, keycloak, backup_agent exist" } else { Stop-Run "Roles missing in the new Postgres: found '$roles'." }
    if ($s.Agent) { Report ok "backup agent running" } else { Stop-Run "The backup agent isn't running." }
    Write-Host ""
    Write-Host "Prepared. The app still runs on the old databases. Next: rehearse -Apply." -ForegroundColor Green
    Write-Host "Move $SecretsDir into the password manager when you're done; it holds production secrets." -ForegroundColor Yellow
}

function Step-Rehearse {
    $s = Get-State
    Write-Section "Preflight"
    if ($s.CutoverDone) { Report ok "cutover already done; nothing to rehearse"; return }
    if (-not (Test-NewPostgres $s)) { Stop-Run "Run prepare first." }
    if (-not (Test-OldDatabases $s)) { Stop-Run "Both old databases must run." }
    if (-not (Test-Versions $s)) { Stop-Run "Fix the Postgres versions first." }

    Write-Section "Copy into scratch databases and compare"
    Invoke-Change "copy both databases into rehearse_app and rehearse_keycloak, compare every table but jgroups_ping, drop them" {
        $watch = [Diagnostics.Stopwatch]::StartNew()
        try { $ok = Copy-AndCompare $s.Old "rehearse_app" "rehearse_keycloak" }
        finally { Invoke-InPostgres '$NEW -d postgres -q -c "DROP DATABASE IF EXISTS rehearse_app WITH (FORCE)" -c "DROP DATABASE IF EXISTS rehearse_keycloak WITH (FORCE)"' }
        Write-Host ("     {0:n0} s in total; the cutover's downtime is about that plus two deploys" -f $watch.Elapsed.TotalSeconds)
        if (-not $ok) { Stop-Run "The copy differs. Don't cut over; find out why first." }
        Write-Host ""
        Write-Host "Rehearsal passed. The scratch copies are dropped. Next: cutover -Apply, in a quiet hour." -ForegroundColor Green
        Write-Host "The backup agent streamed the copy's WAL to the backup bucket. If you don't cut over, empty that bucket: it holds personal data." -ForegroundColor Yellow
    }
}

function Step-Cutover {
    $s = Get-State
    Write-Section "Preflight"
    # The env already points at the new Postgres: the copy is done and the app may have written to it,
    # so never copy again. Finish the steps after the switch instead (deploy, stop old, backup).
    $resume = $s.CutoverDone
    $rollbackPath = Join-Path $SecretsDir "rollback.env"
    $hasBackup = $resume -and (Test-FullBackup (Get-CutoverStart $rollbackPath))
    if ($resume -and $s.ApiHealthy -and $hasBackup -and -not (Get-OldDb $s.Old.App.host).Running -and -not (Get-OldDb $s.Old.Keycloak.host).Running) {
        Report ok "already done: the app runs on the new Postgres, the old databases are stopped and a full backup exists"; return
    }
    if ($resume) { Report info "the env already points at the new Postgres; finishing the steps after the switch (no copy)" }
    if (-not (Test-NewPostgres $s)) { Stop-Run "Run prepare first." }
    if (-not $resume -and -not (Test-OldDatabases $s)) { Stop-Run "Both old databases must run." }
    if (-not $resume -and -not (Test-Versions $s)) { Stop-Run "Fix the Postgres versions first." }
    if (-not $s.Agent) { Stop-Run "The backup agent isn't running." }
    $generated = Read-EnvFile $generatedPath
    if (-not $generated["KEYCLOAK_DB_PASSWORD_NEW"] -or -not $s.Env["APP_DB_PASSWORD"]) { Stop-Run "$generatedPath or APP_DB_PASSWORD is missing. Run prepare." }
    Test-NoDeployRunning
    Test-MigrationsMatch $s.Env

    if (-not $resume) {
    Confirm-Danger "CUTOVER" "This stops the app (downtime until the deploy at the end), copies both databases and points the app at the new Postgres."

    $oldValues = [ordered]@{}
    foreach ($k in "DATABASE_URL", "KEYCLOAK_DB_URL", "KEYCLOAK_DB_USERNAME", "KEYCLOAK_DB_PASSWORD") { $oldValues[$k] = $s.Env[$k] }
    $newValues = [ordered]@{
        DATABASE_URL = "Host=$newHost;Port=5432;Username=$appRole;Password=$($s.Env['APP_DB_PASSWORD']);Database=$appRole"
        KEYCLOAK_DB_URL = "jdbc:postgresql://${newHost}:5432/$keycloakRole"
        KEYCLOAK_DB_USERNAME = $keycloakRole
        KEYCLOAK_DB_PASSWORD = $generated["KEYCLOAK_DB_PASSWORD_NEW"]
    }

    Write-Section "1. Save the rollback values and stop the app"
    Invoke-Change "save the old connection values to $rollbackPath" {
        Write-SecretFile $rollbackPath ((($oldValues.GetEnumerator() | ForEach-Object { "$($_.Key)=$($_.Value)" }) -join "`n") + "`n")
        Write-SecretFile (Join-Path $SecretsDir ("env-backup-{0:yyyyMMdd-HHmmss}-cutover.env" -f (Get-Date))) $s.EnvText
    }
    Invoke-Change "stop api and keycloak (web shows its error page until the end)" { Stop-Services @("api", "keycloak") }

    Write-Section "2. Turn off the old databases' Dokploy backups"
    foreach ($c in $s.Old.App, $s.Old.Keycloak) {
        $db = Get-OldDb $c.host
        if (@($db.Backups | Where-Object enabled).Count) { Invoke-Change "turn off Dokploy backups of $($c.host)" { Disable-OldBackups $db } }
        else { Report ok "$($c.host) has no Dokploy backup schedule on" }
    }

    Write-Section "3. Copy both databases and compare every table but jgroups_ping"
    $restart = "Start the app again on the old databases: pwsh scripts/prod-db.ps1 rollback $(if ($Prod) { "-Prod $Prod " })-Apply"
    Invoke-Change "copy $($s.Old.App.host) -> $appRole and $($s.Old.Keycloak.host) -> $keycloakRole" {
        $ok = $false
        try { $ok = Copy-AndCompare $s.Old $appRole $keycloakRole }
        catch { Write-Host $_ -ForegroundColor Red }
        if (-not $ok) { Stop-Run "The copy failed or differs. Nothing points at the new Postgres yet. $restart" }
    }

    Write-Section "4. Grants and passwords"
    Invoke-Change "grant the backup agent its two tables and rotate the keycloak role's password" {
        Invoke-InPostgres -Vars @{ KC_PASS = $newValues.KEYCLOAK_DB_PASSWORD } @'
$NEW -d skoleoverblikket -q -c 'GRANT SELECT ON "SchoolDeletionRecords", "__EFMigrationsHistory" TO backup_agent'
$NEW -d postgres -q -v kc_pass="$KC_PASS" <<'SQL'
ALTER ROLE keycloak PASSWORD :'kc_pass';
SQL
'@
    }

    Write-Section "5. Point the app at the new Postgres and deploy"
    Invoke-Change "set DATABASE_URL, KEYCLOAK_DB_URL, KEYCLOAK_DB_USERNAME and KEYCLOAK_DB_PASSWORD to host $newHost" {
        Set-ComposeEnv (Update-EnvText (Get-ComposeEnv) $newValues)
    }
    }
    else { Write-Section "5. Deploy" }
    if ($resume -and $s.ApiHealthy) { Report ok "api is healthy on the new Postgres; no deploy needed" }
    else {
        Invoke-Change "deploy and wait for migrate, keycloak, api and web" {
            Invoke-Deploy "prod-db cutover"
            Wait-Healthy @("keycloak", "api", "web") 600
            Test-AppHealth
        }
    }

    Write-Section "6. Stop the old databases (kept for rollback)"
    foreach ($c in $s.Old.App, $s.Old.Keycloak) {
        $db = Get-OldDb $c.host
        if ($db.Running) { Invoke-Change "stop $($c.host) (Stop, not Delete)" { Stop-OldDb $db } } else { Report ok "$($c.host) stopped" }
    }

    Write-Section "7. First backup"
    if ($resume -and $hasBackup) { Report ok "a full backup exists" }
    else {
        Invoke-Change "take a full pgBackRest backup" {
            Invoke-FullBackup
            if (-not (Test-FullBackup (Get-CutoverStart $rollbackPath))) { Stop-Run "The full backup didn't show up in pgBackRest. Run cutover again to retry it." }
        }
    }

    if (-not $Apply) { return }
    Write-Host ""
    Write-Host "Cut over. Now by hand:" -ForegroundColor Green
    @(
        "Log in on app.skoleoverblikket.dk, open a schema, download a file.",
        "Backup console (pwsh scripts/backup-console.ps1 <vps>): green, WAL under 15 minutes old, the heartbeats checked in.",
        "Stripe > Developers > Webhooks: resend any delivery that failed during the window.",
        "elmah.io: no new errors.",
        "GitHub: delete the DATABASE_URL secret of the production environment; it lived in CI, treat it as leaked.",
        "In 7 days, when nothing needs a rollback: delete the two old Dokploy databases and their volumes, and $rollbackPath."
    ) | ForEach-Object { Write-Host "  - $_" }
}

function Test-AppHealth {
    if ($local) {
        $code = try { (Invoke-WebRequest "http://127.0.0.1:18080/api/health" -SkipHttpErrorCheck -TimeoutSec 20).StatusCode } catch { "error" }
        if ($code -ne 200) { Stop-Run "api /api/health answers $code." }
        Report ok "api /api/health 200 (database and Keycloak reachable)"
        Test-LocalLogin
        return
    }
    $r = try { Invoke-WebRequest "https://skoleoverblikket.dk/api/health" -SkipHttpErrorCheck -TimeoutSec 20 } catch { $null }
    if ($r.StatusCode -ne 200) { Stop-Run "https://skoleoverblikket.dk/api/health answers $($r.StatusCode). Check the api logs; rollback is possible." }
    Report ok "https://skoleoverblikket.dk/api/health 200, version $($r.Headers['X-App-Version'])"
}

function Invoke-FullBackup {
    $agent = Get-ContainerId "backup-agent"
    Invoke-Sh @"
for i in `$(seq 1 40); do docker exec $agent pgbackrest --stanza=$stanza info >/dev/null 2>&1 && break; sleep 3; done
active=`$(docker exec $agent sh -c 'cat /pg-control/active 2>/dev/null || echo a' | tr -d '[:space:]')
docker exec $agent pgbackrest --stanza=$stanza --pg1-path=/pgdata/`$active --type=full --log-level-console=warn backup
docker exec $agent pgbackrest --stanza=$stanza info | sed 's/^/     /'
"@
}

# The cutover writes rollback.env right before it stops the app, so its time marks the switch. Without
# it, now: every earlier backup is too old.
function Get-CutoverStart([string]$RollbackPath) {
    if (Test-Path $RollbackPath) { [DateTimeOffset](Get-Item $RollbackPath).LastWriteTimeUtc } else { [DateTimeOffset]::UtcNow }
}

# True when the pgBackRest repo holds a full backup that started after $Since. The agent takes them too,
# so its count; one from before the copy doesn't hold the copied data.
function Test-FullBackup([DateTimeOffset]$Since) {
    $agent = Get-ContainerId "backup-agent"
    if (-not $agent) { return $false }
    $json = Invoke-Sh -Capture -AllowFail "docker exec $agent pgbackrest --stanza=$stanza info --output=json 2>/dev/null || echo '[]'"
    $after = $Since.ToUnixTimeSeconds()
    try { [bool](@(($json | ConvertFrom-Json) | ForEach-Object { $_.backup } | Where-Object { $_ -and $_.type -eq "full" -and $_.timestamp.start -ge $after }).Count) } catch { $false }
}

function Step-Rollback {
    $s = Get-State
    $rollbackPath = Join-Path $SecretsDir "rollback.env"
    $oldValues = Read-EnvFile $rollbackPath
    Write-Section "Preflight"
    if (-not $oldValues.Count) { Stop-Run "No $rollbackPath, so there is nothing to roll back to." }
    $onOld = -not $s.CutoverDone
    if ($onOld) { Report info "the env already points at the old databases; this starts them and the app" }
    else { Report warn "everything written since the cutover stays in the new Postgres and is missing after the rollback" }
    Test-NoDeployRunning
    Test-MigrationsMatch $s.Env

    Confirm-Danger "ROLLBACK" "This points the app back at the old databases. Data written since the cutover is left behind."

    Invoke-Change "stop api and keycloak" { Stop-Services @("api", "keycloak") }
    foreach ($c in $s.Old.App, $s.Old.Keycloak) {
        $db = Get-OldDb $c.host
        if ($db.Running) { Report ok "$($c.host) running" } else { Invoke-Change "start $($c.host)" { Start-OldDb $db } }
    }
    if (-not $onOld) { Invoke-Change "set the four connection values back from $rollbackPath" { Set-ComposeEnv (Update-EnvText (Get-ComposeEnv) $oldValues) } }
    Invoke-Change "wait for the old databases, deploy, wait for keycloak, api and web" {
        Invoke-Sh "for n in $($s.Old.App.host) $($s.Old.Keycloak.host); do for i in `$(seq 1 60); do docker ps --format '{{.Names}}' | grep -qE `"^`$n(\.|$)`" && break; sleep 3; done; done"
        $deadline = (Get-Date).AddMinutes(3)
        while ($true) {
            try { $null = Get-Fingerprint old $s.Old.Keycloak; $null = Get-Fingerprint old $s.Old.App; break }
            catch { if ((Get-Date) -gt $deadline) { throw }; Start-Sleep 5 }
        }
        Invoke-Deploy "prod-db rollback"
        Wait-Healthy @("keycloak", "api", "web") 600
        Test-AppHealth
    }
    if ($Apply) { Write-Host ""; Write-Host "Rolled back. The app runs on the old databases. Their Dokploy backup schedules stay off; turn them on in Dokploy if this lasts." -ForegroundColor Green }
}

function Step-Keycloak {
    $sync = Join-Path $PSScriptRoot "sync-keycloak-auth.ps1"
    $params = @{ Apply = $Apply }
    if ($local) {
        $params.KeycloakBase = "http://localhost:18180"
        $params.AdminUser = "admin"
        $params.Password = (ConvertFrom-EnvText (Get-ComposeEnv))["PRODTEST_KC_ADMIN_PASSWORD"]
        $params.Otp = ""
    }
    else {
        if (-not $AdminUser) { Stop-Run "Pass -AdminUser <your Keycloak master admin>." }
        $params.Server = $Prod
        $params.AdminUser = $AdminUser
    }
    & $sync @params
}

# ── Local fake prod ─────────────────────────────────────────────────────────────

$localUser = @{ Name = "prodtest-user"; Password = "Prodtest-Login-42" }

function Get-LocalToken([string]$Realm, [string]$User, [string]$Password) {
    Invoke-RestMethod -Method Post "http://localhost:18180/realms/$Realm/protocol/openid-connect/token" -Body @{
        grant_type = "password"; client_id = "admin-cli"; username = $User; password = $Password }
}

# The login made by local-up must still work: it proves Keycloak's users and credentials came along.
function Test-LocalLogin {
    try { $null = Get-LocalToken "Skoleoverblikket" $localUser.Name $localUser.Password; Report ok "test login $($localUser.Name) works" }
    catch { Stop-Run "The test login $($localUser.Name) fails: $($_.Exception.Message)" }
}

function Step-LocalUp {
    if (Get-ComposeEnv) { Stop-Run "The local fake prod exists ($work). Run local-down first." }
    New-Item -ItemType Directory -Force $work | Out-Null
    git -C $repo fetch -q origin main 2>$null
    $tag = if ($ImageTag) { $ImageTag } else { "sha-$(git -C $repo rev-parse origin/main)" }

    Write-Section "Images"
    Invoke-Sh @"
for i in api web keycloak; do docker pull -q ghcr.io/nielspilgaard/skoleoverblikket-`$i:$tag >/dev/null; done
echo "     app images $tag"
docker build -q --pull -t prodtest-postgres:local $(Q (Join-Path $repo 'infrastructure/postgres')) >/dev/null
echo "     built prodtest-postgres:local from this checkout"
docker build -q --pull -t prodtest-backup-agent:local -f $(Q (Join-Path $repo 'infrastructure/backup-agent/Dockerfile')) $(Q $repo) >/dev/null
echo "     built prodtest-backup-agent:local from this checkout"
"@

    Write-Section "The old Dokploy databases"
    $appPass = New-Secret 16; $kcPass = New-Secret 16
    Invoke-Sh @"
docker network create prodtest-dokploy >/dev/null
docker run -d --name prodtest-appdb --network prodtest-dokploy -p 127.0.0.1:15435:5432 -v prodtest-old-appdb:/var/lib/postgresql \
  -e POSTGRES_USER=skoleoverblikket -e POSTGRES_PASSWORD=$(Q $appPass) -e POSTGRES_DB=skoleoverblikket postgres:18.7 >/dev/null
docker run -d --name prodtest-kcdb --network prodtest-dokploy -p 127.0.0.1:15436:5432 -v prodtest-old-kcdb:/var/lib/postgresql \
  -e POSTGRES_USER=keycloak -e POSTGRES_PASSWORD=$(Q $kcPass) -e POSTGRES_DB=keycloak postgres:18.7 >/dev/null
for c in prodtest-appdb prodtest-kcdb; do until docker exec `$c pg_isready -q 2>/dev/null; do sleep 1; done; done
sleep 2
echo "     prodtest-appdb and prodtest-kcdb (postgres:18.7) running"
"@

    Write-Section "Seed the app database (the API migrates and seeds Debugskolen when not Production)"
    $appUrl = "Host=prodtest-appdb;Port=5432;Username=skoleoverblikket;Password=$appPass;Database=skoleoverblikket"
    Invoke-Sh @"
export CS=$(Q $appUrl)
docker run -d --name prodtest-seed --network prodtest-dokploy -e ASPNETCORE_ENVIRONMENT=Development -e CS \
  -e 'ConnectionStrings__skoleoverblikket-db'="`$CS" ghcr.io/nielspilgaard/skoleoverblikket-api:$tag >/dev/null
for i in `$(seq 1 90); do
  n=`$(docker exec prodtest-appdb psql -U skoleoverblikket -d skoleoverblikket -Atc 'SELECT count(*) FROM "Schools"' 2>/dev/null || echo 0)
  [ "`${n:-0}" -gt 0 ] 2>/dev/null && break; sleep 2
done
sleep 15
docker logs prodtest-seed 2>&1 | grep -iE 'fail|exception' | head -5 || true
docker rm -f prodtest-seed >/dev/null
docker exec prodtest-appdb psql -U skoleoverblikket -d skoleoverblikket -Atc "SELECT '     ' || count(*) || ' tables, ' || sum(n_live_tup) || ' rows' FROM pg_stat_user_tables"
"@

    Write-Section "The app as prod runs it today (no profile, old databases)"
    $envText = @"
API_IMAGE=ghcr.io/nielspilgaard/skoleoverblikket-api:$tag
WEB_IMAGE=ghcr.io/nielspilgaard/skoleoverblikket-web:$tag
KEYCLOAK_IMAGE=ghcr.io/nielspilgaard/skoleoverblikket-keycloak:$tag
DATABASE_URL=$appUrl
KEYCLOAK_DB_URL=jdbc:postgresql://prodtest-kcdb:5432/keycloak
KEYCLOAK_DB_USERNAME=keycloak
KEYCLOAK_DB_PASSWORD=$kcPass
Keycloak_WebClientId=skoleoverblikket-web
Keycloak_AdminClientId=skoleoverblikket-admin
Keycloak_AdminClientSecret=prodtest
ObjectStorage_ServiceUrl=http://files-s3:9000
ObjectStorage_AccessKey=prodtest
ObjectStorage_SecretKey=prodtest-files
ObjectStorage_DefaultBucketName=prodtest
ObjectStorage_PublicEndpoint=http://localhost
ObjectStorage_PresignedUploadSigningKey=$(New-Secret)
Smtp_Username=prodtest
Smtp_Password=prodtest
Stripe_SecretKey=sk_test_prodtest
Stripe_WebhookSecret=whsec_prodtest
Stripe_BasePriceIdMonthly=price_prodtest
Stripe_BasePriceIdYearly=price_prodtest
Stripe_ModulePriceIds_ParentModule_Monthly=price_prodtest
Stripe_ModulePriceIds_ParentModule_Yearly=price_prodtest
Stripe_ModulePriceIds_BoardModule_Monthly=price_prodtest
Stripe_ModulePriceIds_BoardModule_Yearly=price_prodtest
OTEL_EXPORTER_OTLP_ENDPOINT=
OTEL_EXPORTER_OTLP_HEADERS=
PRODTEST_POSTGRES_IMAGE=prodtest-postgres:local
PRODTEST_AGENT_IMAGE=prodtest-backup-agent:local
PRODTEST_KC_ADMIN_PASSWORD=$(New-Secret 12)
"@
    Set-ComposeEnv $envText
    Invoke-Deploy "local-up"
    Wait-Healthy @("keycloak", "api", "web") 600

    Write-Section "A login in Keycloak (the realm comes from the image, like prod)"
    $admin = Get-LocalToken "master" "admin" (ConvertFrom-EnvText $envText)["PRODTEST_KC_ADMIN_PASSWORD"]
    Invoke-RestMethod -Method Post "http://localhost:18180/admin/realms/Skoleoverblikket/users" -Headers @{ Authorization = "Bearer $($admin.access_token)" } -ContentType "application/json" -Body (@{
        username = $localUser.Name; email = "prodtest@example.com"; firstName = "Prod"; lastName = "Test"; enabled = $true; emailVerified = $true
        credentials = @(@{ type = "password"; value = $localUser.Password; temporary = $false }) } | ConvertTo-Json -Depth 5) | Out-Null
    # The image keeps only prod's redirects, so the site on 18081 can't log in without this one.
    $kcHeaders = @{ Authorization = "Bearer $($admin.access_token)" }
    # Invoke-RestMethod passes a JSON array on as one object; the pipeline unrolls it.
    $clients = Invoke-RestMethod "http://localhost:18180/admin/realms/Skoleoverblikket/clients?clientId=skoleoverblikket-web" -Headers $kcHeaders
    $web = $clients | Select-Object -First 1
    $web.redirectUris = @($web.redirectUris) + "http://localhost:18081/*"
    $web.webOrigins = @($web.webOrigins) + "http://localhost:18081"
    Invoke-RestMethod -Method Put "http://localhost:18180/admin/realms/Skoleoverblikket/clients/$($web.id)" -Headers $kcHeaders -ContentType "application/json" -Body ($web | ConvertTo-Json -Depth 10) | Out-Null
    Test-AppHealth
    Write-Host ""
    Write-Host "Local fake prod is up, like prod today: the site on http://localhost:18081. Next: pwsh scripts/prod-db.ps1 status" -ForegroundColor Green
}

function Step-LocalDown {
    Write-Section "Remove the local fake prod"
    $volumes = (Get-VolumeNames) + "prodtest-old-appdb", "prodtest-old-kcdb"
    Invoke-Sh @"
ids=`$(docker ps -aq -f label=com.docker.compose.project=prodtest)
[ -z "`$ids" ] || docker rm -f `$ids >/dev/null
docker rm -f prodtest-appdb prodtest-kcdb prodtest-seed >/dev/null 2>&1 || true
for v in $($volumes -join ' ') `$(docker volume ls -q -f label=com.docker.compose.project=prodtest); do docker volume rm "`$v" >/dev/null 2>&1 || true; done
docker network rm prodtest-dokploy prodtest_backup-agent >/dev/null 2>&1 || true
echo "     containers, volumes and networks removed"
"@
    if (Test-Path $work) { Remove-Item -Recurse -Force $work }
    Write-Host "     $work removed"
}

# ── Main ────────────────────────────────────────────────────────────────────────

if ($Step -like "local-*" -and -not $local) { Stop-Run "$Step is for the local fake prod only. Leave out -Prod." }
if (-not $Apply -and $Step -notin "status", "local-up", "local-down", "keycloak") {
    Write-Host "Dry run: nothing changes. Add -Apply to make the changes." -ForegroundColor Yellow
}

try {
    if ($local) { Open-Local } else { Open-Prod }
    switch ($Step) {
        "status" { Step-Status }
        "prepare" { Step-Prepare }
        "rehearse" { Step-Rehearse }
        "cutover" { Step-Cutover }
        "rollback" { Step-Rollback }
        "keycloak" { Step-Keycloak }
        "local-up" { Step-LocalUp }
        "local-down" { Step-LocalDown }
    }
}
finally {
    if ($script:tunnel -and -not $script:tunnel.HasExited) { Stop-Process -Id $script:tunnel.Id -ErrorAction SilentlyContinue }
}
