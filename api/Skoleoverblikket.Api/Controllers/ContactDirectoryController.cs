using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Skoleoverblikket.Api.Auth;
using Skoleoverblikket.Api.Services;

namespace Skoleoverblikket.Api.Controllers;

[ApiController]
[Route("api/v1/contact-directory")]
[Authorize(Roles = $"{Roles.Staff},{Roles.Parent}")]
public sealed class ContactDirectoryController(ContactDirectoryService directory) : ControllerBase
{
	public record ContactDirectoryParentDto(
		Guid Id,
		string Name,
		string? Phone,
		string? Address,
		string? PostalCode,
		string? City,
		string? Email,
		string? AvatarUrl,
		IReadOnlyList<string> StudentNames,
		IReadOnlyList<ContactDirectoryStudentDto> Students);

	public record ContactDirectoryStudentDto(Guid Id, string Name);

	[HttpGet]
	public async Task<ActionResult<IReadOnlyList<ContactDirectoryParentDto>>> GetDirectory(CancellationToken cancellationToken)
	{
		var subject = User.GetKeycloakSubject();

		if (string.IsNullOrEmpty(subject))
		{
			return Unauthorized();
		}

		var viewer = User.IsInRole(Roles.Admin) ? ContactDirectoryService.Viewer.Admin
			: User.IsInRole(Roles.Parent) ? ContactDirectoryService.Viewer.Parent
			: ContactDirectoryService.Viewer.Staff;

		return Ok(await directory.GetDirectoryAsync(subject, viewer, cancellationToken));
	}
}
