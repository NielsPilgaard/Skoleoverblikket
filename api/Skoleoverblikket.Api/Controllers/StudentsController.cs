using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Skoleoverblikket.Api.Auth;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Services;
using Skoleoverblikket.Api.Tenancy;
using System.ComponentModel.DataAnnotations;

namespace Skoleoverblikket.Api.Controllers;

[ApiController]
[Route("api/v1/students")]
[RequiresModule(SubscriptionModule.ParentModule)]
// Roles are set per action: everything is admin-only except the elev contact card, which staff may open.
public sealed class StudentsController(StudentService students) : ControllerBase
{
	public record StudentDto(Guid Id, string Name, Guid ClassId, string ClassName, bool IsEnrolledInSfo, DateTimeOffset CreatedAt);
	public record UpsertStudentRequest(
		[Required, StringLength(200, MinimumLength = 1)] string Name,
		Guid ClassId,
		bool IsEnrolledInSfo);

	[HttpGet]
	[Authorize(Roles = Roles.Admin)]
	public async Task<ActionResult<List<StudentDto>>> GetAll([FromQuery] Guid? classId, CancellationToken cancellationToken) =>
		Ok(await students.GetAllAsync(classId, cancellationToken));

	/// <summary>
	/// The elev contact card. Staff only get elever in classes they may work with (the fravær rule);
	/// any other elev is 404, as is an id from another school.
	/// </summary>
	[HttpGet("{id:guid}")]
	[Authorize(Roles = $"{Roles.Admin},{Roles.Staff}")]
	public async Task<ActionResult<StudentDetailDto>> GetById(Guid id, CancellationToken cancellationToken)
	{
		var student = await students.GetStudentAsync(id, User.GetKeycloakSubject(), User.IsInRole(Roles.Admin), cancellationToken);
		return student is null ? NotFound() : Ok(student);
	}

	[HttpPost]
	[Authorize(Roles = Roles.Admin)]
	public async Task<ActionResult<StudentDto>> Create([FromBody] UpsertStudentRequest req, CancellationToken cancellationToken) =>
		await students.CreateAsync(req, cancellationToken) is { } student
			? CreatedAtAction(nameof(GetAll), student)
			: ClassNotFound();

	[HttpPut("{id:guid}")]
	[Authorize(Roles = Roles.Admin)]
	public async Task<ActionResult<StudentDto>> Update(Guid id, [FromBody] UpsertStudentRequest req, CancellationToken cancellationToken)
	{
		var (result, student) = await students.UpdateAsync(id, req, cancellationToken);
		return result switch
		{
			StudentService.UpdateResult.Done => Ok(student),
			StudentService.UpdateResult.ClassNotFound => ClassNotFound(),
			_ => NotFound(),
		};
	}

	[HttpDelete("{id:guid}")]
	[Authorize(Roles = Roles.Admin)]
	public async Task<ActionResult> Delete(Guid id, CancellationToken cancellationToken) =>
		await students.DeleteAsync(id, cancellationToken) ? NoContent() : NotFound();

	public record AvatarPresignRequest(string ContentType, long FileSizeBytes);
	public record AvatarPresignResponse(string UploadUrl, string ObjectKey);

	[HttpPost("{id:guid}/avatar/presign")]
	[Authorize(Roles = Roles.Admin)]
	public async Task<ActionResult<AvatarPresignResponse>> PresignAvatar(
		Guid id, [FromBody] AvatarPresignRequest req, CancellationToken cancellationToken)
	{
		var (result, upload) = await students.PresignAvatarAsync(id, req, cancellationToken);
		return result == StudentService.AvatarResult.Done ? Ok(upload) : AvatarProblem(result);
	}

	public record AvatarConfirmRequest(string ObjectKey);

	[HttpPost("{id:guid}/avatar/confirm")]
	[Authorize(Roles = Roles.Admin)]
	public async Task<IActionResult> ConfirmAvatar(
		Guid id, [FromBody] AvatarConfirmRequest req, CancellationToken cancellationToken)
	{
		var result = await students.SetAvatarAsync(id, req.ObjectKey, cancellationToken);
		return result == StudentService.AvatarResult.Done ? NoContent() : AvatarProblem(result);
	}

	private ActionResult ClassNotFound() => ValidationProblem("ClassId does not reference a valid class.");

	private ActionResult AvatarProblem(StudentService.AvatarResult result) => result switch
	{
		StudentService.AvatarResult.InvalidContentType => BadAvatar("ContentType must be image/jpeg, image/png, or image/webp."),
		StudentService.AvatarResult.InvalidSize => BadAvatar("File must be between 1 byte and 5 MB."),
		StudentService.AvatarResult.InvalidKey => BadAvatar("Invalid object key."),
		_ => NotFound(),
	};

	private ObjectResult BadAvatar(string detail) => Problem(detail: detail, statusCode: StatusCodes.Status400BadRequest);
}
