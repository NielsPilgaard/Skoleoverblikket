using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Tenancy;

namespace Skoleoverblikket.Api.Services;

/// <param name="ActiveToday">The skema the class follows today, see <see cref="ActiveSchemas"/>.</param>
public record SchemaDto(Guid Id, Guid ClassId, string Name, DateOnly? StartDate, DateOnly? EndDate, bool ActiveToday);

public record SetDateRangeRequest(DateOnly? StartDate, DateOnly? EndDate);

public record CreateSchemaRequest([Required][MinLength(1)] string Name, Guid? CopyTimeSlotsFromSchemaId = null);

public record CopySchemaRequest([Required][MinLength(1)] string Name, DateOnly? StartDate = null, DateOnly? EndDate = null);

public record RenameSchemaRequest([Required][MinLength(1)] string Name);

/// <summary>One of a lektion's extra lærere.</summary>
public record LessonTeacherDto(Guid Id, string Name);

public record SchemaSlotDto(
	Guid Id,
	Guid TimeSlotId,
	DayOfWeek Weekday,
	Guid CourseId,
	string CourseName,
	Guid TeacherId,
	string TeacherName,
	Guid? RoomId,
	string? RoomName,
	Guid? AideId,
	string? AideName,
	IReadOnlyList<LessonTeacherDto> ExtraTeachers);

public record SlotsAndConflictsDto(IReadOnlyList<SchemaSlotDto> Slots, IReadOnlyList<ConflictInfo> Conflicts);

/// <param name="RemovedSubstitutes">Vikarer from today on who were booked for the old time.</param>
public record MovedSlotDto(
	IReadOnlyList<SchemaSlotDto> Slots, IReadOnlyList<ConflictInfo> Conflicts, IReadOnlyList<RemovedSubstituteDto> RemovedSubstitutes);

/// <param name="ExtraTeacherIds">The lærere besides the main one. Left out means none.</param>
// A weekday left out of the request binds to Sunday, which the range rejects.
public record UpsertSlotRequest(
	[Required] Guid TimeSlotId,
	[Range((int)DayOfWeek.Monday, (int)DayOfWeek.Friday, ErrorMessage = "Vælg en dag fra mandag til fredag.")] DayOfWeek Weekday,
	[Required] Guid CourseId,
	[Required] Guid TeacherId,
	Guid? RoomId,
	Guid? AideId,
	[MaxLength(20)] IReadOnlyList<Guid>? ExtraTeacherIds = null);

public record MoveSlotRequest(
	[Required] Guid TimeSlotId,
	[Range((int)DayOfWeek.Monday, (int)DayOfWeek.Friday, ErrorMessage = "Vælg en dag fra mandag til fredag.")] DayOfWeek Weekday);

/// <summary>One lektion of an import. With <paramref name="ExistingSlotId"/> it is one the klasse already has, perhaps at a new time.</summary>
public sealed record SchemaImportLesson(
	Guid? ExistingSlotId, DayOfWeek Weekday, Guid TimeSlotId, Guid CourseId, Guid TeacherId, Guid? RoomId, Guid? AideId, string? ExternalKey,
	IReadOnlyList<Guid> ExtraTeacherIds);

/// <param name="CurrentSchemaId">The skema the lektioner are compared with. Null when the klasse has none.</param>
/// <param name="InPlace">Changes that skema. Otherwise a new one takes over from <paramref name="StartDate"/>.</param>
/// <param name="Lessons">All of the klasse's lektioner. Those the skema has beyond these are removed.</param>
public sealed record SchemaImport(
	Guid ClassId, Guid? CurrentSchemaId, bool InPlace, DateOnly StartDate, string NewName, IReadOnlyList<SchemaImportLesson> Lessons);

/// <summary>
/// The only writer of <see cref="Schema"/> and its lektioner (<see cref="SchemaSlot"/>), apart from
/// <see cref="TimeSlotService"/> moving lektioner along with a new lektionsstruktur.
/// A lektion may only use a time slot its skema uses.
/// </summary>
public sealed class SchemaService(
	AppDbContext db,
	ITenantContext tenant,
	TimeSlotService timeSlots,
	ConflictDetectionService conflicts,
	SubstituteService substitutes,
	WeekPlanService weekPlans)
{
	public enum DateRangeStatus { Ok, NotFound, StartAfterEnd }

	public enum SaveSlotStatus { Ok, NotFound, InvalidTimeSlot, UnknownStaff }

	/// <summary>Newest first.</summary>
	public async Task<List<SchemaDto>> GetForClassAsync(Guid classId, CancellationToken cancellationToken)
	{
		var activeId = await ActiveSchemas.ForClassOnAsync(db, classId, SchoolDayCalendar.Today(), cancellationToken);
		return await db.Schemas
			.AsNoTracking()
			.Where(s => s.ClassId == classId)
			.OrderByDescending(s => s.CreatedAt)
			.Select(s => new SchemaDto(s.Id, s.ClassId, s.Name, s.StartDate, s.EndDate, s.Id == activeId))
			.ToListAsync(cancellationToken);
	}

	public async Task<SchemaDto?> GetAsync(Guid classId, Guid schemaId, CancellationToken cancellationToken)
	{
		var activeId = await ActiveSchemas.ForClassOnAsync(db, classId, SchoolDayCalendar.Today(), cancellationToken);
		return await db.Schemas
			.AsNoTracking()
			.Where(s => s.Id == schemaId && s.ClassId == classId)
			.Select(s => new SchemaDto(s.Id, s.ClassId, s.Name, s.StartDate, s.EndDate, s.Id == activeId))
			.FirstOrDefaultAsync(cancellationToken);
	}

	/// <summary>Null when the class has no such schema.</summary>
	public async Task<SlotsAndConflictsDto?> GetSlotsAndConflictsAsync(
		Guid classId, Guid schemaId, CancellationToken cancellationToken) =>
		await ExistsAsync(classId, schemaId, cancellationToken)
			? new SlotsAndConflictsDto(
				await ReadSlotsAsync(schemaId, cancellationToken), await conflicts.DetectAsync(schemaId, cancellationToken))
			: null;

	/// <summary>Null when the class has no such schema.</summary>
	public async Task<IReadOnlyList<SchemaSlotDto>?> GetSlotsAsync(Guid classId, Guid schemaId, CancellationToken cancellationToken) =>
		await ExistsAsync(classId, schemaId, cancellationToken) ? await ReadSlotsAsync(schemaId, cancellationToken) : null;

	/// <summary>Null when the class has no such schema.</summary>
	public async Task<IReadOnlyList<ConflictInfo>?> GetConflictsAsync(
		Guid classId, Guid schemaId, CancellationToken cancellationToken) =>
		await ExistsAsync(classId, schemaId, cancellationToken) ? await conflicts.DetectAsync(schemaId, cancellationToken) : null;

	/// <summary>Puts a lektion in a cell of the grid, or changes the one already there.</summary>
	public async Task<SaveSlotStatus> UpsertSlotAsync(
		Guid classId, Guid schemaId, UpsertSlotRequest req, CancellationToken cancellationToken)
	{
		await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
		if (!await LockAsync(classId, schemaId, cancellationToken))
		{
			return SaveSlotStatus.NotFound;
		}

		if (!(await GetLessonTimeSlotIdsAsync(classId, schemaId, cancellationToken)).Contains(req.TimeSlotId))
		{
			return SaveSlotStatus.InvalidTimeSlot;
		}

		// The query filter scopes this to the tenant; the foreign keys alone would accept another school's staff.
		var staffIds = new[] { req.TeacherId, req.AideId }.OfType<Guid>().Concat(req.ExtraTeacherIds ?? []).Distinct().ToList();
		if (await db.Staff.CountAsync(s => staffIds.Contains(s.Id), cancellationToken) != staffIds.Count)
		{
			return SaveSlotStatus.UnknownStaff;
		}

		var slot = await FindSlotAsync(schemaId, req.TimeSlotId, req.Weekday, cancellationToken);
		if (slot is null)
		{
			slot = new SchemaSlot
			{
				Id = Guid.NewGuid(),
				TenantId = tenant.TenantId,
				SchemaId = schemaId,
				TimeSlotId = req.TimeSlotId,
				Weekday = req.Weekday,
			};
			db.SchemaSlots.Add(slot);
		}

		await db.Entry(slot).Collection(s => s.ExtraTeachers).LoadAsync(cancellationToken);
		var before = LessonSeats.Of(slot);
		slot.CourseId = req.CourseId;
		slot.TeacherId = req.TeacherId;
		slot.RoomId = req.RoomId;
		slot.AideId = req.AideId;
		SetExtraTeachers(slot, req.ExtraTeacherIds ?? []);
		await db.SaveChangesAsync(cancellationToken);
		await substitutes.FollowStaffAsync(new Dictionary<Guid, LessonSeats> { [slot.Id] = before }, cancellationToken);
		await transaction.CommitAsync(cancellationToken);
		return SaveSlotStatus.Ok;
	}

	/// <summary>
	/// Moves a lektion to another cell. A lektion already there takes its old cell. Both keep their id, so what the
	/// ugeplan says about them follows. Their vikarer don't: they were booked for the old time, and are returned.
	/// </summary>
	public async Task<(SaveSlotStatus Status, IReadOnlyList<RemovedSubstituteDto> RemovedSubstitutes)> MoveSlotAsync(
		Guid classId, Guid schemaId, Guid slotId, MoveSlotRequest req, CancellationToken cancellationToken)
	{
		await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
		if (!await LockAsync(classId, schemaId, cancellationToken)
			|| await db.SchemaSlots.FirstOrDefaultAsync(s => s.Id == slotId && s.SchemaId == schemaId, cancellationToken) is not { } slot)
		{
			return (SaveSlotStatus.NotFound, []);
		}

		var other = await FindSlotAsync(schemaId, req.TimeSlotId, req.Weekday, cancellationToken);
		if (other == slot)
		{
			return (SaveSlotStatus.Ok, []);
		}

		var allowed = await GetLessonTimeSlotIdsAsync(classId, schemaId, cancellationToken);
		if (!allowed.Contains(req.TimeSlotId) || (other is not null && !allowed.Contains(slot.TimeSlotId)))
		{
			return (SaveSlotStatus.InvalidTimeSlot, []);
		}

		// Before the move, while the lektioner still have the day the vikarer were booked for.
		var removed = await substitutes.ClearFromThisWeekAsync(other is null ? [slot.Id] : [slot.Id, other.Id], cancellationToken);

		if (other is not null)
		{
			(other.TimeSlotId, other.Weekday) = (slot.TimeSlotId, slot.Weekday);
		}

		(slot.TimeSlotId, slot.Weekday) = (req.TimeSlotId, req.Weekday);
		await db.SaveChangesAsync(cancellationToken);
		await transaction.CommitAsync(cancellationToken);
		return (SaveSlotStatus.Ok, removed);
	}

	/// <summary>False when the class has no such schema or the cell is empty.</summary>
	public async Task<bool> DeleteSlotAsync(
		Guid classId, Guid schemaId, Guid timeSlotId, DayOfWeek weekday, CancellationToken cancellationToken)
	{
		if (!await ExistsAsync(classId, schemaId, cancellationToken)
			|| await FindSlotAsync(schemaId, timeSlotId, weekday, cancellationToken) is not { } slot)
		{
			return false;
		}

		db.SchemaSlots.Remove(slot);
		await db.SaveChangesAsync(cancellationToken);
		return true;
	}

	/// <summary>Null when the class doesn't exist.</summary>
	public async Task<SchemaDto?> CreateAsync(Guid classId, CreateSchemaRequest req, CancellationToken cancellationToken)
	{
		if (!await db.Classes.AnyAsync(c => c.Id == classId, cancellationToken))
		{
			return null;
		}

		var schema = Add(classId, req.Name);
		if (req.CopyTimeSlotsFromSchemaId is { } sourceId)
		{
			timeSlots.AddCopies(schema, await db.TimeSlots.AsNoTracking().Where(s => s.SchemaId == sourceId).ToListAsync(cancellationToken));
		}

		await db.SaveChangesAsync(cancellationToken);
		return await ToDtoAsync(schema, cancellationToken);
	}

	/// <summary>
	/// Copies a skema and its lektioner to a class, the same or another, for the period given. The copy gets its
	/// own time slots unless the class already uses the same ones.
	/// </summary>
	public async Task<(DateRangeStatus Status, SchemaDto? Schema)> CopyAsync(
		Guid classId, Guid schemaId, Guid targetClassId, CopySchemaRequest req, CancellationToken cancellationToken)
	{
		if (req.StartDate > req.EndDate)
		{
			return (DateRangeStatus.StartAfterEnd, null);
		}

		var source = await db.Schemas
			.AsNoTracking()
			.Include(s => s.Slots).ThenInclude(s => s.ExtraTeachers)
			.FirstOrDefaultAsync(s => s.Id == schemaId && s.ClassId == classId, cancellationToken);
		if (source is null || !await db.Classes.AnyAsync(c => c.Id == targetClassId, cancellationToken))
		{
			return (DateRangeStatus.NotFound, null);
		}

		var copy = Add(targetClassId, req.Name);
		copy.StartDate = req.StartDate;
		copy.EndDate = req.EndDate;

		var sourceTimeSlots = await timeSlots.GetUsedAsync(classId, schemaId, cancellationToken);
		var inherited = await timeSlots.GetUsedAsync(targetClassId, null, cancellationToken);
		var newIds = inherited.Select(s => s.Id).ToHashSet().SetEquals(sourceTimeSlots.Select(s => s.Id))
			? sourceTimeSlots.ToDictionary(s => s.Id, s => s.Id)
			: timeSlots.AddCopies(copy, sourceTimeSlots);

		foreach (var slot in source.Slots)
		{
			// Not in the source's own grid either, so there is no cell to copy it to.
			if (!newIds.TryGetValue(slot.TimeSlotId, out var timeSlotId))
			{
				continue;
			}

			AddSlot(copy.Id, new SchemaImportLesson(
				null, slot.Weekday, timeSlotId, slot.CourseId, slot.TeacherId, slot.RoomId, slot.AideId, slot.ExternalKey,
				[.. slot.ExtraTeachers.Select(t => t.StaffId)]));
		}

		await db.SaveChangesAsync(cancellationToken);
		return (DateRangeStatus.Ok, await ToDtoAsync(copy, cancellationToken));
	}

	/// <summary>
	/// Gives a klasse the lektioner of a whole-school import, in its skema or in a new one. A lektion that stays keeps
	/// what the ugeplan says about it, and one that gets a new time loses its vikarer, as in <see cref="MoveSlotAsync"/>.
	/// The caller holds the transaction, one for the whole school.
	/// </summary>
	public async Task ImportAsync(SchemaImport import, CancellationToken cancellationToken)
	{
		if (import.CurrentSchemaId is { } schemaId)
		{
			await LockAsync(import.ClassId, schemaId, cancellationToken);
		}

		var current = await db.Schemas
			.Include(s => s.Slots).ThenInclude(s => s.ExtraTeachers)
			.Include(s => s.TimeSlots)
			.FirstOrDefaultAsync(s => s.Id == import.CurrentSchemaId, cancellationToken);
		var existing = current?.Slots.ToDictionary(s => s.Id) ?? [];
		var moved = import.Lessons
			.Where(l => l.ExistingSlotId is { } id && (existing[id].Weekday, existing[id].TimeSlotId) != (l.Weekday, l.TimeSlotId))
			.Select(l => l.ExistingSlotId!.Value)
			.ToList();

		if (import.InPlace && current is not null)
		{
			// Before the move, while the lektioner still have the day the vikarer were booked for.
			await substitutes.ClearFromThisWeekAsync(moved, cancellationToken);
			var kept = import.Lessons.Select(l => l.ExistingSlotId).OfType<Guid>().ToDictionary(id => id, id => LessonSeats.Of(existing[id]));
			db.SchemaSlots.RemoveRange(existing.Values.Where(s => !kept.ContainsKey(s.Id)));
			foreach (var lesson in import.Lessons)
			{
				if (lesson.ExistingSlotId is { } id)
				{
					Set(existing[id], lesson);
				}
				else
				{
					AddSlot(current.Id, lesson);
				}
			}

			await db.SaveChangesAsync(cancellationToken);
			await substitutes.FollowStaffAsync(kept, cancellationToken);
			return;
		}

		var schema = Add(import.ClassId, import.NewName);
		schema.StartDate = import.StartDate;
		var newTimeSlotIds = new Dictionary<Guid, Guid>();
		if (current is not null)
		{
			// Takes over for the rest of the period.
			schema.EndDate = current.EndDate;
			current.EndDate = import.StartDate.AddDays(-1);
			newTimeSlotIds = timeSlots.AddCopies(schema, [.. current.TimeSlots]);
		}

		var newIdByOldId = new Dictionary<Guid, Guid>();
		foreach (var lesson in import.Lessons)
		{
			var slot = AddSlot(schema.Id, lesson with { TimeSlotId = newTimeSlotIds.GetValueOrDefault(lesson.TimeSlotId, lesson.TimeSlotId) });
			if (lesson.ExistingSlotId is { } id)
			{
				newIdByOldId.Add(id, slot.Id);
			}
		}

		await substitutes.ClearFromAsync(moved, import.StartDate, cancellationToken);
		await weekPlans.MoveToNewLessonsAsync(newIdByOldId, import.StartDate, cancellationToken);
		await db.SaveChangesAsync(cancellationToken);
		await substitutes.FollowStaffAsync(newIdByOldId.ToDictionary(n => n.Value, n => LessonSeats.Of(existing[n.Key])), cancellationToken);
	}

	public async Task<(DateRangeStatus Status, SchemaDto? Schema)> SetDateRangeAsync(
		Guid classId, Guid schemaId, SetDateRangeRequest req, CancellationToken cancellationToken)
	{
		var schema = await FindAsync(classId, schemaId, cancellationToken);
		if (schema is null)
		{
			return (DateRangeStatus.NotFound, null);
		}

		if (req.StartDate > req.EndDate)
		{
			return (DateRangeStatus.StartAfterEnd, null);
		}

		schema.StartDate = req.StartDate;
		schema.EndDate = req.EndDate;
		await db.SaveChangesAsync(cancellationToken);
		return (DateRangeStatus.Ok, await ToDtoAsync(schema, cancellationToken));
	}

	public async Task<SchemaDto?> RenameAsync(
		Guid classId, Guid schemaId, RenameSchemaRequest req, CancellationToken cancellationToken)
	{
		var schema = await FindAsync(classId, schemaId, cancellationToken);
		if (schema is null)
		{
			return null;
		}

		schema.Name = req.Name;
		await db.SaveChangesAsync(cancellationToken);
		return await ToDtoAsync(schema, cancellationToken);
	}

	/// <summary>The database deletes its lektioner and own time slots with it.</summary>
	public async Task<bool> DeleteAsync(Guid classId, Guid schemaId, CancellationToken cancellationToken)
	{
		var schema = await FindAsync(classId, schemaId, cancellationToken);
		if (schema is null)
		{
			return false;
		}

		db.Schemas.Remove(schema);
		await db.SaveChangesAsync(cancellationToken);
		return true;
	}

	private Task<bool> ExistsAsync(Guid classId, Guid schemaId, CancellationToken cancellationToken) =>
		db.Schemas.AnyAsync(s => s.Id == schemaId && s.ClassId == classId, cancellationToken);

	/// <summary>
	/// Holds every skema of the school and its lektioner until the transaction ends: nobody can change them, or write
	/// in the ugeplan for a lektion that has nothing yet, while an import works out what to delete.
	/// </summary>
	public async Task LockAllAsync(CancellationToken cancellationToken)
	{
		await db.Database.ExecuteSqlAsync(
			$"SELECT 1 FROM \"Schemas\" WHERE \"TenantId\" = {tenant.TenantId} ORDER BY \"Id\" FOR NO KEY UPDATE", cancellationToken);
		await db.Database.ExecuteSqlAsync(
			$"SELECT 1 FROM \"SchemaSlots\" WHERE \"TenantId\" = {tenant.TenantId} ORDER BY \"Id\" FOR UPDATE", cancellationToken);
	}

	/// <summary>
	/// Holds the schema until the transaction ends, so two people can't put a lektion in the same cell at once.
	/// One of them would be hidden. False when the class has no such schema.
	/// </summary>
	private async Task<bool> LockAsync(Guid classId, Guid schemaId, CancellationToken cancellationToken) =>
		await db.Schemas
			.FromSqlInterpolated($"SELECT * FROM \"Schemas\" WHERE \"Id\" = {schemaId} FOR NO KEY UPDATE")
			.AsNoTracking()
			.FirstOrDefaultAsync(s => s.ClassId == classId, cancellationToken) is not null;

	/// <summary>The time slots a lektion in the schema may use: the ones in its grid, without breaks.</summary>
	private async Task<HashSet<Guid>> GetLessonTimeSlotIdsAsync(Guid classId, Guid schemaId, CancellationToken cancellationToken) =>
		(await timeSlots.GetUsedAsync(classId, schemaId, cancellationToken)).Where(s => !s.IsBreak).Select(s => s.Id).ToHashSet();

	private Task<SchemaSlot?> FindSlotAsync(
		Guid schemaId, Guid timeSlotId, DayOfWeek weekday, CancellationToken cancellationToken) =>
		db.SchemaSlots.FirstOrDefaultAsync(
			s => s.SchemaId == schemaId && s.TimeSlotId == timeSlotId && s.Weekday == weekday, cancellationToken);

	private Task<List<SchemaSlotDto>> ReadSlotsAsync(Guid schemaId, CancellationToken cancellationToken) =>
		db.SchemaSlots
			.AsNoTracking()
			.Where(s => s.SchemaId == schemaId)
			.Select(s => new SchemaSlotDto(
				s.Id,
				s.TimeSlotId,
				s.Weekday,
				s.CourseId,
				s.Course.Name,
				s.TeacherId,
				s.Teacher.Name,
				s.RoomId,
				s.Room != null ? s.Room.Name : null,
				s.AideId,
				s.Aide != null ? s.Aide.Name : null,
				s.ExtraTeachers.OrderBy(t => t.Staff.Name).Select(t => new LessonTeacherDto(t.StaffId, t.Staff.Name)).ToList()))
			.ToListAsync(cancellationToken);

	private Task<Schema?> FindAsync(Guid classId, Guid schemaId, CancellationToken cancellationToken) =>
		db.Schemas.FirstOrDefaultAsync(s => s.Id == schemaId && s.ClassId == classId, cancellationToken);

	private Schema Add(Guid classId, string name)
	{
		var schema = new Schema { Id = Guid.NewGuid(), TenantId = tenant.TenantId, ClassId = classId, Name = name };
		db.Schemas.Add(schema);
		return schema;
	}

	private SchemaSlot AddSlot(Guid schemaId, SchemaImportLesson lesson)
	{
		var slot = new SchemaSlot { Id = Guid.NewGuid(), TenantId = tenant.TenantId, SchemaId = schemaId };
		Set(slot, lesson);
		db.SchemaSlots.Add(slot);
		return slot;
	}

	private void Set(SchemaSlot slot, SchemaImportLesson lesson)
	{
		slot.Weekday = lesson.Weekday;
		slot.TimeSlotId = lesson.TimeSlotId;
		slot.CourseId = lesson.CourseId;
		slot.TeacherId = lesson.TeacherId;
		slot.RoomId = lesson.RoomId;
		slot.AideId = lesson.AideId;
		slot.ExternalKey = lesson.ExternalKey ?? slot.ExternalKey;
		SetExtraTeachers(slot, lesson.ExtraTeacherIds);
	}

	/// <summary>The slot's own must be loaded. Someone already on the lektion as lærer or pædagog counts once.</summary>
	private void SetExtraTeachers(SchemaSlot slot, IEnumerable<Guid> staffIds)
	{
		var wanted = staffIds.Where(id => id != slot.TeacherId && id != slot.AideId).ToHashSet();
		// Remove is true for one that stays, which leaves only the new ones.
		db.SchemaSlotTeachers.RemoveRange(slot.ExtraTeachers.Where(t => !wanted.Remove(t.StaffId)).ToList());
		db.SchemaSlotTeachers.AddRange(wanted.Select(id =>
			new SchemaSlotTeacher { TenantId = tenant.TenantId, SchemaSlotId = slot.Id, StaffId = id }));
	}

	private async Task<SchemaDto> ToDtoAsync(Schema s, CancellationToken cancellationToken) =>
		new(s.Id, s.ClassId, s.Name, s.StartDate, s.EndDate,
			await ActiveSchemas.ForClassOnAsync(db, s.ClassId, SchoolDayCalendar.Today(), cancellationToken) == s.Id);
}
