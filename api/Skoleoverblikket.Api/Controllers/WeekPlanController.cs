using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Skoleoverblikket.Api.Auth;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Services;
using Skoleoverblikket.Api.Storage;
using Skoleoverblikket.Api.Tenancy;
using static Skoleoverblikket.Api.Services.WeekPlanService;

namespace Skoleoverblikket.Api.Controllers;

[ApiController]
[Route("api/v1/classes/{classId:guid}/week-plan")]
[Authorize]
public sealed class WeekPlanController(AppDbContext db, ITenantContext tenant, IAuthorizationService authz, WeekPlanService weekPlans, IObjectStorage storage) : ControllerBase
{
	public record WeekPlanSlotDto(
		Guid Id,
		Guid SchemaSlotId,
		DayOfWeek Weekday,
		Guid TimeSlotId,
		string TimeSlotLabel,
		TimeOnly StartTime,
		TimeOnly EndTime,
		Guid CourseId,
		string CourseName,
		Guid? OriginalCourseId,
		string? OriginalCourseName,
		string? Description,
		string? Lektier,
		IReadOnlyList<WeekPlanSlotFileDto> Files,
		Guid? SubstituteTeacherId,
		string? SubstituteTeacherName,
		Guid? SubstituteAideId,
		string? SubstituteAideName,
		Guid WeekPlanId);

	public record HolidayDayDto(DayOfWeek Weekday, string Title);

	public record BreakTimeSlotDto(Guid TimeSlotId, string TimeSlotLabel, TimeOnly StartTime, TimeOnly EndTime);

	public record WeekPlanDto(
		Guid Id,
		Guid ClassId,
		int IsoYear,
		int IsoWeek,
		DateOnly WeekStartDate,
		DateOnly WeekEndDate,
		bool IsHolidayWeek,
		string? HolidayTitle,
		IReadOnlyList<HolidayDayDto> HolidayDays,
		IReadOnlyList<BreakTimeSlotDto> BreakSlots,
		IReadOnlyList<WeekPlanSlotDto> Slots,
		string? Notes,
		string? NotesUpdatedBy,
		DateTimeOffset? NotesUpdatedAt,
		bool CanSuggest = false);

	public record UpsertWeekPlanSlotRequest(
		Guid SchemaSlotId,
		string? Description,
		string? Lektier,
		Guid? OverrideCourseId);

	public record AddFileToSlotRequest(Guid SchoolFileId);

	public record UpdateNotesRequest([StringLength(8000)] string? Notes);

	[HttpGet]
	[Authorize(Roles = $"{Roles.Staff},{Roles.Parent}")]
	public async Task<ActionResult<WeekPlanDto>> GetWeekPlan(
		Guid classId,
		[FromQuery] int? isoYear,
		[FromQuery] int? isoWeek,
		[FromQuery] Guid? schemaId,
		[FromServices] WeekPlanSuggestionService suggestions,
		CancellationToken cancellationToken)
	{
		if (isoYear is null || isoWeek is null)
		{
			return Problem("isoYear og isoWeek er påkrævet", statusCode: 400);
		}

		if (!IsoWeekValidation.IsValid(isoYear.Value, isoWeek.Value))
		{
			return Problem("Ugyldigt årstal eller ugenummer", statusCode: 400);
		}

		// Staff read every class; a parent only the classes their children are in.
		var readResult = await authz.AuthorizeAsync(User, classId, Policies.ParentClassAccess);
		if (!readResult.Succeeded)
		{
			return Forbid();
		}

		var klass = await db.Classes.AsNoTracking().FirstOrDefaultAsync(c => c.Id == classId, cancellationToken);
		if (klass is null)
		{
			return NotFound();
		}

		var weekStart = DateOnly.FromDateTime(ISOWeek.ToDateTime(isoYear.Value, isoWeek.Value, DayOfWeek.Monday));
		var weekEnd = weekStart.AddDays(4);

		var holidays = await db.CalendarEntries
			.AsNoTracking()
			.Where(e =>
				(e.Type == CalendarEntryType.Ferie || e.Type == CalendarEntryType.Lukkedag) &&
				e.StartDate <= weekEnd && e.EndDate >= weekStart)
			.OrderBy(e => e.StartDate)
			.ToListAsync(cancellationToken);

		// Only treat the entire week as a holiday if the full Mon–Fri span is covered.
		var isHolidayWeek = holidays.Count > 0 && IsFullWeekCovered(holidays, weekStart, weekEnd);
		var holidayTitle = holidays.FirstOrDefault()?.Title;

		var holidayDays = new List<HolidayDayDto>();
		for (var d = 0; d < 5; d++)
		{
			var date = weekStart.AddDays(d);
			var covering = holidays.FirstOrDefault(h => h.StartDate <= date && h.EndDate >= date);
			if (covering is not null)
			{
				holidayDays.Add(new HolidayDayDto(date.DayOfWeek, covering.Title));
			}
		}

		var today = DateOnly.FromDateTime(DateTime.UtcNow);
		var activeSchema = schemaId.HasValue
			? await db.Schemas.AsNoTracking().FirstOrDefaultAsync(s => s.ClassId == classId && s.Id == schemaId.Value, cancellationToken)
			: await db.Schemas.AsNoTracking().FirstOrDefaultAsync(s => s.ClassId == classId && s.StartDate <= today && s.EndDate >= today, cancellationToken);

		if (activeSchema is null)
		{
			var weekPlanNoSchema = await db.WeekPlans
				.AsNoTracking()
				.FirstOrDefaultAsync(w => w.ClassId == classId && w.IsoYear == isoYear.Value && w.IsoWeek == isoWeek.Value, cancellationToken);

			return Ok(new WeekPlanDto(
				weekPlanNoSchema?.Id ?? Guid.Empty, classId, isoYear.Value, isoWeek.Value,
				weekStart, weekEnd, isHolidayWeek, holidayTitle, holidayDays, [], [],
				weekPlanNoSchema?.Notes, weekPlanNoSchema?.NotesUpdatedBy, weekPlanNoSchema?.NotesUpdatedAt));
		}

		var schemaSlots = await db.SchemaSlots
			.AsNoTracking()
			.Include(s => s.TimeSlot)
			.Include(s => s.Course)
			.Where(s => s.SchemaId == activeSchema.Id)
			.ToListAsync(cancellationToken);

		var weekPlan = await db.WeekPlans
			.Include(w => w.Slots)
				.ThenInclude(s => s.Files)
					.ThenInclude(f => f.SchoolFile)
			.Include(w => w.Slots)
				.ThenInclude(s => s.OverrideCourse)
			.Include(w => w.Slots)
				.ThenInclude(s => s.SubstituteTeacher)
			.Include(w => w.Slots)
				.ThenInclude(s => s.SubstituteAide)
			.AsSplitQuery()
			.FirstOrDefaultAsync(w => w.ClassId == classId && w.IsoYear == isoYear.Value && w.IsoWeek == isoWeek.Value, cancellationToken);

		var breakSlots = schemaSlots
			.Where(ss => ss.TimeSlot.IsBreak)
			.GroupBy(ss => ss.TimeSlotId)
			.Select(g =>
			{
				var ts = g.First().TimeSlot;
				return new BreakTimeSlotDto(ts.Id, ts.Label ?? ts.SortOrder.ToString(), ts.StartTime, ts.EndTime);
			})
			.OrderBy(b => b.StartTime)
			.ToList();

		var holidayWeekdays = holidayDays.Select(h => h.Weekday).ToHashSet();

		var slotDtos = schemaSlots
			.Where(ss => !ss.TimeSlot.IsBreak && !holidayWeekdays.Contains(ss.Weekday))
			.Select(ss =>
		{
			var wps = weekPlan?.Slots.FirstOrDefault(s => s.SchemaSlotId == ss.Id);
			var effectiveCourse = wps?.OverrideCourse ?? ss.Course;
			var timeSlotLabel = ss.TimeSlot.Label ?? ss.TimeSlot.SortOrder.ToString();

			return new WeekPlanSlotDto(
				Id: wps?.Id ?? Guid.Empty,
				SchemaSlotId: ss.Id,
				Weekday: ss.Weekday,
				TimeSlotId: ss.TimeSlotId,
				TimeSlotLabel: timeSlotLabel,
				StartTime: ss.TimeSlot.StartTime,
				EndTime: ss.TimeSlot.EndTime,
				CourseId: effectiveCourse.Id,
				CourseName: effectiveCourse.Name,
				OriginalCourseId: wps?.OverrideCourseId.HasValue == true ? ss.CourseId : null,
				OriginalCourseName: wps?.OverrideCourseId.HasValue == true ? ss.Course.Name : null,
				Description: wps?.Description,
				Lektier: wps?.Lektier,
				Files: (wps?.Files ?? [])
					.Select(f => new WeekPlanSlotFileDto(f.Id, f.SchoolFileId, f.SchoolFile.FileName, storage.GetDownloadUrl(f.SchoolFile.StorageKey)))
					.ToList(),
				SubstituteTeacherId: wps?.SubstituteTeacherId,
				SubstituteTeacherName: wps?.SubstituteTeacher?.Name,
				SubstituteAideId: wps?.SubstituteAideId,
				SubstituteAideName: wps?.SubstituteAide?.Name,
				WeekPlanId: weekPlan?.Id ?? Guid.Empty
			);
		}).ToList();

		return Ok(new WeekPlanDto(
			Id: weekPlan?.Id ?? Guid.Empty,
			ClassId: classId,
			IsoYear: isoYear.Value,
			IsoWeek: isoWeek.Value,
			WeekStartDate: weekStart,
			WeekEndDate: weekEnd,
			IsHolidayWeek: isHolidayWeek,
			HolidayTitle: holidayTitle,
			HolidayDays: holidayDays,
			BreakSlots: breakSlots,
			Slots: slotDtos,
			Notes: weekPlan?.Notes,
			NotesUpdatedBy: weekPlan?.NotesUpdatedBy,
			NotesUpdatedAt: weekPlan?.NotesUpdatedAt,
			CanSuggest: User.IsInRole(Roles.Staff) && await suggestions.IsAvailableAsync(cancellationToken)));
	}

	[HttpPut("slots")]
	public async Task<ActionResult<WeekPlanSlotDto>> UpsertSlot(
		Guid classId,
		[FromQuery] int? isoYear,
		[FromQuery] int? isoWeek,
		[FromQuery] Guid? schemaId,
		[FromBody] UpsertWeekPlanSlotRequest req,
		CancellationToken cancellationToken)
	{
		if (isoYear is null || isoWeek is null)
		{
			return Problem("isoYear og isoWeek er påkrævet", statusCode: 400);
		}

		if (!IsoWeekValidation.IsValid(isoYear.Value, isoWeek.Value))
		{
			return Problem("Ugyldigt årstal eller ugenummer", statusCode: 400);
		}

		var klass = await db.Classes.FirstOrDefaultAsync(c => c.Id == classId, cancellationToken);
		if (klass is null)
		{
			return NotFound();
		}

		var today2 = DateOnly.FromDateTime(DateTime.UtcNow);
		var activeSchema = schemaId.HasValue
			? await db.Schemas.FirstOrDefaultAsync(s => s.ClassId == classId && s.Id == schemaId.Value, cancellationToken)
			: await db.Schemas
				.FirstOrDefaultAsync(s => s.ClassId == classId && s.StartDate <= today2 && s.EndDate >= today2, cancellationToken);

		var schemaSlot = activeSchema is null
			? null
			: await db.SchemaSlots
				.Include(s => s.TimeSlot)
				.Include(s => s.Course)
				.FirstOrDefaultAsync(s => s.SchemaId == activeSchema.Id && s.Id == req.SchemaSlotId, cancellationToken);

		if (schemaSlot is null)
		{
			return Problem("SchemaSlotId tilhører ikke det aktive skema for denne klasse", statusCode: 400);
		}

		var authResult = await authz.AuthorizeAsync(User, (classId, req.SchemaSlotId), Policies.EditWeekPlan);
		if (!authResult.Succeeded)
		{
			return Forbid();
		}

		if (req.OverrideCourseId.HasValue)
		{
			var courseExists = await db.Courses.AnyAsync(c => c.Id == req.OverrideCourseId.Value, cancellationToken);
			if (!courseExists)
			{
				return Problem("OverrideCourseId findes ikke under denne lejer", statusCode: 400);
			}
		}

		var weekPlan = await weekPlans.GetOrCreateWeekPlanAsync(classId, isoYear.Value, isoWeek.Value, cancellationToken);
		var slot = await weekPlans.GetOrAddSlotAsync(weekPlan, req.SchemaSlotId, cancellationToken);
		if (db.Entry(slot).State != EntityState.Added)
		{
			await db.Entry(slot).Collection(s => s.Files).Query().Include(f => f.SchoolFile).LoadAsync(cancellationToken);
		}

		slot.Description = req.Description;
		slot.Lektier = req.Lektier;
		slot.OverrideCourseId = req.OverrideCourseId;
		slot.UpdatedAt = DateTimeOffset.UtcNow;

		await db.SaveChangesAsync(cancellationToken);

		// Reload to get navigation props
		await db.Entry(slot).Reference(s => s.OverrideCourse).LoadAsync(cancellationToken);
		await db.Entry(slot).Reference(s => s.SubstituteTeacher).LoadAsync(cancellationToken);
		await db.Entry(slot).Reference(s => s.SubstituteAide).LoadAsync(cancellationToken);

		var effectiveCourse = slot.OverrideCourse ?? schemaSlot.Course;
		var timeSlotLabel = schemaSlot.TimeSlot.Label ?? schemaSlot.TimeSlot.SortOrder.ToString();

		return Ok(new WeekPlanSlotDto(
			Id: slot.Id,
			SchemaSlotId: schemaSlot.Id,
			Weekday: schemaSlot.Weekday,
			TimeSlotId: schemaSlot.TimeSlotId,
			TimeSlotLabel: timeSlotLabel,
			StartTime: schemaSlot.TimeSlot.StartTime,
			EndTime: schemaSlot.TimeSlot.EndTime,
			CourseId: effectiveCourse.Id,
			CourseName: effectiveCourse.Name,
			OriginalCourseId: slot.OverrideCourseId.HasValue ? schemaSlot.CourseId : null,
			OriginalCourseName: slot.OverrideCourseId.HasValue ? schemaSlot.Course.Name : null,
			Description: slot.Description,
			Lektier: slot.Lektier,
			Files: slot.Files
				.Select(f => new WeekPlanSlotFileDto(f.Id, f.SchoolFileId, f.SchoolFile.FileName, storage.GetDownloadUrl(f.SchoolFile.StorageKey)))
				.ToList(),
			SubstituteTeacherId: slot.SubstituteTeacherId,
			SubstituteTeacherName: slot.SubstituteTeacher?.Name,
			SubstituteAideId: slot.SubstituteAideId,
			SubstituteAideName: slot.SubstituteAide?.Name,
			WeekPlanId: weekPlan.Id
		));
	}

	[HttpPut("notes")]
	public async Task<ActionResult<NotesDto>> UpdateNotes(
		Guid classId,
		[FromQuery] int? isoYear,
		[FromQuery] int? isoWeek,
		[FromBody] UpdateNotesRequest req,
		CancellationToken cancellationToken)
	{
		if (isoYear is null || isoWeek is null)
		{
			return Problem("isoYear og isoWeek er påkrævet", statusCode: 400);
		}

		if (!IsoWeekValidation.IsValid(isoYear.Value, isoWeek.Value))
		{
			return Problem("Ugyldigt årstal eller ugenummer", statusCode: 400);
		}

		var klass = await db.Classes.FirstOrDefaultAsync(c => c.Id == classId, cancellationToken);
		if (klass is null)
		{
			return NotFound();
		}

		var authResult = await authz.AuthorizeAsync(User, (classId, Guid.Empty), Policies.EditWeekPlan);
		if (!authResult.Succeeded)
		{
			return Forbid();
		}

		var notes = await weekPlans.UpdateNotesAsync(
			classId, isoYear.Value, isoWeek.Value, req.Notes, User.GetKeycloakSubject(), User.GetDisplayName(), cancellationToken);

		return Ok(notes);
	}

	[HttpPost("slots/{slotId:guid}/files")]
	public async Task<ActionResult<WeekPlanSlotFileDto>> AddFile(
		Guid classId,
		Guid slotId,
		[FromBody] AddFileToSlotRequest req,
		CancellationToken cancellationToken)
	{
		var slot = await db.WeekPlanSlots
			.Include(s => s.WeekPlan)
			.FirstOrDefaultAsync(s => s.Id == slotId && s.WeekPlan.ClassId == classId, cancellationToken);

		if (slot is null)
		{
			return NotFound();
		}

		var authResult = await authz.AuthorizeAsync(User, (classId, slot.SchemaSlotId), Policies.EditWeekPlan);
		if (!authResult.Succeeded)
		{
			return Forbid();
		}

		var result = await weekPlans.AddFileToSlotAsync(slotId, req.SchoolFileId, User.GetKeycloakSubject(), cancellationToken);
		return result.Outcome switch
		{
			WeekPlanService.AddSlotFileOutcome.SlotNotFound => NotFound(),
			WeekPlanService.AddSlotFileOutcome.FileNotFound =>
				Problem("SchoolFileId findes ikke under denne lejer", statusCode: 400),
			WeekPlanService.AddSlotFileOutcome.AlreadyAttached =>
				Problem("Filen er allerede tilknyttet denne lektion", statusCode: 409),
			_ => CreatedAtAction(nameof(AddFile), new { classId, slotId }, result.File),
		};
	}

	/// <summary>"Foreslå indhold": drafts one lesson's Beskrivelse and Lektier with AI. Saves nothing on the lesson.</summary>
	[HttpPost("suggestions")]
	[Authorize(Roles = Roles.Staff)]
	public async Task<ActionResult<WeekPlanSuggestionService.SuggestionResponse>> Suggest(
		Guid classId,
		[FromBody] WeekPlanSuggestionService.SuggestRequest req,
		[FromServices] WeekPlanSuggestionService suggestions,
		CancellationToken cancellationToken)
	{
		if (!IsoWeekValidation.IsValid(req.IsoYear, req.IsoWeek))
		{
			return Problem("Ugyldigt årstal eller ugenummer", statusCode: 400);
		}

		// The subject counts the calls toward the daily limit per person.
		var authResult = await authz.AuthorizeAsync(User, (classId, req.SchemaSlotId), Policies.EditWeekPlan);
		if (!authResult.Succeeded || User.GetKeycloakSubject() is not { } subject)
		{
			return Forbid();
		}

		var (status, suggestion) = await suggestions.SuggestAsync(classId, req, subject, cancellationToken);
		return status switch
		{
			WeekPlanSuggestionService.Status.Ok => Ok(suggestion),
			WeekPlanSuggestionService.Status.NotFound => NotFound(),
			WeekPlanSuggestionService.Status.DailyLimit => SuggestProblem(429, "Du har brugt dagens AI-forslag. Prøv igen i morgen."),
			WeekPlanSuggestionService.Status.BudgetExceeded => SuggestProblem(429, "Skolen har brugt den AI, der er med i abonnementet denne måned. Forslag virker igen fra den 1. i næste måned."),
			// A teacher can't open Abonnement, so no link: the office can.
			WeekPlanSuggestionService.Status.FreeBudgetExceeded => SuggestProblem(402, "Skolen har brugt den AI, der er gratis hver måned. Kontakt kontoret, hvis I vil bruge mere."),
			WeekPlanSuggestionService.Status.Disabled => SuggestProblem(403, "AI-funktioner er slået fra for skolen. En administrator kan slå dem til under Skoleindstillinger."),
			WeekPlanSuggestionService.Status.NotConfigured => SuggestProblem(503, "Forslag virker ikke lige nu. Prøv igen senere."),
			_ => SuggestProblem(503, "Kunne ikke lave et forslag, prøv igen."),
		};
	}

	private ObjectResult SuggestProblem(int statusCode, string detail) =>
		Problem(title: "Intet forslag", detail: detail, statusCode: statusCode);

	private static bool IsFullWeekCovered(IEnumerable<CalendarEntry> holidays, DateOnly weekStart, DateOnly weekEnd)
	{
		// Build a set of covered days Mon–Fri
		var coveredDays = new HashSet<DateOnly>();
		foreach (var h in holidays)
		{
			for (var d = h.StartDate; d <= h.EndDate; d = d.AddDays(1))
			{
				if (d >= weekStart && d <= weekEnd)
				{
					coveredDays.Add(d);
				}
			}
		}

		for (var d = weekStart; d <= weekEnd; d = d.AddDays(1))
		{
			if (!coveredDays.Contains(d))
			{
				return false;
			}
		}

		return true;
	}

	[HttpDelete("slots/{slotId:guid}/files/{fileId:guid}")]
	public async Task<ActionResult> RemoveFile(Guid classId, Guid slotId, Guid fileId, CancellationToken cancellationToken)
	{
		var link = await db.WeekPlanSlotFiles
			.Include(f => f.WeekPlanSlot).ThenInclude(s => s.WeekPlan)
			.FirstOrDefaultAsync(f => f.Id == fileId && f.WeekPlanSlotId == slotId && f.WeekPlanSlot.WeekPlan.ClassId == classId, cancellationToken);

		if (link is null)
		{
			return NotFound();
		}

		var authResult = await authz.AuthorizeAsync(User, (classId, link.WeekPlanSlot.SchemaSlotId), Policies.EditWeekPlan);
		if (!authResult.Succeeded)
		{
			return Forbid();
		}

		db.WeekPlanSlotFiles.Remove(link);
		await db.SaveChangesAsync(cancellationToken);
		return NoContent();
	}
}
