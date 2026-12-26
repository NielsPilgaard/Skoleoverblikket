using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Skoleoverblikket.Api.Services;

namespace Skoleoverblikket.Api.Controllers;

/// <summary>The invitation page for a new sales partner. The token in the link is the credential.</summary>
[ApiController]
[Route("api/v1/partner-invitations")]
[AllowAnonymous]
[EnableRateLimiting("partner-invitation")]
public sealed class PartnerInvitationsController(PartnerService partners) : ControllerBase
{
	[HttpGet("preview")]
	public async Task<ActionResult<PartnerInvitationPreview>> Preview([FromQuery] string token, CancellationToken cancellationToken) =>
		await partners.PreviewInvitationAsync(token, cancellationToken) is { } preview ? Ok(preview) : InvalidInvitation();

	/// <summary>The partner chooses their password. Returns tokens for their first session.</summary>
	[HttpPost("password")]
	public async Task<ActionResult<InvitationLoginDto>> SetPassword(SetInvitationPasswordRequest req, CancellationToken cancellationToken)
	{
		var (result, login) = await partners.SetPasswordAsync(req.Token, req.Password, cancellationToken);
		return result switch
		{
			SetInvitationPasswordResult.Set => Ok(login),
			SetInvitationPasswordResult.PasswordIsEmail => Problem(
				title: "Adgangskoden kan ikke bruges",
				detail: PasswordRules.IsEmailMessage,
				statusCode: StatusCodes.Status400BadRequest),
			SetInvitationPasswordResult.PasswordAlreadySet => Problem(
				title: "Du har allerede en adgangskode",
				detail: "Log ind med din eksisterende adgangskode.",
				statusCode: StatusCodes.Status409Conflict),
			_ => InvalidInvitation(),
		};
	}

	private ObjectResult InvalidInvitation() => Problem(
		title: "Ugyldig eller udløbet invitation",
		detail: "Invitationslinket er ugyldigt eller udløbet.",
		statusCode: StatusCodes.Status404NotFound);
}
