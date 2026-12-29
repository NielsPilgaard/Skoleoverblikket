using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Skoleoverblikket.Api.Controllers;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Models;
using static Skoleoverblikket.Api.Controllers.SchedulesController;

namespace Skoleoverblikket.Api.Services;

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
			? await ActiveSlotsAsync(s => s.TeacherId == staffId || s.AideId == staffId, cancellationToken)
			: null;

	/// <summary>Null when the lokale does not exist.</summary>
	public async Task<List<ScheduleSlotDto>?> GetRoomScheduleAsync(Guid roomId, CancellationToken cancellationToken) =>
		await db.Rooms.AnyAsync(r => r.Id == roomId, cancellationToken)
			? await ActiveSlotsAsync(s => s.RoomId == roomId, cancellationToken)
			: null;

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
				s.Teacher.Name))
			.ToListAsync(cancellationToken);
	}
}
