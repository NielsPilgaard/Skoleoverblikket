namespace Skoleoverblikket.BackupAgent;

/// <summary>
/// Everything the agent needs to find Postgres, its volumes and its schedule. Bound from the
/// "Agent" section, so compose sets e.g. <c>Agent__SshTunnelCommand</c>. pgBackRest's own settings
/// (repo, S3 keys, cipher pass) come from PGBACKREST_* env vars, which child processes inherit.
/// </summary>
public sealed class AgentOptions
{
	public const string SectionName = "Agent";

	public string Stanza { get; init; } = "main";

	/// <summary>The Postgres socket directory, shared with the postgres container through a volume.</summary>
	public string SocketDirectory { get; init; } = "/var/run/postgresql";

	/// <summary>
	/// Both data volumes are mounted here as <c>a</c> and <c>b</c>, at the same paths as in Postgres,
	/// because pgBackRest refuses a pg1-path that differs from the server's data_directory.
	/// <see cref="DataVolumes"/> decides which one is live.
	/// </summary>
	public string DataRoot { get; init; } = "/pgdata";

	/// <summary>Volume shared with Postgres. Its file <c>active</c> (a or b) picks the data volume at Postgres' next start.</summary>
	public string ControlDirectory { get; init; } = "/pg-control";

	/// <summary>Compose volume names are this plus the slot letter. Shown in the console and typed to confirm.</summary>
	public string VolumeNamePrefix { get; init; } = "pgdata-";

	/// <summary>Persistent agent volume: state.json, the console key and local copies of the ops bucket files.</summary>
	public string StateDirectory { get; init; } = "/var/lib/backup-agent";

	/// <summary>Disk volume for the weekly drill. Nothing restored there survives the drill or an agent restart.</summary>
	public string DrillDirectory { get; init; } = "/drill";

	public string AppDatabase { get; init; } = "skoleoverblikket";
	public string KeycloakDatabase { get; init; } = "keycloak";
	public string KeycloakRealm { get; init; } = "Skoleoverblikket";

	public string DatabaseUser { get; init; } = "backup_agent";
	public string SlotName { get; init; } = "agent";

	/// <summary>
	/// pg_receivewal's directory, on its own named volume (task 60 D2a). Once a segment is flushed
	/// here the slot moves on and Postgres drops its copy, so this is the only copy until
	/// archive-push succeeds. Segments are deleted only after that.
	/// </summary>
	public string WalReceiveDirectory { get; init; } = "/wal-receive";

	/// <summary>
	/// Unpushed WAL in <see cref="WalReceiveDirectory"/> before the agent pauses pg_receivewal (D2a).
	/// Postgres then holds WAL for the slot, up to max_slot_wal_keep_size. Both caps bound the disk use.
	/// </summary>
	public long WalSpoolMaxBytes { get; init; } = 4L * 1024 * 1024 * 1024;

	/// <summary>Retained WAL in Postgres that raises a warning before the slot is lost.</summary>
	public long SlotWarnBytes { get; init; } = 2L * 1024 * 1024 * 1024;

	/// <summary>The DPA promise (BACKUP_RETENTION_DAYS in dataProcessing.ts).</summary>
	public int RetentionDays { get; init; } = 14;

	public string TimeZone { get; init; } = "Europe/Copenhagen";
	public int FullBackupHour { get; init; } = 2;
	public DayOfWeek VerifyDay { get; init; } = DayOfWeek.Wednesday;
	public int VerifyHour { get; init; } = 3;
	public DayOfWeek DrillDay { get; init; } = DayOfWeek.Sunday;
	public int DrillHour { get; init; } = 4;

	/// <summary>How often the agent commits a heartbeat row and switches WAL, so the 15-minute RPO holds on quiet nights.</summary>
	public TimeSpan WalSwitchInterval { get; init; } = TimeSpan.FromMinutes(5);

	public TimeSpan StatusInterval { get; init; } = TimeSpan.FromMinutes(5);

	/// <summary>The RPO. Data secured longer ago than this makes the agent unhealthy.</summary>
	public TimeSpan MaxDataLoss { get; init; } = TimeSpan.FromMinutes(15);

	/// <summary>Shown in the backoffice card and the console, e.g. <c>ssh -L 9090:127.0.0.1:9090 ubuntu@vps</c>.</summary>
	public string? SshTunnelCommand { get; init; }

	/// <summary>
	/// Dev only: a fixed console key, so the Aspire dashboard can link straight into the console.
	/// Leave unset on prod, where the key is random and only readable with <c>docker exec</c>.
	/// </summary>
	public string? ConsoleKey { get; init; }

	public string WalSpoolDirectory => WalReceiveDirectory;

	/// <summary>Finished segments set aside when streaming restarts from a new slot. pg_receivewal ignores subdirectories.</summary>
	public string WalOutboxDirectory => Path.Combine(WalReceiveDirectory, "outbox");

	/// <summary>
	/// WAL already in the OVH repo, waiting for the off-site repo (task 53 Phase 2). Not counted in the
	/// spool cap, so a Scaleway outage never pauses streaming; it has its own cap in <see cref="OffsiteOptions"/>.
	/// </summary>
	public string WalOffsiteDirectory => Path.Combine(WalReceiveDirectory, "offsite");
}

/// <summary>
/// The off-site copy at Scaleway (task 53 Phase 2): pgBackRest repo2 for the database and an
/// rclone-encrypted copy of the uploaded files, in the same bucket. Everything is off until
/// <see cref="S3Bucket"/> is set. Bound from the "Offsite" section.
/// </summary>
public sealed class OffsiteOptions
{
	public const string SectionName = "Offsite";

	/// <summary>
	/// The Scaleway bucket and its key. Not <c>PGBACKREST_REPO2_*</c> in the container's env: those would
	/// reach every <c>pgbackrest</c> run in it, including the runbook's <c>docker exec</c> calls, which
	/// fail on repo2 options without its config. The agent sets them for its off-site calls only.
	/// </summary>
	public string S3Endpoint { get; init; } = "";

	/// <summary>Only for an endpoint on another port than 443 (local dev).</summary>
	public string S3Port { get; init; } = "";
	public string S3Region { get; init; } = "";
	public string S3Bucket { get; init; } = "";
	public string S3Key { get; init; } = "";
	public string S3KeySecret { get; init; } = "";

	/// <summary>pgBackRest's cipher pass for the off-site repo. Not the OVH one.</summary>
	public string CipherPass { get; init; } = "";

	public bool Configured => !string.IsNullOrWhiteSpace(S3Bucket);

	/// <summary>Nightly off-site full backup and files sync, after the 02:00 OVH full backup.</summary>
	public int Hour { get; init; } = 3;

	/// <summary>
	/// WAL waiting for the off-site repo. Over this the oldest segments are dropped: off-site point-in-time
	/// restore gets a gap until the next off-site full backup, and the OVH repo is unaffected.
	/// </summary>
	public long WalQueueMaxBytes { get; init; } = 2L * 1024 * 1024 * 1024;

	/// <summary>The uploaded-files bucket (OVH), read with a read-only key.</summary>
	public string FilesSourceServiceUrl { get; init; } = "";
	public string FilesSourceRegion { get; init; } = "";
	public string FilesSourceBucket { get; init; } = "";
	public string FilesSourceAccessKey { get; init; } = "";
	public string FilesSourceSecretKey { get; init; } = "";

	/// <summary>rclone crypt password and salt. Keep both in the password manager: without them the file copy is unreadable.</summary>
	public string FilesCryptPassword { get; init; } = "";
	public string FilesCryptSalt { get; init; } = "";

	/// <summary>Prefix in the off-site bucket for the files copy. The database repo is under /pgbackrest.</summary>
	public string FilesPrefix { get; init; } = "files";

	/// <summary>Files the weekly drill downloads from both sides and compares.</summary>
	public int FilesDrillSample { get; init; } = 20;

	public bool FilesConfigured =>
		Configured && new[] { FilesSourceServiceUrl, FilesSourceBucket, FilesSourceAccessKey, FilesSourceSecretKey, FilesCryptPassword, FilesCryptSalt }
			.All(v => !string.IsNullOrWhiteSpace(v));
}

/// <summary>The S3 ops bucket (task 60 D3). Not the backup repo and not the files bucket.</summary>
public sealed class OpsBucketOptions
{
	public const string SectionName = "OpsBucket";

	public string ServiceUrl { get; init; } = "";
	public string AccessKey { get; init; } = "";
	public string SecretKey { get; init; } = "";
	public string BucketName { get; init; } = "skoleoverblikket-ops";

	public bool IsConfigured =>
		!string.IsNullOrWhiteSpace(ServiceUrl) && !string.IsNullOrWhiteSpace(AccessKey) && !string.IsNullOrWhiteSpace(SecretKey);
}

public enum HeartbeatProvider
{
	ElmahIo,
	Ping,
}

/// <summary>
/// Heartbeats (task 53 D3). <see cref="Wal"/>, <see cref="Backup"/>, <see cref="Drill"/>,
/// <see cref="Verify"/> and <see cref="Offsite"/> are each heartbeat's target: the heartbeat id for elmah.io, the ping URL for
/// <see cref="HeartbeatProvider.Ping"/>. A heartbeat without a target is skipped.
/// </summary>
public sealed class HeartbeatOptions
{
	public const string SectionName = "Heartbeats";

	public HeartbeatProvider Provider { get; init; } = HeartbeatProvider.ElmahIo;

	public string Wal { get; init; } = "";
	public string Backup { get; init; } = "";
	public string Drill { get; init; } = "";
	public string Verify { get; init; } = "";

	/// <summary>The nightly off-site copy (task 53 Phase 2): database and files.</summary>
	public string Offsite { get; init; } = "";

	public ElmahIoHeartbeatOptions ElmahIo { get; init; } = new();
	public PingHeartbeatOptions Ping { get; init; } = new();
}

public sealed class ElmahIoHeartbeatOptions
{
	/// <summary>Overridable so a local stack can point at a mock.</summary>
	public string BaseUrl { get; init; } = "https://api.elmah.io";

	public string ApiKey { get; init; } = "";
	public string LogId { get; init; } = "";
}

public sealed class PingHeartbeatOptions
{
	/// <summary>Appended to the ping URL to report a failure. <c>/fail</c> suits Healthchecks.io and Better Stack; Cronitor wants <c>?state=fail</c>.</summary>
	public string FailSuffix { get; init; } = "/fail";
}
