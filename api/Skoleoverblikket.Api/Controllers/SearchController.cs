using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Skoleoverblikket.Api.Auth;
using Skoleoverblikket.Api.Services;

namespace Skoleoverblikket.Api.Controllers;

/// <summary>Record search for the phone navigation's Mere sheet (task 86). Parents and board search pages only.</summary>
[ApiController]
[Route("api/v1/search")]
[Authorize(Roles = $"{Roles.Admin},{Roles.Staff}")]
public sealed class SearchController(SearchService search) : ControllerBase
{
	[HttpGet]
	public async Task<ActionResult<IReadOnlyList<SearchHitDto>>> Search(
		[FromQuery, StringLength(100)] string? q, CancellationToken cancellationToken) =>
		Ok(await search.SearchAsync(q, User.GetKeycloakSubject(), User.IsInRole(Roles.Admin), cancellationToken));
}
