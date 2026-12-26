using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Skoleoverblikket.Api.Auth;
using Skoleoverblikket.Api.Services;

namespace Skoleoverblikket.Api.Controllers;

/// <summary>
/// The sales partner's own page, Mine skoler. The partner always comes from the login, never from a
/// parameter, so one partner can't ask for another's schools.
/// </summary>
[ApiController]
[Route("api/v1/partner")]
[Authorize(Roles = Roles.Partner)]
public sealed class PartnerController(PartnerService partners) : ControllerBase
{
	[HttpGet("schools")]
	public async Task<ActionResult<PartnerOverviewDto>> GetSchools(CancellationToken cancellationToken) =>
		User.GetKeycloakSubject() is { } subject && await partners.GetOwnOverviewAsync(subject, cancellationToken) is { } overview
			? Ok(overview)
			: Forbid();
}
