using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Skoleoverblikket.Api.Services;
using Skoleoverblikket.Api.Auth;

namespace Skoleoverblikket.Api.Controllers;

[ApiController]
[Route("api/v1/classes/{classId:guid}/schemas")]
[Authorize]
public sealed class SchemasController(SchemaService schemas, IAuthorizationService authz)
	: ControllerBase
{
	public record SchemaDetailDto(
		SchemaDto Schema,
		IReadOnlyList<SchemaSlotDto> Slots,
		IReadOnlyList<ConflictInfo> Conflicts,
		bool CanEdit,
		bool CanImport);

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

		return Ok(await schemas.GetForClassAsync(classId, cancellationToken));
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

		if (await schemas.GetAsync(classId, schemaId, cancellationToken) is not { } schema
			|| await schemas.GetSlotsAndConflictsAsync(classId, schemaId, cancellationToken) is not { } content)
		{
			return NotFound();
		}

		// Staff read every class's schema, so the builder needs to know when to show it read-only.
		var canEdit = (await authz.AuthorizeAsync(User, classId, Policies.EditClass)).Succeeded;

		return Ok(new SchemaDetailDto(
					  schema,
					  content.Slots,
					  content.Conflicts,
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
			_ => InvalidDateRange(),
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
		Guid classId, Guid schemaId, Guid targetClassId, CopySchemaRequest req, CancellationToken cancellationToken)
	{
		var (status, copy) = await schemas.CopyAsync(classId, schemaId, targetClassId, req, cancellationToken);
		return status switch
		{
			SchemaService.DateRangeStatus.Ok => CreatedAtAction(nameof(GetById), new { classId = targetClassId, schemaId = copy!.Id }, copy),
			SchemaService.DateRangeStatus.NotFound => NotFound(),
			_ => InvalidDateRange(),
		};
	}

	private ObjectResult InvalidDateRange() =>
		Problem(title: "Ugyldig datoperiode", detail: "Startdato skal være før eller lig med slutdato.", statusCode: 422);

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
	public async Task<ActionResult<List<SchemaSlotDto>>> GetSlots(Guid classId, Guid schemaId, CancellationToken cancellationToken)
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

		return await schemas.GetSlotsAsync(classId, schemaId, cancellationToken) is { } slots ? Ok(slots) : NotFound();
	}

	[HttpPut("{schemaId:guid}/slots")]
	public async Task<ActionResult<SavedSlotDto>> UpsertSlot(Guid classId, Guid schemaId,
		[FromBody] UpsertSlotRequest req, CancellationToken cancellationToken)
	{
		var authResult = await authz.AuthorizeAsync(User, classId, Policies.EditClass);
		if (!authResult.Succeeded)
		{
			return Forbid();
		}

		var (status, removedSubstitutes) = await schemas.UpsertSlotAsync(classId, schemaId, req, cancellationToken);
		return await SlotSavedAsync(classId, schemaId, status, removedSubstitutes, cancellationToken);
	}

	/// <summary>Moves a lektion to another cell, and swaps the two when the cell is taken.</summary>
	[HttpPost("{schemaId:guid}/slots/{slotId:guid}/move")]
	[Authorize(Roles = Roles.Staff)]
	public async Task<ActionResult<SavedSlotDto>> MoveSlot(Guid classId, Guid schemaId, Guid slotId,
		[FromBody] MoveSlotRequest req, CancellationToken cancellationToken)
	{
		var authResult = await authz.AuthorizeAsync(User, classId, Policies.EditClass);
		if (!authResult.Succeeded)
		{
			return Forbid();
		}

		var (status, removedSubstitutes) = await schemas.MoveSlotAsync(classId, schemaId, slotId, req, cancellationToken);
		return await SlotSavedAsync(classId, schemaId, status, removedSubstitutes, cancellationToken);
	}

	private async Task<ActionResult<SavedSlotDto>> SlotSavedAsync(
		Guid classId, Guid schemaId, SchemaService.SaveSlotStatus status, IReadOnlyList<RemovedSubstituteDto> removedSubstitutes,
		CancellationToken cancellationToken)
	{
		if (status != SchemaService.SaveSlotStatus.Ok)
		{
			return SlotNotSaved(status);
		}

		return await schemas.GetSlotsAndConflictsAsync(classId, schemaId, cancellationToken) is { } saved
			? Ok(new SavedSlotDto(saved.Slots, saved.Conflicts, removedSubstitutes))
			: NotFound();
	}

	private ActionResult SlotNotSaved(SchemaService.SaveSlotStatus status) => status switch
	{
		SchemaService.SaveSlotStatus.NotFound => NotFound(),
		SchemaService.SaveSlotStatus.UnknownStaff => Problem(
			title: "Ukendt medarbejder",
			detail: "En af medarbejderne findes ikke længere. Genindlæs siden, og prøv igen.",
			statusCode: 422),
		_ => Problem(
			title: "Ugyldigt tidspunkt",
			detail: "Tidspunktet er ikke en lektion i skemaets lektionsstruktur. Genindlæs siden, og prøv igen.",
			statusCode: 422),
	};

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

		return await schemas.DeleteSlotAsync(classId, schemaId, timeSlotId, (DayOfWeek)weekday, cancellationToken)
			? Ok(await schemas.GetSlotsAndConflictsAsync(classId, schemaId, cancellationToken))
			: NotFound();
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

		return await schemas.GetConflictsAsync(classId, schemaId, cancellationToken) is { } conflicts ? Ok(conflicts) : NotFound();
	}
}
