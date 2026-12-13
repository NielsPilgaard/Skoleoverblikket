#Requires -Version 7.4
<#
.SYNOPSIS
    Creates the backup agent's two OVH buckets, their users and keys, and writes the keys into
    backup.env for scripts/prod-db.ps1 (task 54). Dry run unless you pass -Apply.

.DESCRIPTION
    Through the OVH API, in the Public Cloud project and region that hold the files bucket:

      - the pgBackRest repo bucket, owned by its own user with a read-write policy on that bucket only
      - skoleoverblikket-ops, owned by the agent's user (read-write), plus a read-only user for the API's
        backoffice backup card, and a lifecycle rule that deletes history/ after 400 days
      - a read-only user on the files bucket, for the agent's off-site copy (task 53)
      - S3 keys for the four users, written into backup.env (PGBACKREST_REPO1_S3_*, OpsBucket_*,
        BackupStatus_*, Offsite_FilesSource*). Other lines in backup.env are kept.

    Each user owns or reads only its own bucket, so a leaked files key or API key can't touch the
    backups. Then it checks that with real S3 calls (docker, amazon/aws-cli): each key reaches what it
    should and nothing else. It also warns if another user in the project has a policy for every bucket.

    Can be run again: what exists is checked, not recreated. Secrets are never printed.

    OVH API access, once. The account is on OVHcloud Canada, so its API is ca.api.ovh.com even though
    the buckets are in a European region (https://ca.api.ovh.com/createApp/ gives the key and secret):
        $env:OVH_APPLICATION_KEY = "..."; $env:OVH_APPLICATION_SECRET = "..."
        pwsh scripts/ovh-backup-buckets.ps1
    The first run asks OVH for a consumer key limited to /cloud/project, prints it and a link to
    approve it. Set $env:OVH_CONSUMER_KEY to it, approve, and run again.

    Heartbeats are separate: four checks on Healthchecks.io, their ping URLs in backup.env
    (Heartbeats_*, Heartbeats_Provider=Ping).

.PARAMETER Apply
    Make the changes. Without it, only checks and prints what it would do.
#>
param(
    [switch]$Apply,
    [string]$ProjectId,
    [string]$Region,
    [string]$FilesBucket = "skoleoverblikket",
    [string]$RepoBucket = "skoleoverblikket-pgbackrest",
    [string]$OpsBucket = "skoleoverblikket-ops",
    [string]$SecretsDir = (Join-Path $HOME ".skoleoverblikket/prod"),
    [string]$ApiBase = "https://ca.api.ovh.com/1.0",
    [switch]$SkipAccessTest
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$awsImage = "amazon/aws-cli:2.17.0"
$users = [ordered]@{
    repo      = @{ Description = "skoleoverblikket-pgbackrest"; Bucket = $RepoBucket; Access = "readWrite" }
    agent     = @{ Description = "skoleoverblikket-ops-agent"; Bucket = $OpsBucket; Access = "readWrite" }
    opsRead   = @{ Description = "skoleoverblikket-ops-api"; Bucket = $OpsBucket; Access = "readOnly" }
    filesRead = @{ Description = "skoleoverblikket-files-offsite"; Bucket = $FilesBucket; Access = "readOnly" }
}

function Stop-Run([string]$Message) { Write-Host "STOP  $Message" -ForegroundColor Red; exit 1 }
function Report([string]$Kind, [string]$Message) {
    $color = @{ ok = "Green"; todo = "Yellow"; warn = "Yellow"; fail = "Red"; info = "Gray" }[$Kind]
    Write-Host ("  {0,-5} {1}" -f $Kind, $Message) -ForegroundColor $color
}
function Invoke-Change([string]$What, [scriptblock]$Do) {
    if (-not $Apply) { Write-Host "  would $What" -ForegroundColor Cyan; return $null }
    Write-Host "  -> $What" -ForegroundColor Cyan
    & $Do
}

# ── OVH API ─────────────────────────────────────────────────────────────────────

# Trimmed: a pasted key often brings a space or quote along, and OVH then calls the key invalid.
$appKey, $appSecret, $consumerKey = $env:OVH_APPLICATION_KEY, $env:OVH_APPLICATION_SECRET, $env:OVH_CONSUMER_KEY |
ForEach-Object { "$_".Trim().Trim('"', "'").Trim() }
if (-not $appKey -or -not $appSecret) {
    Stop-Run "Set `$env:OVH_APPLICATION_KEY and `$env:OVH_APPLICATION_SECRET (create an application at https://ca.api.ovh.com/createApp/)."
}
$skew = [long](Invoke-RestMethod "$ApiBase/auth/time") - [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()

if (-not $consumerKey) {
    $rules = foreach ($m in "GET", "POST", "PUT") { @{ method = $m; path = "/cloud/project/*" } }
    $rules = @($rules) + @{ method = "GET"; path = "/cloud/project" }
    $cred = Invoke-RestMethod -Method Post "$ApiBase/auth/credential" -Headers @{ "X-Ovh-Application" = $appKey } `
        -ContentType "application/json" -Body (@{ accessRules = $rules } | ConvertTo-Json -Depth 5 -Compress)
    Write-Host "No OVH_CONSUMER_KEY. Requested one with access to /cloud/project only:" -ForegroundColor Yellow
    Write-Host "  1. Approve it: $($cred.validationUrl)"
    Write-Host "  2. `$env:OVH_CONSUMER_KEY = '$($cred.consumerKey)'   (a secret: keep it out of the repo)"
    Write-Host "  3. Run this script again."
    exit 1
}

function Invoke-Ovh([string]$Method, [string]$Path, $Body) {
    $url = "$ApiBase$Path"
    $json = if ($null -ne $Body) { ConvertTo-Json $Body -Depth 10 -Compress } else { "" }
    $ts = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds() + $skew
    $bytes = [Security.Cryptography.SHA1]::HashData([Text.Encoding]::UTF8.GetBytes("$appSecret+$consumerKey+$Method+$url+$json+$ts"))
    $headers = @{
        "X-Ovh-Application" = $appKey; "X-Ovh-Consumer" = $consumerKey; "X-Ovh-Timestamp" = "$ts"
        "X-Ovh-Signature" = "`$1`$" + [Convert]::ToHexString($bytes).ToLowerInvariant()
    }
    $params = @{ Method = $Method; Uri = $url; Headers = $headers }
    if ($json) { $params.Body = $json; $params.ContentType = "application/json" }
    # Invoke-RestMethod returns a JSON list as one object. Through a variable, callers get its items, so
    # Where-Object tests each user instead of matching all of them at once.
    $response = Invoke-RestMethod @params
    $response
}

# ── Find the project and region of the files bucket ────────────────────────────

Write-Host "Project and region"
$projects = if ($ProjectId) { @($ProjectId) } else { @(Invoke-Ovh GET "/cloud/project") }
$found = $null
foreach ($p in $projects) {
    $regions = if ($Region) { @($Region) } else { @(Invoke-Ovh GET "/cloud/project/$p/region") }
    foreach ($r in $regions) {
        $list = try { @(Invoke-Ovh GET "/cloud/project/$p/region/$r/storage") } catch { @() }
        if ($list | Where-Object { $_.name -eq $FilesBucket }) { $found = @{ Project = $p; Region = $r; Buckets = $list }; break }
    }
    if ($found) { break }
}
if (-not $found) { Stop-Run "No project has an S3 bucket called '$FilesBucket'. Pass -ProjectId and -Region, or -FilesBucket." }
$project = $found.Project; $region = $found.Region
$base = "/cloud/project/$project"
$files = Invoke-Ovh GET "$base/region/$region/storage/$FilesBucket"
$s3Region = $region.ToLowerInvariant()
$s3Host = if ($files.virtualHost -match "^(?:https?://)?$([regex]::Escape($FilesBucket))\.(.+?)/?$") { $Matches[1] } else { "s3.$s3Region.io.cloud.ovh.net" }
Report ok "files bucket $FilesBucket in project $project, region $region ($s3Host)"

# ── Users ───────────────────────────────────────────────────────────────────────

Write-Host "`nUsers"
$allUsers = @(Invoke-Ovh GET "$base/user")
foreach ($key in $users.Keys) {
    $u = $users[$key]
    $existing = $allUsers | Where-Object { $_.description -eq $u.Description -and $_.status -ne "deleted" } | Select-Object -First 1
    if ($existing) { $u.Id = $existing.id; Report ok "user $($u.Description) exists"; continue }
    $created = Invoke-Change "create user $($u.Description) (objectstore_operator)" {
        Invoke-Ovh POST "$base/user" @{ description = $u.Description; role = "objectstore_operator" }
    }
    if (-not $created) { continue }
    $u.Id = $created.id
    for ($i = 0; $i -lt 60 -and (Invoke-Ovh GET "$base/user/$($u.Id)").status -ne "ok"; $i++) { Start-Sleep 2 }
}

# ── Buckets ─────────────────────────────────────────────────────────────────────

Write-Host "`nBuckets"
foreach ($b in @(@{ Name = $RepoBucket; Owner = "repo" }, @{ Name = $OpsBucket; Owner = "agent" })) {
    $owner = $users[$b.Owner]
    $exists = $found.Buckets | Where-Object { $_.name -eq $b.Name }
    if ($exists) {
        $c = Invoke-Ovh GET "$base/region/$region/storage/$($b.Name)"
        if ($owner.ContainsKey("Id") -and "$($c.ownerId)" -ne "$($owner.Id)") { Report warn "$($b.Name) exists but is owned by user $($c.ownerId), not $($owner.Description). Its owner has full access whatever the policies say." }
        else { Report ok "bucket $($b.Name) exists" }
        continue
    }
    $null = Invoke-Change "create bucket $($b.Name), owned by $($owner.Description), encrypted at rest" {
        try { Invoke-Ovh POST "$base/region/$region/storage" @{ name = $b.Name; ownerId = $owner.Id; encryption = @{ sseAlgorithm = "AES256" } } }
        catch { Stop-Run "Couldn't create $($b.Name): $($_.ErrorDetails.Message ?? $_.Exception.Message). Bucket names are unique across all of OVH: pass another name with -RepoBucket." }
    }
}

$lifecycle = @{ rules = @(@{ id = "delete-history-after-400-days"; status = "enabled"; filter = @{ prefix = "history/" }; expiration = @{ days = 400 } }) }
$current = try { Invoke-Ovh GET "$base/region/$region/storage/$OpsBucket/lifecycle" } catch { $null }
if ($current -and @($current.rules | Where-Object { $_.filter.prefix -eq "history/" -and $_.expiration.days -eq 400 -and $_.status -eq "enabled" }).Count) { Report ok "$OpsBucket deletes history/ after 400 days" }
else { $null = Invoke-Change "set the lifecycle rule on ${OpsBucket}: delete history/ after 400 days" { Invoke-Ovh PUT "$base/region/$region/storage/$OpsBucket/lifecycle" $lifecycle } }

# ── Policies: each user reaches one bucket ──────────────────────────────────────

Write-Host "`nPolicies"
$actions = @{
    readWrite = @("s3:GetObject", "s3:PutObject", "s3:DeleteObject", "s3:ListBucket", "s3:GetBucketLocation",
        "s3:ListMultipartUploadParts", "s3:ListBucketMultipartUploads", "s3:AbortMultipartUpload")
    readOnly  = @("s3:GetObject", "s3:ListBucket", "s3:GetBucketLocation")
}
# Same text for the same policy, whatever order the JSON keys and lists are in.
function ConvertTo-Canonical([string]$Json) {
    if (-not $Json) { return "" }
    $statements = foreach ($st in ($Json | ConvertFrom-Json -AsHashtable)["Statement"]) {
        (@($st.Keys) | Sort-Object | ForEach-Object { "$_=$(@($st[$_] | ForEach-Object { $_ -is [string] ? $_ : (ConvertTo-Json $_ -Depth 10 -Compress) } | Sort-Object) -join ',')" }) -join ";"
    }
    @($statements | Sort-Object) -join "`n"
}
foreach ($key in $users.Keys) {
    $u = $users[$key]
    if (-not $u.ContainsKey("Id")) { Report todo "policy for $($u.Description) (after the user exists)"; continue }
    $policy = @{ Statement = @(@{ Sid = "$($u.Access)-$($u.Bucket)"; Effect = "Allow"; Action = $actions[$u.Access]
                Resource = @("arn:aws:s3:::$($u.Bucket)", "arn:aws:s3:::$($u.Bucket)/*") 
            }) 
    } | ConvertTo-Json -Depth 10 -Compress
    $live = try { (Invoke-Ovh GET "$base/user/$($u.Id)/policy").policy } catch { "" }
    if ((ConvertTo-Canonical $live) -eq (ConvertTo-Canonical $policy)) { Report ok "$($u.Description): $($u.Access) on $($u.Bucket) only" }
    else { $null = Invoke-Change "set $($u.Description)'s policy: $($u.Access) on $($u.Bucket) only" { Invoke-Ovh POST "$base/user/$($u.Id)/policy" @{ policy = $policy } } }
}

# Another user whose policy covers every bucket (the files bucket's key, say) could reach the backups.
$ourIds = @($users.Values | Where-Object { $_.ContainsKey("Id") } | ForEach-Object { "$($_.Id)" })
foreach ($other in $allUsers | Where-Object { "$($_.id)" -notin $ourIds -and $_.status -eq "ok" }) {
    $p = try { (Invoke-Ovh GET "$base/user/$($other.id)/policy").policy } catch { "" }
    if ($p -match '"arn:aws:s3:::\*"|"\*"') { Report warn "user '$($other.description)' ($($other.username)) has a policy for every bucket. Restrict it to its own bucket, or it can read and delete the backups." }
}

# ── Keys into backup.env ────────────────────────────────────────────────────────

Write-Host "`nKeys"
$keys = @{}
foreach ($key in $users.Keys) {
    $u = $users[$key]
    if (-not $u.ContainsKey("Id")) { Report todo "S3 key for $($u.Description) (after the user exists)"; continue }
    $cred = @(Invoke-Ovh GET "$base/user/$($u.Id)/s3Credentials") | Select-Object -First 1
    if ($cred) {
        $secret = (Invoke-Ovh POST "$base/user/$($u.Id)/s3Credentials/$($cred.access)/secret").secret
        $keys[$key] = @{ Access = $cred.access; Secret = $secret }
        Report ok "S3 key for $($u.Description) exists"
    }
    else {
        $new = Invoke-Change "create an S3 key for $($u.Description)" { Invoke-Ovh POST "$base/user/$($u.Id)/s3Credentials" }
        if ($new) { $keys[$key] = @{ Access = $new.access; Secret = $new.secret } }
    }
}

$values = [ordered]@{
    PGBACKREST_REPO1_S3_ENDPOINT = $s3Host; PGBACKREST_REPO1_S3_REGION = $s3Region; PGBACKREST_REPO1_S3_BUCKET = $RepoBucket
    OpsBucket_ServiceUrl = "https://$s3Host"
}
if ($keys.ContainsKey("repo")) { $values.PGBACKREST_REPO1_S3_KEY = $keys["repo"].Access; $values.PGBACKREST_REPO1_S3_KEY_SECRET = $keys["repo"].Secret }
if ($keys.ContainsKey("agent")) { $values.OpsBucket_AccessKey = $keys["agent"].Access; $values.OpsBucket_SecretKey = $keys["agent"].Secret }
if ($keys.ContainsKey("opsRead")) { $values.BackupStatus_AccessKey = $keys["opsRead"].Access; $values.BackupStatus_SecretKey = $keys["opsRead"].Secret }
$values.Offsite_FilesSourceServiceUrl = "https://$s3Host"; $values.Offsite_FilesSourceRegion = $s3Region; $values.Offsite_FilesSourceBucket = $FilesBucket
if ($keys.ContainsKey("filesRead")) { $values.Offsite_FilesSourceAccessKey = $keys["filesRead"].Access; $values.Offsite_FilesSourceSecretKey = $keys["filesRead"].Secret }
if ($OpsBucket -ne "skoleoverblikket-ops") { Report warn "the agent and API default to the bucket 'skoleoverblikket-ops'; set OpsBucket__BucketName and BackupStatus__BucketName in the compose for '$OpsBucket'" }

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

$envPath = Join-Path $SecretsDir "backup.env"
$lines = [System.Collections.Generic.List[string]]::new()
if (Test-Path $envPath) { foreach ($l in Get-Content $envPath) { $lines.Add($l) } }
$changed = @()
foreach ($name in $values.Keys) {
    $i = -1
    for ($j = 0; $j -lt $lines.Count; $j++) { if ($lines[$j].StartsWith("$name=")) { $i = $j; break } }
    $line = "$name=$($values[$name])"
    if ($i -ge 0) { if ($lines[$i] -ne $line) { $lines[$i] = $line; $changed += $name } }
    else { $lines.Add($line); $changed += $name }
}
if (-not $changed) { Report ok "backup.env has the bucket settings and keys" }
else {
    $null = Invoke-Change "write $($changed -join ', ') to $envPath" {
        Write-SecretLines $envPath $lines
    }
}

# ── Check access with real S3 calls ─────────────────────────────────────────────

if (-not $Apply -or $SkipAccessTest) { if (-not $Apply) { Write-Host "`nDry run: nothing changed. Add -Apply to make the changes." -ForegroundColor Yellow }; exit 0 }
if ($keys.Count -ne $users.Count) { Report todo "access check skipped: not all keys exist yet"; exit 0 }

Write-Host "`nAccess check (S3 calls with each key)"
function Test-S3([hashtable]$Key, [string[]]$S3Args) {
    $env:AWS_ACCESS_KEY_ID = $Key.Access; $env:AWS_SECRET_ACCESS_KEY = $Key.Secret
    try {
        docker run --rm -e AWS_ACCESS_KEY_ID -e AWS_SECRET_ACCESS_KEY -e AWS_DEFAULT_REGION=$s3Region $awsImage `
            --endpoint-url "https://$s3Host" s3api @S3Args *> $null
        $LASTEXITCODE -eq 0
    }
    finally { Remove-Item Env:AWS_ACCESS_KEY_ID, Env:AWS_SECRET_ACCESS_KEY -ErrorAction SilentlyContinue }
}
$probe = "access-check/ovh-backup-buckets"
$checks = @(
    @{ Who = "repo"; What = "writes $RepoBucket"; Expect = $true; Args = @("put-object", "--bucket", $RepoBucket, "--key", $probe) }
    @{ Who = "repo"; What = "deletes in $RepoBucket"; Expect = $true; Args = @("delete-object", "--bucket", $RepoBucket, "--key", $probe) }
    @{ Who = "repo"; What = "lists $OpsBucket"; Expect = $false; Args = @("list-objects-v2", "--bucket", $OpsBucket, "--max-items", "1") }
    @{ Who = "repo"; What = "lists $FilesBucket"; Expect = $false; Args = @("list-objects-v2", "--bucket", $FilesBucket, "--max-items", "1") }
    @{ Who = "agent"; What = "writes $OpsBucket"; Expect = $true; Args = @("put-object", "--bucket", $OpsBucket, "--key", $probe) }
    @{ Who = "agent"; What = "deletes in $OpsBucket"; Expect = $true; Args = @("delete-object", "--bucket", $OpsBucket, "--key", $probe) }
    @{ Who = "agent"; What = "lists $RepoBucket"; Expect = $false; Args = @("list-objects-v2", "--bucket", $RepoBucket, "--max-items", "1") }
    @{ Who = "opsRead"; What = "lists $OpsBucket"; Expect = $true; Args = @("list-objects-v2", "--bucket", $OpsBucket, "--max-items", "1") }
    @{ Who = "opsRead"; What = "writes $OpsBucket"; Expect = $false; Args = @("put-object", "--bucket", $OpsBucket, "--key", $probe) }
    @{ Who = "opsRead"; What = "lists $RepoBucket"; Expect = $false; Args = @("list-objects-v2", "--bucket", $RepoBucket, "--max-items", "1") }
    @{ Who = "filesRead"; What = "lists $FilesBucket"; Expect = $true; Args = @("list-objects-v2", "--bucket", $FilesBucket, "--max-items", "1") }
    @{ Who = "filesRead"; What = "writes $FilesBucket"; Expect = $false; Args = @("put-object", "--bucket", $FilesBucket, "--key", $probe) }
    @{ Who = "filesRead"; What = "lists $RepoBucket"; Expect = $false; Args = @("list-objects-v2", "--bucket", $RepoBucket, "--max-items", "1") }
)
$failed = 0
foreach ($c in $checks) {
    $label = "$($users[$c.Who].Description) $(if ($c.Expect) { 'can' } else { 'cannot' }) $($c.What -replace '^(\w+)s ', '$1 ')"
    $ok = (Test-S3 $keys[$c.Who] $c.Args) -eq $c.Expect
    # New users and policies can take a few seconds to reach the S3 gateway.
    for ($i = 0; -not $ok -and $i -lt 6; $i++) { Start-Sleep 10; $ok = (Test-S3 $keys[$c.Who] $c.Args) -eq $c.Expect }
    if ($ok) { Report ok $label } else { Report fail $label; $failed++ }
}
if ($failed) { Stop-Run "$failed access check(s) failed. Fix the policies before using these keys." }
Write-Host "`nDone. Next: the Healthchecks.io ping URLs into $envPath (Heartbeats_*), if not there yet, then scripts/prod-db.ps1 prepare." -ForegroundColor Green
