using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Skoleoverblikket.Api.Auth;
using Skoleoverblikket.Api.Services;
using static Skoleoverblikket.Api.Services.PartnerService;

namespace Skoleoverblikket.Api.Controllers;

/// <summary>Superadmin creates sales partners, invites them, and ties schools to them.</summary>
[ApiController]
[Route("api/v1/admin")]
[Authorize(Roles = Roles.SuperAdmin)]
public sealed class SuperAdminPartnersController(PartnerService partners) : ControllerBase
{
	/// <summary>Null <see cref="PartnerId"/> removes the partner from the school.</summary>
	public sealed record SetSchoolPartnerRequest(Guid? PartnerId);

	/// <param name="Partner">Null when the school has no partner.</param>
	public sealed record SchoolPartnerResponse(SchoolPartnerDto? Partner);

	[HttpGet("partners")]
	public async Task<ActionResult<IReadOnlyList<PartnerDto>>> GetPartners(CancellationToken cancellationToken) =>
		Ok(await partners.ListAsync(cancellationToken));

	[HttpPost("partners")]
	[ProducesResponseType(StatusCodes.Status204NoContent)]
	public async Task<IActionResult> CreatePartner(CreatePartnerRequest req, CancellationToken cancellationToken) =>
		ToResult(await partners.CreateAsync(req, cancellationToken));

	[HttpPut("partners/{id:guid}")]
	[ProducesResponseType(StatusCodes.Status204NoContent)]
	public async Task<IActionResult> UpdatePartner(Guid id, UpdatePartnerRequest req, CancellationToken cancellationToken) =>
		ToResult(await partners.UpdateAsync(id, req, cancellationToken));

	/// <summary>The partner's schools and commission per month, for the payout.</summary>
	[HttpGet("partners/{id:guid}/overview")]
	public async Task<ActionResult<PartnerOverviewDto>> GetPartnerOverview(Guid id, CancellationToken cancellationToken) =>
		await partners.GetOverviewAsync(id, cancellationToken) is { } overview ? Ok(overview) : NotFound();

	[HttpPost("partners/{id:guid}/invitation")]
	[ProducesResponseType(StatusCodes.Status204NoContent)]
	public async Task<IActionResult> InvitePartner(Guid id, CancellationToken cancellationToken) =>
		await partners.InviteAsync(id, cancellationToken) switch
		{
			InviteResult.Sent => NoContent(),
			InviteResult.NotFound => NotFound(),
			InviteResult.Inactive => Conflict("Partneren er ikke aktiv", "Gør partneren aktiv, før du sender en invitation."),
			InviteResult.EmailTaken => Conflict("E-mailen er allerede i brug", "Der findes allerede et login med den e-mail, for eksempel på en skole. Brug en anden e-mail til partneren."),
			InviteResult.AlreadyHasLogin => Conflict("Partneren har allerede et login", "Partneren har valgt en adgangskode og kan logge ind."),
			_ => Problem(title: "Kunne ikke sende invitationen", detail: "Mailen kunne ikke sendes. Prøv igen.", statusCode: StatusCodes.Status502BadGateway),
		};

	[HttpGet("tenants/{schoolId:guid}/partner")]
	public async Task<ActionResult<SchoolPartnerResponse>> GetSchoolPartner(Guid schoolId, CancellationToken cancellationToken) =>
		Ok(new SchoolPartnerResponse(await partners.GetSchoolPartnerAsync(schoolId, cancellationToken)));

	[HttpPut("tenants/{schoolId:guid}/partner")]
	[ProducesResponseType(StatusCodes.Status204NoContent)]
	public async Task<IActionResult> SetSchoolPartner(Guid schoolId, SetSchoolPartnerRequest req, CancellationToken cancellationToken) =>
		await partners.SetSchoolPartnerAsync(schoolId, req.PartnerId, cancellationToken) switch
		{
			SetSchoolPartnerResult.Saved => NoContent(),
			SetSchoolPartnerResult.PartnerInactive => Conflict("Partneren er ikke aktiv", "En inaktiv partner kan ikke få nye skoler."),
			_ => NotFound(),
		};

	private IActionResult ToResult(SaveResult result) => result switch
	{
		SaveResult.Saved => NoContent(),
		SaveResult.NotFound => NotFound(),
		SaveResult.CodeTaken => Conflict("Referral-linket er allerede i brug", "Vælg et andet, fx med efternavn."),
		SaveResult.EmailTaken => Conflict("E-mailen er allerede i brug", "En anden partner har den e-mail."),
		SaveResult.EmailLocked => Conflict("E-mailen kan ikke ændres", "Partneren logger ind med den e-mail."),
		_ => throw new InvalidOperationException($"Unhandled result {result}"),
	};

	private ObjectResult Conflict(string title, string detail) =>
		Problem(title: title, detail: detail, statusCode: StatusCodes.Status409Conflict);
}
