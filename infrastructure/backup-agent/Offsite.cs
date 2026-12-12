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
	public OffsiteRepo(IOptions<AgentOptions> options, IOptions<OffsiteOptions> offsite, DataVolumes volumes)
	{
		Configured = offsite.Value.Configured;
		Cli = PgBackRest.Offsite(options, offsite.Value, volumes);
		Info = new RepoInfoCache(Cli);
	}

	public bool Configured { get; }
	public PgBackRest Cli { get; }
	public RepoInfoCache Info { get; }
}

/// <summary>Breaks in the off-site WAL chain, kept in <see cref="AgentState.OffsiteGaps"/>.</summary>
public static class OffsiteGaps
{
	/// <summary>
	/// Records that WAL up to <paramref name="segment"/> is missing off-site and asks for an off-site full
	/// backup. Repeats of the same reason extend the open gap instead of adding one per segment. True
	/// when a new gap was added.
	/// </summary>
	public static bool Record(AgentState state, string reason, string? segment)
	{
		state.OffsiteFullRequested = reason;
		var open = state.OffsiteGaps.FindLastIndex(g => g.ClosedAt is null && g.Reason == reason);
		if (open >= 0)
		{
			state.OffsiteGaps[open] = state.OffsiteGaps[open] with { LastPushedSegment = segment ?? state.OffsiteGaps[open].LastPushedSegment };
			return false;
		}

		state.OffsiteGaps.Add(new WalGap(DateTimeOffset.UtcNow, reason, segment));
		return true;
	}

	/// <summary>
	/// Closes the open gaps a backup made irrelevant: those whose missing WAL ends before the backup's
	/// first segment. A gap from later on stays open, with its request. True when none is left open.
	/// </summary>
	public static bool CloseBefore(AgentState state, RepoBackup backup)
	{
		for (var i = 0; i < state.OffsiteGaps.Count; i++)
		{
			var gap = state.OffsiteGaps[i];
			var superseded = gap.LastPushedSegment is { Length: >= 24 } segment
				? string.CompareOrdinal(segment[..24], backup.WalStart) < 0
				: gap.DetectedAt < backup.StartedAt;
			if (gap.ClosedAt is null && superseded)
			{
				state.OffsiteGaps[i] = gap with { ClosedAt = DateTimeOffset.UtcNow, ClosedByBackup = backup.Label };
			}
		}

		var allClosed = state.OffsiteGaps.All(g => g.ClosedAt is not null);
		if (allClosed)
		{
			state.OffsiteFullRequested = null;
		}

		return allClosed;
	}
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
		// First, so a stanza-create retrying against a dead endpoint can't hold up the cap.
		await TrimAsync(cancellationToken);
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
	}

	private List<(string Path, string Name)> Queue() =>
		[.. Directory.EnumerateFiles(_directory)
			.Select(path => (Path: path, Name: Path.GetFileName(path)))
			.Where(f => Wal.SegmentName().IsMatch(f.Name) || Wal.HistoryName().IsMatch(f.Name) || Wal.PartialName().IsMatch(f.Name))
			.OrderBy(f => Wal.HistoryName().IsMatch(f.Name) ? 0 : 1)
			.ThenBy(f => f.Name, StringComparer.Ordinal)];

	/// <summary>
	/// Pushes the queue in order. A slow Scaleway can make one pass take long while WAL keeps arriving,
	/// so the cap is checked between pushes too; a segment the trim dropped is skipped.
	/// </summary>
	private async Task PushAsync(CancellationToken cancellationToken)
	{
		var nextTrim = DateTimeOffset.UtcNow + Tick;
		foreach (var (path, name) in Queue())
		{
			if (DateTimeOffset.UtcNow >= nextTrim)
			{
				await TrimAsync(cancellationToken);
				nextTrim = DateTimeOffset.UtcNow + Tick;
			}

			if (!File.Exists(path))
			{
				continue;
			}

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
		Exception? failed = null;
		if (bytes > cap)
		{
			foreach (var (path, name, size) in files.Where(f => !Wal.HistoryName().IsMatch(f.Name)))
			{
				if (bytes <= cap * 3 / 4)
				{
					break;
				}

				try
				{
					File.Delete(path);
				}
				catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
				{
					// Record what was dropped so far; the rest is retried next tick.
					failed = ex;
					break;
				}

				bytes -= size;
				lastDropped = name;
			}
		}

		var left = Directory.EnumerateFiles(_directory).Count();
		wal.Set(s => s with { QueueBytes = bytes, QueueFiles = left });
		if (lastDropped is not null)
		{
			var reason = $"Off-site WAL queue over {Fmt.Bytes(cap)}: oldest segments dropped";
			var added = false;
			state.Update(s => added = OffsiteGaps.Record(s, reason, lastDropped));
			logger.LogWarning("{Reason}, up to {Segment}", reason, lastDropped);
			if (added)
			{
				await ops.AppendHistoryAsync(new HistoryEntry(DateTimeOffset.UtcNow, "offsite-gap", false, $"{reason}. Off-site full backup requested."), cancellationToken);
			}
		}

		if (failed is not null)
		{
			throw new IOException("Off-site WAL queue: couldn't drop a segment", failed);
		}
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
		var database = await PhaseAsync("Off-site backup", () => BackupAsync(job, reason, cancellationToken), job, cancellationToken);
		var files = withFiles && FilesConfigured ? await PhaseAsync("Files sync", () => SyncFilesAsync(job, cancellationToken), job, cancellationToken) : null;

		var ok = database.Ok && files?.Ok != false;
		var filesNote = files?.Summary ?? (FilesConfigured ? "" : "Files copy not set up.");
		var summary = $"{database.Summary} {filesNote}".Trim();

		// A database-only run (a repair) must not report an earlier failed files sync as healthy.
		var lastFiles = state.Read(s => s.LastFilesSync);
		var filesFailing = files is null && FilesConfigured && lastFiles is { Ok: false };
		if (filesFailing)
		{
			summary += $" Last files sync failed: {lastFiles!.Summary}";
		}

		var health = !ok || filesFailing ? Health.Unhealthy : FilesConfigured ? Health.Healthy : Health.Degraded;
		await heartbeats.SendAsync(Heartbeats.Kind.Offsite, health, summary, DateTimeOffset.UtcNow - started, cancellationToken);
		return new JobOutcome(ok, summary, new { database = database.Details, files = files?.Summary, reason });
	}

	/// <summary>The database and the files are independent: one failing, even with an exception, doesn't skip the other.</summary>
	private static async Task<JobOutcome> PhaseAsync(string name, Func<Task<JobOutcome>> phase, Job job, CancellationToken cancellationToken)
	{
		try
		{
			return await phase();
		}
		catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
		{
			job.Log($"{name} failed: {ex.Message}");
			return new JobOutcome(false, $"{name} failed: {ex.GetType().Name}");
		}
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
		// expire-auto=n in pgbackrest-offsite.conf: nothing old is expired before this backup is restorable.
		job.Log($"Waiting for WAL {backup.WalStart}…{backup.WalStop} to reach the off-site repo…");
		await live.MarkAsync(cancellationToken);
		if (!await WaitForBackupWalAsync(backup, cancellationToken))
		{
			return new JobOutcome(false, $"Off-site backup {backup.Label}: WAL {backup.WalStart}…{backup.WalStop} not all in the off-site repo within {WalWait.TotalMinutes:0} min");
		}

		state.Update(s => OffsiteGaps.CloseBefore(s, backup));
		job.Log("WAL in the off-site repo. Expiring old off-site backups…");
		var expire = await repo.Cli.ExpireAsync(job.Log, cancellationToken);
		snapshot = await repo.Info.RefreshAsync(cancellationToken);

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

	/// <summary>
	/// Waits until the repo holds every full WAL segment from the backup's start to its stop, i.e. until
	/// the repo listing gives the backup a restorable range. Partials don't count: archive-get never
	/// fetches them. The WAL loop's progress only decides when to look.
	/// </summary>
	private async Task<bool> WaitForBackupWalAsync(RepoBackup backup, CancellationToken cancellationToken)
	{
		var stop = new RepoSegment(backup.WalStop, default);
		var end = Wal.SegmentEnd(backup.WalStop);
		var deadline = DateTimeOffset.UtcNow + WalWait;
		var nextRepoCheck = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(30);
		while (DateTimeOffset.UtcNow < deadline)
		{
			var current = wal.Current;
			var pushed = current.PushedTimeline == stop.Timeline && current.PushedEnd >= end;
			if (pushed || DateTimeOffset.UtcNow >= nextRepoCheck)
			{
				var snapshot = await repo.Info.RefreshAsync(cancellationToken);
				if (snapshot.Ranges.Any(r => r.FromBackup == backup.Label))
				{
					return true;
				}

				nextRepoCheck = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(30);
			}

			await Task.Delay(TimeSpan.FromSeconds(pushed ? 10 : 2), cancellationToken);
		}

		return false;
	}

	/// <summary>
	/// rclone sync of the files bucket into the encrypted off-site copy. Object keys are ids, but a
	/// stray name in a key must not end up in the job log, the status or a heartbeat, so rclone's
	/// lines go through <see cref="Rclone.Redact"/> and the summary is built from counts.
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
		], line => job.Log(Rclone.Redact(line)), cancellationToken);
		// The last one-line stats: "12.3 MiB / 12.3 MiB, 100%, …". No file names in it.
		var stats = result.Output.LastOrDefault(l => l.Contains("NOTICE:", StringComparison.Ordinal) && l.Contains('%'));
		var errors = result.Output.Count(l => l.Contains("ERROR :", StringComparison.Ordinal));
		var summary = result.Ok
			? $"Files synced in {Fmt.Duration((DateTimeOffset.UtcNow - started).TotalSeconds)}{(stats is null ? "." : $" ({Shorten(stats)}).")}"
			: $"Files sync failed (rclone exit {result.ExitCode}, {errors} errors; job log for details).";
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

		// Reservoir sampling over stdout as it streams: every file has the same chance, however many
		// there are, and rclone's own messages (stderr) never become a path.
		var size = options.Value.FilesDrillSample;
		var sample = new List<string>(size);
		long seen = 0;
		void Offer(string line)
		{
			if (line.Length == 0)
			{
				return;
			}

			seen++;
			if (sample.Count < size)
			{
				sample.Add(line);
			}
			else if (Random.Shared.NextInt64(seen) is var slot && slot < size)
			{
				sample[(int)slot] = line;
			}
		}

		var list = await rclone.RunAsync(["lsf", rclone.Source, "--recursive", "--files-only", "--fast-list", $"--min-age={minAge}s"], null, cancellationToken, Offer);
		if (!list.Ok)
		{
			return new CheckResult("Off-site files", false, $"Can't list the files bucket (rclone exit {list.ExitCode})");
		}

		if (sample.Count == 0)
		{
			return new CheckResult("Off-site files", null, "No files to compare yet");
		}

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
			["RCLONE_CONFIG_OFFSITE_ENDPOINT"] = Endpoint(options.S3Endpoint, options.S3Port),
			["RCLONE_CONFIG_OFFSITE_REGION"] = options.S3Region,
			["RCLONE_CONFIG_OFFSITE_ACCESS_KEY_ID"] = options.S3Key,
			["RCLONE_CONFIG_OFFSITE_SECRET_ACCESS_KEY"] = options.S3KeySecret,
			["RCLONE_CONFIG_OFFSITE_FORCE_PATH_STYLE"] = "true",
			["RCLONE_CONFIG_OFFSITE_NO_CHECK_BUCKET"] = "true",
			// Scaleway allows 1000 parts per multipart upload.
			["RCLONE_CONFIG_OFFSITE_MAX_UPLOAD_PARTS"] = "1000",
			// Object Lock rejects an upload without Content-MD5. rclone sends it on every multipart part
			// but not on a single-part upload through crypt, so every upload is multipart.
			["RCLONE_CONFIG_OFFSITE_UPLOAD_CUTOFF"] = "0",

			["RCLONE_CONFIG_OFFSITECRYPT_TYPE"] = "crypt",
			["RCLONE_CONFIG_OFFSITECRYPT_REMOTE"] = $"offsite:{options.S3Bucket}/{options.FilesPrefix.Trim('/')}",
			["RCLONE_CONFIG_OFFSITECRYPT_PASSWORD"] = await ObscureAsync(options.FilesCryptPassword, cancellationToken),
			["RCLONE_CONFIG_OFFSITECRYPT_PASSWORD2"] = await ObscureAsync(options.FilesCryptSalt, cancellationToken),
		};

		return new Rclone(environment, $"source:{options.FilesSourceBucket}");
	}

	public Task<ShellResult> RunAsync(IEnumerable<string> arguments, Action<string>? log, CancellationToken cancellationToken, Action<string>? onStdout = null) =>
		Shell.RunAsync("rclone", arguments, log, cancellationToken, _environment, onStdout: onStdout);

	/// <summary>
	/// rclone logs "LEVEL : object key: message". Keeps the level and message, drops the key, so a
	/// file's name never reaches the job log.
	/// </summary>
	public static string Redact(string line)
	{
		var level = line.IndexOf(": ", StringComparison.Ordinal);
		if (level < 0)
		{
			return line;
		}

		var rest = line[(level + 2)..];
		var key = rest.IndexOf(": ", StringComparison.Ordinal);
		return key < 0 ? line : $"{line[..(level + 2)]}<file>: {rest[(key + 2)..]}";
	}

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
