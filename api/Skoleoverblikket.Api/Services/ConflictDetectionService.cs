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
		var teacherIds = own.Select(l => l.TeacherId).Distinct().ToList();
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
						 || (s.RoomId != null && roomIds.Contains(s.RoomId.Value))
						 || (s.AideId != null && aideIds.Contains(s.AideId.Value))))
			.Select(ToLesson)
			.ToListAsync(cancellationToken);

		var conflicts = new List<ConflictInfo>();
		for (var i = 0; i < own.Count; i++)
		{
			var a = own[i];

			// Only the schema's later lektioner, so each pair is found once.
			foreach (var b in own.Skip(i + 1).Concat(others))
			{
				if (a.Weekday != b.Weekday || a.StartTime >= b.EndTime || b.StartTime >= a.EndTime)
				{
					continue;
				}

				if (a.TeacherId == b.TeacherId)
				{
					conflicts.Add(Conflict(ConflictType.TeacherDoubleBooked, a, b, a.TeacherId, a.TeacherName));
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

	private static ConflictInfo Conflict(ConflictType type, Lesson a, Lesson b, Guid resourceId, string? resourceName) =>
		new(type, a.Id, b.Id, resourceId, resourceName ?? string.Empty, a.Weekday, a.StartTime, a.EndTime,
			a.CourseName, b.CourseName, a.ClassName, b.ClassName);

	private static readonly Expression<Func<SchemaSlot, Lesson>> ToLesson = s => new Lesson(
		s.Id, s.Weekday, s.TimeSlot.StartTime, s.TimeSlot.EndTime,
		s.TeacherId, s.Teacher.Name,
		s.RoomId, s.Room != null ? s.Room.Name : null,
		s.AideId, s.Aide != null ? s.Aide.Name : null,
		s.Course.Name, s.Schema.Class.Name);

	private sealed record Lesson(
		Guid Id, DayOfWeek Weekday, TimeOnly StartTime, TimeOnly EndTime,
		Guid TeacherId, string TeacherName, Guid? RoomId, string? RoomName, Guid? AideId, string? AideName,
		string CourseName, string ClassName);
}
