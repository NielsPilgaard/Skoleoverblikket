using System.Diagnostics;
using Microsoft.Extensions.Options;

namespace Skoleoverblikket.BackupAgent;

/// <summary>Full and incremental backups, expire and verify.</summary>
public sealed class BackupService(
	IOptions<AgentOptions> options,
	PgBackRest pgBackRest,
	LivePostgres live,
	WalState wal,
	StateStore state,
	RepoInfoCache repo,
	Heartbeats heartbeats,
	OffsiteRepo offsite,
	OffsiteService offsiteService)
{
	private static readonly TimeSpan WalWait = TimeSpan.FromMinutes(10);
	private const long DrillHeadroomBytes = 1L << 30;

	public async Task<JobOutcome> BackupAsync(Job job, string type, string reason, CancellationToken cancellationToken)
	{
		job.Log($"Reason: {reason}");
		var started = DateTimeOffset.UtcNow;
		var result = await pgBackRest.BackupAsync(type, job.Log, cancellationToken);
		if (!result.Ok)
		{
			return await FailAsync(type, $"pgbackrest backup failed: {result.Tail(2)}", cancellationToken);
		}

		var snapshot = await repo.RefreshAsync(cancellationToken);
		var backup = snapshot.Backups.Where(b => b.StartedAt >= started.AddMinutes(-1)).MaxBy(b => b.StartedAt);
		if (backup is null)
		{
			return await FailAsync(type, "Backup missing from pgbackrest info", cancellationToken);
		}

		// pgBackRest runs with archive-check=n: it refuses to check the archive when Postgres has no
		// archive_mode (Phase 0). So the agent checks itself that the WAL the backup needs is in the
		// repo. Until then the backup can't be restored.
		job.Log($"Waiting for WAL segment {backup.WalStop} to reach the repo…");
		await live.MarkAsync(cancellationToken);
		if (!await WaitForSegmentAsync(backup.WalStop, cancellationToken))
		{
			return await FailAsync(type, $"WAL segment {backup.WalStop} didn't reach the repo within {WalWait.TotalMinutes:0} min", cancellationToken);
		}

		job.Log("WAL in the repo. Expiring old backups…");
		var expire = await pgBackRest.ExpireAsync(job.Log, cancellationToken);
		if (!expire.Ok)
		{
			job.Log($"expire failed: {expire.Tail(2)}");
		}

		snapshot = await repo.RefreshAsync(cancellationToken);
		if (type == "full")
		{
			state.Update(s =>
			{
				s.FullBackupRequested = null;
				if (s.LastGoLive is { } goLive && backup.StartedAt > goLive.At)
				{
					s.Checklist.TryAdd("full-backup", DateTimeOffset.UtcNow);
				}

				for (var i = 0; i < s.Gaps.Count; i++)
				{
					if (s.Gaps[i].ClosedAt is null)
					{
						s.Gaps[i] = s.Gaps[i] with { ClosedAt = DateTimeOffset.UtcNow, ClosedByBackup = backup.Label };
					}
				}
			});
		}

		var summary = $"{(type == "full" ? "Full" : "Incremental")} backup {backup.Label}: {Fmt.Bytes(backup.DatabaseBytes)} " +
			$"({Fmt.Bytes(backup.RepoBytes)} in repo) in {Fmt.Duration(backup.DurationSeconds)}. {snapshot.Backups.Count} backups in repo.";
		if (type == "full")
		{
			await heartbeats.SendAsync(Heartbeats.Kind.Backup, expire.Ok ? Health.Healthy : Health.Degraded, summary, DateTimeOffset.UtcNow - started, cancellationToken);
		}

		// The backup succeeded even when expire didn't: the Degraded heartbeat and the retention check
		// report that. A failed job would make the scheduler re-run the full backup every hour.
		return new JobOutcome(true, expire.Ok ? summary : $"{summary} expire failed: {expire.Tail(2)}", new { backup.Label, type, backup.DatabaseBytes, backup.RepoBytes, backup.DurationSeconds, reason, expireOk = expire.Ok });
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
				var snapshot = await repo.RefreshAsync(cancellationToken);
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

	private async Task<JobOutcome> FailAsync(string type, string reason, CancellationToken cancellationToken)
	{
		if (type == "full")
		{
			await heartbeats.SendAsync(Heartbeats.Kind.Backup, Health.Unhealthy, reason, null, cancellationToken);
		}

		return new JobOutcome(false, reason);
	}

	public async Task<JobOutcome> VerifyAsync(Job job, CancellationToken cancellationToken)
	{
		var stopwatch = Stopwatch.StartNew();
		var result = await pgBackRest.VerifyAsync(job.Log, cancellationToken);
		var summary = result.Ok ? "All backups and WAL read and decrypted" : $"verify failed: {result.Tail(3)}";
		state.Update(s => s.LastVerify = new VerifyResult(DateTimeOffset.UtcNow, result.Ok, summary));
		await heartbeats.SendAsync(Heartbeats.Kind.Verify, result.Ok ? Health.Healthy : Health.Unhealthy, summary, stopwatch.Elapsed, cancellationToken);
		return new JobOutcome(result.Ok, summary);
	}

	/// <summary>
	/// The weekly 53 drill: restore into the drill volume, check against live, throw it away. With an
	/// off-site repo it restores from there (53 Phase 2): the path we'd need if OVH were gone, and it
	/// proves every week that the off-site cipher pass still decrypts.
	/// </summary>
	public async Task<JobOutcome> DrillAsync(Job job, DrillChecks checks, CancellationToken cancellationToken)
	{
		var opts = options.Value;
		var total = Stopwatch.StartNew();
		var primary = await repo.RefreshAsync(cancellationToken);
		var offsiteSnapshot = offsite.Configured ? await offsite.Info.RefreshAsync(cancellationToken) : null;
		var fromOffsite = offsiteSnapshot is { Backups.Count: > 0 };

		// Point-in-time 30 minutes back (53 Phase 4). Too early for that (a fresh repo): just before the
		// newest heartbeat commit that is known to be in the repo, so the drill still replays WAL.
		// A time target needs a commit after it in the archive, which that heartbeat is. The fallback
		// only knows what reached OVH, so it isn't used for the off-site repo.
		DateTimeOffset? target = DateTimeOffset.UtcNow.AddMinutes(-30);
		CheckResult? offsitePoint = null;
		if (fromOffsite && offsiteSnapshot!.RangeFor(target.Value) is null)
		{
			if (offsiteSnapshot.Backups.Min(b => b.StoppedAt) > target)
			{
				// Set up less than 30 minutes ago: restore its newest backup, without a point in time.
				offsitePoint = new CheckResult("Off-site point in time", null, "Off-site repo is younger than 30 minutes: restored its newest backup without a point in time");
			}
			else
			{
				// A gap, or WAL lagging: the off-site repo can't reach the target. Say so, and still prove
				// point-in-time restore from OVH.
				offsitePoint = new CheckResult("Off-site point in time", false,
					$"No unbroken off-site WAL reaches {Fmt.DateTime(target)}, so the drill restored from the OVH repo. Off-site restorable up to {Fmt.DateTime(offsiteSnapshot.NewestRestorable)}");
				fromOffsite = false;
			}
		}

		var source = fromOffsite ? offsite.Cli : pgBackRest;
		var snapshot = fromOffsite ? offsiteSnapshot! : primary;
		var newest = snapshot.Backups.MaxBy(b => b.StoppedAt);
		if (newest is null)
		{
			return await DrillFailedAsync("No backups to restore", total.Elapsed, cancellationToken);
		}

		var range = snapshot.RangeFor(target.Value);
		if (range is null && !fromOffsite && wal.Current.DataSecuredAt is { } secured)
		{
			target = secured.AddSeconds(-1);
			range = snapshot.RangeFor(target.Value);
		}

		string[] targetArguments;
		string description;
		if (range is not null)
		{
			targetArguments = ["--type=time", $"--target={Fmt.PgTimestamp(target.Value)}", $"--target-timeline={range.Timeline}"];
			description = Fmt.DateTime(target);
		}
		else
		{
			targetArguments = ["--type=immediate", $"--set={newest.Label}"];
			description = $"backup {newest.Label}";
			target = null;
		}

		description += fromOffsite ? " (off-site repo)" : "";

		var dataDirectory = Path.Combine(opts.DrillDirectory, "pgdata");
		try
		{
			Volumes.Recreate(dataDirectory);

			// The drill volume shares the host's disk with live Postgres. A restore that fills it would stop
			// live writes, so leave room for the cluster, the WAL it replays, and spare.
			var needed = newest.DatabaseBytes * 2 + DrillHeadroomBytes;
			var free = new DriveInfo(opts.DrillDirectory).AvailableFreeSpace;
			if (free < needed)
			{
				return await DrillFailedAsync($"Not enough disk for the drill: needs {Fmt.Bytes(needed)}, {Fmt.Bytes(free)} free", total.Elapsed, cancellationToken);
			}

			job.Log($"Restoring to {description} in {dataDirectory}…");
			var restoreWatch = Stopwatch.StartNew();
			var restore = await source.RestoreAsync(dataDirectory, targetArguments, job.Log, cancellationToken);
			if (!restore.Ok)
			{
				return await DrillFailedAsync($"pgbackrest restore failed: {restore.Tail(2)}", total.Elapsed, cancellationToken);
			}

			var restoreSeconds = restoreWatch.Elapsed.TotalSeconds;
			job.Log("Starting a temporary Postgres, replaying WAL…");
			var recoveryWatch = Stopwatch.StartNew();
			CheckReport report;
			await using (var temp = await TempPostgres.StartAsync(dataDirectory, "drill", 5434, source, job.Log, cancellationToken))
			{
				var recoverySeconds = recoveryWatch.Elapsed.TotalSeconds;
				report = await checks.RunAsync(temp, target, job.Log, cancellationToken);
				await temp.StopAsync();
				if (offsitePoint is not null)
				{
					report.Checks.Add(offsitePoint);
				}

				report.Checks.AddRange(await RepoChecksAsync(primary, offsiteSnapshot, opts.RetentionDays, job.Log, cancellationToken));

				var ok = report.Checks.All(c => c.Ok != false);
				var result = new DrillResult(DateTimeOffset.UtcNow, ok, total.Elapsed.TotalSeconds, restoreSeconds, recoverySeconds,
					description, report.ReachedAt, report.Checks, report.TableCount, report.Rows, report.MigrationId);
				state.Update(s => s.LastDrill = result);

				var failed = report.Checks.Where(c => c.Ok == false).Select(c => $"{c.Name}: {c.Detail}").ToList();
				var summary = ok
					? $"Drill OK: {report.TableCount} tables, {Fmt.Number(report.Rows)} rows, restored in {Fmt.Duration(total.Elapsed.TotalSeconds)}"
					: $"Drill failed: {string.Join("; ", failed)}";
				await heartbeats.SendAsync(Heartbeats.Kind.Drill, ok ? Health.Healthy : Health.Unhealthy, summary, total.Elapsed, cancellationToken);
				return new JobOutcome(ok, summary, result);
			}
		}
		finally
		{
			// No restored copy survives the drill, or a deleted school would live on in it.
			Volumes.Delete(dataDirectory);
		}
	}

	private async Task<JobOutcome> DrillFailedAsync(string reason, TimeSpan took, CancellationToken cancellationToken)
	{
		var result = new DrillResult(DateTimeOffset.UtcNow, false, took.TotalSeconds, 0, 0, "—", null, [new CheckResult("Restore", false, reason)], 0, 0, null);
		state.Update(s => s.LastDrill = result);
		await heartbeats.SendAsync(Heartbeats.Kind.Drill, Health.Unhealthy, reason, took, cancellationToken);
		return new JobOutcome(false, reason, result);
	}

	/// <summary>
	/// Retention per repo, and with an off-site repo: a fresh off-site full backup and a sample of files
	/// that match the files bucket.
	/// </summary>
	private async Task<List<CheckResult>> RepoChecksAsync(RepoSnapshot primary, RepoSnapshot? offsiteSnapshot, int retentionDays, Action<string> log, CancellationToken cancellationToken)
	{
		if (offsiteSnapshot is null)
		{
			return [RetentionCheck(primary, retentionDays)];
		}

		var checks = new List<CheckResult>
		{
			RetentionCheck(primary, retentionDays) with { Name = "Retention (OVH)" },
			RetentionCheck(offsiteSnapshot, retentionDays) with { Name = "Retention (off-site)" },
		};
		var newestOffsite = offsiteSnapshot.NewestRestorableFull;
		checks.Add(newestOffsite is null
			? new CheckResult("Off-site backup", false, offsiteSnapshot.Error ?? "No restorable off-site full backup")
			: new CheckResult("Off-site backup", DateTimeOffset.UtcNow - newestOffsite.StoppedAt <= TimeSpan.FromHours(26),
				$"Newest off-site full {Fmt.DateTime(newestOffsite.StoppedAt)}, newest OVH full {Fmt.DateTime(primary.NewestFull?.StoppedAt)}"));
		if (await offsiteService.CheckFilesAsync(log, cancellationToken) is { } files)
		{
			checks.Add(files);
		}

		return checks;
	}

	public static CheckResult RetentionCheck(RepoSnapshot snapshot, int retentionDays)
	{
		var oldest = snapshot.Oldest;
		if (oldest is null)
		{
			return new CheckResult("Retention", null, "No backups");
		}

		var age = DateTimeOffset.UtcNow - oldest.StartedAt;
		return new CheckResult("Retention", age.TotalDays <= retentionDays,
			$"Oldest backup {age.TotalDays:0.#} days old (max {retentionDays}, DPA)");
	}
}

/// <summary>Wiping restore targets. Only ever the drill volume or the spare volume, never the live one.</summary>
public static class Volumes
{
	public static void Recreate(string directory)
	{
		Delete(directory);
		Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
	}

	public static void Delete(string directory)
	{
		if (Directory.Exists(directory))
		{
			Directory.Delete(directory, recursive: true);
		}
	}

	/// <summary>Empties a mount point (a volume root can't be deleted itself) and keeps it 0700 for Postgres.</summary>
	public static void WipeContents(string mountPoint)
	{
		foreach (var directory in Directory.EnumerateDirectories(mountPoint))
		{
			Directory.Delete(directory, recursive: true);
		}

		foreach (var file in Directory.EnumerateFiles(mountPoint))
		{
			File.Delete(file);
		}

		File.SetUnixFileMode(mountPoint, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
	}

	/// <summary>"device:inode" of a directory, to tell whether two mounts are the same volume.</summary>
	public static async Task<string?> IdentityAsync(string path, CancellationToken cancellationToken)
	{
		var result = await Shell.RunAsync("stat", ["-c", "%d:%i", path], null, cancellationToken);
		return result.Ok ? result.Output.FirstOrDefault()?.Trim() : null;
	}
}
