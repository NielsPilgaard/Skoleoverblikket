using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Skoleoverblikket.Api.Auth;
using Skoleoverblikket.Api.Services;

namespace Skoleoverblikket.Api.Controllers;

/// <summary>How-to articles for the "Hvad vil du?" box (task 90, phase 2). Parents and board aren't its users.</summary>
[ApiController]
[Route("api/v1/help-articles")]
[Authorize(Roles = $"{Roles.Admin},{Roles.Staff}")]
public sealed class HelpArticlesController(HelpArticleService articles) : ControllerBase
{
	[HttpGet]
	public ActionResult<IReadOnlyList<HelpArticleDto>> List() =>
		Ok(articles.ForRole(User.IsInRole(Roles.Admin)));
}
