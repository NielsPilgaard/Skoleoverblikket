using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Skoleoverblikket.Api.Auth;
using Skoleoverblikket.Api.Services;

namespace Skoleoverblikket.Api.Controllers;

[ApiController]
[Route("api/v1")]
[Authorize]
public sealed class SchedulesController(ScheduleService schedules, IAuthorizationService authz) : ControllerBase
{
	public record ScheduleSlotDto(
		DayOfWeek Weekday,
		string StartTime,
		string EndTime,
		string CourseName,
		string? CourseColor,
		string ClassName,
		Guid ClassId,
		Guid SchemaId,
		Guid? RoomId,
		string? RoomName,
		Guid? AideId,
		string? AideName,
		Guid? TeacherId,
		string? TeacherName,
		IReadOnlyList<LessonTeacherDto> ExtraTeachers);

	/// <summary>
	/// Weekly schedule for a class from its active schema.
	/// </summary>
	[HttpGet("classes/{classId:guid}/schedule")]
	public async Task<ActionResult<List<ScheduleSlotDto>>> GetClassSchedule(Guid classId, CancellationToken cancellationToken)
	{
		if (User.IsInRole(Roles.Board)
			&& !(await authz.AuthorizeAsync(User, null, Policies.CanAccessTeacherData)).Succeeded)
		{
			return Forbid();
		}

		if (!(await authz.AuthorizeAsync(User, classId, Policies.ParentClassAccess)).Succeeded)
		{
			return Forbid();
		}

		var slots = await schedules.GetClassScheduleAsync(classId, cancellationToken);
		return slots is null ? NotFound() : Ok(slots);
	}

	/// <summary>
	/// Weekly schedule for a staff member (teacher or aide) across all active schemas.
	/// </summary>
	[HttpGet("staff/{staffId:guid}/schedule")]
	[Authorize(Roles = Roles.Staff)]
	public async Task<ActionResult<List<ScheduleSlotDto>>> GetStaffSchedule(Guid staffId, CancellationToken cancellationToken)
	{
		var slots = await schedules.GetStaffScheduleAsync(staffId, cancellationToken);
		return slots is null ? NotFound() : Ok(slots);
	}

	/// <summary>
	/// Weekly schedule for a room across all active schemas.
	/// </summary>
	[HttpGet("rooms/{roomId:guid}/schedule")]
	[Authorize(Roles = Roles.Staff)]
	public async Task<ActionResult<List<ScheduleSlotDto>>> GetRoomSchedule(Guid roomId, CancellationToken cancellationToken)
	{
		var slots = await schedules.GetRoomScheduleAsync(roomId, cancellationToken);
		return slots is null ? NotFound() : Ok(slots);
	}
}
