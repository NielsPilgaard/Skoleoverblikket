using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Skoleoverblikket.Api.Auth;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Services;
using Skoleoverblikket.Api.Tenancy;
using System.ComponentModel.DataAnnotations;

namespace Skoleoverblikket.Api.Controllers;

[ApiController]
[Route("api/v1/parents")]
[Authorize(Roles = Roles.Admin)]
[RequiresModule(SubscriptionModule.ParentModule)]
public sealed class ParentsController(
	ParentService parents,
	ParentInvitationService invitationService,
	AccountService accounts,
	ILogger<ParentsController> logger) : ControllerBase
{
	public record ParentSummaryDto(Guid Id, string Name, string Email, string? Phone, string? Address, string? PostalCode, string? City, IReadOnlyList<StudentRefDto> Students, bool HasAccount, bool HasPendingInvitation, DateTimeOffset CreatedAt, bool AdresseBeskyttet);
	public record ParentDto(Guid Id, string Name, string Email, string? Phone, string? Address, string? PostalCode, string? City, IReadOnlyList<StudentRefDto> Students, bool HasAccount, DateTimeOffset CreatedAt, bool AdresseBeskyttet, CoParentDto? CoParent);
	public record StudentRefDto(Guid Id, string Name, Guid ClassId, string ClassName);
	public record CoParentDto(Guid Id, string Name);
	public record InviteParentRequest(
		[Required, StringLength(200, MinimumLength = 1)] string Name,
		[Required, EmailAddress, StringLength(500)] string Email,
		[Required] IReadOnlyList<Guid> StudentIds);

	[HttpGet]
	public async Task<ActionResult<List<ParentSummaryDto>>> GetAll(CancellationToken cancellationToken) =>
		Ok(await parents.GetAllAsync(cancellationToken));

	[HttpGet("{id:guid}")]
	public async Task<ActionResult<ParentDto>> GetById(Guid id, CancellationToken cancellationToken) =>
		await parents.GetByIdAsync(id, cancellationToken) is { } parent
			? Ok(parent)
			: Problem(statusCode: StatusCodes.Status404NotFound);

	[HttpPost("invite")]
	public async Task<ActionResult<ParentDto>> Invite([FromBody] InviteParentRequest req, CancellationToken cancellationToken)
	{
		(ParentInvitationService.InviteResult Result, Guid? ParentId) invite;
		try
		{
			invite = await invitationService.InviteAsync(req.Name, req.Email, req.StudentIds, cancellationToken);
		}
		catch (InvalidOperationException ex)
		{
			return Problem(title: "Konfigurationsfejl", detail: ex.Message, statusCode: 500);
		}
		catch (Exception ex)
		{
			logger.LogError(ex, "Failed to invite a parent"); // No email: logs name people by id only.
			return Problem(title: "Kunne ikke sende invitation", detail: "Der opstod en fejl. Prøv igen.", statusCode: 502);
		}

		switch (invite.Result)
		{
			case ParentInvitationService.InviteResult.StudentsNotFound:
				return ValidationProblem("One or more student IDs were not found.");
			case ParentInvitationService.InviteResult.EmailInOtherSchool:
				return Problem(
					title: "E-mailadressen bruges på en anden skole",
					detail: "Denne e-mail bruges allerede på en anden skole. Brug en anden e-mailadresse.",
					statusCode: StatusCodes.Status409Conflict);
		}

		var parent = await parents.GetByIdAsync(invite.ParentId!.Value, cancellationToken);
		return CreatedAtAction(nameof(GetById), new { id = invite.ParentId }, parent);
	}

	/// <summary>Turns off two-factor for a parent who lost their phone and recovery codes.</summary>
	[HttpPost("{id:guid}/reset-two-factor")]
	[ProducesResponseType(StatusCodes.Status204NoContent)]
	public async Task<IActionResult> ResetTwoFactor(Guid id, CancellationToken cancellationToken) =>
		AccountController.ResetResponse(this, await accounts.ResetTwoFactorAsync(
			AccountService.PersonKind.Parent, id, User.GetKeycloakSubject() ?? "", cancellationToken));

	[HttpDelete("{id:guid}")]
	public async Task<ActionResult> Delete(Guid id, CancellationToken cancellationToken) =>
		await invitationService.DeleteAsync(id, cancellationToken) ? NoContent() : NotFound();

	[HttpPost("{id:guid}/students/{studentId:guid}")]
	public async Task<ActionResult> LinkStudent(Guid id, Guid studentId, CancellationToken cancellationToken) =>
		await parents.LinkStudentAsync(id, studentId, cancellationToken) switch
		{
			ParentService.LinkResult.Linked => NoContent(),
			ParentService.LinkResult.AlreadyLinked => Conflict(),
			_ => NotFound(),
		};

	[HttpDelete("{id:guid}/students/{studentId:guid}")]
	public async Task<ActionResult> UnlinkStudent(Guid id, Guid studentId, CancellationToken cancellationToken) =>
		await parents.UnlinkStudentAsync(id, studentId, cancellationToken) ? NoContent() : NotFound();

	[HttpPatch("{id:guid}/adresse-beskyttelse")]
	public async Task<ActionResult> SetAdresseBeskyttelse(Guid id, [FromBody] AdresseBeskyttelseRequest req, CancellationToken cancellationToken) =>
		await parents.SetAdresseBeskyttelseAsync(id, req.AdresseBeskyttet, cancellationToken) ? NoContent() : NotFound();

	public record AdresseBeskyttelseRequest(bool AdresseBeskyttet);

	public record UpdateParentContactRequest(
		[Required, StringLength(200, MinimumLength = 1)] string Name,
		[StringLength(50)] string? Phone,
		[StringLength(500)] string? Address,
		[StringLength(10)] string? PostalCode,
		[StringLength(100)] string? City);

	[HttpPatch("{id:guid}/contact")]
	public async Task<ActionResult> UpdateContact(Guid id, [FromBody] UpdateParentContactRequest req, CancellationToken cancellationToken) =>
		await parents.UpdateContactAsync(id, req, cancellationToken) switch
		{
			ParentService.ContactResult.Done => NoContent(),
			ParentService.ContactResult.NameMissing => FieldError("name", "Navn er påkrævet."),
			ParentService.ContactResult.InvalidPhone => FieldError("phone", "Telefonnummer skal være 8 cifre, evt. med +45 foran."),
			ParentService.ContactResult.InvalidPostalCode => FieldError("postalCode", "Postnummer skal være 4 cifre."),
			_ => NotFound(),
		};

	private ActionResult FieldError(string field, string message) =>
		ValidationProblem(new ValidationProblemDetails { Errors = { [field] = [message] } });
}
