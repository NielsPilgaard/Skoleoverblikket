using Microsoft.Extensions.Options;

namespace Skoleoverblikket.BackupAgent;

// status.json in the ops bucket. PII-free. The API's BackupStatusService reads generatedAt, health,
// issues, dataSecuredAt, backups.*, drill.* and sshTunnelCommand; keep those names stable.

public sealed record AgentStatus(
	int SchemaVersion,
	DateTimeOffset GeneratedAt,
	Health Health,
	IReadOnlyList<string> Issues,
	DateTimeOffset? DataSecuredAt,
	WalStatus Wal,
	BackupsStatus Backups,
	DrillStatus Drill,
	VerifyStatus Verify,
	DiskStatus? Disk,
	PostgresStatus Postgres,
	ScheduleStatus Schedule,
	VolumesStatus Volumes,
	string? SshTunnelCommand,
	OffsiteStatus Offsite);

public sealed record WalStatus(
	string SlotStatus,
	long? RetainedBytes,
	long SlotCapBytes,
	long SpoolBytes,
	bool ReceiverRunning,
	bool ReceiverPaused,
	string? LastPushedSegment,
	DateTimeOffset? LastPushAt,
	string? RepoNewestSegment,
	DateTimeOffset? RepoNewestSegmentAt,
	int OpenGaps,
	DateTimeOffset? OpenGapSince);

public sealed record BackupsStatus(
	DateTimeOffset? LastFullAt,
	string? LastFullLabel,
	long? LastFullBytes,
	double? LastFullSeconds,
	int Count,
	DateTimeOffset? OldestRestorableAt,
	DateTimeOffset? NewestRestorableAt,
	int RetentionDays,
	bool RetentionOk);

public sealed record DrillStatus(DateTimeOffset? LastAt, bool? LastOk, double? LastMinutes, string? LastTarget, DateOnly? LastManualDrill, DateOnly? NextManualDrillDue);

public sealed record VerifyStatus(DateTimeOffset? LastAt, bool? LastOk);

public sealed record DiskStatus(int UsedPercent, long FreeBytes);

public sealed record PostgresStatus(bool Reachable, int? Version, int? Timeline);

public sealed record ScheduleStatus(DateTimeOffset NextFull, DateTimeOffset NextVerify, DateTimeOffset NextDrill);

/// <summary>The off-site copy at Scaleway (task 53 Phase 2). Everything but the two flags is null or zero while it isn't set up.</summary>
public sealed record OffsiteStatus(
	bool Configured,
	bool FilesConfigured,
	DateTimeOffset? LastFullAt,
	string? LastFullLabel,
	int Count,
	DateTimeOffset? OldestRestorableAt,
	DateTimeOffset? NewestRestorableAt,
	bool RetentionOk,
	long WalQueueBytes,
	DateTimeOffset? LastWalPushAt,
	int OpenGaps,
	DateTimeOffset? LastFilesSyncAt,
	bool? LastFilesSyncOk,
	string? LastFilesSyncSummary,
	DateTimeOffset? NextRun);

/// <summary><see cref="GoLivePending"/>: the spare goes live on the next redeploy.</summary>
public sealed record VolumesStatus(string Live, string Spare, DateTimeOffset? OldVolumeSince, string? SpareContents, bool GoLivePending);

/// <summary>Builds the status from the WAL loop, the repo snapshot and the agent's state, and decides the health.</summary>
public sealed class StatusBuilder(
	IOptions<AgentOptions> options,
	WalState wal,
	RepoInfoCache repo,
	StateStore state,
	OpsBucket ops,
	RestoreService restore,
	DataVolumes volumes,
	OffsiteRepo offsite,
	OffsiteWalState offsiteWal,
	IOptions<OffsiteOptions> offsiteOptions)
{
	private readonly AgentOptions _options = options.Value;
	private readonly OffsiteOptions _offsiteOptions = offsiteOptions.Value;
	private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;

	public AgentStatus? Last { get; private set; }

	public async Task<AgentStatus> BuildAsync(CancellationToken cancellationToken)
	{
		var now = DateTimeOffset.UtcNow;
		var w = wal.Current;
		var snapshot = repo.Current;
		var s = state.Read(x => new
		{
			Gaps = x.Gaps.Where(g => g.ClosedAt is null).ToList(),
			x.LastDrill,
			x.LastVerify,
			x.OldVolume,
			x.Spare,
			x.FullBackupRequested,
			x.LastManualDrill,
			x.NextManualDrillDue,
			x.OffsiteSince,
			OffsiteGaps = x.OffsiteGaps.Where(g => g.ClosedAt is null).ToList(),
			x.LastFilesSync,
		});
		var disk = await Disk.UsageAsync(volumes.LiveDirectory, cancellationToken) ?? await Disk.UsageAsync(_options.StateDirectory, cancellationToken);
		var spareProblem = await restore.SpareProblemAsync(cancellationToken);

		var issues = new List<(Health Severity, string Text)>();
		void Issue(Health severity, string text) => issues.Add((severity, text));

		if (!w.PostgresReachable)
		{
			Issue(Health.Unhealthy, $"Postgres down: {w.PostgresError}");
		}

		if (w.Problem is not null)
		{
			Issue(Health.Unhealthy, w.Problem);
		}

		if (!ops.IsConfigured)
		{
			Issue(Health.Degraded, "Ops bucket not set up; status and history only on the agent's volume");
		}
		else if (ops.LastError is not null)
		{
			Issue(Health.Degraded, $"Can't write to the ops bucket: {ops.LastError}");
		}

		if (w.Slot?.WalStatus == "lost")
		{
			Issue(Health.Unhealthy, "Replication slot lost");
		}

		if (s.Gaps.Count > 0)
		{
			Issue(Health.Unhealthy, $"WAL gap since {Fmt.DateTime(s.Gaps.Min(g => g.DetectedAt))} ({s.Gaps[^1].Reason}). The next full backup closes it.");
		}

		var running = now - _startedAt > _options.MaxDataLoss;
		if (w.DataSecuredAt is { } secured ? now - secured > _options.MaxDataLoss : running)
		{
			Issue(Health.Unhealthy, $"Data secured {Fmt.Ago(w.DataSecuredAt, now)} (target: {_options.MaxDataLoss.TotalMinutes:0} min)");
		}

		if (w.PushFailingSince is { } failing && now - failing > TimeSpan.FromMinutes(5))
		{
			Issue(Health.Unhealthy, $"archive-push failing since {Fmt.DateTime(failing)}: {w.PushError}");
		}

		if (w.ReceiverPaused)
		{
			Issue(Health.Unhealthy, $"WAL receiver paused: {Fmt.Bytes(w.SpoolBytes)} waiting to be pushed");
		}

		if (w.Slot?.RetainedBytes is { } retained && retained >= _options.SlotWarnBytes)
		{
			Issue(Health.Degraded, $"Postgres holds {Fmt.Bytes(retained)} WAL for the agent (slot dropped at {Fmt.Bytes(w.Server?.SlotKeepBytes)})");
		}

		if (snapshot.Error is not null && snapshot.ReadAt != DateTimeOffset.MinValue)
		{
			Issue(Health.Unhealthy, $"pgbackrest info failing: {snapshot.Error}");
		}

		// When the repo can't be read, "no backups" would be a guess; the info error above says it instead.
		var newestFull = snapshot.NewestFull;
		var repoRead = snapshot.ReadAt != DateTimeOffset.MinValue && (snapshot.Error is null || snapshot.Backups.Count > 0);
		if (repoRead && (newestFull is null || now - newestFull.StoppedAt > TimeSpan.FromHours(26)))
		{
			Issue(Health.Unhealthy, newestFull is null ? "No full backup" : $"Newest full backup is from {Fmt.DateTime(newestFull.StoppedAt)} (over 26 h)");
		}

		var retentionCheck = BackupService.RetentionCheck(snapshot, _options.RetentionDays);
		if (retentionCheck.Ok == false)
		{
			Issue(Health.Unhealthy, $"{retentionCheck.Detail}. Delete the old backups (RESTORE.md).");
		}

		if (s.LastDrill is { Ok: false } failedDrill)
		{
			Issue(Health.Unhealthy, $"Drill failed {Fmt.DateTime(failedDrill.At)}");
		}
		else if (s.LastDrill is null || now - s.LastDrill.At > TimeSpan.FromDays(8))
		{
			Issue(Health.Degraded, "No successful drill in 8 days");
		}

		if (s.LastVerify is { Ok: false } failedVerify)
		{
			Issue(Health.Unhealthy, $"Verify failed {Fmt.DateTime(failedVerify.At)}");
		}

		if (disk is { } d && d.UsedPercent >= 80)
		{
			Issue(d.UsedPercent >= 90 ? Health.Unhealthy : Health.Degraded, $"Disk {d.UsedPercent}% full");
		}

		if (s.OldVolume is { } old)
		{
			var days = (now - old.Since).TotalDays;
			if (days >= _options.RetentionDays)
			{
				Issue(Health.Unhealthy, $"{old.Name} has held the old database for {days:0} days (DPA max {_options.RetentionDays}). Delete it on the Restore page.");
			}
			else if (days >= 7)
			{
				Issue(Health.Degraded, $"{old.Name} has held the old database for {days:0} days. Delete it when you're done investigating.");
			}
		}

		if (volumes.UnknownLiveDirectory is { } unknown)
		{
			Issue(Health.Unhealthy, $"Postgres runs on {unknown}, not on /pgdata/a or /pgdata/b. Restores are off.");
		}
		else if (volumes.GoLivePending)
		{
			Issue(Health.Degraded, $"{volumes.SpareName} goes live on the next redeploy");
		}
		else if (spareProblem is not null)
		{
			Issue(Health.Degraded, spareProblem);
		}

		if (s.NextManualDrillDue is { } due && due < Fmt.LocalDate(now))
		{
			Issue(Health.Unhealthy, $"Quarterly manual drill overdue since {Fmt.Date(due)}. Log it on the Drills page.");
		}

		if (s.FullBackupRequested is not null && running)
		{
			Issue(Health.Degraded, $"Full backup pending: {s.FullBackupRequested}");
		}

		var offsiteStatus = OffsiteIssues(now, s.OffsiteSince, s.OffsiteGaps, s.LastFilesSync, Issue);

		var health = issues.Count == 0 ? Health.Healthy : issues.Max(i => i.Severity);
		var newestSegment = snapshot.NewestSegment;
		var status = new AgentStatus(
			SchemaVersion: 1,
			GeneratedAt: now,
			Health: health,
			Issues: [.. issues.OrderByDescending(i => i.Severity).Select(i => i.Text)],
			DataSecuredAt: w.DataSecuredAt,
			Wal: new WalStatus(
				w.Slot?.WalStatus ?? (w.PostgresReachable ? "missing" : "unknown"),
				w.Slot?.RetainedBytes,
				w.Server?.SlotKeepBytes ?? 0,
				w.SpoolBytes,
				w.ReceiverRunning,
				w.ReceiverPaused,
				w.LastPushedSegment,
				w.LastPushAt,
				newestSegment?.Name,
				newestSegment?.PushedAt,
				s.Gaps.Count,
				s.Gaps.Count == 0 ? null : s.Gaps.Min(g => g.DetectedAt)),
			Backups: new BackupsStatus(
				newestFull?.StoppedAt,
				newestFull?.Label,
				newestFull?.DatabaseBytes,
				newestFull?.DurationSeconds,
				snapshot.Backups.Count,
				snapshot.OldestRestorable,
				snapshot.NewestRestorable,
				_options.RetentionDays,
				retentionCheck.Ok != false),
			Drill: new DrillStatus(s.LastDrill?.At, s.LastDrill?.Ok, s.LastDrill is null ? null : s.LastDrill.TotalSeconds / 60, s.LastDrill?.TargetDescription, s.LastManualDrill?.Date, s.NextManualDrillDue),
			Verify: new VerifyStatus(s.LastVerify?.At, s.LastVerify?.Ok),
			Disk: disk is { } usage ? new DiskStatus(usage.UsedPercent, usage.FreeBytes) : null,
			Postgres: new PostgresStatus(w.PostgresReachable, w.Server?.VersionNum, w.Server?.Timeline),
			Schedule: new ScheduleStatus(
				Schedule.Next(now, _options.FullBackupHour, null),
				Schedule.Next(now, _options.VerifyHour, _options.VerifyDay),
				Schedule.Next(now, _options.DrillHour, _options.DrillDay)),
			Volumes: new VolumesStatus(volumes.LiveName, volumes.SpareName, s.OldVolume?.Since,
				s.OldVolume is not null ? "old live database" : s.Spare is not null ? $"restored to {s.Spare.TargetDescription}" : restore.SpareIsEmpty ? "empty" : "unknown contents",
				volumes.GoLivePending),
			SshTunnelCommand: _options.SshTunnelCommand,
			Offsite: offsiteStatus);
		Last = status;
		return status;
	}

	/// <summary>
	/// The off-site copy's issues. Off-site trouble is Degraded while the OVH repo is fine, except when
	/// the off-site copy is a day stale or keeps data past the DPA's 14 days: then it's Unhealthy.
	/// </summary>
	private OffsiteStatus OffsiteIssues(DateTimeOffset now, DateTimeOffset? since, List<WalGap> gaps, FilesSyncResult? files, Action<Health, string> issue)
	{
		if (!offsite.Configured)
		{
			issue(Health.Degraded, "Off-site copy not set up: everything is at OVH only (RESTORE.md, Off-site copy)");
			return new OffsiteStatus(false, false, null, null, 0, null, null, true, 0, null, 0, null, null, null, null);
		}

		var w = offsiteWal.Current;
		var snapshot = offsite.Info.Current;
		var settledIn = since is { } first && now - first > TimeSpan.FromHours(26);
		if (w.Problem is not null)
		{
			issue(Health.Degraded, w.Problem);
		}

		if (w.PushFailingSince is { } failing && now - failing > TimeSpan.FromHours(1))
		{
			issue(Health.Degraded, $"Off-site archive-push failing since {Fmt.DateTime(failing)}: {w.PushError}");
		}

		if (w.QueueBytes >= _offsiteOptions.WalQueueMaxBytes / 2)
		{
			issue(Health.Degraded, $"{Fmt.Bytes(w.QueueBytes)} WAL waiting for the off-site repo (dropped over {Fmt.Bytes(_offsiteOptions.WalQueueMaxBytes)})");
		}

		if (gaps.Count > 0)
		{
			issue(Health.Degraded, $"Off-site WAL gap since {Fmt.DateTime(gaps.Min(g => g.DetectedAt))}. The next off-site full backup closes it.");
		}

		var repoRead = snapshot.ReadAt != DateTimeOffset.MinValue && (snapshot.Error is null || snapshot.Backups.Count > 0);
		if (snapshot.Error is not null && snapshot.ReadAt != DateTimeOffset.MinValue)
		{
			issue(Health.Degraded, $"Off-site pgbackrest info failing: {snapshot.Error}");
		}

		// Only a full whose WAL reached the repo counts: one without its WAL can't be restored.
		var newestFull = snapshot.NewestRestorableFull;
		if (repoRead && (newestFull is null ? settledIn : now - newestFull.StoppedAt > TimeSpan.FromHours(26)))
		{
			issue(Health.Unhealthy, newestFull is null ? "No restorable off-site full backup" : $"Newest restorable off-site full backup is from {Fmt.DateTime(newestFull.StoppedAt)} (over 26 h)");
		}

		var retention = BackupService.RetentionCheck(snapshot, _options.RetentionDays);
		if (retention.Ok == false)
		{
			issue(Health.Unhealthy, $"Off-site: {retention.Detail}. Check the bucket's lifecycle rules (RESTORE.md).");
		}

		if (!_offsiteOptions.FilesConfigured)
		{
			issue(Health.Degraded, "Off-site files copy not set up: uploaded files are at OVH only");
		}
		else if (files is { Ok: false })
		{
			issue(Health.Unhealthy, $"Off-site files sync failed {Fmt.DateTime(files.At)}: {files.Summary}");
		}
		else if (files is null ? settledIn : now - files.At > TimeSpan.FromHours(26))
		{
			issue(Health.Unhealthy, files is null ? "Uploaded files never copied off-site" : $"Uploaded files last copied off-site {Fmt.Ago(files.At, now)}");
		}

		return new OffsiteStatus(
			true,
			_offsiteOptions.FilesConfigured,
			newestFull?.StoppedAt,
			newestFull?.Label,
			snapshot.Backups.Count,
			snapshot.OldestRestorable,
			snapshot.NewestRestorable,
			retention.Ok != false,
			w.QueueBytes,
			w.LastPushAt,
			gaps.Count,
			files?.At,
			files?.Ok,
			files?.Summary,
			Schedule.Next(now, _offsiteOptions.Hour, null));
	}
}

public static class Schedule
{
	/// <summary>The next Europe/Copenhagen occurrence of <paramref name="hour"/>:00, optionally on <paramref name="day"/>.</summary>
	public static DateTimeOffset Next(DateTimeOffset now, int hour, DayOfWeek? day)
	{
		var local = Fmt.Local(now);
		var candidate = local.Date.AddHours(hour);
		while (candidate <= local.DateTime || (day is { } d && candidate.DayOfWeek != d))
		{
			candidate = candidate.AddDays(1);
		}

		return new DateTimeOffset(candidate, Fmt.Copenhagen.GetUtcOffset(candidate));
	}
}
