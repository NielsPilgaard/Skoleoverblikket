using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using ClosedXML.Excel;
using Skoleoverblikket.Api.Controllers;
using Skoleoverblikket.Api.IntegrationTests.Infrastructure;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Services;
using TUnit.Assertions.Enums;
using static Skoleoverblikket.Api.IntegrationTests.Infrastructure.AbsenceTestKit;

namespace Skoleoverblikket.Api.IntegrationTests;

/// <summary>
/// Several lærere on one lektion, as in projektundervisning. An extra lærer counts like the main one: double
/// bookings, own schedule, hours, access to the ugeplan, and a vikar of their own when they are sick.
/// </summary>
[ClassDataSource<ApiFactory>(Shared = SharedType.PerTestSession)]
public sealed class ExtraTeacherTests(ApiFactory factory)
{
	private sealed record CreatedDto(Guid Id);

	private AbsenceTestKit _kit = null!;
	private HttpClient _admin = null!;
	private DateOnly _monday;
	private TimeSlotDto _first = null!;
	private Guid _course;
	private Guid _classId;
	private Guid _schemaId;
	private HttpClient _mainClient = null!;
	private HttpClient _extraClient = null!;
	private Staff _main = null!;
	private Staff _extra = null!;

	[Before(Test)]
	public async Task SetUp()
	{
		_kit = new AbsenceTestKit(factory);
		await _kit.InitAsync();
		_admin = await _kit.AdminAsync();
		_monday = Enumerable.Range(1, 7).Select(DanishToday().AddDays).First(d => d.DayOfWeek == DayOfWeek.Monday);
		_first = await TestDataBuilder.CreateTimeSlotAsync(factory.Services, _kit.TenantId, new(8, 0), new(8, 45), 1);
		_course = (await TestDataBuilder.CreateCourseAsync(factory.Services, _kit.TenantId, "Projekt")).Id;
		var (klass, schema) = await TestDataBuilder.CreateClassWithSchemaAsync(factory.Services, _kit.TenantId, "7.a");
		(_classId, _schemaId) = (klass.Id, schema.Id);
		(_mainClient, _main) = await _kit.TeacherAsync("extra-main", "Maja Main");
		(_extraClient, _extra) = await _kit.TeacherAsync("extra-extra", "Erik Ekstra");
	}

	[Test]
	public async Task Save_AddsAndRemovesTeachers_AndCountsNobodyTwice()
	{
		var third = await TestDataBuilder.CreateStaffAsync(factory.Services, _kit.TenantId, "Tove Tredje");
		var aide = await TestDataBuilder.CreateStaffAsync(factory.Services, _kit.TenantId, "Pia Pædagog", StaffRole.Aide);

		var saved = await SaveAsync(_main.Id, aide.Id, third.Id, _extra.Id, _extra.Id, _main.Id, aide.Id);
		await Assert.That(saved.ExtraTeachers.Select(t => t.Name)).IsEquivalentTo(["Erik Ekstra", "Tove Tredje"]);

		// The main lærer and an extra one trade places.
		var swapped = await SaveAsync(_extra.Id, null, _main.Id);
		await Assert.That((swapped.Id, swapped.TeacherId)).IsEqualTo((saved.Id, _extra.Id));
		await Assert.That(swapped.ExtraTeachers.Select(t => t.Id)).IsEquivalentTo([_main.Id]);

		await Assert.That((await SaveAsync(_main.Id, null)).ExtraTeachers).IsEmpty();
	}

	[Test]
	public async Task Save_WithStaffFromAnotherSchool_Returns422()
	{
		var otherTenant = Guid.NewGuid();
		await TestDataBuilder.CreateSchoolAsync(factory.Services, otherTenant, "Anden Skole");
		var stranger = await TestDataBuilder.CreateStaffAsync(factory.Services, otherTenant, "Fremmed Lærer");

		foreach (var request in new[] { Request(_main.Id, null, stranger.Id), Request(stranger.Id, null), Request(_main.Id, stranger.Id) })
		{
			await Assert.That((await SaveRawAsync(request)).StatusCode).IsEqualTo(HttpStatusCode.UnprocessableEntity);
		}

		await Assert.That(await LessonsAsync(_classId, _schemaId)).IsEmpty();
	}

	[Test]
	public async Task ExtraTeacher_IsDoubleBooked_AgainstMainAndExtraTeachersAndAides()
	{
		var other = await TestDataBuilder.CreateStaffAsync(factory.Services, _kit.TenantId, "Otto Other");
		foreach (var (name, main, extra) in new[] { ("8.a", _extra.Id, other.Id), ("8.b", other.Id, _extra.Id) })
		{
			var (_, schema) = await TestDataBuilder.CreateClassWithSchemaAsync(factory.Services, _kit.TenantId, name);
			await TestDataBuilder.CreateSchemaSlotAsync(
				factory.Services, _kit.TenantId, schema.Id, _first.Id, _course, main, DayOfWeek.Monday, extra);
		}

		var (withAide, aideSchema) = await TestDataBuilder.CreateClassWithSchemaAsync(factory.Services, _kit.TenantId, "8.c");
		(await _admin.PutAsJsonAsync($"/api/v1/classes/{withAide.Id}/schemas/{aideSchema.Id}/slots",
			Request(other.Id, _extra.Id), JsonOpts)).EnsureSuccessStatusCode();

		var response = await SaveRawAsync(Request(_main.Id, null, _extra.Id));
		var conflicts = (await response.Content.ReadFromJsonAsync<SlotsAndConflictsDto>(JsonOpts))!.Conflicts;

		await Assert.That(conflicts.Select(c => (c.Type, c.ResourceName, c.SlotBClassName))).IsEquivalentTo(
		[
			(ConflictType.TeacherDoubleBooked, "Erik Ekstra", "8.a"),
			(ConflictType.TeacherDoubleBooked, "Erik Ekstra", "8.b"),
			(ConflictType.TeacherDoubleBooked, "Erik Ekstra", "8.c"),
		]);
	}

	[Test]
	public async Task ExtraTeacher_SeesTheLesson_AndGetsTheHours()
	{
		await SaveAsync(_main.Id, null, _extra.Id);

		var own = await _extraClient.GetFromJsonAsync<List<SchedulesController.ScheduleSlotDto>>(
			$"/api/v1/staff/{_extra.Id}/schedule", JsonOpts);
		await Assert.That(own!.Single().TeacherName).IsEqualTo("Maja Main");
		await Assert.That(own!.Single().ExtraTeachers.Single().Name).IsEqualTo("Erik Ekstra");

		var stats = await _admin.GetFromJsonAsync<StatsController.DashboardStats>("/api/v1/stats/dashboard", JsonOpts);
		await Assert.That(stats!.HoursPerStaff.Select(h => (h.StaffName, h.Hours))).IsEquivalentTo([("Erik Ekstra", 0.75), ("Maja Main", 0.75)]);
		await Assert.That(stats.HoursPerCourse.Single().Hours).IsEqualTo(0.75);

		var hours = await SheetAsync("hours/staff.xlsx");
		await Assert.That(hours.RowsUsed().Skip(1).Select(r => (r.Cell(1).GetString(), r.Cell(3).GetDouble())))
			.IsEquivalentTo([("Erik Ekstra", 0.75), ("Maja Main", 0.75)]);
		await Assert.That((await SheetAsync("schema.xlsx")).Cell(2, 6).GetString()).IsEqualTo("Maja Main, Erik Ekstra");
	}

	[Test]
	public async Task ExtraTeacher_CanWriteInTheUgeplanOfARestrictedClass()
	{
		var lesson = await SaveAsync(_main.Id, null, _extra.Id);
		var (outsiderClient, _) = await _kit.TeacherAsync("extra-outsider", "Uden Adgang");
		var (_, permitted) = await _kit.TeacherAsync("extra-permitted", "Med Adgang");
		await _kit.RestrictClassToAsync(_classId, permitted.Id);
		var request = new WeekPlanController.UpsertWeekPlanSlotRequest(lesson.Id, "Vi bygger broer", null, null);

		await Assert.That((await _extraClient.PutAsJsonAsync(WeekPlanUrl("/slots"), request, JsonOpts)).StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That((await outsiderClient.PutAsJsonAsync(WeekPlanUrl("/slots"), request, JsonOpts)).StatusCode)
			.IsEqualTo(HttpStatusCode.Forbidden);
	}

	[Test]
	public async Task ExtraTeacher_IsOnTheClass_AndCannotBeDeletedWhileTheyTeach()
	{
		await SaveAsync(_main.Id, null, _extra.Id);

		var chats = await _extraClient.GetAsync($"/api/v1/class-chats/{_classId}/messages");
		await Assert.That((await _admin.DeleteAsync($"/api/v1/staff/{_extra.Id}")).StatusCode).IsEqualTo(HttpStatusCode.Conflict);
		await SaveAsync(_main.Id, null);
		var chatsAfter = await _extraClient.GetAsync($"/api/v1/class-chats/{_classId}/messages");
		await Assert.That((await _admin.DeleteAsync($"/api/v1/staff/{_extra.Id}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);

		await Assert.That((chats.StatusCode, chatsAfter.StatusCode)).IsEqualTo((HttpStatusCode.OK, HttpStatusCode.Forbidden));
	}

	[Test]
	public async Task BothTeachersSick_EachNeedsTheirOwnVikar()
	{
		var lesson = await SaveAsync(_main.Id, null, _extra.Id);
		var (mainVikarClient, mainVikar) = await _kit.TeacherAsync("extra-vikar-1", "Vikar Et");
		var (extraVikarClient, extraVikar) = await _kit.TeacherAsync("extra-vikar-2", "Vikar To");
		var mainAbsence = await ReportAsync(_main.Id);
		var extraAbsence = await ReportAsync(_extra.Id);

		await AssignAsync(extraAbsence, lesson.Id, extraVikar.Id);
		await Assert.That((await LessonOfAsync(extraAbsence)).SubstituteName).IsEqualTo("Vikar To");
		await Assert.That((await LessonOfAsync(mainAbsence)).SubstituteName).IsNull();
		var all = await _admin.PutAsJsonAsync($"/api/v1/staff-absences/{mainAbsence}/substitute/all",
			new AssignAllSubstituteRequest(mainVikar.Id), JsonOpts);
		await Assert.That(await all.Content.ReadFromJsonAsync<AssignAllSubstituteResponse>(JsonOpts)).IsEqualTo(new AssignAllSubstituteResponse(1, 0));

		await Assert.That((await SubstitutionsAsync(mainVikarClient)).Single().AbsentStaffName).IsEqualTo("Maja Main");
		await Assert.That((await SubstitutionsAsync(extraVikarClient)).Single().AbsentStaffName).IsEqualTo("Erik Ekstra");
		var shown = await WeekPlanLessonAsync(lesson.Id);
		await Assert.That(shown.SubstituteTeacherName).IsEqualTo("Vikar Et");
		await Assert.That(shown.ExtraSubstituteNames).IsEquivalentTo(["Vikar To"]);

		// Back to work: only their own vikar is cancelled.
		await Assert.That((await _admin.DeleteAsync($"/api/v1/staff-absences/{extraAbsence}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
		await Assert.That(await SubstitutionsAsync(extraVikarClient)).IsEmpty();
		await Assert.That((await SubstitutionsAsync(mainVikarClient)).Count).IsEqualTo(1);
	}

	[Test]
	public async Task AssignToAll_FillsAnExtraTeachersSeat_AndNeverReplacesTheirVikar()
	{
		var lesson = await SaveAsync(_main.Id, null, _extra.Id);
		var absence = await ReportAsync(_extra.Id);
		var vikars = new List<Staff>();
		foreach (var name in new[] { "Vikar Et", "Vikar To" })
		{
			vikars.Add(await TestDataBuilder.CreateStaffAsync(factory.Services, _kit.TenantId, name, StaffRole.Substitute));
		}

		var results = await Task.WhenAll(vikars.Select(async v =>
		{
			var response = await _admin.PutAsJsonAsync($"/api/v1/staff-absences/{absence}/substitute/all", new AssignAllSubstituteRequest(v.Id), JsonOpts);
			return (Vikar: v.Id, Result: (await response.Content.ReadFromJsonAsync<AssignAllSubstituteResponse>(JsonOpts))!);
		}));

		var winner = results.Single(r => r.Result.Assigned == 1);
		await Assert.That(results.All(r => r.Result.StillUncovered == 0)).IsTrue();
		await Assert.That((await LessonOfAsync(absence)).SubstituteId).IsEqualTo(winner.Vikar);

		// Choosing another one by hand does replace them.
		var other = vikars.Single(v => v.Id != winner.Vikar);
		await AssignAsync(absence, lesson.Id, other.Id);
		await Assert.That((await LessonOfAsync(absence)).SubstituteId).IsEqualTo(other.Id);
	}

	[Test]
	public async Task ExtraTeacherAndTheirVikar_AreBusyAtThatTime_AndASickVikarIsReleased()
	{
		var lesson = await SaveAsync(_main.Id, null, _extra.Id);
		var (_, vikar) = await _kit.TeacherAsync("extra-busy-vikar", "Vikar Et");
		var sick = await TestDataBuilder.CreateStaffAsync(factory.Services, _kit.TenantId, "Syg Lærer");
		var (_, schema) = await TestDataBuilder.CreateClassWithSchemaAsync(factory.Services, _kit.TenantId, "9.a");
		await TestDataBuilder.CreateSchemaSlotAsync(factory.Services, _kit.TenantId, schema.Id, _first.Id, _course, sick.Id);
		var sickAbsence = await ReportAsync(sick.Id);

		async Task<List<Guid>> FreeAsync() => [.. (await LessonOfAsync(sickAbsence)).Candidates.Select(c => c.Id)];
		await Assert.That(await FreeAsync()).Contains(vikar.Id);
		await Assert.That(await FreeAsync()).DoesNotContain(_extra.Id);

		var absence = await ReportAsync(_extra.Id);
		await AssignAsync(absence, lesson.Id, vikar.Id);
		await Assert.That(await FreeAsync()).DoesNotContain(vikar.Id);

		await ReportAsync(vikar.Id);
		await Assert.That((await LessonOfAsync(absence)).SubstituteId).IsNull();
	}

	[Test]
	public async Task TakingAnExtraTeacherOffTheLesson_FreesTheirVikar()
	{
		var lesson = await SaveAsync(_main.Id, null, _extra.Id);
		var (vikarClient, vikar) = await _kit.TeacherAsync("extra-freed-vikar", "Vikar Et");
		await AssignAsync(await ReportAsync(_extra.Id), lesson.Id, vikar.Id);

		// Saving the lektion with the same people keeps the booking.
		await SaveAsync(_main.Id, null, _extra.Id);
		await Assert.That((await SubstitutionsAsync(vikarClient)).Count).IsEqualTo(1);

		await SaveAsync(_main.Id, null);
		await Assert.That(await SubstitutionsAsync(vikarClient)).IsEmpty();
	}

	[Test]
	public async Task ChangingSeats_KeepsEachVikarWithTheirTeacher()
	{
		var lesson = await SaveAsync(_main.Id, null, _extra.Id);
		var mainVikar = await VikarAsync("Vikar Et");
		var extraVikar = await VikarAsync("Vikar To");
		var lastWeek = _monday.AddDays(-7);
		var absences = new List<(Guid Main, Guid Extra)>();
		foreach (var date in new[] { lastWeek, _monday })
		{
			var (mainAbsence, extraAbsence) = (await ReportAsync(_main.Id, date), await ReportAsync(_extra.Id, date));
			await AssignAsync(mainAbsence, lesson.Id, mainVikar.Id, date);
			await AssignAsync(extraAbsence, lesson.Id, extraVikar.Id, date);
			absences.Add((mainAbsence, extraAbsence));
		}

		async Task AssertCoverAsync(params string?[] expected)
		{
			var shown = new List<string?>();
			foreach (var (main, extra) in absences)
			{
				shown.Add((await LessonOfAsync(main)).SubstituteName);
				shown.Add((await LessonOfAsync(extra)).SubstituteName);
			}

			await Assert.That(shown).IsEquivalentTo(expected, CollectionOrdering.Matching);
		}

		await SaveAsync(_extra.Id, null, _main.Id);
		await AssertCoverAsync("Vikar Et", "Vikar To", "Vikar Et", "Vikar To");
		await SaveAsync(_main.Id, _extra.Id);
		await AssertCoverAsync("Vikar Et", "Vikar To", "Vikar Et", "Vikar To");

		// The main lærer leaves and the extra one takes over. Coming back, only what already happened is still there.
		await SaveAsync(_extra.Id, null);
		await SaveAsync(_extra.Id, null, _main.Id);
		await AssertCoverAsync("Vikar Et", "Vikar To", null, "Vikar To");
	}

	[Test]
	public async Task Vikar_CannotCoverTwoTeachersOnTheSameLesson()
	{
		var lesson = await SaveAsync(_main.Id, null, _extra.Id);
		var vikar = await VikarAsync("Vikar Et");
		var mainAbsence = await ReportAsync(_main.Id);
		var extraAbsence = await ReportAsync(_extra.Id);
		await AssignAsync(mainAbsence, lesson.Id, vikar.Id);

		// Still a choice where they are booked, but not for the other lærer.
		await Assert.That((await LessonOfAsync(mainAbsence)).Candidates.Select(c => c.Id)).Contains(vikar.Id);
		await Assert.That((await LessonOfAsync(extraAbsence)).Candidates.Select(c => c.Id)).DoesNotContain(vikar.Id);
		await AssignAsync(mainAbsence, lesson.Id, vikar.Id);
		await AssignAsync(extraAbsence, lesson.Id, vikar.Id, expected: HttpStatusCode.Conflict);

		await AssignAsync(mainAbsence, lesson.Id, null);
		await AssignAsync(extraAbsence, lesson.Id, vikar.Id);
		var shown = await WeekPlanLessonAsync(lesson.Id);
		var inUgeplan = await _admin.PutAsJsonAsync(
			$"/api/v1/week-plans/{shown.WeekPlanId}/slots/{shown.Id}/substitute", new AssignSubstituteRequest(vikar.Id, null), JsonOpts);
		await Assert.That(inUgeplan.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
	}

	[Test]
	[Arguments(true)]
	[Arguments(false)]
	public async Task Vikar_CannotBeDeleted_BeforeTheyAreTakenOffTheUgeplan(bool forExtraTeacher)
	{
		var lesson = await SaveAsync(_main.Id, null, _extra.Id);
		var vikar = await VikarAsync("Vikar Et");
		var lastWeek = _monday.AddDays(-7);
		var absence = await ReportAsync(forExtraTeacher ? _extra.Id : _main.Id, lastWeek);
		await AssignAsync(absence, lesson.Id, vikar.Id, lastWeek);

		await Assert.That((await _admin.DeleteAsync($"/api/v1/staff/{vikar.Id}")).StatusCode).IsEqualTo(HttpStatusCode.Conflict);
		await Assert.That((await LessonOfAsync(absence)).SubstituteId).IsEqualTo(vikar.Id);

		await AssignAsync(absence, lesson.Id, null, lastWeek);
		await Assert.That((await _admin.DeleteAsync($"/api/v1/staff/{vikar.Id}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
	}

	[Test]
	public async Task UndoOfTheSchoolDay_FreesTheVikarOfATeacherItTakesOff()
	{
		await SaveAsync(_main.Id, null);
		var day = new UpsertTimeSlotTemplateRequest(45, new(8, 0), new(8, 45), "1,2,3,4,5", []);
		(await _admin.PutAsJsonAsync("/api/v1/time-slot-template", day, JsonOpts)).EnsureSuccessStatusCode();
		var lesson = await SaveAsync(_main.Id, null, _extra.Id);
		var (vikarClient, vikar) = await _kit.TeacherAsync("extra-undo-vikar", "Vikar Et");
		await AssignAsync(await ReportAsync(_extra.Id), lesson.Id, vikar.Id);
		await Assert.That((await SubstitutionsAsync(vikarClient)).Count).IsEqualTo(1);

		(await _admin.PostAsync("/api/v1/time-slot-template/restore", null)).EnsureSuccessStatusCode();

		await Assert.That((await LessonsAsync(_classId, _schemaId)).Single().ExtraTeachers).IsEmpty();
		await Assert.That(await SubstitutionsAsync(vikarClient)).IsEmpty();
	}

	[Test]
	public async Task MovingTheLesson_RemovesTheExtraTeachersVikar_AndSaysSo()
	{
		var second = await TestDataBuilder.CreateTimeSlotAsync(factory.Services, _kit.TenantId, new(9, 0), new(9, 45), 2);
		var lesson = await SaveAsync(_main.Id, null, _extra.Id);
		var (vikarClient, vikar) = await _kit.TeacherAsync("extra-moved-vikar", "Vikar Et");
		await AssignAsync(await ReportAsync(_extra.Id), lesson.Id, vikar.Id);

		var response = await _admin.PostAsJsonAsync($"/api/v1/classes/{_classId}/schemas/{_schemaId}/slots/{lesson.Id}/move",
			new MoveSlotRequest(second.Id, DayOfWeek.Tuesday), JsonOpts);

		var moved = (await response.Content.ReadFromJsonAsync<MovedSlotDto>(JsonOpts))!;
		await Assert.That(moved.RemovedSubstitutes).IsEquivalentTo([new RemovedSubstituteDto("Vikar Et", _monday)]);
		await Assert.That(moved.Slots.Single().ExtraTeachers.Single().Id).IsEqualTo(_extra.Id);
		await Assert.That(await SubstitutionsAsync(vikarClient)).IsEmpty();
	}

	[Test]
	public async Task CopyAndUndoOfTheSchoolDay_KeepTheExtraTeachers()
	{
		await SaveAsync(_main.Id, null, _extra.Id);
		var copyResponse = await _admin.PostAsJsonAsync(
			$"/api/v1/classes/{_classId}/schemas/{_schemaId}/copy", new CopySchemaRequest("Kopi", _monday.AddYears(1)), JsonOpts);
		var copy = (await copyResponse.Content.ReadFromJsonAsync<SchemaDto>(JsonOpts))!;
		await Assert.That((await LessonsAsync(_classId, copy.Id)).Single().ExtraTeachers.Single().Id).IsEqualTo(_extra.Id);

		var day = new UpsertTimeSlotTemplateRequest(45, new(8, 0), new(8, 45), "1,2,3,4,5", []);
		(await _admin.PutAsJsonAsync("/api/v1/time-slot-template", day, JsonOpts)).EnsureSuccessStatusCode();
		await SaveAsync(_main.Id, null);
		(await _admin.PostAsync("/api/v1/time-slot-template/restore", null)).EnsureSuccessStatusCode();

		await Assert.That((await LessonsAsync(_classId, _schemaId)).Single().ExtraTeachers.Single().Id).IsEqualTo(_extra.Id);
	}

	private UpsertSlotRequest Request(Guid teacherId, Guid? aideId, params Guid[] extraTeacherIds) =>
		new(_first.Id, DayOfWeek.Monday, _course, teacherId, null, aideId, extraTeacherIds);

	private Task<HttpResponseMessage> SaveRawAsync(UpsertSlotRequest request) =>
		_admin.PutAsJsonAsync($"/api/v1/classes/{_classId}/schemas/{_schemaId}/slots", request, JsonOpts);

	/// <summary>Saves 7.a's only lektion, Monday at 8.</summary>
	private async Task<SchemaSlotDto> SaveAsync(Guid teacherId, Guid? aideId, params Guid[] extraTeacherIds)
	{
		var response = await SaveRawAsync(Request(teacherId, aideId, extraTeacherIds));
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		return (await response.Content.ReadFromJsonAsync<SlotsAndConflictsDto>(JsonOpts))!.Slots.Single();
	}

	private async Task<List<SchemaSlotDto>> LessonsAsync(Guid classId, Guid schemaId) =>
		(await _admin.GetFromJsonAsync<List<SchemaSlotDto>>($"/api/v1/classes/{classId}/schemas/{schemaId}/slots", JsonOpts))!;

	private Task<Staff> VikarAsync(string name) =>
		TestDataBuilder.CreateStaffAsync(factory.Services, _kit.TenantId, name, StaffRole.Substitute);

	private async Task<Guid> ReportAsync(Guid staffId, DateOnly? date = null)
	{
		var response = await _admin.PostAsJsonAsync("/api/v1/staff-absences",
			new ReportStaffAbsenceRequest(staffId, date ?? _monday, null, "Syg"), JsonOpts);
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Created);
		return (await response.Content.ReadFromJsonAsync<CreatedDto>(JsonOpts))!.Id;
	}

	private async Task<AffectedLessonDto> LessonOfAsync(Guid absenceId) =>
		(await _admin.GetFromJsonAsync<StaffAbsenceDetailDto>($"/api/v1/staff-absences/{absenceId}", JsonOpts))!.Lessons.Single();

	private async Task AssignAsync(
		Guid absenceId, Guid lessonId, Guid? staffId, DateOnly? date = null, HttpStatusCode expected = HttpStatusCode.NoContent)
	{
		var response = await _admin.PutAsJsonAsync($"/api/v1/staff-absences/{absenceId}/substitute",
			new AssignAbsenceSubstituteRequest(lessonId, date ?? _monday, staffId), JsonOpts);
		await Assert.That(response.StatusCode).IsEqualTo(expected);
	}

	private async Task<List<MySubstitutionDto>> SubstitutionsAsync(HttpClient client) =>
		(await client.GetFromJsonAsync<List<MySubstitutionDto>>(
			$"/api/v1/substitutions/mine?from={_monday:yyyy-MM-dd}&to={_monday.AddDays(6):yyyy-MM-dd}", JsonOpts))!;

	private string WeekPlanUrl(string path = "")
	{
		var day = _monday.ToDateTime(TimeOnly.MinValue);
		return $"/api/v1/classes/{_classId}/week-plan{path}?isoYear={ISOWeek.GetYear(day)}&isoWeek={ISOWeek.GetWeekOfYear(day)}";
	}

	private async Task<WeekPlanController.WeekPlanSlotDto> WeekPlanLessonAsync(Guid lessonId) =>
		(await _admin.GetFromJsonAsync<WeekPlanController.WeekPlanDto>(WeekPlanUrl(), JsonOpts))!.Slots.Single(s => s.SchemaSlotId == lessonId);

	private async Task<IXLWorksheet> SheetAsync(string report)
	{
		var response = await _admin.GetAsync($"/api/v1/reports/{report}");
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		return new XLWorkbook(await response.Content.ReadAsStreamAsync()).Worksheets.Single();
	}
}
