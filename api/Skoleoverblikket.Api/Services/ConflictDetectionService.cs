using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Models;

namespace Skoleoverblikket.Api.Services;

public enum ConflictType
{
	TeacherDoubleBooked,
	RoomDoubleBooked,
	AideDoubleBooked,
	SubstituteDoubleBooked
}

public record ConflictInfo(
	ConflictType Type,
	Guid SlotAId,
	Guid SlotBId,
	Guid ResourceId, // TeacherId / RoomId / AideId
	string ResourceName,
	DayOfWeek Weekday,
	TimeOnly StartTime,
	TimeOnly EndTime,
	string SlotACourseName,
	string SlotBCourseName,
	string SlotAClassName,
	string SlotBClassName);

/// <summary>A lektion as the conflict check sees it, saved or not.</summary>
public sealed record ConflictLesson(
	Guid Id, DayOfWeek Weekday, TimeOnly StartTime, TimeOnly EndTime,
	Guid TeacherId, string TeacherName, Guid? RoomId, string? RoomName, Guid? AideId, string? AideName,
	string CourseName, string ClassName, IReadOnlyList<LessonTeacherDto> ExtraTeachers)
{
	/// <summary>All its lærere, the main one first.</summary>
	public IEnumerable<LessonTeacherDto> Teachers => ExtraTeachers.Prepend(new LessonTeacherDto(TeacherId, TeacherName));
}

public sealed class ConflictDetectionService(AppDbContext db)
{
	/// <summary>
	/// Every double-booked teacher, room or aide in the schema: two lektioner on the same weekday that overlap in
	/// clock time. Compares with the skemaer of other classes that run in the same period, not with those running
	/// today, so next year can be planned. The class's other skemaer don't count: they are drafts or versions, and
	/// the class only follows one at a time.
	/// </summary>
	public async Task<IReadOnlyList<ConflictInfo>> DetectAsync(Guid schemaId, CancellationToken cancellationToken = default)
	{
		var schema = await db.Schemas
			.AsNoTracking()
			.Where(s => s.Id == schemaId)
			.Select(s => new { s.ClassId, s.StartDate, s.EndDate })
			.FirstOrDefaultAsync(cancellationToken);
		if (schema is null)
		{
			return [];
		}

		var own = await db.SchemaSlots
			.AsNoTracking()
			.Where(s => s.SchemaId == schemaId)
			.Select(ToLesson)
			.ToListAsync(cancellationToken);
		if (own.Count == 0)
		{
			return [];
		}

		var weekdays = own.Select(l => l.Weekday).Distinct().ToList();
		var teacherIds = own.SelectMany(l => l.Teachers).Select(t => t.Id).Distinct().ToList();
		var roomIds = own.Select(l => l.RoomId).OfType<Guid>().Distinct().ToList();
		var aideIds = own.Select(l => l.AideId).OfType<Guid>().Distinct().ToList();
		// Other classes' lektioner on days they follow that skema during this one's period.
		var inUse = (await ActiveSchemas.LoadAsync(db, cancellationToken)).Between(schema.StartDate, schema.EndDate);
		var others = await db.SchemaSlots
			.AsNoTracking()
			.Where(s => inUse.Contains(s.SchemaId)
					 && s.Schema.ClassId != schema.ClassId
					 && weekdays.Contains(s.Weekday)
					 && (teacherIds.Contains(s.TeacherId)
						 || s.ExtraTeachers.Any(t => teacherIds.Contains(t.StaffId))
						 || (s.RoomId != null && roomIds.Contains(s.RoomId.Value))
						 || (s.AideId != null && aideIds.Contains(s.AideId.Value))))
			.Select(ToLesson)
			.ToListAsync(cancellationToken);

		return Find(own, others);
	}

	/// <summary>
	/// The lektioner of every klasse but these, in skemaer followed on some day of the period. For comparing with
	/// lektioner that aren't saved yet. No end date is open-ended.
	/// </summary>
	public async Task<IReadOnlyList<ConflictLesson>> GetLessonsOfOthersAsync(
		IReadOnlyCollection<Guid> exceptClassIds, DateOnly from, DateOnly? to, CancellationToken cancellationToken)
	{
		var inUse = (await ActiveSchemas.LoadAsync(db, cancellationToken)).Between(from, to);
		return await db.SchemaSlots
			.AsNoTracking()
			.Where(s => inUse.Contains(s.SchemaId) && !exceptClassIds.Contains(s.Schema.ClassId))
			.Select(ToLesson)
			.ToListAsync(cancellationToken);
	}

	/// <summary>Double bookings among <paramref name="own"/>, and between them and <paramref name="others"/>.</summary>
	public static IReadOnlyList<ConflictInfo> Find(IReadOnlyList<ConflictLesson> own, IReadOnlyList<ConflictLesson> others)
	{
		var conflicts = new List<ConflictInfo>();
		for (var i = 0; i < own.Count; i++)
		{
			// Only the later ones of its own, so each pair is found once.
			conflicts.AddRange(FindBetween([own[i]], [.. own.Skip(i + 1), .. others]));
		}

		return conflicts;
	}

	/// <summary>Double bookings between the two lists, not those within one of them.</summary>
	public static IReadOnlyList<ConflictInfo> FindBetween(IReadOnlyList<ConflictLesson> own, IReadOnlyList<ConflictLesson> others)
	{
		var conflicts = new List<ConflictInfo>();
		foreach (var a in own)
		{
			foreach (var b in others)
			{
				if (a.Weekday != b.Weekday || a.StartTime >= b.EndTime || b.StartTime >= a.EndTime)
				{
					continue;
				}

				foreach (var teacher in a.Teachers.Where(t => b.Teachers.Any(other => other.Id == t.Id)))
				{
					conflicts.Add(Conflict(ConflictType.TeacherDoubleBooked, a, b, teacher.Id, teacher.Name));
				}

				if (a.RoomId is { } roomId && roomId == b.RoomId)
				{
					conflicts.Add(Conflict(ConflictType.RoomDoubleBooked, a, b, roomId, a.RoomName));
				}

				if (a.AideId is { } aideId && aideId == b.AideId)
				{
					conflicts.Add(Conflict(ConflictType.AideDoubleBooked, a, b, aideId, a.AideName));
				}
			}
		}

		return conflicts;
	}

	private static ConflictInfo Conflict(ConflictType type, ConflictLesson a, ConflictLesson b, Guid resourceId, string? resourceName) =>
		new(type, a.Id, b.Id, resourceId, resourceName ?? string.Empty, a.Weekday, a.StartTime, a.EndTime,
			a.CourseName, b.CourseName, a.ClassName, b.ClassName);

	private static readonly Expression<Func<SchemaSlot, ConflictLesson>> ToLesson = s => new ConflictLesson(
		s.Id, s.Weekday, s.TimeSlot.StartTime, s.TimeSlot.EndTime,
		s.TeacherId, s.Teacher.Name,
		s.RoomId, s.Room != null ? s.Room.Name : null,
		s.AideId, s.Aide != null ? s.Aide.Name : null,
		s.Course.Name, s.Schema.Class.Name,
		s.ExtraTeachers.Select(t => new LessonTeacherDto(t.StaffId, t.Staff.Name)).ToList());
}
