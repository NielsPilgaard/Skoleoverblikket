using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Skoleoverblikket.Api.Auth;
using Skoleoverblikket.Api.Services;

namespace Skoleoverblikket.Api.Controllers;

[ApiController]
[Route("api/v1")]
[Authorize]
public sealed class TimeSlotsController(TimeSlotService timeSlots) : ControllerBase
{
	[HttpGet("time-slot-template")]
	public async Task<ActionResult<TimeSlotTemplateDto>> GetTemplate(CancellationToken cancellationToken) =>
		await timeSlots.GetTemplateAsync(cancellationToken) is { } template ? Ok(template) : NotFound();

	/// <summary>409 when more lessons would be deleted than <paramref name="deleteLessons"/>, the number the user agreed to.</summary>
	[HttpPut("time-slot-template")]
	[Authorize(Roles = Roles.Admin)]
	public async Task<ActionResult<TimeSlotTemplateDto>> UpsertTemplate(
		[FromBody] UpsertTimeSlotTemplateRequest req, CancellationToken cancellationToken, [FromQuery] int deleteLessons = 0)
	{
		var result = await timeSlots.SaveTemplateAsync(req, deleteLessons, cancellationToken);
		return result.Status switch
		{
			TimeSlotService.SaveStatus.Ok => Ok(result.Template),
			TimeSlotService.SaveStatus.LosesLessons => LosesLessons(result.LostLessons),
			_ => Problem(title: "Ugyldig pausekonfiguration", detail: result.BreakError, statusCode: 422),
		};
	}

	/// <summary>Returns the vikarer from today on that went with it, so the admin can tell them.</summary>
	[HttpPost("time-slot-template/restore")]
	[Authorize(Roles = Roles.Admin)]
	public async Task<ActionResult<IReadOnlyList<RemovedSubstituteDto>>> RestoreTemplate(CancellationToken cancellationToken)
	{
		var result = await timeSlots.RestoreTemplateAsync(cancellationToken);
		return result.Status switch
		{
			TimeSlotService.RestoreStatus.Ok => Ok(result.RemovedSubstitutes),
			TimeSlotService.RestoreStatus.NoBackup => Problem(
				title: "Ingen sikkerhedskopi fundet",
				detail: "Der findes ingen sikkerhedskopi at gendanne.",
				statusCode: 404),
			TimeSlotService.RestoreStatus.Unreadable => Problem(
				title: "Ugyldig sikkerhedskopi",
				detail: "Sikkerhedskopien kunne ikke læses.",
				statusCode: 422),
			_ => Problem(
				title: "Gendannelse mislykkedes",
				detail: "Ændringen kunne ikke fortrydes. Der kan være slettet et skema, et fag eller en medarbejder siden.",
				statusCode: 500),
		};
	}

	[HttpGet("classes/{classId:guid}/time-slots")]
	public async Task<ActionResult<List<TimeSlotDto>>> GetForClass(Guid classId, CancellationToken cancellationToken) =>
		Ok(await timeSlots.GetForClassAsync(classId, cancellationToken));

	[HttpGet("classes/{classId:guid}/schemas/{schemaId:guid}/time-slots")]
	public async Task<ActionResult<List<TimeSlotDto>>> GetForSchema(Guid classId, Guid schemaId, CancellationToken cancellationToken) =>
		await timeSlots.GetForSchemaAsync(classId, schemaId, cancellationToken) is { } slots ? Ok(slots) : NotFound();

	/// <summary>409 when more lessons would be deleted than <paramref name="deleteLessons"/>, the number the user agreed to.</summary>
	[HttpPut("classes/{classId:guid}/schemas/{schemaId:guid}/time-slots")]
	[Authorize(Roles = Roles.Admin)]
	public async Task<ActionResult<List<TimeSlotDto>>> ReplaceForSchema(
		Guid classId, Guid schemaId, [FromBody] IReadOnlyList<UpsertTimeSlotRequest> req, CancellationToken cancellationToken,
		[FromQuery] int deleteLessons = 0) =>
		ToResult(await timeSlots.ReplaceAsync(classId, schemaId, req, deleteLessons, cancellationToken));

	/// <summary>409 when more lessons would be deleted than <paramref name="deleteLessons"/>, the number the user agreed to.</summary>
	[HttpPut("classes/{classId:guid}/time-slots")]
	[Authorize(Roles = Roles.Admin)]
	public async Task<ActionResult<List<TimeSlotDto>>> ReplaceForClass(
		Guid classId, [FromBody] IReadOnlyList<UpsertTimeSlotRequest> req, CancellationToken cancellationToken,
		[FromQuery] int deleteLessons = 0) =>
		ToResult(await timeSlots.ReplaceAsync(classId, null, req, deleteLessons, cancellationToken));

	[HttpGet("time-slots")]
	public async Task<ActionResult<List<TimeSlotDto>>> GetSchoolLevelSlots(CancellationToken cancellationToken) =>
		Ok(await timeSlots.GetForSchoolAsync(cancellationToken));

	private ActionResult ToResult(TimeSlotService.ReplaceResult result) => result.Status switch
	{
		TimeSlotService.SaveStatus.Ok => Ok(result.Slots),
		TimeSlotService.SaveStatus.LosesLessons => LosesLessons(result.LostLessons),
		_ => NotFound(),
	};

	private ObjectResult LosesLessons(int count)
	{
		var result = Problem(
			title: "Lektioner bliver slettet",
			detail: count == 1
				? "1 lektion passer ikke til de nye tider og bliver slettet, også det, der står om den i ugeplanen."
				: $"{count} lektioner passer ikke til de nye tider og bliver slettet, også det, der står om dem i ugeplanen.",
			statusCode: 409);
		((ProblemDetails)result.Value!).Extensions["lessonCount"] = count;
		return result;
	}
}
