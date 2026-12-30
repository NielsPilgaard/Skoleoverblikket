using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Skoleoverblikket.Api.Controllers;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Models;
using static Skoleoverblikket.Api.Controllers.SchedulesController;

namespace Skoleoverblikket.Api.Services;

public record HoursPerStaff(Guid StaffId, string StaffName, StaffRole Role, double Hours);

/// <summary>
/// Read-only weekly schedules (from the schemas running today) for a klasse, a staff member or a lokale.
/// The response record stays nested in <see cref="SchedulesController"/> so its OpenAPI schema name, and with it
/// the generated web client, is unchanged.
/// </summary>
public sealed class ScheduleService(AppDbContext db)
{
	/// <summary>Null when the klasse does not exist.</summary>
	public async Task<List<ScheduleSlotDto>?> GetClassScheduleAsync(Guid classId, CancellationToken cancellationToken) =>
		await db.Classes.AnyAsync(c => c.Id == classId, cancellationToken)
			? await ActiveSlotsAsync(s => s.Schema.ClassId == classId, cancellationToken)
			: null;

	/// <summary>Lektioner the staff member teaches or assists in. Null when the staff member does not exist.</summary>
	public async Task<List<ScheduleSlotDto>?> GetStaffScheduleAsync(Guid staffId, CancellationToken cancellationToken) =>
		await db.Staff.AnyAsync(s => s.Id == staffId, cancellationToken)
			? await ActiveSlotsAsync(LessonStaff.Includes(staffId), cancellationToken)
			: null;

	/// <summary>Null when the lokale does not exist.</summary>
	public async Task<List<ScheduleSlotDto>?> GetRoomScheduleAsync(Guid roomId, CancellationToken cancellationToken) =>
		await db.Rooms.AnyAsync(r => r.Id == roomId, cancellationToken)
			? await ActiveSlotsAsync(s => s.RoomId == roomId, cancellationToken)
			: null;

	/// <summary>
	/// Weekly hours for everyone on a lektion in the skemaer the classes follow today, by name. All of a lektion's
	/// lærere get its full length.
	/// </summary>
	public async Task<List<HoursPerStaff>> GetHoursPerStaffAsync(CancellationToken cancellationToken)
	{
		var inUse = await ActiveSchemas.InUseOnAsync(db, SchoolDayCalendar.Today(), cancellationToken);
		var lessons = await db.SchemaSlots
			.AsNoTracking()
			// An archived klasse keeps its skema, but nobody teaches it.
			.Where(s => inUse.Contains(s.SchemaId) && s.Schema.Class.ArchivedAt == null)
			.Select(s => new
			{
				s.TimeSlot.StartTime,
				s.TimeSlot.EndTime,
				s.TeacherId,
				s.AideId,
				Extra = s.ExtraTeachers.Select(t => t.StaffId).ToList(),
			})
			.ToListAsync(cancellationToken);
		var hoursById = lessons
			.SelectMany(l => l.Extra
				.Append(l.TeacherId)
				.Concat(l.AideId is { } aideId ? [aideId] : [])
				.Distinct()
				.Select(id => (StaffId: id, (l.EndTime - l.StartTime).TotalHours)))
			.GroupBy(l => l.StaffId, l => l.TotalHours)
			.ToDictionary(g => g.Key, g => Math.Round(g.Sum(), 2));
		var staff = await db.Staff
			.AsNoTracking()
			.Select(s => new { s.Id, s.Name, s.Role })
			.ToListAsync(cancellationToken);
		return staff
			.Where(s => hoursById.ContainsKey(s.Id))
			.Select(s => new HoursPerStaff(s.Id, s.Name, s.Role, hoursById[s.Id]))
			.OrderBy(h => h.StaffName)
			.ToList();
	}

	/// <summary>Slots matching <paramref name="filter"/> in the skemaer the classes follow today, ordered by weekday and time.</summary>
	private async Task<List<ScheduleSlotDto>> ActiveSlotsAsync(
		Expression<Func<SchemaSlot, bool>> filter, CancellationToken cancellationToken)
	{
		var inUse = await ActiveSchemas.InUseOnAsync(db, SchoolDayCalendar.Today(), cancellationToken);
		return await db.SchemaSlots
			.AsNoTracking()
			.Where(s => inUse.Contains(s.SchemaId))
			.Where(filter)
			.OrderBy(s => s.Weekday)
			.ThenBy(s => s.TimeSlot.SortOrder)
			.Select(s => new ScheduleSlotDto(
				s.Weekday,
				s.TimeSlot.StartTime.ToString("HH:mm"),
				s.TimeSlot.EndTime.ToString("HH:mm"),
				s.Course.Name,
				s.Course.Color,
				s.Schema.Class.Name,
				s.Schema.ClassId,
				s.SchemaId,
				s.RoomId,
				s.Room != null ? s.Room.Name : null,
				s.AideId,
				s.Aide != null ? s.Aide.Name : null,
				s.TeacherId,
				s.Teacher.Name,
				s.ExtraTeachers.OrderBy(t => t.Staff.Name).Select(t => new LessonTeacherDto(t.StaffId, t.Staff.Name)).ToList()))
			.ToListAsync(cancellationToken);
	}
}
