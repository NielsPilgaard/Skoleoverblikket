using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Skoleoverblikket.Api.Auth;
using Skoleoverblikket.Api.Services;
using System.ComponentModel.DataAnnotations;

namespace Skoleoverblikket.Api.Controllers;

[ApiController]
[Route("api/v1/classes")]
[Authorize]
public sealed class ClassesController(ClassService classes, IAuthorizationService authz) : ControllerBase
{
	public record ClassDto(Guid Id, string Name, string? Description, int? GradeLevel, bool IsAccessibleToCurrentUser = true);
	public record UpsertClassRequest(
		[Required, StringLength(200, MinimumLength = 1)] string Name,
		[StringLength(1000)] string? Description,
		[Range(0, 10)] int? GradeLevel);

	[HttpGet]
	public async Task<ActionResult<List<ClassDto>>> GetAll(CancellationToken cancellationToken)
	{
		if (User.IsInRole(Roles.Board))
		{
			var authResult = await authz.AuthorizeAsync(User, null, Policies.CanAccessTeacherData);
			if (!authResult.Succeeded)
			{
				return Forbid();
			}
		}

		return Ok(await classes.GetAllAsync(User.GetKeycloakSubject(), User.IsInRole(Roles.Admin), cancellationToken));
	}

	[HttpGet("{id:guid}")]
	public async Task<ActionResult<ClassDto>> GetById(Guid id, CancellationToken cancellationToken)
	{
		if (User.IsInRole(Roles.Board))
		{
			var authResult = await authz.AuthorizeAsync(User, null, Policies.CanAccessTeacherData);
			if (!authResult.Succeeded)
			{
				return Forbid();
			}
		}

		return await classes.GetByIdAsync(id, cancellationToken) is { } klasse ? Ok(klasse) : NotFound();
	}

	[HttpPost]
	[Authorize(Roles = Roles.Admin)]
	public async Task<ActionResult<ClassDto>> Create([FromBody] UpsertClassRequest req, CancellationToken cancellationToken)
	{
		var klasse = await classes.CreateAsync(req, cancellationToken);
		return CreatedAtAction(nameof(GetById), new { id = klasse.Id }, klasse);
	}

	[HttpPut("{id:guid}")]
	[Authorize(Roles = Roles.Admin)]
	public async Task<ActionResult<ClassDto>> Update(Guid id, [FromBody] UpsertClassRequest req, CancellationToken cancellationToken) =>
		await classes.UpdateAsync(id, req, cancellationToken) is { } klasse ? Ok(klasse) : NotFound();

	[HttpDelete("{id:guid}")]
	[Authorize(Roles = Roles.Admin)]
	public async Task<ActionResult> Delete(Guid id, CancellationToken cancellationToken) =>
		await classes.DeleteAsync(id, cancellationToken) ? NoContent() : NotFound();

	[HttpGet("archived")]
	[Authorize(Roles = Roles.Admin)]
	public async Task<ActionResult<List<ClassDto>>> GetArchived(CancellationToken cancellationToken) =>
		Ok(await classes.GetArchivedAsync(cancellationToken));

	public record YearRollRenameEntry(Guid ClassId, string NewName);
	public record YearRollCreateEntry(string Name);
	public record YearRollRequest(
		IReadOnlyList<YearRollRenameEntry> Renames,
		IReadOnlyList<Guid> Archive,
		IReadOnlyList<YearRollCreateEntry> Create);

	[HttpPost("year-roll")]
	[Authorize(Roles = Roles.Admin)]
	public async Task<ActionResult> YearRoll([FromBody] YearRollRequest req, CancellationToken cancellationToken) =>
		await classes.YearRollAsync(req, cancellationToken) switch
		{
			ClassService.YearRollResult.RenamedAndArchived =>
				ValidationProblem("A class cannot be both renamed and archived in the same year-roll."),
			ClassService.YearRollResult.DuplicateNames =>
				ValidationProblem("Two or more classes would receive the same new name."),
			_ => NoContent(),
		};
}
