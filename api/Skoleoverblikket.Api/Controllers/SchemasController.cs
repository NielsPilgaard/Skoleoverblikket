using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Services;
using Skoleoverblikket.Api.Auth;
using Skoleoverblikket.Api.Tenancy;

namespace Skoleoverblikket.Api.Controllers;

[ApiController]
[Route("api/v1/classes/{classId:guid}/schemas")]
[Authorize]
public sealed class SchemasController(AppDbContext db, ITenantContext tenant, SchemaService schemas, ConflictDetectionService conflicts, IAuthorizationService authz)
	: ControllerBase
{
	public record SlotDto(
		Guid Id,
		Guid TimeSlotId,
		DayOfWeek Weekday,
		Guid CourseId,
		string CourseName,
		Guid TeacherId,
		string TeacherName,
		Guid? RoomId,
		string? RoomName,
		Guid? AideId,
		string? AideName);

	public record SchemaDetailDto(
		SchemaDto Schema,
		IReadOnlyList<SlotDto> Slots,
		IReadOnlyList<ConflictInfo> Conflicts,
		bool CanEdit,
		bool CanImport);

	public record SlotsAndConflictsDto(IReadOnlyList<SlotDto> Slots, IReadOnlyList<ConflictInfo> Conflicts);

	public record UpsertSlotRequest(
		[Required] Guid TimeSlotId,
		DayOfWeek Weekday,
		[Required] Guid CourseId,
		[Required] Guid TeacherId,
		Guid? RoomId,
		Guid? AideId);

	[HttpGet]
	[Authorize(Roles = $"{Roles.Admin},{Roles.Staff},{Roles.Parent},{Roles.Board}")]
	public async Task<ActionResult<List<SchemaDto>>> GetAll(Guid classId, CancellationToken cancellationToken)
	{
		if (User.IsInRole(Roles.Board))
		{
			var boardResult = await authz.AuthorizeAsync(User, null, Policies.CanAccessTeacherData);
			if (!boardResult.Succeeded)
			{
				return Forbid();
			}
		}

		var authResult = await authz.AuthorizeAsync(User, classId, Policies.ParentClassAccess);
		if (!authResult.Succeeded)
		{
			return Forbid();
		}

		var schemas = await db.Schemas
							  .AsNoTracking()
							  .Where(s => s.ClassId == classId)
							  .OrderByDescending(s => s.CreatedAt)
							  .Select(s => new SchemaDto(s.Id, s.ClassId, s.Name, s.StartDate, s.EndDate))
							  .ToListAsync(cancellationToken);

		return Ok(schemas);
	}

	[HttpGet("{schemaId:guid}")]
	[Authorize(Roles = $"{Roles.Admin},{Roles.Staff},{Roles.Parent},{Roles.Board}")]
	public async Task<ActionResult<SchemaDetailDto>> GetById(
		Guid classId, Guid schemaId, [FromServices] SchemaImportService import, CancellationToken cancellationToken)
	{
		if (User.IsInRole(Roles.Board))
		{
			var boardResult = await authz.AuthorizeAsync(User, null, Policies.CanAccessTeacherData);
			if (!boardResult.Succeeded)
			{
				return Forbid();
			}
		}

		var authResult = await authz.AuthorizeAsync(User, classId, Policies.ParentClassAccess);
		if (!authResult.Succeeded)
		{
			return Forbid();
		}

		var schema = await db.Schemas.FirstOrDefaultAsync(s => s.Id == schemaId && s.ClassId == classId, cancellationToken);
		if (schema is null)
		{
			return NotFound();
		}

		var slots = await GetSlotDtos(schemaId, cancellationToken);
		var conflictList = await conflicts.DetectAsync(schemaId, cancellationToken);
		// Staff read every class's schema, so the builder needs to know when to show it read-only.
		var canEdit = (await authz.AuthorizeAsync(User, classId, Policies.EditClass)).Succeeded;

		return Ok(new SchemaDetailDto(
					  new SchemaDto(schema.Id, schema.ClassId, schema.Name, schema.StartDate, schema.EndDate),
					  slots,
					  conflictList,
					  canEdit,
					  CanImport: User.IsInRole(Roles.Admin) && await import.IsAvailableAsync(cancellationToken)));
	}

	[HttpPost]
	public async Task<ActionResult<SchemaDto>> Create(Guid classId, [FromBody] CreateSchemaRequest req,
		CancellationToken cancellationToken)
	{
		var authResult = await authz.AuthorizeAsync(User, classId, Policies.EditClass);
		if (!authResult.Succeeded)
		{
			return Forbid();
		}

		return await schemas.CreateAsync(classId, req, cancellationToken) is { } schema
			? CreatedAtAction(nameof(GetById), new { classId, schemaId = schema.Id }, schema)
			: NotFound();
	}

	[HttpPut("{schemaId:guid}/daterange")]
	public async Task<ActionResult<SchemaDto>> SetDateRange(Guid classId, Guid schemaId,
		[FromBody] SetDateRangeRequest req, CancellationToken cancellationToken)
	{
		var authResult = await authz.AuthorizeAsync(User, classId, Policies.EditClass);
		if (!authResult.Succeeded)
		{
			return Forbid();
		}

		var (status, schema) = await schemas.SetDateRangeAsync(classId, schemaId, req, cancellationToken);
		return status switch
		{
			SchemaService.DateRangeStatus.Ok => Ok(schema),
			SchemaService.DateRangeStatus.NotFound => NotFound(),
			_ => Problem(
				title: "Ugyldig datoperiode",
				detail: "Startdato skal være før eller lig med slutdato.",
				statusCode: 422),
		};
	}

	[HttpPost("{schemaId:guid}/copy")]
	public async Task<ActionResult<SchemaDto>> Copy(Guid classId, Guid schemaId,
		[FromBody] CopySchemaRequest req, CancellationToken cancellationToken)
	{
		var authResult = await authz.AuthorizeAsync(User, classId, Policies.EditClass);
		if (!authResult.Succeeded)
		{
			return Forbid();
		}

		return await CopyAsync(classId, schemaId, classId, req, cancellationToken);
	}

	[HttpPost("{schemaId:guid}/copy-to/{targetClassId:guid}")]
	public async Task<ActionResult<SchemaDto>> CopyToClass(Guid classId, Guid schemaId, Guid targetClassId,
		[FromBody] CopySchemaRequest req, CancellationToken cancellationToken)
	{
		var sourceAuthResult = await authz.AuthorizeAsync(User, classId, Policies.EditClass);
		if (!sourceAuthResult.Succeeded)
		{
			return Forbid();
		}

		var authResult = await authz.AuthorizeAsync(User, targetClassId, Policies.EditClass);
		if (!authResult.Succeeded)
		{
			return Forbid();
		}

		return await CopyAsync(classId, schemaId, targetClassId, req, cancellationToken);
	}

	private async Task<ActionResult<SchemaDto>> CopyAsync(
		Guid classId, Guid schemaId, Guid targetClassId, CopySchemaRequest req, CancellationToken cancellationToken) =>
		await schemas.CopyAsync(classId, schemaId, targetClassId, req, cancellationToken) is { } copy
			? CreatedAtAction(nameof(GetById), new { classId = targetClassId, schemaId = copy.Id }, copy)
			: NotFound();

	[HttpPut("{schemaId:guid}/rename")]
	public async Task<ActionResult<SchemaDto>> Rename(Guid classId, Guid schemaId,
		[FromBody] RenameSchemaRequest req, CancellationToken cancellationToken)
	{
		var authResult = await authz.AuthorizeAsync(User, classId, Policies.EditClass);
		if (!authResult.Succeeded)
		{
			return Forbid();
		}

		return await schemas.RenameAsync(classId, schemaId, req, cancellationToken) is { } schema ? Ok(schema) : NotFound();
	}

	[HttpDelete("{schemaId:guid}")]
	public async Task<ActionResult> Delete(Guid classId, Guid schemaId, CancellationToken cancellationToken)
	{
		var authResult = await authz.AuthorizeAsync(User, classId, Policies.EditClass);
		if (!authResult.Succeeded)
		{
			return Forbid();
		}

		return await schemas.DeleteAsync(classId, schemaId, cancellationToken) ? NoContent() : NotFound();
	}

	[HttpGet("{schemaId:guid}/slots")]
	[Authorize(Roles = $"{Roles.Admin},{Roles.Staff},{Roles.Parent},{Roles.Board}")]
	public async Task<ActionResult<List<SlotDto>>> GetSlots(Guid classId, Guid schemaId, CancellationToken cancellationToken)
	{
		if (User.IsInRole(Roles.Board))
		{
			var boardResult = await authz.AuthorizeAsync(User, null, Policies.CanAccessTeacherData);
			if (!boardResult.Succeeded)
			{
				return Forbid();
			}
		}

		var authResult = await authz.AuthorizeAsync(User, classId, Policies.ParentClassAccess);
		if (!authResult.Succeeded)
		{
			return Forbid();
		}

		var schemaExists = await db.Schemas.AnyAsync(s => s.Id == schemaId && s.ClassId == classId, cancellationToken);

		return schemaExists
				   ? Ok(await GetSlotDtos(schemaId, cancellationToken))
				   : NotFound();
	}

	[HttpPut("{schemaId:guid}/slots")]
	public async Task<ActionResult<SlotsAndConflictsDto>> UpsertSlot(Guid classId, Guid schemaId,
		[FromBody] UpsertSlotRequest req, CancellationToken cancellationToken)
	{
		var authResult = await authz.AuthorizeAsync(User, classId, Policies.EditClass);
		if (!authResult.Succeeded)
		{
			return Forbid();
		}

		var schema = await db.Schemas.FirstOrDefaultAsync(s => s.Id == schemaId && s.ClassId == classId, cancellationToken);
		if (schema is null)
		{
			return NotFound();
		}

		var slot = await db.SchemaSlots.FirstOrDefaultAsync(
					   s => s.SchemaId == schemaId && s.TimeSlotId == req.TimeSlotId && s.Weekday == req.Weekday,
					   cancellationToken);

		if (slot is null)
		{
			slot = new SchemaSlot
			{
				Id = Guid.NewGuid(),
				TenantId = tenant.TenantId,
				SchemaId = schemaId,
				TimeSlotId = req.TimeSlotId,
				Weekday = req.Weekday,
				CourseId = req.CourseId,
				TeacherId = req.TeacherId,
				RoomId = req.RoomId,
				AideId = req.AideId,
			};

			db.SchemaSlots.Add(slot);
		}
		else
		{
			slot.CourseId = req.CourseId;
			slot.TeacherId = req.TeacherId;
			slot.RoomId = req.RoomId;
			slot.AideId = req.AideId;
		}

		await db.SaveChangesAsync(cancellationToken);

		// Return updated slot list + conflicts
		var slots = await GetSlotDtos(schemaId, cancellationToken);
		var conflictList = await conflicts.DetectAsync(schemaId, cancellationToken);
		return Ok(new SlotsAndConflictsDto(slots, conflictList));
	}

	[HttpDelete("{schemaId:guid}/slots/{timeSlotId:guid}/{weekday:int}")]
	public async Task<ActionResult<SlotsAndConflictsDto>> DeleteSlot(Guid classId, Guid schemaId, Guid timeSlotId,
		int weekday, CancellationToken cancellationToken)
	{
		// Validate weekday is in valid range (0-6 for DayOfWeek enum)
		if (weekday is < 0 or > 6)
		{
			return BadRequest(new ProblemDetails
			{
				Title = "Ugyldigt ugedag",
				Detail = "Ugedagen skal være mellem 0 (søndag) og 6 (lørdag).",
				Status = 400
			});
		}

		var authResult = await authz.AuthorizeAsync(User, classId, Policies.EditClass);
		if (!authResult.Succeeded)
		{
			return Forbid();
		}

		var schemaExists = await db.Schemas.AnyAsync(s => s.Id == schemaId && s.ClassId == classId, cancellationToken);
		if (!schemaExists)
		{
			return NotFound();
		}

		var slot = await db.SchemaSlots.FirstOrDefaultAsync(
					   s => s.SchemaId == schemaId && s.TimeSlotId == timeSlotId && s.Weekday == (DayOfWeek)weekday,
					   cancellationToken);

		if (slot is null)
		{
			return NotFound();
		}

		db.SchemaSlots.Remove(slot);
		await db.SaveChangesAsync(cancellationToken);

		var slots = await GetSlotDtos(schemaId, cancellationToken);
		var conflictList = await conflicts.DetectAsync(schemaId, cancellationToken);
		return Ok(new SlotsAndConflictsDto(slots, conflictList));
	}

	/// <summary>Reads an old schedule (CSV, Excel, PDF) and suggests lessons. Saves nothing.</summary>
	[HttpPost("{schemaId:guid}/import")]
	[Authorize(Roles = Roles.Admin)]
	[Consumes("multipart/form-data")]
	// Room for the multipart headers, so a file just over the limit gets the message below.
	[RequestSizeLimit(SchemaImportService.MaxFileBytes + 1024 * 1024)]
	public async Task<ActionResult<SchemaImportSuggestionResponse>> Import(
		Guid classId, Guid schemaId, IFormFile file, [FromServices] SchemaImportService import, CancellationToken cancellationToken)
	{
		await using var stream = file.OpenReadStream();
		var (status, suggestions) = await import.SuggestAsync(classId, schemaId, file.FileName, file.Length, stream, cancellationToken);

		return status switch
		{
			SchemaImportService.Status.Ok => Ok(suggestions),
			SchemaImportService.Status.NotFound => NotFound(),
			SchemaImportService.Status.NoTimeSlots => ImportProblem(422, "Opsæt skemaets lektionsstruktur først, så lektionerne kan placeres."),
			SchemaImportService.Status.UnsupportedType => ImportProblem(422, "Vælg en fil af typen Excel (.xlsx), CSV eller PDF. En ældre Excel-fil (.xls) skal først gemmes som .xlsx."),
			SchemaImportService.Status.TooLarge => ImportProblem(422, "Filen må højst fylde 10 MB."),
			SchemaImportService.Status.Unreadable => ImportProblem(422, "Filen kunne ikke læses. Den kan være beskadiget eller beskyttet med adgangskode."),
			SchemaImportService.Status.NoText => ImportProblem(422, "Der er ingen tekst i filen, som vi kan læse. Er skemaet scannet, så prøv en tydeligere scanning. Er det et billede, så gem det som PDF. Excel og CSV virker også."),
			SchemaImportService.Status.TooMuchText => ImportProblem(422, "Filen er for lang. Prøv med en fil, der kun har klassens eget skema."),
			SchemaImportService.Status.NoLessons => ImportProblem(422, "Vi fandt ingen lektioner til klassen i filen. Tjek, at det er det rigtige skema."),
			SchemaImportService.Status.BudgetUsed => ImportProblem(429, "Skolen har brugt den AI, der er med i abonnementet denne måned. I kan importere igen fra den 1. i næste måned, eller tilføje lektionerne selv."),
			// 402 makes the dialog link to Abonnement.
			SchemaImportService.Status.FreeBudgetUsed => ImportProblem(402, "Skolen har brugt den AI, der er gratis hver måned. Med et abonnement kan I bruge mere."),
			SchemaImportService.Status.Disabled => ImportProblem(403, "AI-funktioner er slået fra for skolen. En administrator kan slå dem til under Skoleindstillinger."),
			_ => ImportProblem(503, "Skemaimport virker ikke lige nu. Prøv igen senere, eller tilføj lektionerne selv."),
		};
	}

	private ObjectResult ImportProblem(int statusCode, string detail) =>
		Problem(title: "Skemaet kunne ikke importeres", detail: detail, statusCode: statusCode);

	[HttpGet("{schemaId:guid}/conflicts")]
	[Authorize(Roles = $"{Roles.Admin},{Roles.Staff},{Roles.Parent},{Roles.Board}")]
	public async Task<ActionResult<List<ConflictInfo>>> GetConflicts(Guid classId, Guid schemaId, CancellationToken cancellationToken)
	{
		if (User.IsInRole(Roles.Board))
		{
			var boardResult = await authz.AuthorizeAsync(User, null, Policies.CanAccessTeacherData);
			if (!boardResult.Succeeded)
			{
				return Forbid();
			}
		}

		var authResult = await authz.AuthorizeAsync(User, classId, Policies.ParentClassAccess);
		if (!authResult.Succeeded)
		{
			return Forbid();
		}

		var schemaExists = await db.Schemas.AnyAsync(s => s.Id == schemaId && s.ClassId == classId, cancellationToken);

		return schemaExists
				   ? Ok(await conflicts.DetectAsync(schemaId, cancellationToken))
				   : NotFound();
	}

	private async Task<IReadOnlyList<SlotDto>> GetSlotDtos(Guid schemaId, CancellationToken cancellationToken) =>
		await db.SchemaSlots
				.AsNoTrackingWithIdentityResolution()
				.Where(s => s.SchemaId == schemaId)
				.Include(s => s.Course)
				.Include(s => s.Teacher)
				.Include(s => s.Room)
				.Include(s => s.Aide)
				.Select(s => new SlotDto(
							s.Id,
							s.TimeSlotId,
							s.Weekday,
							s.CourseId,
							s.Course.Name,
							s.TeacherId,
							s.Teacher.Name,
							s.RoomId,
							s.Room != null ? s.Room.Name : null,
							s.AideId,
							s.Aide != null ? s.Aide.Name : null))
				.ToListAsync(cancellationToken);
}
