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
	/// Find a school in the public CVR register by name or CVR number. Anonymous, because it is used on the
	/// signup form. 404 means no match, 503 that the register can't be reached; the fields are then typed by hand.
	/// </summary>
	[HttpGet]
	[AllowAnonymous]
	[EnableRateLimiting("company-lookup")]
	public async Task<ActionResult<CompanyDto>> Find(
		[FromQuery][Required][StringLength(100, MinimumLength = 2)] string query, CancellationToken cancellationToken)
	{
		var result = await companies.FindAsync(query, cancellationToken);
		return result switch
		{
			{ Company: { } company } => Ok(company),
			{ Available: true } => Problem(title: "Ikke fundet i CVR-registret", statusCode: StatusCodes.Status404NotFound),
			_ => Problem(title: "CVR-opslag virker ikke lige nu", statusCode: StatusCodes.Status503ServiceUnavailable),
		};
	}
}
