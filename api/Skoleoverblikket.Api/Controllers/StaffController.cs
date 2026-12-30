using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Skoleoverblikket.Api.Auth;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Services;

namespace Skoleoverblikket.Api.Controllers;

[ApiController]
[Route("api/v1/staff")]
[Authorize(Roles = $"{Roles.Staff},{Roles.Board}")]
public sealed class StaffController(StaffService staffService, AccountService accounts, IAuthorizationService authz) : ControllerBase
{
	public record StaffDto(Guid Id, string Name, string? Email, string? Phone, StaffRole Role, bool IsAdmin, string? KeycloakSubject);
	public record UpsertStaffRequest(string Name, string? Email, string? Phone, StaffRole Role, bool IsAdmin = false);
	public record PatchAdminPermissionRequest(bool IsAdmin);

	[HttpGet]
	public async Task<ActionResult<List<StaffDto>>> GetAll(CancellationToken cancellationToken)
	{
		if (User.IsInRole(Roles.Board))
		{
			var authResult = await authz.AuthorizeAsync(User, null, Policies.CanAccessTeacherData);
			if (!authResult.Succeeded)
			{
				return Forbid();
			}
		}

		return Ok(await staffService.GetAllAsync(cancellationToken));
	}

	[HttpGet("me")]
	public async Task<ActionResult<StaffDto>> GetMe(CancellationToken cancellationToken)
	{
		var subject = User.GetKeycloakSubject();

		if (string.IsNullOrWhiteSpace(subject))
		{
			return Unauthorized();
		}

		return await staffService.GetBySubjectAsync(subject, cancellationToken) is { } staff
			? Ok(staff)
			: NotFound();
	}

	[HttpGet("{id:guid}")]
	public async Task<ActionResult<StaffDto>> GetById(Guid id, CancellationToken cancellationToken)
	{
		if (User.IsInRole(Roles.Board))
		{
			var authResult = await authz.AuthorizeAsync(User, null, Policies.CanAccessTeacherData);
			if (!authResult.Succeeded)
			{
				return Forbid();
			}
		}

		return await staffService.GetByIdAsync(id, cancellationToken) is { } staff
			? Ok(staff)
			: NotFound();
	}

	[HttpPost]
	[Authorize(Roles = Roles.Admin)]
	public async Task<ActionResult<StaffDto>> Create([FromBody] UpsertStaffRequest req, CancellationToken cancellationToken) =>
		await staffService.CreateAsync(req, cancellationToken) is { } created
			? CreatedAtAction(nameof(GetById), new { id = created.Id }, created)
			: EmailTaken();

	[HttpPut("{id:guid}")]
	[Authorize(Roles = Roles.Admin)]
	public async Task<ActionResult<StaffDto>> Update(Guid id, [FromBody] UpsertStaffRequest req, CancellationToken cancellationToken) =>
		ToResult(await staffService.UpdateAsync(id, req, User.GetKeycloakSubject(), cancellationToken));

	[HttpPatch("{id:guid}/admin-permission")]
	[Authorize(Roles = Roles.Admin)]
	public async Task<ActionResult<StaffDto>> PatchAdminPermission(Guid id, [FromBody] PatchAdminPermissionRequest req, CancellationToken cancellationToken) =>
		ToResult(await staffService.SetAdminAsync(id, req.IsAdmin, User.GetKeycloakSubject(), cancellationToken));

	/// <summary>Turns off two-factor for a staff member who lost their phone and recovery codes.</summary>
	[HttpPost("{id:guid}/reset-two-factor")]
	[Authorize(Roles = Roles.Admin)]
	[ProducesResponseType(StatusCodes.Status204NoContent)]
	public async Task<IActionResult> ResetTwoFactor(Guid id, CancellationToken cancellationToken) =>
		AccountController.ResetResponse(this, await accounts.ResetTwoFactorAsync(
			AccountService.PersonKind.Staff, id, User.GetKeycloakSubject() ?? "", cancellationToken));

	[HttpDelete("{id:guid}")]
	[Authorize(Roles = Roles.Admin)]
	public async Task<ActionResult> Delete(Guid id, CancellationToken cancellationToken) =>
		await staffService.DeleteAsync(id, User.GetKeycloakSubject(), cancellationToken) switch
		{
			StaffService.DeleteResult.Deleted => NoContent(),
			StaffService.DeleteResult.Self => Problem(
				detail: "Du kan ikke slette din egen konto.",
				statusCode: StatusCodes.Status403Forbidden),
			StaffService.DeleteResult.HasLessons => Problem(
				detail: "Medarbejderen er tildelt en eller flere lektioner og kan ikke slettes. Fjern medarbejderen fra alle lektioner først.",
				statusCode: StatusCodes.Status409Conflict),
			StaffService.DeleteResult.IsSubstitute => Problem(
				detail: "Medarbejderen står som vikar i en eller flere ugeplaner, måske i uger, der er gået, og kan ikke slettes. Fjern medarbejderen som vikar først.",
				statusCode: StatusCodes.Status409Conflict),
			_ => NotFound(),
		};

	private ActionResult<StaffDto> ToResult((StaffService.ChangeResult Result, StaffDto? Staff) change) => change.Result switch
	{
		StaffService.ChangeResult.Done => Ok(change.Staff),
		StaffService.ChangeResult.EmailTaken => EmailTaken(),
		StaffService.ChangeResult.NotAccepted => Problem(
			title: "Invitation ikke accepteret",
			detail: "Medarbejderen skal acceptere invitationen, før administratoradgang kan ændres.",
			statusCode: 409),
		StaffService.ChangeResult.CannotRemoveOwnAdmin => Problem(
			title: "Ikke tilladt",
			detail: "Du kan ikke fjerne din egen administratoradgang.",
			statusCode: 409),
		StaffService.ChangeResult.LastAdmin => Problem(
			title: "Ikke tilladt",
			detail: "Der skal altid være mindst én administrator. Tildel administratoradgang til en anden medarbejder først.",
			statusCode: 409),
		_ => NotFound(),
	};

	private ActionResult EmailTaken() => ValidationProblem(new ValidationProblemDetails
	{
		Errors = { ["email"] = ["En medarbejder med denne e-mailadresse findes allerede."] }
	});
}
