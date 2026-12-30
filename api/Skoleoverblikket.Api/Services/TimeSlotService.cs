using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Storage;
using Skoleoverblikket.Api.Tenancy;

namespace Skoleoverblikket.Api.Services;

public record TimeSlotDto(Guid Id, Guid? ClassId, int SortOrder, TimeOnly StartTime, TimeOnly EndTime, string? Label, bool IsBreak);

public record UpsertTimeSlotRequest(int SortOrder, TimeOnly StartTime, TimeOnly EndTime, string? Label, bool IsBreak = false);

public record TimeSlotTemplateBreakDto(Guid Id, TimeOnly StartTime, int DurationMinutes);

public record TimeSlotTemplateDto(
	Guid Id, int LessonDurationMinutes, TimeOnly DayStartTime, TimeOnly DayEndTime, string ActiveDays,
	IReadOnlyList<TimeSlotTemplateBreakDto> Breaks);

public record UpsertTimeSlotTemplateBreakRequest(TimeOnly StartTime, int DurationMinutes);

public record UpsertTimeSlotTemplateRequest(
	int LessonDurationMinutes, TimeOnly DayStartTime, TimeOnly DayEndTime, string ActiveDays,
	IReadOnlyList<UpsertTimeSlotTemplateBreakRequest> Breaks);

/// <summary>
/// The only writer of <see cref="TimeSlot"/> and <see cref="TimeSlotTemplate"/>, the lektionsstruktur of a schema,
/// a class or the school. A schema uses its own, else the class's, else the school's. Lessons are written by
/// <see cref="SchemaService"/>, except that a new lektionsstruktur moves the lessons it affects along, and
/// undoing a change to the school day brings its lessons back.
/// </summary>
public sealed class TimeSlotService(
	AppDbContext db, ITenantContext tenant, IObjectStorage storage, SubstituteService substitutes, ILogger<TimeSlotService> logger)
{
	public enum SaveStatus { Ok, NotFound, InvalidBreak, LosesLessons }

	public enum RestoreStatus { Ok, NoBackup, Unreadable, Failed }

	/// <param name="RemovedSubstitutes">Vikarer from today on for lessons and people the restore takes away.</param>
	public sealed record RestoreResult(RestoreStatus Status, IReadOnlyList<RemovedSubstituteDto> RemovedSubstitutes)
	{
		public static implicit operator RestoreResult(RestoreStatus status) => new(status, []);
	}

	/// <param name="LostLessons">How many lessons the save deletes. Nothing is saved when the status is LosesLessons.</param>
	public sealed record ReplaceResult(SaveStatus Status, IReadOnlyList<TimeSlotDto> Slots, int LostLessons = 0);

	/// <param name="BreakError">Why a break can't start where it does, for the user.</param>
	public sealed record SaveTemplateResult(
		SaveStatus Status, TimeSlotTemplateDto? Template = null, string? BreakError = null, int LostLessons = 0);

	private sealed record Replacement(
		IReadOnlyList<(TimeSlot Slot, UpsertTimeSlotRequest Values)> Slots,
		IReadOnlyList<TimeSlot> Removed,
		IReadOnlyList<(SchemaSlot Lesson, Guid TimeSlotId)> Moved,
		IReadOnlyList<SchemaSlot> Lost);

	// The property names are the format of the backups already in storage.
	private sealed record BackupTimeSlot(
		Guid Id, Guid? ClassId, Guid? SchemaId, int SortOrder, TimeOnly StartTime, TimeOnly EndTime, string? Label, bool IsBreak);
	private sealed record BackupSchemaSlot(
		Guid Id, Guid SchemaId, Guid TimeSlotId, DayOfWeek Weekday, Guid CourseId, Guid? RoomId,
		string? ExternalKey = null, IReadOnlyList<Guid>? StaffIds = null, Guid? TeacherId = null, Guid? AideId = null)
	{
		/// <summary>Backups from before a lektion had a list of staff name a lærer and perhaps a pædagog.</summary>
		public IReadOnlyList<Guid> GetStaffIds() => StaffIds ?? [.. new[] { TeacherId, AideId }.OfType<Guid>()];
	}
	private sealed record BackupBreak(Guid Id, TimeOnly StartTime, int DurationMinutes);
	private sealed record BackupTemplate(
		int LessonDurationMinutes, TimeOnly DayStartTime, TimeOnly DayEndTime, string ActiveDays, IReadOnlyList<BackupBreak> Breaks);
	private sealed record Backup(
		BackupTemplate Template,
		IReadOnlyList<BackupTimeSlot> SchoolLevelSlots,
		IReadOnlyList<BackupTimeSlot> SchemaLevelSlots,
		IReadOnlyList<BackupSchemaSlot> SchemaSlots);

	private string BackupKey => $"backups/{tenant.TenantId}/default-schedule-backup.json";

	/// <summary>In day order, breaks included. Null when the class has no such schema.</summary>
	public async Task<List<TimeSlotDto>?> GetForSchemaAsync(Guid classId, Guid schemaId, CancellationToken cancellationToken) =>
		await db.Schemas.AnyAsync(s => s.Id == schemaId && s.ClassId == classId, cancellationToken)
			? (await GetUsedAsync(classId, schemaId, cancellationToken)).ConvertAll(ToDto)
			: null;

	/// <summary>What a schema without its own time slots uses in this class.</summary>
	public async Task<List<TimeSlotDto>> GetForClassAsync(Guid classId, CancellationToken cancellationToken) =>
		(await GetUsedAsync(classId, null, cancellationToken)).ConvertAll(ToDto);

	public async Task<List<TimeSlotDto>> GetForSchoolAsync(CancellationToken cancellationToken) =>
		(await GetUsedAsync(null, null, cancellationToken)).ConvertAll(ToDto);

	/// <summary>
	/// The time slots a schema's lessons may use, in day order, breaks included.
	/// Without a schema: what the class uses. Without a class: what the school uses.
	/// </summary>
	public async Task<List<TimeSlot>> GetUsedAsync(Guid? classId, Guid? schemaId, CancellationToken cancellationToken)
	{
		var candidates = await db.TimeSlots
			.AsNoTracking()
			.Where(s => (s.SchemaId == null || s.SchemaId == schemaId) && (s.ClassId == null || s.ClassId == classId))
			.OrderBy(s => s.SortOrder)
			.ToListAsync(cancellationToken);

		return candidates
			.GroupBy(s => s.SchemaId is not null ? 0 : s.ClassId is not null ? 1 : 2)
			.MinBy(level => level.Key)?
			.ToList() ?? [];
	}

	/// <summary>Gives a new schema its own copy of the time slots, saved by the caller. Returns old id → new id.</summary>
	public Dictionary<Guid, Guid> AddCopies(Schema schema, IReadOnlyList<TimeSlot> source)
	{
		var copies = source.ToDictionary(
			s => s.Id,
			s => Create(schema.ClassId, schema.Id, new UpsertTimeSlotRequest(s.SortOrder, s.StartTime, s.EndTime, s.Label, s.IsBreak)));
		db.TimeSlots.AddRange(copies.Values);
		return copies.ToDictionary(c => c.Key, c => c.Value.Id);
	}

	/// <summary>
	/// Sets the time slots of a schema, of a class (no schema) or of the school (neither). An empty list goes back to
	/// the inherited ones. Lessons follow to the time slot with the same start and end time. When some have none,
	/// nothing is saved unless <paramref name="deleteLessons"/>, the number the user agreed to delete, covers them.
	/// </summary>
	public async Task<ReplaceResult> ReplaceAsync(
		Guid? classId, Guid? schemaId, IReadOnlyList<UpsertTimeSlotRequest> slots, int deleteLessons, CancellationToken cancellationToken)
	{
		var exists = schemaId is not null
			? await db.Schemas.AnyAsync(s => s.Id == schemaId && s.ClassId == classId, cancellationToken)
			: classId is null || await db.Classes.AnyAsync(c => c.Id == classId, cancellationToken);
		if (!exists)
		{
			return new ReplaceResult(SaveStatus.NotFound, []);
		}

		var replacement = await PlanAsync(classId, schemaId, slots, cancellationToken);
		if (replacement.Lost.Count > deleteLessons)
		{
			return new ReplaceResult(SaveStatus.LosesLessons, [], replacement.Lost.Count);
		}

		Apply(replacement);
		await db.SaveChangesAsync(cancellationToken);
		return new ReplaceResult(SaveStatus.Ok, replacement.Slots.Select(s => ToDto(s.Slot)).ToList(), replacement.Lost.Count);
	}

	public async Task<TimeSlotTemplateDto?> GetTemplateAsync(CancellationToken cancellationToken) =>
		await db.TimeSlotTemplates
			.AsNoTrackingWithIdentityResolution()
			.Include(t => t.Breaks)
			.FirstOrDefaultAsync(cancellationToken) is { } template
			? ToDto(template)
			: null;

	/// <summary>
	/// Saves the school day and generates the school's time slots from it, with the same rule for lessons as
	/// <see cref="ReplaceAsync"/>. The state before the save is backed up for <see cref="RestoreTemplateAsync"/>.
	/// </summary>
	public async Task<SaveTemplateResult> SaveTemplateAsync(
		UpsertTimeSlotTemplateRequest req, int deleteLessons, CancellationToken cancellationToken)
	{
		if (FindBreakError(req) is { } breakError)
		{
			return new SaveTemplateResult(SaveStatus.InvalidBreak, BreakError: breakError);
		}

		var replacement = await PlanAsync(null, null, GenerateSlots(req), cancellationToken);
		if (replacement.Lost.Count > deleteLessons)
		{
			return new SaveTemplateResult(SaveStatus.LosesLessons, LostLessons: replacement.Lost.Count);
		}

		var template = await db.TimeSlotTemplates.Include(t => t.Breaks).FirstOrDefaultAsync(cancellationToken);
		if (template is null)
		{
			template = new TimeSlotTemplate { Id = Guid.NewGuid(), TenantId = tenant.TenantId };
			db.TimeSlotTemplates.Add(template);
		}

		await BackUpAsync(template, cancellationToken);

		template.LessonDurationMinutes = req.LessonDurationMinutes;
		template.DayStartTime = req.DayStartTime;
		template.DayEndTime = req.DayEndTime;
		template.ActiveDays = req.ActiveDays;
		ReplaceBreaks(template, req.Breaks.Select(b => new BackupBreak(Guid.NewGuid(), b.StartTime, b.DurationMinutes)));

		Apply(replacement);
		await db.SaveChangesAsync(cancellationToken);
		return new SaveTemplateResult(SaveStatus.Ok, ToDto(template), LostLessons: replacement.Lost.Count);
	}

	/// <summary>
	/// Puts the school's and schemas' time slots and every lesson back as they were before the last
	/// <see cref="SaveTemplateAsync"/>. Rows that still exist are updated, so their ugeplan content survives.
	/// </summary>
	public async Task<RestoreResult> RestoreTemplateAsync(CancellationToken cancellationToken)
	{
		Backup? backup;
		await using (var stream = await storage.OpenReadAsync(BackupKey, cancellationToken))
		{
			if (stream is null)
			{
				return RestoreStatus.NoBackup;
			}

			try
			{
				backup = await JsonSerializer.DeserializeAsync<Backup>(stream, cancellationToken: cancellationToken);
			}
			catch (JsonException ex)
			{
				logger.LogError(ex, "The lektionsstruktur backup can't be read");
				return RestoreStatus.Unreadable;
			}
		}

		if (backup is null)
		{
			return RestoreStatus.Unreadable;
		}

		await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
		// Before reading the lessons: a save or a vikar booking under way finishes first, and later ones wait.
		await SchemaLocks.HoldAllAsync(db, tenant.TenantId, cancellationToken);
		var lessons = await db.SchemaSlots.Include(s => s.Staff).ToDictionaryAsync(s => s.Id, cancellationToken);
		var wantedLessons = backup.SchemaSlots.ToDictionary(s => s.Id, s => new SchemaSlot
		{
			Id = s.Id,
			TenantId = tenant.TenantId,
			SchemaId = s.SchemaId,
			TimeSlotId = s.TimeSlotId,
			Weekday = s.Weekday,
			CourseId = s.CourseId,
			RoomId = s.RoomId,
			ExternalKey = s.ExternalKey,
		});

		// Before the lessons go, since their vikarer go with them.
		var removed = await substitutes.ClearFromAsync(
			[.. lessons.Keys.Where(id => !wantedLessons.ContainsKey(id))], SchoolDayCalendar.Today(), cancellationToken);

		// Lessons first: removing a time slot also removes the lessons still pointing at it.
		Sync(lessons, wantedLessons);
		foreach (var lesson in backup.SchemaSlots)
		{
			LessonStaff.Set(db, tenant.TenantId, lessons.GetValueOrDefault(lesson.Id, wantedLessons[lesson.Id]), lesson.GetStaffIds());
		}

		Sync(
			await db.TimeSlots.Where(s => s.ClassId == null || s.SchemaId != null).ToDictionaryAsync(s => s.Id, cancellationToken),
			backup.SchoolLevelSlots.Concat(backup.SchemaLevelSlots).ToDictionary(s => s.Id, s => new TimeSlot
			{
				Id = s.Id,
				TenantId = tenant.TenantId,
				ClassId = s.ClassId,
				SchemaId = s.SchemaId,
				SortOrder = s.SortOrder,
				StartTime = s.StartTime,
				EndTime = s.EndTime,
				Label = s.Label,
				IsBreak = s.IsBreak,
			}));

		if (await db.TimeSlotTemplates.Include(t => t.Breaks).FirstOrDefaultAsync(cancellationToken) is { } template)
		{
			template.LessonDurationMinutes = backup.Template.LessonDurationMinutes;
			template.DayStartTime = backup.Template.DayStartTime;
			template.DayEndTime = backup.Template.DayEndTime;
			template.ActiveDays = backup.Template.ActiveDays;
			ReplaceBreaks(template, backup.Template.Breaks.Select(b => b with { Id = Guid.NewGuid() }));
		}

		try
		{
			await db.SaveChangesAsync(cancellationToken);
			var leavers = await substitutes.ClearForLeaversAsync(wantedLessons.Keys, cancellationToken);
			await transaction.CommitAsync(cancellationToken);
			return new RestoreResult(RestoreStatus.Ok, [.. removed.Concat(leavers).OrderBy(s => s.Date)]);
		}
		catch (DbUpdateException ex)
		{
			// For example a lesson whose skema, fag or lærer was deleted after the backup.
			logger.LogError(ex, "The lektionsstruktur backup can't be restored");
			return RestoreStatus.Failed;
		}
	}

	/// <summary>Works out what a new lektionsstruktur does to the time slots and lessons. Changes nothing.</summary>
	private async Task<Replacement> PlanAsync(
		Guid? classId, Guid? schemaId, IReadOnlyList<UpsertTimeSlotRequest> requested, CancellationToken cancellationToken)
	{
		var removed = await db.TimeSlots.Where(s => s.ClassId == classId && s.SchemaId == schemaId).ToListAsync(cancellationToken);
		var inherited = schemaId is not null ? await GetUsedAsync(classId, null, cancellationToken)
			: classId is not null ? await GetUsedAsync(null, null, cancellationToken)
			: [];
		var shownBefore = LessonSlots(removed.Count > 0 ? removed : inherited).Select(s => s.Id).ToHashSet();

		var slots = new List<(TimeSlot Slot, UpsertTimeSlotRequest Values)>();
		foreach (var values in requested)
		{
			var unchanged = removed.Find(s =>
				s.StartTime == values.StartTime && s.EndTime == values.EndTime && s.IsBreak == values.IsBreak);
			if (unchanged is not null)
			{
				removed.Remove(unchanged);
			}

			slots.Add((unchanged ?? Create(classId, schemaId, values), values));
		}

		var grid = LessonSlots(slots.Count > 0 ? slots.ConvertAll(s => s.Slot) : inherited);
		var gridIds = grid.Select(s => s.Id).ToHashSet();
		var removedIds = removed.Select(s => s.Id).ToHashSet();

		// Every schema that uses these time slots, now or after the save.
		var schemaIds = (await db.Schemas
			.Where(s => schemaId != null
				? s.Id == schemaId
				: !s.TimeSlots.Any() && (classId != null
					? s.ClassId == classId
					: !db.TimeSlots.Any(t => t.ClassId == s.ClassId && t.SchemaId == null)))
			.Select(s => s.Id)
			.ToListAsync(cancellationToken)).ToHashSet();
		var lessons = await db.SchemaSlots
			.Include(l => l.TimeSlot)
			.Where(l => schemaIds.Contains(l.SchemaId) || removedIds.Contains(l.TimeSlotId))
			.ToListAsync(cancellationToken);

		var taken = lessons.Where(l => gridIds.Contains(l.TimeSlotId)).Select(l => (l.SchemaId, l.Weekday, l.TimeSlotId)).ToHashSet();
		var moved = new List<(SchemaSlot Lesson, Guid TimeSlotId)>();
		var lost = new List<SchemaSlot>();

		// The lessons the user sees go first, so one that was already outside the grid can't take their cell.
		foreach (var lesson in lessons.Where(l => !gridIds.Contains(l.TimeSlotId)).OrderByDescending(l => shownBefore.Contains(l.TimeSlotId)))
		{
			var match = schemaIds.Contains(lesson.SchemaId)
				? grid.Find(s => s.StartTime == lesson.TimeSlot.StartTime
					&& s.EndTime == lesson.TimeSlot.EndTime
					&& !taken.Contains((lesson.SchemaId, lesson.Weekday, s.Id)))
				: null;
			if (match is not null)
			{
				taken.Add((lesson.SchemaId, lesson.Weekday, match.Id));
				moved.Add((lesson, match.Id));
			}
			else if (shownBefore.Contains(lesson.TimeSlotId) || removedIds.Contains(lesson.TimeSlotId))
			{
				lost.Add(lesson);
			}
		}

		return new Replacement(slots, removed, moved, lost);
	}

	private void Apply(Replacement replacement)
	{
		foreach (var (slot, values) in replacement.Slots)
		{
			slot.SortOrder = values.SortOrder;
			slot.Label = values.Label;
			if (db.Entry(slot).State == EntityState.Detached)
			{
				db.TimeSlots.Add(slot);
			}
		}

		foreach (var (lesson, timeSlotId) in replacement.Moved)
		{
			lesson.TimeSlotId = timeSlotId;
		}

		db.SchemaSlots.RemoveRange(replacement.Lost);
		// Removing a time slot also removes the lessons EF still knows it by, so the moves must be seen first.
		db.ChangeTracker.DetectChanges();
		db.TimeSlots.RemoveRange(replacement.Removed);
	}

	private async Task BackUpAsync(TimeSlotTemplate template, CancellationToken cancellationToken)
	{
		var timeSlots = await db.TimeSlots
			.AsNoTracking()
			.Where(s => s.ClassId == null || s.SchemaId != null)
			.Select(s => new BackupTimeSlot(s.Id, s.ClassId, s.SchemaId, s.SortOrder, s.StartTime, s.EndTime, s.Label, s.IsBreak))
			.ToListAsync(cancellationToken);
		var lessons = await db.SchemaSlots
			.AsNoTracking()
			.Select(s => new BackupSchemaSlot(s.Id, s.SchemaId, s.TimeSlotId, s.Weekday, s.CourseId, s.RoomId, s.ExternalKey,
				s.Staff.OrderBy(t => t.Position).Select(t => t.StaffId).ToList(), null, null))
			.ToListAsync(cancellationToken);

		var backup = new Backup(
			new BackupTemplate(
				template.LessonDurationMinutes, template.DayStartTime, template.DayEndTime, template.ActiveDays,
				template.Breaks.Select(b => new BackupBreak(b.Id, b.StartTime, b.DurationMinutes)).ToList()),
			timeSlots.Where(s => s.SchemaId is null).ToList(),
			timeSlots.Where(s => s.SchemaId is not null).ToList(),
			lessons);

		using var stream = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(backup));
		await storage.UploadAsync(BackupKey, "application/json", stream, cancellationToken);
	}

	/// <summary>Makes the rows equal to the wanted ones: updates those that exist, adds the missing, removes the rest.</summary>
	private void Sync<T>(Dictionary<Guid, T> existing, Dictionary<Guid, T> wanted) where T : class
	{
		foreach (var (id, row) in wanted)
		{
			if (existing.TryGetValue(id, out var current))
			{
				db.Entry(current).CurrentValues.SetValues(row);
			}
			else
			{
				db.Add(row);
			}
		}

		db.RemoveRange(existing.Where(e => !wanted.ContainsKey(e.Key)).Select(e => e.Value));
	}

	private void ReplaceBreaks(TimeSlotTemplate template, IEnumerable<BackupBreak> breaks)
	{
		// Removed and added separately: through the collection, EF tracks the deletes twice and throws a concurrency exception.
		db.TimeSlotTemplateBreaks.RemoveRange(template.Breaks.ToList());
		template.Breaks.Clear();
		db.TimeSlotTemplateBreaks.AddRange(breaks.Select(b => new TimeSlotTemplateBreak
		{
			Id = b.Id,
			TenantId = tenant.TenantId,
			TimeSlotTemplateId = template.Id,
			StartTime = b.StartTime,
			DurationMinutes = b.DurationMinutes,
		}).ToList());
	}

	private TimeSlot Create(Guid? classId, Guid? schemaId, UpsertTimeSlotRequest values) => new()
	{
		Id = Guid.NewGuid(),
		TenantId = tenant.TenantId,
		ClassId = classId,
		SchemaId = schemaId,
		SortOrder = values.SortOrder,
		StartTime = values.StartTime,
		EndTime = values.EndTime,
		Label = values.Label,
		IsBreak = values.IsBreak,
	};

	/// <summary>
	/// Returns an error message if any break starts in the middle of a lesson.
	/// Walks the day, since earlier breaks move the lessons after them.
	/// </summary>
	private static string? FindBreakError(UpsertTimeSlotTemplateRequest req)
	{
		var sortedBreaks = req.Breaks.OrderBy(b => b.StartTime).ToList();

		foreach (var @break in sortedBreaks)
		{
			if (@break.StartTime < req.DayStartTime)
			{
				return $"Pausen kl. {@break.StartTime:HH\\:mm} starter før skoledagen.";
			}

			var cursor = req.DayStartTime;
			var moduleNumber = 1;
			while (cursor < @break.StartTime)
			{
				var prevBreak = sortedBreaks.FirstOrDefault(pb => pb.StartTime == cursor && pb != @break);
				if (prevBreak is not null)
				{
					cursor = cursor.AddMinutes(prevBreak.DurationMinutes);
					continue;
				}

				var nextBoundary = cursor.AddMinutes(req.LessonDurationMinutes);
				if (nextBoundary > @break.StartTime)
				{
					return $"Pausen kl. {@break.StartTime:HH\\:mm} falder midt i modul {moduleNumber} ({cursor:HH\\:mm}–{nextBoundary:HH\\:mm}). Pauser skal starte præcis ved en lektionsovergang.";
				}

				cursor = nextBoundary;
				if (cursor < @break.StartTime)
				{
					moduleNumber++;
				}
			}
		}

		return null;
	}

	private static List<UpsertTimeSlotRequest> GenerateSlots(UpsertTimeSlotTemplateRequest req)
	{
		var slots = new List<UpsertTimeSlotRequest>();
		var current = req.DayStartTime;

		while (current < req.DayEndTime)
		{
			var breakHere = req.Breaks.FirstOrDefault(b => b.StartTime == current);
			var end = current.AddMinutes(breakHere?.DurationMinutes ?? req.LessonDurationMinutes);
			if (breakHere is null && end > req.DayEndTime)
			{
				break;
			}

			slots.Add(new UpsertTimeSlotRequest(slots.Count + 1, current, end, breakHere is null ? null : "Pause", breakHere is not null));
			current = end;
		}

		return slots;
	}

	private static List<TimeSlot> LessonSlots(IEnumerable<TimeSlot> slots) => slots.Where(s => !s.IsBreak).ToList();

	private static TimeSlotDto ToDto(TimeSlot s) => new(s.Id, s.ClassId, s.SortOrder, s.StartTime, s.EndTime, s.Label, s.IsBreak);

	private static TimeSlotTemplateDto ToDto(TimeSlotTemplate t) => new(
		t.Id, t.LessonDurationMinutes, t.DayStartTime, t.DayEndTime, t.ActiveDays,
		t.Breaks.OrderBy(b => b.StartTime).Select(b => new TimeSlotTemplateBreakDto(b.Id, b.StartTime, b.DurationMinutes)).ToList());
}
