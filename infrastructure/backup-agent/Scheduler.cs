using Microsoft.Extensions.Options;

namespace Skoleoverblikket.BackupAgent;

/// <summary>
/// The agent's clock: status every 5 minutes (status.json, ledger and migration mirrors, the agent
/// heartbeat), a full backup at 02:00 and whenever one is requested (new slot, gap, go-live), the
/// off-site copy at 03:00 and when requested, weekly verify and weekly drill. One heavy job at a time
/// through <see cref="JobRunner"/>.
/// </summary>
public sealed class Scheduler(
	IOptions<AgentOptions> options,
	JobRunner jobs,
	BackupService backups,
	DrillChecks checks,
	StatusBuilder status,
	RepoInfoCache repo,
	WalState wal,
	StateStore state,
	LivePostgres live,
	OpsBucket ops,
	Heartbeats heartbeats,
	OffsiteRepo offsite,
	OffsiteWalState offsiteWal,
	OffsiteService offsiteService,
	IOptions<OffsiteOptions> offsiteOptions,
	ILogger<Scheduler> logger) : BackgroundService
{
	private static readonly TimeSpan Tick = TimeSpan.FromSeconds(30);
	private static readonly TimeSpan RetryAfter = TimeSpan.FromHours(1);

	/// <summary>The off-site repo is listed less often than OVH: it's another provider's API, and its status changes daily.</summary>
	private static readonly TimeSpan OffsiteInfoInterval = TimeSpan.FromMinutes(15);

	private readonly AgentOptions _options = options.Value;
	private DateTimeOffset _nextStatus = DateTimeOffset.MinValue;
	private DateTimeOffset _nextOffsiteInfo = DateTimeOffset.MinValue;
	private Task? _offsiteRefresh;
	private Task? _running;

	/// <summary>Asks for a status refresh on the next tick, e.g. after a job.</summary>
	public void RefreshSoon() => _nextStatus = DateTimeOffset.MinValue;

	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
		try
		{
			await ops.SyncDownAsync(stoppingToken);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			logger.LogWarning(ex, "Could not sync ops bucket down");
		}

		// Give the WAL loop a moment to find Postgres and the slot before the first status.
		await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken).ContinueWith(_ => { }, CancellationToken.None);
		while (!stoppingToken.IsCancellationRequested)
		{
			try
			{
				if (DateTimeOffset.UtcNow >= _nextStatus)
				{
					_nextStatus = DateTimeOffset.UtcNow + _options.StatusInterval;
					await PublishStatusAsync(stoppingToken);
				}

				// In the background: pgbackrest info keeps retrying for minutes against a dead Scaleway,
				// and that must not hold up the status, the WAL heartbeat or the OVH jobs.
				if (offsite.Configured && DateTimeOffset.UtcNow >= _nextOffsiteInfo && _offsiteRefresh is not { IsCompleted: false })
				{
					_nextOffsiteInfo = DateTimeOffset.UtcNow + OffsiteInfoInterval;
					_offsiteRefresh = Task.Run(() => RefreshOffsiteAsync(stoppingToken), stoppingToken);
				}

				StartDueJob();
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				logger.LogError(ex, "Scheduler tick failed");
			}

			await Task.Delay(Tick, stoppingToken).ContinueWith(_ => { }, CancellationToken.None);
		}
	}

	/// <summary>A failed read already shows as the snapshot's error; anything thrown is logged here, not lost in the task.</summary>
	private async Task RefreshOffsiteAsync(CancellationToken cancellationToken)
	{
		try
		{
			await offsite.Info.RefreshAsync(cancellationToken);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
		}
		catch (Exception ex)
		{
			logger.LogError(ex, "Off-site repo refresh failed");
		}
	}

	private async Task PublishStatusAsync(CancellationToken cancellationToken)
	{
		await repo.RefreshAsync(cancellationToken);
		await MirrorLedgerAsync(cancellationToken);
		await MirrorMigrationsAsync(cancellationToken);
		var current = await status.BuildAsync(cancellationToken);
		await ops.WriteAsync(OpsBucket.StatusKey, current, cancellationToken);

		// The agent heartbeat (53's WAL heartbeat) carries the overall health, so any Unhealthy issue
		// alerts within minutes, and a dead agent alerts through the missing heartbeat.
		await heartbeats.SendAsync(Heartbeats.Kind.Wal, current.Health,
			current.Issues.Count == 0 ? $"Data secured {Fmt.Ago(current.DataSecuredAt, current.GeneratedAt)}" : string.Join(" | ", current.Issues.Take(3)),
			null, cancellationToken);
	}

	/// <summary>
	/// Union of the live SchoolDeletionRecords table and the bucket's ledger.json. Never overwrite with
	/// the table alone: after a restore it is rewound and would forget schools deleted since.
	/// </summary>
	private async Task MirrorLedgerAsync(CancellationToken cancellationToken)
	{
		List<LedgerRow> rows;
		try
		{
			rows = await live.LedgerAsync(cancellationToken);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			logger.LogWarning("Could not read SchoolDeletionRecords: {Message}", ex.Message);
			return;
		}

		var existing = await ops.ReadAsync<List<LedgerEntry>>(OpsBucket.LedgerKey, preferRemote: true, cancellationToken) ?? [];
		var cutoff = DateTimeOffset.UtcNow.AddDays(-(_options.RetentionDays + 1));
		var merged = existing
			.Concat(rows.Select(r => new LedgerEntry(r.SchoolId, r.SchoolName, r.DeletedAt)))
			.Where(e => e.DeletedAt >= cutoff)
			.DistinctBy(e => (e.SchoolId, e.DeletedAt.UtcTicks))
			.OrderBy(e => e.DeletedAt)
			.ToList();
		if (!merged.SequenceEqual(existing))
		{
			await ops.WriteAsync(OpsBucket.LedgerKey, merged, cancellationToken);
		}
	}

	private async Task MirrorMigrationsAsync(CancellationToken cancellationToken)
	{
		List<MigrationRow> rows;
		try
		{
			rows = await live.MigrationsAsync(cancellationToken);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			logger.LogWarning("Could not read __EFMigrationsHistory: {Message}", ex.Message);
			return;
		}

		var existing = await ops.ReadAsync<List<MigrationRow>>(OpsBucket.MigrationsKey, preferRemote: false, cancellationToken) ?? [];
		var known = existing.Where(m => m.AppliedAt is not null).ToDictionary(m => m.MigrationId, m => m.AppliedAt);
		var merged = rows.Select(r => r with { AppliedAt = r.AppliedAt ?? known.GetValueOrDefault(r.MigrationId) }).ToList();
		if (!merged.SequenceEqual(existing))
		{
			await ops.WriteAsync(OpsBucket.MigrationsKey, merged, cancellationToken);
		}
	}

	private void StartDueJob()
	{
		if (_running is { IsCompleted: false } || jobs.Current is not null)
		{
			return;
		}

		var w = wal.Current;
		if (!w.PostgresReachable || !w.StanzaReady)
		{
			return;
		}

		var now = DateTimeOffset.UtcNow;
		var requested = state.Read(s => s.FullBackupRequested);
		if (requested is not null && Attempt("requested-full", now, TimeSpan.FromMinutes(30)))
		{
			// Counts as today's full backup, so the 02:00 one doesn't run right after it.
			Run("full", JobKind.Backup, "Full backup", (job, ct) => backups.BackupAsync(job, "full", requested, ct), "requested-full");
		}
		else if (Due("full", _options.FullBackupHour, null, now))
		{
			Run("full", JobKind.Backup, "Daily full backup", (job, ct) => backups.BackupAsync(job, "full", $"Scheduled at {_options.FullBackupHour:00}:00", ct));
		}
		else if (offsite.Configured && offsiteWal.Current.StanzaReady && state.Read(s => s.OffsiteFullRequested) is { } offsiteRequested
			&& Attempt("requested-offsite", now, TimeSpan.FromMinutes(30)))
		{
			// The database only, unless files have never been copied (first start) or tonight's copy is
			// still due: then this run is tonight's. A database-only run never counts as the nightly one.
			var nightlyDue = Fmt.Local(now).Hour >= offsiteOptions.Value.Hour
				&& state.Read(s => s.LastScheduled.GetValueOrDefault("offsite")) != DateOnly.FromDateTime(Fmt.Local(now).DateTime);
			var withFiles = state.Read(s => s.LastFilesSync) is null || nightlyDue;
			Run(withFiles ? "offsite" : "requested-offsite", JobKind.Offsite, "Off-site copy",
				(job, ct) => offsiteService.RunAsync(job, offsiteRequested, withFiles, ct), "requested-offsite");
		}
		else if (offsite.Configured && Due("offsite", offsiteOptions.Value.Hour, null, now))
		{
			Run("offsite", JobKind.Offsite, "Nightly off-site copy", (job, ct) => offsiteService.RunAsync(job, $"Scheduled at {offsiteOptions.Value.Hour:00}:00", withFiles: true, ct));
		}
		else if (Due("verify", _options.VerifyHour, _options.VerifyDay, now))
		{
			Run("verify", JobKind.Verify, "Weekly verify", backups.VerifyAsync);
		}
		else if (Due("drill", _options.DrillHour, _options.DrillDay, now))
		{
			Run("drill", JobKind.Drill, "Weekly drill", (job, ct) => backups.DrillAsync(job, checks, ct));
		}
	}

	private bool Due(string key, int hour, DayOfWeek? day, DateTimeOffset now)
	{
		var local = Fmt.Local(now);
		if (local.Hour < hour || (day is { } d && local.DayOfWeek != d))
		{
			return false;
		}

		var today = DateOnly.FromDateTime(local.DateTime);
		return state.Read(s => s.LastScheduled.GetValueOrDefault(key)) != today && Attempt(key, now, RetryAfter);
	}

	private bool Attempt(string key, DateTimeOffset now, TimeSpan retryAfter)
	{
		var last = state.Read(s => s.LastAttempt.TryGetValue(key, out var at) ? at : (DateTimeOffset?)null);
		if (last is { } at && now - at < retryAfter)
		{
			return false;
		}

		state.Update(s => s.LastAttempt[key] = now);
		return true;
	}

	/// <summary>Runs a scheduled job. On success the slot is marked done and the retry throttle is cleared, so the next request runs at once.</summary>
	private void Run(string key, JobKind kind, string title, Func<Job, CancellationToken, Task<JobOutcome>> work, string? attemptKey = null)
	{
		_running = Task.Run(async () =>
		{
			var job = await jobs.RunAsync(kind, title, work);
			if (job.Ok == true)
			{
				state.Update(s =>
				{
					s.LastScheduled[key] = Fmt.LocalDate(job.StartedAt);
					s.LastAttempt.Remove(attemptKey ?? key);
				});
			}

			RefreshSoon();
		});
	}
}
