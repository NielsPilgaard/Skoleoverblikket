#Requires -Version 7.4
<#
.SYNOPSIS
    Creates the Scaleway bucket for the off-site backup copy, the backup agent's key for it and the
    encryption secrets, and writes them into backup.env (task 53). Dry run unless you pass -Apply.

.DESCRIPTION
    Through Scaleway's API and S3 (docker, amazon/aws-cli):

      - a project of its own. IAM permissions cover a whole project, so the agent's key reaches
        nothing else at Scaleway
      - the bucket with Object Lock, a default retention of 13 days in Compliance mode, and lifecycle
        rules that delete old versions (docs/RESTORE.md §15 explains the numbers)
      - an IAM application with an API key, and a bucket policy that lets it read, write and delete
        objects only. Without the policy, Scaleway's object-write permission also covers the bucket's
        Object Lock settings
      - the three encryption secrets, made once and never replaced: a new one can't read the old copy

    Then it checks with real S3 calls that the agent's key can do its job and no more, and that your own
    key can't delete a locked version either.

    Can be run again: what exists is checked, not recreated. Secrets are never printed.

    Needs an API key of your own user (an owner of the organization), from
    https://console.scaleway.com/iam/api-keys. Delete it there afterwards:
        $env:SCW_ACCESS_KEY = "..."; $env:SCW_SECRET_KEY = "..."
        pwsh scripts/scaleway-offsite-bucket.ps1

    The read-only key for the uploaded files is OVH's: scripts/ovh-backup-buckets.ps1.

.PARAMETER Apply
    Make the changes. Without it, only checks and prints what it would do.
#>
param(
    [switch]$Apply,
    [string]$Bucket = "skoleoverblikket-offsite",
    [string]$ProjectName = "skoleoverblikket-offsite",
    [string]$Region = "fr-par",
    [string]$SecretsDir = (Join-Path $HOME ".skoleoverblikket/prod"),
    [string]$ApiBase = "https://api.scaleway.com",
    [string]$S3Url = "https://s3.$Region.scw.cloud"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$awsImage = "amazon/aws-cli:2.17.0"
$appName = "skoleoverblikket-backup-agent"
$retentionDays = 13
# Old versions: prefix -> days kept. Change together with repo2-retention-full and RESTORE.md §15.
$noncurrentDays = [ordered]@{ "pgbackrest/" = 1; "files/" = 12 }

function Stop-Run([string]$Message) { Write-Host "STOP  $Message" -ForegroundColor Red; exit 1 }
function Report([string]$Kind, [string]$Message) {
    $color = @{ ok = "Green"; todo = "Yellow"; warn = "Yellow"; fail = "Red" }[$Kind]
    Write-Host ("  {0,-5} {1}" -f $Kind, $Message) -ForegroundColor $color
}
function Invoke-Change([string]$What, [scriptblock]$Do) {
    if (-not $Apply) { Write-Host "  would $What" -ForegroundColor Cyan; return $null }
    Write-Host "  -> $What" -ForegroundColor Cyan
    & $Do
}

$accessKey, $secretKey = $env:SCW_ACCESS_KEY, $env:SCW_SECRET_KEY | ForEach-Object { "$_".Trim().Trim('"', "'").Trim() }
if (-not $accessKey -or -not $secretKey) {
    Stop-Run "Set `$env:SCW_ACCESS_KEY and `$env:SCW_SECRET_KEY (your own API key, https://console.scaleway.com/iam/api-keys)."
}

function Invoke-Scw([string]$Method, [string]$Path, $Body) {
    $params = @{ Method = $Method; Uri = "$ApiBase$Path"; Headers = @{ "X-Auth-Token" = $secretKey } }
    if ($null -ne $Body) { $params.Body = ConvertTo-Json $Body -Depth 10 -Compress; $params.ContentType = "application/json" }
    try { Invoke-RestMethod @params }
    catch { Stop-Run "$Method $($Path -replace '\?.*') failed: $($_.ErrorDetails.Message ?? $_.Exception.Message)" }
}

function Invoke-S3([hashtable]$Key, [string[]]$S3Args) {
    $env:AWS_ACCESS_KEY_ID = $Key.Access; $env:AWS_SECRET_ACCESS_KEY = $Key.Secret
    try {
        $out = docker run --rm -e AWS_ACCESS_KEY_ID -e AWS_SECRET_ACCESS_KEY -e AWS_DEFAULT_REGION=$Region $awsImage `
            --endpoint-url $S3Url --output json s3api @S3Args 2>&1 | Out-String
        @{ Ok = $LASTEXITCODE -eq 0; Out = $out.Trim() }
    }
    finally { Remove-Item Env:AWS_ACCESS_KEY_ID, Env:AWS_SECRET_ACCESS_KEY -ErrorAction SilentlyContinue }
}
function Invoke-S3OrStop([hashtable]$Key, [string[]]$S3Args) {
    $r = Invoke-S3 $Key $S3Args
    if (-not $r.Ok) { Stop-Run "$($S3Args[0]) failed: $($r.Out)" }
}

docker version --format '{{.Server.Version}}' *> $null
if ($LASTEXITCODE -ne 0) { Stop-Run "Docker isn't running. The S3 calls need it." }

# ── Project ─────────────────────────────────────────────────────────────────────

Write-Host "Project"
$me = Invoke-Scw GET "/iam/v1alpha1/api-keys/$accessKey"
$userId = $me.PSObject.Properties["user_id"]?.Value
if (-not $userId) { Stop-Run "This API key belongs to an application. Use one of your own user's." }
$org = (Invoke-Scw GET "/account/v3/projects/$($me.default_project_id)").organization_id
$project = (Invoke-Scw GET "/account/v3/projects?organization_id=$org&name=$ProjectName").projects | Where-Object name -EQ $ProjectName | Select-Object -First 1
if ($project) { Report ok "project $ProjectName exists" }
else {
    $project = Invoke-Change "create project $ProjectName" {
        Invoke-Scw POST "/account/v3/projects" @{ name = $ProjectName; organization_id = $org; description = "Off-site backup copy. Nothing else goes in here." }
    }
}

# ── The agent's identity ────────────────────────────────────────────────────────

Write-Host "`nIAM"
$app = (Invoke-Scw GET "/iam/v1alpha1/applications?organization_id=$org&name=$appName").applications | Where-Object name -EQ $appName | Select-Object -First 1
if ($app) { Report ok "application $appName exists" }
else {
    $app = Invoke-Change "create application $appName" {
        Invoke-Scw POST "/iam/v1alpha1/applications" @{ name = $appName; organization_id = $org; description = "Backup agent: off-site copy" }
    }
}
$policies = if ($app) { @((Invoke-Scw GET "/iam/v1alpha1/policies?organization_id=$org&application_ids=$($app.id)").policies) } else { @() }
$policy = $policies | Where-Object name -EQ $appName | Select-Object -First 1
if ($policy) {
    # The bucket policy and the access check cover only this bucket, so a wider grant would go unnoticed.
    $granted = @((Invoke-Scw GET "/iam/v1alpha1/rules?policy_id=$($policy.id)&page_size=100").rules)
    $outside = @($granted | Where-Object {
            $ids = @($_.PSObject.Properties["project_ids"]?.Value | Where-Object { $_ })
            -not $project -or -not $ids -or ($ids | Where-Object { $_ -ne $project.id })
        })
    if (-not $granted -or $outside) { Stop-Run "The policy '$appName' doesn't grant access to project $ProjectName only. Delete it in the console (IAM > Policies) and run this again." }
    Report ok "policy $appName exists, for project $ProjectName only"
}
else {
    $null = Invoke-Change "create policy ${appName}: read, write and delete objects in project $ProjectName" {
        Invoke-Scw POST "/iam/v1alpha1/policies" @{
            name = $appName; description = "Objects in the off-site project only"; organization_id = $org; application_id = $app.id
            rules = @(@{ permission_set_names = @("ObjectStorageObjectsRead", "ObjectStorageObjectsWrite", "ObjectStorageObjectsDelete"); project_ids = @($project.id) })
        }
    }
}
foreach ($p in $policies | Where-Object name -NE $appName) { Report warn "the application also has the policy '$($p.name)'. It should have only '$appName'." }

# ── Bucket ──────────────────────────────────────────────────────────────────────

Write-Host "`nBucket"
# key@project: S3 calls otherwise go to the key's preferred project.
$owner = if ($project) { @{ Access = "$accessKey@$($project.id)"; Secret = $secretKey } } else { $null }
$exists = $false
if ($owner) {
    $head = Invoke-S3 $owner @("head-bucket", "--bucket", $Bucket)
    if (-not $head.Ok -and $head.Out -notmatch "404|Not Found") { Stop-Run "Can't look up ${Bucket}: $($head.Out)" }
    $exists = $head.Ok
}
if ($exists) { Report ok "bucket $Bucket exists" }
else {
    $null = Invoke-Change "create bucket $Bucket in $Region with Object Lock" {
        Invoke-S3OrStop $owner @("create-bucket", "--bucket", $Bucket, "--object-lock-enabled-for-bucket", "--create-bucket-configuration", "LocationConstraint=$Region")
    }
}

$lockJson = @{ ObjectLockEnabled = "Enabled"; Rule = @{ DefaultRetention = @{ Mode = "COMPLIANCE"; Days = $retentionDays } } } | ConvertTo-Json -Depth 5 -Compress
$lock = if ($exists) { Invoke-S3 $owner @("get-object-lock-configuration", "--bucket", $Bucket) } else { $null }
if ($lock -and $lock.Ok -and $lock.Out -match '"Mode":\s*"COMPLIANCE"' -and $lock.Out -match "`"Days`":\s*$retentionDays\b") { Report ok "new objects are locked for $retentionDays days (Compliance)" }
else {
    $null = Invoke-Change "lock new objects for $retentionDays days (Compliance: nobody can delete them earlier, you included)" {
        Invoke-S3OrStop $owner @("put-object-lock-configuration", "--bucket", $Bucket, "--object-lock-configuration", $lockJson)
    }
}

$rules = @(foreach ($prefix in $noncurrentDays.Keys) {
        @{
            ID = "old-versions-$($prefix.TrimEnd('/'))"; Status = "Enabled"; Filter = @{ Prefix = $prefix }
            NoncurrentVersionExpiration = @{ NoncurrentDays = $noncurrentDays[$prefix] }
            AbortIncompleteMultipartUpload = @{ DaysAfterInitiation = 1 }
        }
    })
$lifecycleJson = @{ Rules = $rules } | ConvertTo-Json -Depth 6 -Compress
function Test-Lifecycle {
    $r = Invoke-S3 $owner @("get-bucket-lifecycle-configuration", "--bucket", $Bucket)
    if (-not $r.Ok) { return $false }
    $live = @(($r.Out | ConvertFrom-Json -AsHashtable).Rules)
    if ($live.Count -ne $rules.Count) { return $false }
    foreach ($want in $rules) {
        $have = $live | Where-Object { $_["ID"] -eq $want.ID }
        if (-not $have -or $have["Status"] -ne "Enabled" -or $have["Filter"]?["Prefix"] -ne $want.Filter.Prefix -or
            $have["NoncurrentVersionExpiration"]?["NoncurrentDays"] -ne $want.NoncurrentVersionExpiration.NoncurrentDays -or
            $have["AbortIncompleteMultipartUpload"]?["DaysAfterInitiation"] -ne 1) { return $false }
    }
    $true
}
$lifecycleText = ($noncurrentDays.Keys | ForEach-Object { "$_ after $($noncurrentDays[$_]) d" }) -join ", "
if ($exists -and (Test-Lifecycle)) { Report ok "old versions are deleted: $lifecycleText" }
else {
    $null = Invoke-Change "set the lifecycle rules (old versions: $lifecycleText; unfinished uploads after 1 d)" {
        Invoke-S3OrStop $owner @("put-bucket-lifecycle-configuration", "--bucket", $Bucket, "--lifecycle-configuration", $lifecycleJson)
        if (-not (Test-Lifecycle)) { Stop-Run "Scaleway didn't keep the lifecycle rules as sent. Don't use the bucket: the DPA's 14 days depend on them." }
    }
}

# Version 2023-04-17 allows only what is listed, for everyone. So the owner is listed too.
$null = Invoke-Change "set the bucket policy: you everything, the agent objects only" {
    $policy = @{
        Version = "2023-04-17"; Id = "offsite"
        Statement = @(
            @{ Sid = "owner"; Effect = "Allow"; Principal = @{ SCW = "user_id:$userId" }; Action = @("s3:*"); Resource = @($Bucket, "$Bucket/*") }
            @{ Sid = "backup-agent"; Effect = "Allow"; Principal = @{ SCW = "application_id:$($app.id)" }; Resource = @($Bucket, "$Bucket/*")
                Action = @("s3:ListBucket", "s3:GetBucketLocation", "s3:ListBucketMultipartUploads", "s3:GetObject", "s3:PutObject",
                    "s3:DeleteObject", "s3:AbortMultipartUpload", "s3:ListMultipartUploadParts")
            }
        )
    } | ConvertTo-Json -Depth 6 -Compress
    Invoke-S3OrStop $owner @("put-bucket-policy", "--bucket", $Bucket, "--policy", $policy)
}

# ── Key and secrets into backup.env ─────────────────────────────────────────────

Write-Host "`nbackup.env"
$envPath = Join-Path $SecretsDir "backup.env"
$lines = [System.Collections.Generic.List[string]]::new()
if (Test-Path $envPath) { foreach ($l in Get-Content $envPath) { $lines.Add($l) } }
function Get-EnvValue([string]$Name) {
    $line = $lines | Where-Object { $_.StartsWith("$Name=") } | Select-Object -First 1
    if ($line) { $line.Substring($Name.Length + 1).Trim() } else { "" }
}
# On Linux and macOS, closed to others before any secret goes in. On Windows the profile folder already is.
function Write-SecretLines([string]$Path, [string[]]$Value) {
    $dir = Split-Path $Path
    $newDir = -not (Test-Path $dir)
    New-Item -ItemType Directory -Force $dir | Out-Null
    if (-not $IsWindows) {
        if ($newDir) { chmod 700 $dir; if ($LASTEXITCODE -ne 0) { Stop-Run "Can't restrict access to $dir." } }
        if (-not (Test-Path $Path)) { New-Item -ItemType File $Path | Out-Null }
        chmod 600 $Path; if ($LASTEXITCODE -ne 0) { Stop-Run "Can't restrict access to $Path." }
    }
    Set-Content -Path $Path -Value $Value
}
function Set-EnvValues([System.Collections.IDictionary]$Values) {
    foreach ($name in $Values.Keys) {
        $i = $lines.FindIndex({ param($l) $l.StartsWith("$name=") })
        if ($i -ge 0) { $lines[$i] = "$name=$($Values[$name])" } else { $lines.Add("$name=$($Values[$name])") }
    }
    Write-SecretLines $envPath $lines
}

$settings = [ordered]@{ Offsite_S3Endpoint = ([uri]$S3Url).Authority; Offsite_S3Region = $Region; Offsite_S3Bucket = $Bucket }
$stale = [ordered]@{}
foreach ($name in $settings.Keys) { if ((Get-EnvValue $name) -ne $settings[$name]) { $stale[$name] = $settings[$name] } }
if ($stale.Count) { $null = Invoke-Change "write $($stale.Keys -join ', ')" { Set-EnvValues $stale } } else { Report ok "bucket settings" }

$secretNames = "Offsite_CipherPass", "Offsite_FilesCryptPassword", "Offsite_FilesCryptSalt"
$missing = @($secretNames | Where-Object { -not (Get-EnvValue $_) })
if (-not $missing) { Report ok "encryption secrets exist (kept)" }
else {
    $null = Invoke-Change "generate $($missing -join ', ')" {
        $new = [ordered]@{}
        foreach ($name in $missing) { $new[$name] = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(48)) }
        Set-EnvValues $new
    }
}

$agentAccess = Get-EnvValue "Offsite_S3Key"
$liveKeys = if ($app) { @((Invoke-Scw GET "/iam/v1alpha1/api-keys?organization_id=$org&bearer_id=$($app.id)").api_keys) } else { @() }
if ($agentAccess -and (Get-EnvValue "Offsite_S3KeySecret") -and ($liveKeys | Where-Object access_key -EQ $agentAccess)) { Report ok "the agent's API key exists" }
else {
    if ($liveKeys) { Report warn "the application has $($liveKeys.Count) key(s) that aren't in backup.env. Their secrets can't be read again: delete them in the console." }
    $null = Invoke-Change "create an API key for $appName and write it" {
        $key = Invoke-Scw POST "/iam/v1alpha1/api-keys" @{ application_id = $app.id; default_project_id = $project.id; description = "Off-site copy, backup agent on the VPS" }
        Set-EnvValues ([ordered]@{ Offsite_S3Key = $key.access_key; Offsite_S3KeySecret = $key.secret_key })
    }
}

if (-not $Apply) { Write-Host "`nDry run: nothing changed. Add -Apply to make the changes." -ForegroundColor Yellow; exit 0 }

# ── Check access with real S3 calls ─────────────────────────────────────────────

Write-Host "`nAccess check (S3 calls with each key; new permissions can take 5 minutes)"
$agent = @{ Access = Get-EnvValue "Offsite_S3Key"; Secret = Get-EnvValue "Offsite_S3KeySecret" }
# Under pgbackrest/, outside the repo's own folders, so the lifecycle rule removes it again.
$probe = @("--bucket", $Bucket, "--key", "pgbackrest/access-check")
$script:failed = 0
function Assert-Allowed([string]$What, [string[]]$S3Args) {
    $r = Invoke-S3 $agent $S3Args
    for ($i = 0; -not $r.Ok -and $i -lt 20; $i++) { Start-Sleep 15; $r = Invoke-S3 $agent $S3Args }
    if ($r.Ok) { Report ok "the agent can $What" } else { Report fail "the agent can't ${What}: $($r.Out)"; $script:failed++ }
    $r
}
# Only a refusal counts: a timeout or a typo would also fail the call.
function Assert-Refused([string]$Label, [hashtable]$Key, [string[]]$S3Args, [string]$Expect = "AccessDenied|Forbidden") {
    $r = Invoke-S3 $Key $S3Args
    if (-not $r.Ok -and $r.Out -match $Expect) { Report ok $Label }
    else { Report fail "${Label}: expected a refusal, got $(if ($r.Ok) { 'success' } else { $r.Out })"; $script:failed++ }
}

# Object Lock wants Content-MD5. This is the MD5 of an empty body.
$put = Assert-Allowed "write an object" (@("put-object") + $probe + @("--content-md5", "1B2M2Y8AsgTpgAmY7PhCfg=="))
if (-not $put.Ok) { Stop-Run "The agent's key can't write, so the rest can't be checked. Run the script again in a few minutes." }
$version = ($put.Out | ConvertFrom-Json).VersionId
$null = Assert-Allowed "list the bucket" @("list-objects-v2", "--bucket", $Bucket, "--max-items", "1")
$null = Assert-Allowed "read an object" (@("head-object") + $probe)
$upload = Assert-Allowed "start a multipart upload" (@("create-multipart-upload") + $probe)
if ($upload.Ok) { $null = Assert-Allowed "abort it" (@("abort-multipart-upload") + $probe + @("--upload-id", ($upload.Out | ConvertFrom-Json).UploadId)) }
$null = Assert-Allowed "delete an object (the version stays)" (@("delete-object") + $probe)
Assert-Refused "the agent can't delete a version" $agent (@("delete-object") + $probe + @("--version-id", $version))
# These two send the settings the bucket already has, so nothing changes if they go through.
Assert-Refused "the agent can't change Object Lock" $agent @("put-object-lock-configuration", "--bucket", $Bucket, "--object-lock-configuration", $lockJson)
Assert-Refused "the agent can't change the lifecycle rules" $agent @("put-bucket-lifecycle-configuration", "--bucket", $Bucket, "--lifecycle-configuration", $lifecycleJson)
# Servers word a lock differently, so any S3 error counts, as long as the version is still there.
Assert-Refused "you can't delete a locked version either" $owner (@("delete-object") + $probe + @("--version-id", $version)) "An error occurred \("
if (-not (Invoke-S3 $owner (@("head-object") + $probe + @("--version-id", $version))).Ok) { Report fail "the locked version is gone"; $script:failed++ }
if ($script:failed) { Stop-Run "$($script:failed) check(s) failed. Don't put these settings in Dokploy yet." }

Write-Host "`nDone. Save the three encryption secrets from $envPath in the password manager and on paper: without them nobody can read the copy." -ForegroundColor Green
Write-Host "Then scripts/ovh-backup-buckets.ps1 -Apply for the read-only files key (Offsite_FilesSource*)." -ForegroundColor Green
