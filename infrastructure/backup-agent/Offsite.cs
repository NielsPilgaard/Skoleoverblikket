using System.Security.Cryptography;
using Microsoft.Extensions.Options;

namespace Skoleoverblikket.BackupAgent;

// Task 53 Phase 2: a copy of everything at a second EU provider (Scaleway), so losing OVH (the 2021
// Strasbourg fire) or the OVH account doesn't lose the schools' data.
//
// - Database: pgBackRest repo2. WAL reaches it after the OVH repo: the WAL loop moves each pushed
//   segment to /wal-receive/offsite, and OffsiteWalPusher pushes it on. A daily off-site full backup
//   runs at Offsite:Hour. Off-site trouble never holds up the OVH repo or the replication slot.
// - Files: rclone sync of the uploaded-files bucket into the same Scaleway bucket under files/,
//   encrypted with rclone crypt. Deletes become delete markers, and Object Lock keeps old versions
//   for the retention period (RESTORE.md, "Off-site copy").
// - The weekly drill restores from the off-site repo and compares a sample of files.

/// <summary>What the off-site WAL loop knows right now.</summary>
public sealed record OffsiteWalSnapshot(
	bool StanzaReady,
	string? Problem,
	long QueueBytes,
	int QueueFiles,
	DateTimeOffset? LastPushAt,
	int PushedTimeline,
	ulong PushedEnd,
	string? PushError,
	DateTimeOffset? PushFailingSince);

public sealed class OffsiteWalState
{
	private readonly Lock _gate = new();
	private OffsiteWalSnapshot _snapshot = new(false, "Off-site repo not checked yet (stanza-create running)", 0, 0, null, 0, 0, null, null);

	public OffsiteWalSnapshot Current => Volatile.Read(ref _snapshot);

	public void Set(Func<OffsiteWalSnapshot, OffsiteWalSnapshot> change)
	{
		lock (_gate)
		{
			Volatile.Write(ref _snapshot, change(_snapshot));
		}
	}
}

/// <summary>The off-site pgBackRest repo and its last snapshot. <see cref="Configured"/> is fixed for the agent's lifetime.</summary>
public sealed class OffsiteRepo
{
	public OffsiteRepo(IOptions<AgentOptions> options, DataVolumes volumes)
	{
		Cli = PgBackRest.Offsite(options, volumes);
		Info = new RepoInfoCache(Cli);
	}

	public bool Configured { get; } = PgBackRest.OffsiteConfigured;
	public PgBackRest Cli { get; }
	public RepoInfoCache Info { get; }
}

/// <summary>
/// Pushes WAL that is already in the OVH repo on to the off-site repo, oldest first. Over
/// <see cref="OffsiteOptions.WalQueueMaxBytes"/> it drops the oldest segments and records an off-site
/// gap, which the next off-site full backup closes. It never touches the OVH side.
/// </summary>
public sealed class OffsiteWalPusher(
	IOptions<AgentOptions> agentOptions,
	IOptions<OffsiteOptions> offsiteOptions,
	OffsiteRepo repo,
	OffsiteWalState wal,
	StateStore state,
	OpsBucket ops,
	ILogger<OffsiteWalPusher> logger) : BackgroundService
{
	private static readonly TimeSpan Tick = TimeSpan.FromSeconds(10);

	private readonly string _directory = agentOptions.Value.WalOffsiteDirectory;
	private bool _stanzaReady;
	private DateTimeOffset _stanzaRetryAt = DateTimeOffset.MinValue;

	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
		if (!repo.Configured)
		{
			// Switched off (or never on). The queue only holds WAL that is already in the OVH repo, so
			// it can go. Setting it up again starts over with a new off-site full backup.
			if (Directory.Exists(_directory))
			{
				Directory.Delete(_directory, recursive: true);
			}

			if (state.Read(s => s.OffsiteSince) is not null)
			{
				state.Update(s =>
				{
					s.OffsiteSince = null;
					s.OffsiteFullRequested = null;
					s.OffsiteGaps.Clear();
				});
			}

			return;
		}

		Directory.CreateDirectory(_directory);
		if (state.Read(s => s.OffsiteSince) is null)
		{
			state.Update(s =>
			{
				s.OffsiteSince = DateTimeOffset.UtcNow;
				s.OffsiteFullRequested ??= "Off-site repo set up";
			});
		}

		while (!stoppingToken.IsCancellationRequested)
		{
			try
			{
				await TickAsync(stoppingToken);
			}
			catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
			{
				break;
			}
			catch (Exception ex)
			{
				logger.LogError(ex, "Off-site WAL loop failed");
			}

			await Task.Delay(Tick, stoppingToken).ContinueWith(_ => { }, CancellationToken.None);
		}
	}

	private async Task TickAsync(CancellationToken cancellationToken)
	{
		if (!_stanzaReady && DateTimeOffset.UtcNow >= _stanzaRetryAt)
		{
			var result = await repo.Cli.StanzaCreateAsync(null, cancellationToken);
			_stanzaReady = result.Ok;
			_stanzaRetryAt = DateTimeOffset.UtcNow + TimeSpan.FromMinutes(5);
			wal.Set(s => s with { StanzaReady = _stanzaReady, Problem = _stanzaReady ? null : $"Off-site repo unreachable (stanza-create): {result.Tail(2)}" });
		}

		if (_stanzaReady)
		{
			await PushAsync(cancellationToken);
		}

		await TrimAsync(cancellationToken);
	}

	private List<(string Path, string Name)> Queue() =>
		[.. Directory.EnumerateFiles(_directory)
			.Select(path => (Path: path, Name: Path.GetFileName(path)))
			.Where(f => Wal.SegmentName().IsMatch(f.Name) || Wal.HistoryName().IsMatch(f.Name) || Wal.PartialName().IsMatch(f.Name))
			.OrderBy(f => Wal.HistoryName().IsMatch(f.Name) ? 0 : 1)
			.ThenBy(f => f.Name, StringComparer.Ordinal)];

	private async Task PushAsync(CancellationToken cancellationToken)
	{
		foreach (var (path, name) in Queue())
		{
			var result = await repo.Cli.ArchivePushAsync(path, cancellationToken);
			if (!result.Ok && Wal.PartialName().IsMatch(name))
			{
				logger.LogWarning("Off-site archive-push of partial {Name} failed: {Error}", name, result.Tail(2));
				continue;
			}

			if (!result.Ok)
			{
				var error = result.Tail(2);
				wal.Set(s => s with { PushError = error, PushFailingSince = s.PushFailingSince ?? DateTimeOffset.UtcNow });
				logger.LogWarning("Off-site archive-push {Name} failed: {Error}", name, error);
				return;
			}

			File.Delete(path);
			if (Wal.SegmentName().IsMatch(name))
			{
				var segment = new RepoSegment(name, DateTimeOffset.UtcNow);
				wal.Set(s => s with
				{
					LastPushAt = DateTimeOffset.UtcNow,
					PushError = null,
					PushFailingSince = null,
					PushedTimeline = segment.Timeline,
					PushedEnd = segment.Timeline == s.PushedTimeline ? Math.Max(s.PushedEnd, Wal.SegmentEnd(name)) : Wal.SegmentEnd(name),
				});
			}
		}
	}

	/// <summary>Keeps the queue under its cap by dropping the oldest segments. History files are tiny and needed for timelines, so they stay.</summary>
	private async Task TrimAsync(CancellationToken cancellationToken)
	{
		var files = Queue().Select(f => (f.Path, f.Name, Bytes: new FileInfo(f.Path).Length)).ToList();
		var bytes = files.Sum(f => f.Bytes);
		var cap = offsiteOptions.Value.WalQueueMaxBytes;
		string? lastDropped = null;
		if (bytes > cap)
		{
			foreach (var (path, name, size) in files.Where(f => !Wal.HistoryName().IsMatch(f.Name)))
			{
				if (bytes <= cap * 3 / 4)
				{
					break;
				}

				File.Delete(path);
				bytes -= size;
				lastDropped = name;
			}
		}

		var left = Directory.EnumerateFiles(_directory).Count();
		wal.Set(s => s with { QueueBytes = bytes, QueueFiles = left });
		if (lastDropped is null)
		{
			return;
		}

		var reason = $"Off-site WAL queue over {Fmt.Bytes(cap)}: dropped segments up to {lastDropped}";
		state.Update(s =>
		{
			s.OffsiteGaps.Add(new WalGap(DateTimeOffset.UtcNow, reason, lastDropped));
			s.OffsiteFullRequested = reason;
		});
		logger.LogWarning("{Reason}", reason);
		await ops.AppendHistoryAsync(new HistoryEntry(DateTimeOffset.UtcNow, "offsite-gap", false, $"{reason}. Off-site full backup requested."), cancellationToken);
	}
}

/// <summary>The nightly off-site job (database full backup, then files) and the drill's files check.</summary>
public sealed class OffsiteService(
	IOptions<OffsiteOptions> options,
	IOptions<AgentOptions> agentOptions,
	OffsiteRepo repo,
	OffsiteWalState wal,
	LivePostgres live,
	StateStore state,
	Heartbeats heartbeats)
{
	private static readonly TimeSpan WalWait = TimeSpan.FromMinutes(10);

	public bool FilesConfigured => repo.Configured && options.Value.FilesConfigured;

	/// <summary>
	/// Database first, then files when <paramref name="withFiles"/> (the nightly run, and the first one).
	/// One heartbeat for both: Unhealthy if either failed, Degraded when files aren't set up.
	/// </summary>
	public async Task<JobOutcome> RunAsync(Job job, string reason, bool withFiles, CancellationToken cancellationToken)
	{
		var started = DateTimeOffset.UtcNow;
		var database = await BackupAsync(job, reason, cancellationToken);
		var files = withFiles && FilesConfigured ? await SyncFilesAsync(job, cancellationToken) : null;

		var ok = database.Ok && files?.Ok != false;
		var filesNote = files?.Summary ?? (FilesConfigured ? "" : "Files copy not set up.");
		var summary = $"{database.Summary} {filesNote}".Trim();
		var health = !ok ? Health.Unhealthy : FilesConfigured ? Health.Healthy : Health.Degraded;
		await heartbeats.SendAsync(Heartbeats.Kind.Offsite, health, summary, DateTimeOffset.UtcNow - started, cancellationToken);
		return new JobOutcome(ok, summary, new { database = database.Details, files = files?.Summary, reason });
	}

	private async Task<JobOutcome> BackupAsync(Job job, string reason, CancellationToken cancellationToken)
	{
		job.Log($"Off-site full backup. Reason: {reason}");
		var started = DateTimeOffset.UtcNow;
		var result = await repo.Cli.BackupAsync("full", job.Log, cancellationToken);
		if (!result.Ok)
		{
			return new JobOutcome(false, $"Off-site backup failed: {result.Tail(2)}");
		}

		var snapshot = await repo.Info.RefreshAsync(cancellationToken);
		var backup = snapshot.Backups.Where(b => b.StartedAt >= started.AddMinutes(-1)).MaxBy(b => b.StartedAt);
		if (backup is null)
		{
			return new JobOutcome(false, "Off-site backup missing from pgbackrest info");
		}

		// archive-check=n, as on the OVH repo: the agent checks itself that the backup's WAL reached
		// the off-site repo. It goes OVH first, then the off-site queue.
		job.Log($"Waiting for WAL segment {backup.WalStop} to reach the off-site repo…");
		await live.MarkAsync(cancellationToken);
		if (!await WaitForSegmentAsync(backup.WalStop, cancellationToken))
		{
			return new JobOutcome(false, $"Off-site backup {backup.Label}: WAL segment {backup.WalStop} didn't reach the off-site repo within {WalWait.TotalMinutes:0} min");
		}

		job.Log("WAL in the off-site repo. Expiring old off-site backups…");
		var expire = await repo.Cli.ExpireAsync(job.Log, cancellationToken);
		snapshot = await repo.Info.RefreshAsync(cancellationToken);
		state.Update(s =>
		{
			s.OffsiteFullRequested = null;
			for (var i = 0; i < s.OffsiteGaps.Count; i++)
			{
				if (s.OffsiteGaps[i].ClosedAt is null)
				{
					s.OffsiteGaps[i] = s.OffsiteGaps[i] with { ClosedAt = DateTimeOffset.UtcNow, ClosedByBackup = backup.Label };
				}
			}
		});

		var retention = BackupService.RetentionCheck(snapshot, agentOptions.Value.RetentionDays);
		var summary = $"Off-site backup {backup.Label}: {Fmt.Bytes(backup.DatabaseBytes)} ({Fmt.Bytes(backup.RepoBytes)} in repo) in {Fmt.Duration(backup.DurationSeconds)}, {snapshot.Backups.Count} off-site backups.";
		if (!expire.Ok)
		{
			return new JobOutcome(false, $"{summary} expire failed: {expire.Tail(2)}");
		}

		return retention.Ok == false
			? new JobOutcome(false, $"{summary} {retention.Detail}")
			: new JobOutcome(true, summary, new { backup.Label, backup.DatabaseBytes, backup.RepoBytes, backup.DurationSeconds });
	}

	private async Task<bool> WaitForSegmentAsync(string segmentName, CancellationToken cancellationToken)
	{
		var segment = new RepoSegment(segmentName, default);
		var end = Wal.SegmentEnd(segmentName);
		var deadline = DateTimeOffset.UtcNow + WalWait;
		var nextRepoCheck = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(30);
		while (DateTimeOffset.UtcNow < deadline)
		{
			var current = wal.Current;
			if (current.PushedTimeline == segment.Timeline && current.PushedEnd >= end)
			{
				return true;
			}

			if (DateTimeOffset.UtcNow >= nextRepoCheck)
			{
				var snapshot = await repo.Info.RefreshAsync(cancellationToken);
				if (snapshot.Segments.Any(s => s.Timeline == segment.Timeline && s.Index >= segment.Index))
				{
					return true;
				}

				nextRepoCheck = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(30);
			}

			await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
		}

		return false;
	}

	/// <summary>
	/// rclone sync of the files bucket into the encrypted off-site copy. Logs at NOTICE only: object
	/// keys are ids, but a stray name in a key must not end up in the job log.
	/// </summary>
	private async Task<JobOutcome> SyncFilesAsync(Job job, CancellationToken cancellationToken)
	{
		job.Log("Syncing uploaded files to the off-site copy…");
		var started = DateTimeOffset.UtcNow;
		var rclone = await Rclone.CreateAsync(options.Value, cancellationToken);
		var result = await rclone.RunAsync(
		[
			"sync", rclone.Source, Rclone.Destination,
			"--fast-list", "--transfers=4", "--checkers=8",
			"--log-level=NOTICE", "--stats=1m", "--stats-one-line", "--stats-log-level=NOTICE",
		], job.Log, cancellationToken);
		// The last one-line stats: "12.3 MiB / 12.3 MiB, 100%, …". No file names in it.
		var stats = result.Output.LastOrDefault(l => l.Contains("NOTICE:", StringComparison.Ordinal) && l.Contains('%'));
		var summary = result.Ok
			? $"Files synced in {Fmt.Duration((DateTimeOffset.UtcNow - started).TotalSeconds)}{(stats is null ? "." : $" ({Shorten(stats)}).")}"
			: $"Files sync failed: {result.Tail(2)}";
		state.Update(s => s.LastFilesSync = new FilesSyncResult(started, DateTimeOffset.UtcNow, result.Ok, summary));
		return new JobOutcome(result.Ok, summary);
	}

	/// <summary>Drops rclone's timestamp and level, and the ETA after the percentage.</summary>
	private static string Shorten(string stats)
	{
		var text = stats[(stats.IndexOf("NOTICE:", StringComparison.Ordinal) + "NOTICE:".Length)..].Trim();
		var percent = text.IndexOf('%');
		return percent < 0 ? text : text[..(percent + 1)];
	}

	/// <summary>
	/// The drill's files check: downloads a random sample of files that the last sync should hold from
	/// both sides and compares them. Null when files aren't set up or haven't been synced yet.
	/// </summary>
	public async Task<CheckResult?> CheckFilesAsync(Action<string> log, CancellationToken cancellationToken)
	{
		if (!FilesConfigured)
		{
			return null;
		}

		var lastSync = state.Read(s => s.LastFilesSync);
		if (lastSync is not { Ok: true })
		{
			return new CheckResult("Off-site files", false, lastSync is null ? "No files sync yet" : $"Last files sync failed: {lastSync.Summary}");
		}

		// Only files the last sync must have copied (older than its start); newer uploads go off-site tonight.
		var minAge = (long)Math.Ceiling((DateTimeOffset.UtcNow - lastSync.StartedAt).TotalSeconds);
		var rclone = await Rclone.CreateAsync(options.Value, cancellationToken);
		var list = await rclone.RunAsync(["lsf", rclone.Source, "--recursive", "--files-only", "--fast-list", $"--min-age={minAge}s"], null, cancellationToken);
		if (!list.Ok)
		{
			return new CheckResult("Off-site files", false, $"Can't list the files bucket: {list.Tail(1)}");
		}

		var candidates = list.Output.Where(line => line.Length > 0).ToArray();
		if (candidates.Length == 0)
		{
			return new CheckResult("Off-site files", null, "No files to compare yet");
		}

		RandomNumberGenerator.Shuffle(candidates.AsSpan());
		var sample = candidates.Take(options.Value.FilesDrillSample).ToList();
		var listFile = Path.Combine(Path.GetTempPath(), $"offsite-sample-{Guid.NewGuid():N}.txt");
		try
		{
			await File.WriteAllLinesAsync(listFile, sample, cancellationToken);
			log($"Comparing {sample.Count} random files with the off-site copy…");
			var check = await rclone.RunAsync(["check", rclone.Source, Rclone.Destination, "--download", "--one-way", $"--files-from-raw={listFile}", "--log-level=ERROR"], null, cancellationToken);
			return check.Ok
				? new CheckResult("Off-site files", true, $"{sample.Count} random files identical in the off-site copy (decrypted)")
				: new CheckResult("Off-site files", false, $"{sample.Count} random files compared, some differ or are missing (rclone check exit {check.ExitCode})");
		}
		finally
		{
			File.Delete(listFile);
		}
	}
}

/// <summary>
/// rclone with its remotes defined in environment variables, so no config file holds the keys:
/// <c>source</c> is the files bucket, <c>offsite</c> the Scaleway bucket (same bucket and key as
/// pgBackRest repo2), <c>offsitecrypt</c> encrypts into <c>offsite:bucket/files</c>.
/// </summary>
public sealed class Rclone
{
	public const string Destination = "offsitecrypt:";

	private readonly IReadOnlyDictionary<string, string?> _environment;

	private Rclone(IReadOnlyDictionary<string, string?> environment, string source)
	{
		_environment = environment;
		Source = source;
	}

	public string Source { get; }

	public static async Task<Rclone> CreateAsync(OffsiteOptions options, CancellationToken cancellationToken)
	{
		static string Env(string name) => Environment.GetEnvironmentVariable(name) ?? "";
		var bucket = Env("PGBACKREST_REPO2_S3_BUCKET");
		var environment = new Dictionary<string, string?>
		{
			// No config file: everything is below.
			["RCLONE_CONFIG"] = "/dev/null",

			["RCLONE_CONFIG_SOURCE_TYPE"] = "s3",
			["RCLONE_CONFIG_SOURCE_PROVIDER"] = "Other",
			["RCLONE_CONFIG_SOURCE_ENDPOINT"] = options.FilesSourceServiceUrl,
			["RCLONE_CONFIG_SOURCE_REGION"] = options.FilesSourceRegion,
			["RCLONE_CONFIG_SOURCE_ACCESS_KEY_ID"] = options.FilesSourceAccessKey,
			["RCLONE_CONFIG_SOURCE_SECRET_ACCESS_KEY"] = options.FilesSourceSecretKey,
			["RCLONE_CONFIG_SOURCE_FORCE_PATH_STYLE"] = "true",
			["RCLONE_CONFIG_SOURCE_NO_CHECK_BUCKET"] = "true",

			["RCLONE_CONFIG_OFFSITE_TYPE"] = "s3",
			["RCLONE_CONFIG_OFFSITE_PROVIDER"] = "Other",
			["RCLONE_CONFIG_OFFSITE_ENDPOINT"] = Endpoint(Env("PGBACKREST_REPO2_S3_ENDPOINT"), Env("PGBACKREST_REPO2_STORAGE_PORT")),
			["RCLONE_CONFIG_OFFSITE_REGION"] = Env("PGBACKREST_REPO2_S3_REGION"),
			["RCLONE_CONFIG_OFFSITE_ACCESS_KEY_ID"] = Env("PGBACKREST_REPO2_S3_KEY"),
			["RCLONE_CONFIG_OFFSITE_SECRET_ACCESS_KEY"] = Env("PGBACKREST_REPO2_S3_KEY_SECRET"),
			["RCLONE_CONFIG_OFFSITE_FORCE_PATH_STYLE"] = "true",
			["RCLONE_CONFIG_OFFSITE_NO_CHECK_BUCKET"] = "true",
			// Scaleway allows 1000 parts per multipart upload.
			["RCLONE_CONFIG_OFFSITE_MAX_UPLOAD_PARTS"] = "1000",
			// Object Lock rejects an upload without Content-MD5. rclone sends it on every multipart part
			// but not on a single-part upload through crypt, so every upload is multipart.
			["RCLONE_CONFIG_OFFSITE_UPLOAD_CUTOFF"] = "0",

			["RCLONE_CONFIG_OFFSITECRYPT_TYPE"] = "crypt",
			["RCLONE_CONFIG_OFFSITECRYPT_REMOTE"] = $"offsite:{bucket}/{options.FilesPrefix.Trim('/')}",
			["RCLONE_CONFIG_OFFSITECRYPT_PASSWORD"] = await ObscureAsync(options.FilesCryptPassword, cancellationToken),
			["RCLONE_CONFIG_OFFSITECRYPT_PASSWORD2"] = await ObscureAsync(options.FilesCryptSalt, cancellationToken),
		};

		return new Rclone(environment, $"source:{options.FilesSourceBucket}");
	}

	public Task<ShellResult> RunAsync(IEnumerable<string> arguments, Action<string>? log, CancellationToken cancellationToken) =>
		Shell.RunAsync("rclone", arguments, log, cancellationToken, _environment);

	/// <summary>pgBackRest takes a bare host plus a port setting; rclone wants a URL.</summary>
	public static string Endpoint(string endpoint, string port)
	{
		var url = endpoint.Contains("://", StringComparison.Ordinal) ? endpoint : $"https://{endpoint}";
		return string.IsNullOrWhiteSpace(port) || new Uri(url).IsDefaultPort == false ? url : $"{url.TrimEnd('/')}:{port}";
	}

	/// <summary>rclone wants crypt passwords obscured. The password goes in on stdin, never as an argument.</summary>
	private static async Task<string> ObscureAsync(string secret, CancellationToken cancellationToken)
	{
		var result = await Shell.RunAsync("rclone", ["obscure", "-"], null, cancellationToken, input: secret);
		return result.Ok && result.Output.Count > 0
			? result.Output[^1].Trim()
			: throw new InvalidOperationException($"rclone obscure failed: {result.Tail(1)}");
	}
}
