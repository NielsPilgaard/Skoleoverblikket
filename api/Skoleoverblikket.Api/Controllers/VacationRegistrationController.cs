using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Skoleoverblikket.Api.Auth;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Services;

namespace Skoleoverblikket.Api.Controllers;

[ApiController]
[Route("api/v1/vacation-registration")]
[Authorize]
public sealed class VacationRegistrationController(AppDbContext db, VacationRegistrationService vacationRegistrations) : ControllerBase
{
	// ── DTOs ────────────────────────────────────────────────────────────────

	public record WindowDto(
		Guid Id,
		string Title,
		DateOnly RegistrationDeadline,
		DateOnly CareStartDate,
		DateOnly CareEndDate,
		VacationRegistrationGranularity Granularity,
		bool IsOpen,
		int EntryCount,
		DateTimeOffset CreatedAt);

	public record CreateWindowRequest(
		string Title,
		DateOnly RegistrationDeadline,
		DateOnly CareStartDate,
		DateOnly CareEndDate,
		VacationRegistrationGranularity Granularity,
		bool IsOpen);

	public record UpdateWindowRequest(
		string Title,
		DateOnly RegistrationDeadline,
		DateOnly CareStartDate,
		DateOnly CareEndDate,
		VacationRegistrationGranularity Granularity,
		bool IsOpen);

	public record EntryDto(
		Guid Id,
		Guid StudentId,
		string StudentName,
		string ClassName,
		Guid SubmittedByParentId,
		string SubmittedByParentName,
		string[] SelectedDates,
		string? Note,
		DateTimeOffset SubmittedAt,
		DateTimeOffset UpdatedAt);

	public record UpsertEntryRequest(string[] SelectedDates, string? Note);

	public record MyEntryDto(
		Guid StudentId,
		string StudentName,
		string[] SelectedDates,
		string? Note,
		DateTimeOffset? SubmittedAt);

	// ── Admin: windows ───────────────────────────────────────────────────────

	[HttpGet]
	[Authorize(Roles = Roles.Admin)]
	public async Task<ActionResult<IReadOnlyList<WindowDto>>> GetWindows(CancellationToken cancellationToken)
	{
		var windows = await db.VacationRegistrationWindows
			.AsNoTracking()
			.OrderByDescending(w => w.CreatedAt)
			.Select(w => new WindowDto(
				w.Id, w.Title, w.RegistrationDeadline, w.CareStartDate, w.CareEndDate,
				w.Granularity, w.IsOpen, w.Entries.Count, w.CreatedAt))
			.ToListAsync(cancellationToken);

		return Ok(windows);
	}

	[HttpPost]
	[Authorize(Roles = Roles.Admin)]
	public async Task<IActionResult> CreateWindow([FromBody] CreateWindowRequest req, CancellationToken cancellationToken)
	{
		await vacationRegistrations.CreateWindowAsync(req, cancellationToken);
		return CreatedAtAction(nameof(GetWindows), new { }, null);
	}

	[HttpPut("{id:guid}")]
	[Authorize(Roles = Roles.Admin)]
	public async Task<IActionResult> UpdateWindow(Guid id, [FromBody] UpdateWindowRequest req, CancellationToken cancellationToken) =>
		await vacationRegistrations.UpdateWindowAsync(id, req, cancellationToken) ? NoContent() : NotFound();

	[HttpDelete("{id:guid}")]
	[Authorize(Roles = Roles.Admin)]
	public async Task<IActionResult> DeleteWindow(Guid id, CancellationToken cancellationToken) =>
		await vacationRegistrations.DeleteWindowAsync(id, cancellationToken) ? NoContent() : NotFound();

	[HttpGet("{id:guid}/entries")]
	[Authorize(Roles = Roles.Admin)]
	public async Task<ActionResult<IReadOnlyList<EntryDto>>> GetEntries(Guid id, CancellationToken cancellationToken)
	{
		var windowExists = await db.VacationRegistrationWindows
			.AnyAsync(w => w.Id == id, cancellationToken);

		if (!windowExists)
		{
			return NotFound();
		}

		var entries = await db.VacationRegistrationEntries
			.AsNoTracking()
			.Include(e => e.Student).ThenInclude(s => s.Class)
			.Include(e => e.SubmittedByParent)
			.Where(e => e.WindowId == id)
			.OrderBy(e => e.Student.Name)
			.Select(e => new EntryDto(
				e.Id,
				e.StudentId,
				e.Student.Name,
				e.Student.Class.Name,
				e.SubmittedByParentId,
				e.SubmittedByParent.Name,
				e.SelectedDates == string.Empty ? Array.Empty<string>() : e.SelectedDates.Split(',', StringSplitOptions.RemoveEmptyEntries),
				e.Note,
				e.SubmittedAt,
				e.UpdatedAt))
			.ToListAsync(cancellationToken);

		return Ok(entries);
	}

	// ── Parent: open windows ─────────────────────────────────────────────────

	[HttpGet("open")]
	[Authorize(Roles = Roles.Parent)]
	public async Task<ActionResult<IReadOnlyList<WindowDto>>> GetOpenWindows(CancellationToken cancellationToken)
	{
		var today = DateOnly.FromDateTime(DateTime.UtcNow);

		var windows = await db.VacationRegistrationWindows
			.AsNoTracking()
			.Where(w => w.IsOpen && w.RegistrationDeadline >= today)
			.OrderBy(w => w.RegistrationDeadline)
			.Select(w => new WindowDto(
				w.Id, w.Title, w.RegistrationDeadline, w.CareStartDate, w.CareEndDate,
				w.Granularity, w.IsOpen, w.Entries.Count, w.CreatedAt))
			.ToListAsync(cancellationToken);

		return Ok(windows);
	}

	[HttpGet("{id:guid}/my-entries")]
	[Authorize(Roles = Roles.Parent)]
	public async Task<ActionResult<IReadOnlyList<MyEntryDto>>> GetMyEntries(Guid id, CancellationToken cancellationToken)
	{
		var (result, entries) = await vacationRegistrations.GetMyEntriesAsync(id, User.GetKeycloakSubject(), cancellationToken);
		return result switch
		{
			VacationEntryResult.NotYourChild => Forbid(),
			VacationEntryResult.NotFound => NotFound(),
			_ => Ok(entries),
		};
	}

	[HttpPut("{id:guid}/entries/{studentId:guid}")]
	[Authorize(Roles = Roles.Parent)]
	public async Task<IActionResult> UpsertEntry(Guid id, Guid studentId, [FromBody] UpsertEntryRequest req, CancellationToken cancellationToken) =>
		ToResponse(
			await vacationRegistrations.UpsertEntryAsync(id, studentId, req, User.GetKeycloakSubject(), cancellationToken),
			closedDetail: "Ferietilmeldingen er ikke åben for registreringer.");

	[HttpDelete("{id:guid}/entries/{studentId:guid}")]
	[Authorize(Roles = Roles.Parent)]
	public async Task<IActionResult> DeleteEntry(Guid id, Guid studentId, CancellationToken cancellationToken) =>
		ToResponse(
			await vacationRegistrations.DeleteEntryAsync(id, studentId, User.GetKeycloakSubject(), cancellationToken),
			closedDetail: "Ferietilmeldingen er ikke åben for ændringer.");

	private IActionResult ToResponse(VacationEntryResult result, string closedDetail) => result switch
	{
		VacationEntryResult.NotYourChild => Forbid(),
		VacationEntryResult.NotFound => NotFound(),
		VacationEntryResult.WindowClosed => Problem(
			title: "Vinduet er lukket",
			detail: closedDetail,
			statusCode: StatusCodes.Status409Conflict),
		_ => NoContent(),
	};
}
