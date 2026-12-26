using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Skoleoverblikket.Api.Services;

namespace Skoleoverblikket.Api.Controllers;

[ApiController]
[Route("api/v1/company-lookup")]
public sealed class CompanyLookupController(CompanyLookupService companies) : ControllerBase
{
	/// <summary>
	/// Search the public CVR register by name or CVR number. Anonymous, because it is used on the signup
	/// form. An empty list means no match, 503 that the register can't be reached; the fields are then typed by hand.
	/// </summary>
	[HttpGet]
	[AllowAnonymous]
	[EnableRateLimiting("company-lookup")]
	public async Task<ActionResult<IReadOnlyList<CompanyDto>>> Search(
		[FromQuery][Required][StringLength(100, MinimumLength = 2)] string query, CancellationToken cancellationToken) =>
		await companies.SearchAsync(query, cancellationToken) is { } matches
			? Ok(matches)
			: Problem(title: "CVR-opslag virker ikke lige nu", statusCode: StatusCodes.Status503ServiceUnavailable);
}
