using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Storage;
using Skoleoverblikket.Api.Tenancy;

namespace Skoleoverblikket.Api.Services;

/// <summary>
/// The one place <see cref="WeekPlan"/> and <see cref="WeekPlanSlot"/> rows are created. Both are
/// created lazily — the first edit, note or vikar assignment for a klasse's week brings them into
/// existence — so several features need "get or create".
/// </summary>
public sealed class WeekPlanService(AppDbContext db, ITenantContext tenant, IObjectStorage storage)
{
	/// <summary>
	/// Returns the tracked week plan for the klasse and ISO week, creating and saving it if missing.
	/// A concurrent request creating the same row is tolerated: the unique index rejects the
	/// duplicate and the winner's row is reused.
	/// </summary>
	public async Task<WeekPlan> GetOrCreateWeekPlanAsync(
		Guid classId, int isoYear, int isoWeek, CancellationToken cancellationToken)
	{
		var weekPlan = await db.WeekPlans
			.FirstOrDefaultAsync(w => w.ClassId == classId && w.IsoYear == isoYear && w.IsoWeek == isoWeek, cancellationToken);

		if (weekPlan is not null)
		{
			return weekPlan;
		}

		weekPlan = new WeekPlan
		{
			Id = Guid.NewGuid(),
			TenantId = tenant.TenantId,
			ClassId = classId,
			IsoYear = isoYear,
			IsoWeek = isoWeek,
		};
		db.WeekPlans.Add(weekPlan);

		try
		{
			await db.SaveChangesAsync(cancellationToken);
			return weekPlan;
		}
		catch (DbUpdateException)
		{
			db.Entry(weekPlan).State = EntityState.Detached;
			return await db.WeekPlans
				.FirstAsync(w => w.ClassId == classId && w.IsoYear == isoYear && w.IsoWeek == isoWeek, cancellationToken);
		}
	}

	/// <summary>
	/// Returns the tracked slot for the lektion in that week, adding (not saving) a new one if missing.
	/// The caller sets its fields and saves.
	/// </summary>
	public async Task<WeekPlanSlot> GetOrAddSlotAsync(
		WeekPlan weekPlan, Guid schemaSlotId, CancellationToken cancellationToken)
	{
		var slot = await db.WeekPlanSlots
			.FirstOrDefaultAsync(s => s.WeekPlanId == weekPlan.Id && s.SchemaSlotId == schemaSlotId, cancellationToken);

		if (slot is null)
		{
			slot = new WeekPlanSlot
			{
				Id = Guid.NewGuid(),
				TenantId = tenant.TenantId,
				WeekPlanId = weekPlan.Id,
				SchemaSlotId = schemaSlotId,
			};
			db.WeekPlanSlots.Add(slot);
		}

		return slot;
	}

	/// <summary>
	/// Saves what the ugeplan says about a lektion in that week, and returns it with its files, fag and vikarer.
	/// </summary>
	public async Task<WeekPlanSlot> SaveContentAsync(
		Guid classId, int isoYear, int isoWeek, Guid schemaSlotId, string? description, string? lektier, Guid? overrideCourseId,
		CancellationToken cancellationToken)
	{
		var weekPlan = await GetOrCreateWeekPlanAsync(classId, isoYear, isoWeek, cancellationToken);
		var slot = await GetOrAddSlotAsync(weekPlan, schemaSlotId, cancellationToken);
		slot.Description = description;
		slot.Lektier = lektier;
		slot.OverrideCourseId = overrideCourseId;
		slot.UpdatedAt = DateTimeOffset.UtcNow;
		await db.SaveChangesAsync(cancellationToken);

		return await db.WeekPlanSlots
			.AsNoTracking()
			.Include(s => s.Files).ThenInclude(f => f.SchoolFile)
			.Include(s => s.OverrideCourse)
			.Include(s => s.Substitutes).ThenInclude(x => x.Substitute)
			.Include(s => s.Substitutes).ThenInclude(x => x.AbsentStaff)
			.AsSplitQuery()
			.FirstAsync(s => s.Id == slot.Id, cancellationToken);
	}

	/// <summary>
	/// The lektioner the klasse's ugeplan shows for the week that starts on <paramref name="monday"/>, with their time
	/// slot, fag and staff: each day from the skema the klasse follows that day, or all from <paramref name="schemaId"/>.
	/// </summary>
	public async Task<List<SchemaSlot>> GetLessonsAsync(
		Guid classId, DateOnly monday, Guid? schemaId, CancellationToken cancellationToken)
	{
		var byDay = schemaId is null ? await ActiveSchemas.ForClassInWeekAsync(db, classId, monday, cancellationToken) : [];
		var schemaIds = schemaId is { } chosen ? [chosen] : byDay.Values.Distinct().ToList();
		var lessons = await db.SchemaSlots
			.AsNoTracking()
			.Include(s => s.TimeSlot)
			.Include(s => s.Course)
			.Include(s => s.Staff).ThenInclude(t => t.Staff)
			.Where(s => s.Schema.ClassId == classId && schemaIds.Contains(s.SchemaId))
			.ToListAsync(cancellationToken);
		return lessons.FindAll(s => s.SchemaId == (schemaId ?? byDay[s.Weekday]));
	}

	/// <summary>
	/// Holds what the ugeplan says about the lektioner until the transaction ends. A save under way finishes first,
	/// and a later one waits.
	/// </summary>
	public Task LockContentAsync(IReadOnlyCollection<Guid> schemaSlotIds, CancellationToken cancellationToken)
	{
		var ids = schemaSlotIds.ToArray();
		return db.Database.ExecuteSqlAsync(
			$"SELECT 1 FROM \"WeekPlanSlots\" WHERE \"SchemaSlotId\" = ANY({ids}) AND \"TenantId\" = {tenant.TenantId} ORDER BY \"Id\" FOR UPDATE",
			cancellationToken);
	}

	/// <summary>
	/// Lets what the ugeplan says from the date on follow its lektioner into a new skema, saved by the caller.
	/// Earlier days stay with the old skema's lektioner.
	/// </summary>
	public async Task MoveToNewLessonsAsync(
		IReadOnlyDictionary<Guid, Guid> newIdByOldId, DateOnly from, CancellationToken cancellationToken)
	{
		var oldIds = newIdByOldId.Keys.ToList();
		var slots = await db.WeekPlanSlots
			.Include(s => s.WeekPlan)
			.Include(s => s.SchemaSlot)
			.Where(s => oldIds.Contains(s.SchemaSlotId))
			.ToListAsync(cancellationToken);
		foreach (var slot in slots.Where(s =>
			DateOnly.FromDateTime(ISOWeek.ToDateTime(s.WeekPlan.IsoYear, s.WeekPlan.IsoWeek, s.SchemaSlot.Weekday)) >= from))
		{
			slot.SchemaSlotId = newIdByOldId[slot.SchemaSlotId];
		}
	}

	/// <summary>
	/// Saves the klasse's "Generelt for ugen". An unchanged text keeps its author and time, so
	/// re-saving doesn't tell parents the note is new. The author is the staff member's name, since
	/// that's who parents know, or the login's own name for someone who isn't staff.
	/// </summary>
	public record NotesDto(string? Notes, string? NotesUpdatedBy, DateTimeOffset? NotesUpdatedAt);

	public async Task<NotesDto> UpdateNotesAsync(
		Guid classId, int isoYear, int isoWeek, string? notes, string? subject, string? loginName, CancellationToken cancellationToken)
	{
		var weekPlan = await GetOrCreateWeekPlanAsync(classId, isoYear, isoWeek, cancellationToken);
		if (weekPlan.Notes == notes)
		{
			return new NotesDto(weekPlan.Notes, weekPlan.NotesUpdatedBy, weekPlan.NotesUpdatedAt);
		}

		var staffName = subject is null
			? null
			: await db.Staff.AsNoTracking()
				.Where(s => s.KeycloakSubject == subject)
				.Select(s => s.Name)
				.FirstOrDefaultAsync(cancellationToken);

		weekPlan.Notes = notes;
		weekPlan.NotesUpdatedBy = notes is null ? null : staffName ?? loginName;
		weekPlan.NotesUpdatedAt = notes is null ? null : DateTimeOffset.UtcNow;
		// Write author and time even when unchanged, so a concurrent save can't pair our text with its own.
		db.Entry(weekPlan).Property(w => w.NotesUpdatedBy).IsModified = true;
		db.Entry(weekPlan).Property(w => w.NotesUpdatedAt).IsModified = true;
		await db.SaveChangesAsync(cancellationToken);
		return new NotesDto(weekPlan.Notes, weekPlan.NotesUpdatedBy, weekPlan.NotesUpdatedAt);
	}

	public enum AddSlotFileOutcome
	{
		Added,
		SlotNotFound,
		FileNotFound,
		AlreadyAttached,
	}

	public record WeekPlanSlotFileDto(Guid Id, Guid SchoolFileId, string FileName, string Url);

	public record AddSlotFileResult(AddSlotFileOutcome Outcome, WeekPlanSlotFileDto? File);

	/// <summary>Attaches a school file to a lektion, remembering who did it for "Senest brugt af dig".</summary>
	public async Task<AddSlotFileResult> AddFileToSlotAsync(
		Guid slotId, Guid schoolFileId, string? attachedBySubject, CancellationToken cancellationToken)
	{
		// The query filter scopes this to the tenant; the foreign key alone would accept another school's slot.
		if (!await db.WeekPlanSlots.AnyAsync(s => s.Id == slotId, cancellationToken))
		{
			return new AddSlotFileResult(AddSlotFileOutcome.SlotNotFound, null);
		}

		var file = await db.SchoolFiles.AsNoTracking().FirstOrDefaultAsync(f => f.Id == schoolFileId, cancellationToken);
		if (file is null)
		{
			return new AddSlotFileResult(AddSlotFileOutcome.FileNotFound, null);
		}

		var link = new WeekPlanSlotFile
		{
			Id = Guid.NewGuid(),
			TenantId = tenant.TenantId,
			WeekPlanSlotId = slotId,
			SchoolFileId = schoolFileId,
			AttachedBySubject = attachedBySubject,
		};
		db.WeekPlanSlotFiles.Add(link);

		try
		{
			await db.SaveChangesAsync(cancellationToken);
		}
		catch (DbUpdateException ex) when (ex.InnerException?.Message.Contains("unique") == true ||
											ex.InnerException?.Message.Contains("duplicate") == true)
		{
			return new AddSlotFileResult(AddSlotFileOutcome.AlreadyAttached, null);
		}

		return new AddSlotFileResult(
			AddSlotFileOutcome.Added, new WeekPlanSlotFileDto(link.Id, link.SchoolFileId, file.FileName, storage.GetDownloadUrl(file.StorageKey)));
	}

	public record RecentFileDto(
		Guid Id,
		string FileName,
		string ContentType,
		long SizeBytes,
		string? CourseName,
		DateTimeOffset LastUsedAt);

	/// <summary>The files this user most recently attached to a lektion, newest first, each file once.</summary>
	public async Task<List<RecentFileDto>> GetRecentlyAttachedFilesAsync(
		string subject, int take, CancellationToken cancellationToken)
	{
		var recent = await db.WeekPlanSlotFiles
			.AsNoTracking()
			.Where(f => f.AttachedBySubject == subject)
			.GroupBy(f => f.SchoolFileId)
			.Select(g => new { SchoolFileId = g.Key, LastUsedAt = g.Max(f => f.AttachedAt) })
			.OrderByDescending(g => g.LastUsedAt)
			.Take(take)
			.ToListAsync(cancellationToken);

		var ids = recent.Select(r => r.SchoolFileId).ToList();
		var files = await db.SchoolFiles
			.AsNoTracking()
			.Where(f => ids.Contains(f.Id))
			.Select(f => new { f.Id, f.FileName, f.ContentType, f.SizeBytes, CourseName = f.Course != null ? f.Course.Name : null })
			.ToDictionaryAsync(f => f.Id, cancellationToken);

		return recent
			.Where(r => files.ContainsKey(r.SchoolFileId))
			.Select(r =>
			{
				var f = files[r.SchoolFileId];
				return new RecentFileDto(f.Id, f.FileName, f.ContentType, f.SizeBytes, f.CourseName, r.LastUsedAt);
			})
			.ToList();
	}
}
