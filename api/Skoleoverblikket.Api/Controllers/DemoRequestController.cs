using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Skoleoverblikket.Api.Services;

namespace Skoleoverblikket.Api.Controllers;

[ApiController]
[Route("api/v1/demo-request")]
[AllowAnonymous]
public sealed class DemoRequestController(DemoRequestService demoRequests) : ControllerBase
{
	[HttpPost]
	[EnableRateLimiting("demo-request")]
	public async Task<IActionResult> Submit([FromBody] DemoRequest request, CancellationToken cancellationToken)
	{
		await demoRequests.SubmitAsync(request, cancellationToken);
		return Ok();
	}
}
