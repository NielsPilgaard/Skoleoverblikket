using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Skoleoverblikket.Api.Auth;
using Skoleoverblikket.Api.Services;

namespace Skoleoverblikket.Api.Controllers;

[ApiController]
[Route("api/v1/staff/me")]
[Authorize]
public sealed class StaffMeController(StaffService staffService) : ControllerBase
{
	public record AvatarPresignRequest(string ContentType, long FileSizeBytes);
	public record AvatarPresignResponse(string UploadUrl, string ObjectKey);

	[HttpPost("avatar/presign")]
	public async Task<ActionResult<AvatarPresignResponse>> PresignAvatar(
		[FromBody] AvatarPresignRequest req, CancellationToken cancellationToken)
	{
		var (result, upload) = await staffService.PresignAvatarAsync(User.GetKeycloakSubject(), req, cancellationToken);
		return result switch
		{
			StaffService.AvatarResult.Done => Ok(upload),
			StaffService.AvatarResult.InvalidContentType =>
				BadRequest(new { detail = "ContentType must be image/jpeg, image/png, or image/webp." }),
			StaffService.AvatarResult.InvalidSize => BadRequest(new { detail = "File must be between 1 byte and 5 MB." }),
			_ => NotFound(),
		};
	}

	public record AvatarConfirmRequest(string ObjectKey);

	[HttpPost("avatar/confirm")]
	public async Task<IActionResult> ConfirmAvatar(
		[FromBody] AvatarConfirmRequest req, CancellationToken cancellationToken) =>
		await staffService.SetAvatarAsync(User.GetKeycloakSubject(), req.ObjectKey, cancellationToken) switch
		{
			StaffService.AvatarResult.Done => NoContent(),
			StaffService.AvatarResult.InvalidKey => BadRequest(new { detail = "Invalid object key." }),
			_ => NotFound(),
		};
}
