using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Skoleoverblikket.Api.Controllers;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.IntegrationTests.Infrastructure;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Services;
using Skoleoverblikket.Api.Storage;
using Skoleoverblikket.Api.Tenancy;
using TUnit.Assertions.Enums;
using static Skoleoverblikket.Api.IntegrationTests.Infrastructure.AbsenceTestKit;

namespace Skoleoverblikket.Api.IntegrationTests;

/// <summary>
/// The people on a lektion, one or more. They all count the same, lærer or pædagog, first or last: double bookings,
/// own schedule, hours, access to the ugeplan, and a vikar of their own when they are sick.
/// </summary>
[ClassDataSource<ApiFactory>(Shared = SharedType.PerTestSession)]
public sealed class LessonStaffTests(ApiFactory factory)
{
	private sealed record CreatedDto(Guid Id);

	private AbsenceTestKit _kit = null!;
	private HttpClient _admin = null!;
	private DateOnly _monday;
	/// <summary>A Monday 7 to 13 days back, whatever day it is: always past, and recent enough to report fravær for.</summary>
	private DateOnly _pastMonday;
	private TimeSlotDto _first = null!;
	private Guid _course;
	private Guid _classId;
	private Guid _schemaId;
	private HttpClient _erikClient = null!;
	private Staff _maja = null!;
	private Staff _erik = null!;

	[Before(Test)]
	public async Task SetUp()
	{
		_kit = new AbsenceTestKit(factory);
		await _kit.InitAsync();
		_admin = await _kit.AdminAsync();
		_monday = Enumerable.Range(1, 7).Select(DanishToday().AddDays).First(d => d.DayOfWeek == DayOfWeek.Monday);
		_pastMonday = _monday.AddDays(-14);
		_first = await TestDataBuilder.CreateTimeSlotAsync(factory.Services, _kit.TenantId, new(8, 0), new(8, 45), 1);
		_course = (await TestDataBuilder.CreateCourseAsync(factory.Services, _kit.TenantId, "Projekt")).Id;
		var (klass, schema) = await TestDataBuilder.CreateClassWithSchemaAsync(factory.Services, _kit.TenantId, "7.a");
		(_classId, _schemaId) = (klass.Id, schema.Id);
		(_, _maja) = await _kit.TeacherAsync("staff-maja", "Maja Holm");
		(_erikClient, _erik) = await _kit.TeacherAsync("staff-erik", "Erik Krogh");
	}

	[Test]
	public async Task Save_KeepsTheOrder_AndCountsNobodyTwice()
	{
		var aide = await TestDataBuilder.CreateStaffAsync(factory.Services, _kit.TenantId, "Pia Pædagog", StaffRole.Aide);

		var saved = await SaveAsync(_maja.Id, aide.Id, _erik.Id, _erik.Id, _maja.Id);
		await Assert.That(saved.Staff.Select(p => p.Name)).IsEquivalentTo(["Maja Holm", "Pia Pædagog", "Erik Krogh"], CollectionOrdering.Matching);

		var reordered = await SaveAsync(_erik.Id, _maja.Id, aide.Id);
		await Assert.That(reordered.Id).IsEqualTo(saved.Id);
		await Assert.That(reordered.Staff.Select(p => p.Id)).IsEquivalentTo([_erik.Id, _maja.Id, aide.Id], CollectionOrdering.Matching);

		// A pædagog can have a lektion alone.
		await Assert.That((await SaveAsync(aide.Id)).Staff.Single().Id).IsEqualTo(aide.Id);
	}

	[Test]
	public async Task Save_WithNobody_Returns400()
	{
		await Assert.That((await SaveRawAsync(Request())).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
		await Assert.That(await LessonsAsync(_classId, _schemaId)).IsEmpty();
	}

	[Test]
	public async Task Save_WithStaffFromAnotherSchool_Returns422()
	{
		var otherTenant = Guid.NewGuid();
		await TestDataBuilder.CreateSchoolAsync(factory.Services, otherTenant, "Anden Skole");
		var stranger = await TestDataBuilder.CreateStaffAsync(factory.Services, otherTenant, "Fremmed Lærer");

		foreach (var request in new[] { Request(stranger.Id), Request(_maja.Id, stranger.Id) })
		{
			await Assert.That((await SaveRawAsync(request)).StatusCode).IsEqualTo(HttpStatusCode.UnprocessableEntity);
		}

		await Assert.That(await LessonsAsync(_classId, _schemaId)).IsEmpty();
	}

	[Test]
	public async Task Everyone_IsDoubleBooked_WhateverTheirPlaceInTheList()
	{
		var other = await TestDataBuilder.CreateStaffAsync(factory.Services, _kit.TenantId, "Otto Other");
		foreach (var (name, first, second) in new[] { ("8.a", _erik.Id, other.Id), ("8.b", other.Id, _erik.Id) })
		{
			var (_, schema) = await TestDataBuilder.CreateClassWithSchemaAsync(factory.Services, _kit.TenantId, name);
			await TestDataBuilder.CreateSchemaSlotAsync(
				factory.Services, _kit.TenantId, schema.Id, _first.Id, _course, first, DayOfWeek.Monday, second);
		}

		var response = await SaveRawAsync(Request(_maja.Id, _erik.Id));
		var conflicts = (await response.Content.ReadFromJsonAsync<SavedSlotDto>(JsonOpts))!.Conflicts;

		await Assert.That(conflicts.Select(c => (c.Type, c.ResourceName, c.SlotBClassName))).IsEquivalentTo(
			[(ConflictType.StaffDoubleBooked, "Erik Krogh", "8.a"), (ConflictType.StaffDoubleBooked, "Erik Krogh", "8.b")]);
	}

	[Test]
	public async Task Everyone_SeesTheLesson_AndGetsTheHours()
	{
		await SaveAsync(_maja.Id, _erik.Id);

		var own = await _erikClient.GetFromJsonAsync<List<SchedulesController.ScheduleSlotDto>>(
			$"/api/v1/staff/{_erik.Id}/schedule", JsonOpts);
		await Assert.That(own!.Single().Staff.Select(p => p.Name)).IsEquivalentTo(["Maja Holm", "Erik Krogh"], CollectionOrdering.Matching);

		var stats = await _admin.GetFromJsonAsync<StatsController.DashboardStats>("/api/v1/stats/dashboard", JsonOpts);
		await Assert.That(stats!.HoursPerStaff.Select(h => (h.StaffName, h.Hours))).IsEquivalentTo([("Erik Krogh", 0.75), ("Maja Holm", 0.75)]);
		await Assert.That(stats.HoursPerCourse.Single().Hours).IsEqualTo(0.75);

		var hours = await SheetAsync("hours/staff.xlsx");
		await Assert.That(hours.RowsUsed().Skip(1).Select(r => (r.Cell(1).GetString(), r.Cell(3).GetDouble())))
			.IsEquivalentTo([("Erik Krogh", 0.75), ("Maja Holm", 0.75)]);
		await Assert.That((await SheetAsync("schema.xlsx")).Cell(2, 6).GetString()).IsEqualTo("Maja Holm, Erik Krogh");
	}

	[Test]
	public async Task Everyone_CanWriteInTheUgeplanOfARestrictedClass()
	{
		var lesson = await SaveAsync(_maja.Id, _erik.Id);
		var (outsiderClient, _) = await _kit.TeacherAsync("staff-outsider", "Uden Adgang");
		var (_, permitted) = await _kit.TeacherAsync("staff-permitted", "Med Adgang");
		await _kit.RestrictClassToAsync(_classId, permitted.Id);
		var request = new WeekPlanController.UpsertWeekPlanSlotRequest(lesson.Id, "Vi bygger broer", null, null);

		await Assert.That((await _erikClient.PutAsJsonAsync(WeekPlanUrl("/slots"), request, JsonOpts)).StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That((await outsiderClient.PutAsJsonAsync(WeekPlanUrl("/slots"), request, JsonOpts)).StatusCode)
			.IsEqualTo(HttpStatusCode.Forbidden);
	}

	[Test]
	public async Task Everyone_IsOnTheClass_AndCannotBeDeletedWhileTheyTeach()
	{
		await SaveAsync(_maja.Id, _erik.Id);

		var chats = await _erikClient.GetAsync($"/api/v1/class-chats/{_classId}/messages");
		await Assert.That((await _admin.DeleteAsync($"/api/v1/staff/{_erik.Id}")).StatusCode).IsEqualTo(HttpStatusCode.Conflict);
		await SaveAsync(_maja.Id);
		var chatsAfter = await _erikClient.GetAsync($"/api/v1/class-chats/{_classId}/messages");
		await Assert.That((await _admin.DeleteAsync($"/api/v1/staff/{_erik.Id}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);

		await Assert.That((chats.StatusCode, chatsAfter.StatusCode)).IsEqualTo((HttpStatusCode.OK, HttpStatusCode.Forbidden));
	}

	[Test]
	public async Task TwoPeopleSick_EachNeedsTheirOwnVikar()
	{
		var lesson = await SaveAsync(_maja.Id, _erik.Id);
		var (majaVikarClient, majaVikar) = await _kit.TeacherAsync("staff-vikar-1", "Vikar Et");
		var (erikVikarClient, erikVikar) = await _kit.TeacherAsync("staff-vikar-2", "Vikar To");
		var majaAbsence = await ReportAsync(_maja.Id);
		var erikAbsence = await ReportAsync(_erik.Id);

		await AssignAsync(erikAbsence, lesson.Id, erikVikar.Id);
		await Assert.That((await LessonOfAsync(erikAbsence)).SubstituteName).IsEqualTo("Vikar To");
		await Assert.That((await LessonOfAsync(majaAbsence)).SubstituteName).IsNull();
		var all = await _admin.PutAsJsonAsync($"/api/v1/staff-absences/{majaAbsence}/substitute/all",
			new AssignAllSubstituteRequest(majaVikar.Id), JsonOpts);
		await Assert.That(await all.Content.ReadFromJsonAsync<AssignAllSubstituteResponse>(JsonOpts)).IsEqualTo(new AssignAllSubstituteResponse(1, 0));

		await Assert.That((await SubstitutionsAsync(majaVikarClient)).Single().AbsentStaffName).IsEqualTo("Maja Holm");
		await Assert.That((await SubstitutionsAsync(erikVikarClient)).Single().AbsentStaffName).IsEqualTo("Erik Krogh");
		var shown = await WeekPlanLessonAsync(lesson.Id);
		await Assert.That(shown.SubstituteNames).IsEquivalentTo(["Vikar Et", "Vikar To"], CollectionOrdering.Matching);
		await Assert.That(shown.Staff.Select(p => (p.Name, p.Substitute!.Name))).IsEquivalentTo(
			[("Maja Holm", "Vikar Et"), ("Erik Krogh", "Vikar To")], CollectionOrdering.Matching);

		// Back to work: only their own vikar is cancelled.
		await Assert.That((await _admin.DeleteAsync($"/api/v1/staff-absences/{erikAbsence}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
		await Assert.That(await SubstitutionsAsync(erikVikarClient)).IsEmpty();
		await Assert.That((await SubstitutionsAsync(majaVikarClient)).Count).IsEqualTo(1);
	}

	[Test]
	public async Task AssignToAll_NeverReplacesAVikar()
	{
		var lesson = await SaveAsync(_maja.Id, _erik.Id);
		var absence = await ReportAsync(_erik.Id);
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
	public async Task EveryoneAndTheirVikar_AreBusyAtThatTime_AndASickVikarIsReleased()
	{
		var lesson = await SaveAsync(_maja.Id, _erik.Id);
		var (_, vikar) = await _kit.TeacherAsync("staff-busy-vikar", "Vikar Et");
		var sick = await TestDataBuilder.CreateStaffAsync(factory.Services, _kit.TenantId, "Syg Lærer");
		var (_, schema) = await TestDataBuilder.CreateClassWithSchemaAsync(factory.Services, _kit.TenantId, "9.a");
		await TestDataBuilder.CreateSchemaSlotAsync(factory.Services, _kit.TenantId, schema.Id, _first.Id, _course, sick.Id);
		var sickAbsence = await ReportAsync(sick.Id);

		async Task<List<Guid>> FreeAsync() => [.. (await LessonOfAsync(sickAbsence)).Candidates.Select(c => c.Id)];
		await Assert.That(await FreeAsync()).Contains(vikar.Id);
		await Assert.That(await FreeAsync()).DoesNotContain(_erik.Id);

		var absence = await ReportAsync(_erik.Id);
		await AssignAsync(absence, lesson.Id, vikar.Id);
		await Assert.That(await FreeAsync()).DoesNotContain(vikar.Id);

		await ReportAsync(vikar.Id);
		await Assert.That((await LessonOfAsync(absence)).SubstituteId).IsNull();
	}

	[Test]
	public async Task TakingSomeoneOffTheLesson_FreesTheirVikar_AndSaysSo()
	{
		var lesson = await SaveAsync(_maja.Id, _erik.Id);
		var (vikarClient, vikar) = await _kit.TeacherAsync("staff-freed-vikar", "Vikar Et");
		await AssignAsync(await ReportAsync(_erik.Id), lesson.Id, vikar.Id);

		// Another order, with the same people, keeps the booking.
		await SaveAsync(_erik.Id, _maja.Id);
		await Assert.That((await SubstitutionsAsync(vikarClient)).Count).IsEqualTo(1);

		var saved = await (await SaveRawAsync(Request(_maja.Id))).Content.ReadFromJsonAsync<SavedSlotDto>(JsonOpts);
		await Assert.That(saved!.RemovedSubstitutes).IsEquivalentTo([new RemovedSubstituteDto("Vikar Et", _monday)]);
		await Assert.That(await SubstitutionsAsync(vikarClient)).IsEmpty();
	}

	[Test]
	public async Task ReplacingTheStaff_KeepsPastVikarerWithThePersonTheyCovered()
	{
		var lesson = await SaveAsync(_maja.Id);
		var vikar = await VikarAsync("Vikar Et");
		foreach (var date in new[] { _pastMonday, _monday })
		{
			await AssignAsync(await ReportAsync(_maja.Id, date), lesson.Id, vikar.Id, date);
		}

		await SaveAsync(_erik.Id);

		await Assert.That((await WeekPlanLessonAsync(lesson.Id)).SubstituteNames).IsEmpty();
		var past = await WeekPlanLessonAsync(lesson.Id, _pastMonday);
		await Assert.That(past.Staff.Select(p => (p.Name, p.Substitute?.Name, p.HasLeft))).IsEquivalentTo(
			[("Erik Krogh", null, false), ("Maja Holm", "Vikar Et", true)], CollectionOrdering.Matching);

		// The past vikar can still be taken off, or they could never be deleted. A new one for someone who left can't be booked.
		await Assert.That((await AssignInUgeplanAsync(past, _maja.Id, (await VikarAsync("Vikar To")).Id)).StatusCode).IsEqualTo(HttpStatusCode.Conflict);
		await Assert.That((await _admin.DeleteAsync($"/api/v1/staff/{vikar.Id}")).StatusCode).IsEqualTo(HttpStatusCode.Conflict);
		await Assert.That((await AssignInUgeplanAsync(past, _maja.Id, null)).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
		await Assert.That((await _admin.DeleteAsync($"/api/v1/staff/{vikar.Id}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
	}

	[Test]
	public async Task Ugeplan_CanAssignAVikarForAnyone_AndParentsOnlySeeTheVikar()
	{
		var lesson = await SaveAsync(_maja.Id, _erik.Id);
		var vikar = await VikarAsync("Vikar Et");
		(await _admin.PutAsJsonAsync(WeekPlanUrl("/slots"), new WeekPlanController.UpsertWeekPlanSlotRequest(lesson.Id, "Projekt", null, null), JsonOpts))
			.EnsureSuccessStatusCode();
		var shown = await WeekPlanLessonAsync(lesson.Id);

		await Assert.That((await AssignInUgeplanAsync(shown, _erik.Id, _erik.Id)).StatusCode).IsEqualTo(HttpStatusCode.Conflict);
		await Assert.That((await AssignInUgeplanAsync(shown, _erik.Id, vikar.Id)).StatusCode).IsEqualTo(HttpStatusCode.NoContent);

		await Assert.That((await WeekPlanLessonAsync(lesson.Id)).Staff.Select(p => (p.Name, p.Substitute?.Name))).IsEquivalentTo(
			[("Maja Holm", null), ("Erik Krogh", "Vikar Et")], CollectionOrdering.Matching);
		var student = await _kit.CreateStudentAsync(_classId);
		var parent = await _kit.ParentOfAsync(student.Id, "staff-parent");
		var forParents = (await parent.GetFromJsonAsync<WeekPlanController.WeekPlanDto>(WeekPlanUrl(), JsonOpts))!.Slots.Single();
		await Assert.That(forParents.SubstituteNames).IsEquivalentTo(["Vikar Et"]);
		await Assert.That(forParents.Staff).IsEmpty();
	}

	[Test]
	public async Task Vikar_CannotCoverTwoPeopleOnTheSameLesson()
	{
		var lesson = await SaveAsync(_maja.Id, _erik.Id);
		var vikar = await VikarAsync("Vikar Et");
		var majaAbsence = await ReportAsync(_maja.Id);
		var erikAbsence = await ReportAsync(_erik.Id);
		await AssignAsync(majaAbsence, lesson.Id, vikar.Id);

		// Still a choice where they are booked, but not for the other one.
		await Assert.That((await LessonOfAsync(majaAbsence)).Candidates.Select(c => c.Id)).Contains(vikar.Id);
		await Assert.That((await LessonOfAsync(erikAbsence)).Candidates.Select(c => c.Id)).DoesNotContain(vikar.Id);
		await AssignAsync(majaAbsence, lesson.Id, vikar.Id);
		await AssignAsync(erikAbsence, lesson.Id, vikar.Id, expected: HttpStatusCode.Conflict);

		await AssignAsync(majaAbsence, lesson.Id, null);
		await AssignAsync(erikAbsence, lesson.Id, vikar.Id);
		var shown = await WeekPlanLessonAsync(lesson.Id);
		await Assert.That((await AssignInUgeplanAsync(shown, _maja.Id, vikar.Id)).StatusCode).IsEqualTo(HttpStatusCode.Conflict);
	}

	[Test]
	public async Task Vikar_CannotBeDeleted_BeforeTheyAreTakenOffTheUgeplan()
	{
		var lesson = await SaveAsync(_maja.Id, _erik.Id);
		var vikar = await VikarAsync("Vikar Et");
		var absence = await ReportAsync(_erik.Id, _pastMonday);
		await AssignAsync(absence, lesson.Id, vikar.Id, _pastMonday);

		await Assert.That((await _admin.DeleteAsync($"/api/v1/staff/{vikar.Id}")).StatusCode).IsEqualTo(HttpStatusCode.Conflict);
		await Assert.That((await LessonOfAsync(absence)).SubstituteId).IsEqualTo(vikar.Id);

		await AssignAsync(absence, lesson.Id, null, _pastMonday);
		await Assert.That((await _admin.DeleteAsync($"/api/v1/staff/{vikar.Id}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
	}

	[Test]
	public async Task DeletingAVikar_SaysWhereTheyAreBooked_AndIgnoresWhatTheUgeplanHides()
	{
		var lesson = await SaveAsync(_maja.Id);
		var vikar = await VikarAsync("Vikar Et");
		foreach (var date in new[] { _pastMonday, _monday })
		{
			await AssignAsync(await ReportAsync(_maja.Id, date), lesson.Id, vikar.Id, date);
		}

		await TestDataBuilder.CreateCalendarEntryAsync(factory.Services, _kit.TenantId, CalendarEntryType.Lukkedag, "Lukket", _monday, _monday);

		var refused = await _admin.DeleteAsync($"/api/v1/staff/{vikar.Id}");
		await Assert.That(refused.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
		var pastDate = _pastMonday.ToString("d. MMMM yyyy", CultureInfo.GetCultureInfo("da-DK"));
		await Assert.That((await refused.Content.ReadFromJsonAsync<ProblemDetails>(JsonOpts))!.Detail).EndsWith($"først: 7.a den {pastDate}.");

		var past = await WeekPlanLessonAsync(lesson.Id, _pastMonday);
		await Assert.That((await AssignInUgeplanAsync(past, _maja.Id, null)).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
		await Assert.That((await _admin.DeleteAsync($"/api/v1/staff/{vikar.Id}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
	}

	[Test]
	public async Task RemovingAVikar_WhileAnImportMovesTheLesson_NeverSaysDoneWithoutDoingIt()
	{
		var lesson = await SaveAsync(_maja.Id);
		var vikar = await VikarAsync("Vikar Et");
		await AssignAsync(await ReportAsync(_maja.Id), lesson.Id, vikar.Id);
		var shown = await WeekPlanLessonAsync(lesson.Id);
		var (_, newSchema) = await TestDataBuilder.CreateClassWithSchemaAsync(factory.Services, _kit.TenantId, "Ny");
		var newLesson = await TestDataBuilder.CreateSchemaSlotAsync(
			factory.Services, _kit.TenantId, newSchema.Id, _first.Id, _course, _maja.Id, DayOfWeek.Monday);

		await using var scope = factory.Services.CreateAsyncScope();
		scope.ServiceProvider.GetRequiredService<HttpTenantContext>().UseBackgroundTenant(_kit.TenantId);
		var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
		await using var transaction = await db.Database.BeginTransactionAsync();
		await SchemaLocks.HoldAllAsync(db, _kit.TenantId, CancellationToken.None);
		await scope.ServiceProvider.GetRequiredService<WeekPlanService>().MoveToNewLessonsAsync(
			new Dictionary<Guid, Guid> { [lesson.Id] = newLesson.Id }, _monday, CancellationToken.None);
		await db.SaveChangesAsync();

		var remove = AssignInUgeplanAsync(shown, _maja.Id, null);
		await Task.WhenAny(remove, Task.Delay(TimeSpan.FromSeconds(1)));
		await Assert.That(remove.IsCompleted).IsFalse();
		await transaction.CommitAsync();

		await Assert.That((await remove).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
		// The slot is the same one in the new skema, so a second try takes the vikar off.
		await Assert.That((await AssignInUgeplanAsync(shown, _maja.Id, null)).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
		await Assert.That(await db.WeekPlanSlotSubstitutes.AnyAsync(s => s.SubstituteId == vikar.Id)).IsFalse();
	}

	[Test]
	public async Task UndoOfTheSchoolDay_FreesTheVikarOfWhatItTakesAway_AndSaysSo()
	{
		await SaveAsync(_maja.Id);
		var day = new UpsertTimeSlotTemplateRequest(45, new(8, 0), new(8, 45), "1,2,3,4,5", []);
		(await _admin.PutAsJsonAsync("/api/v1/time-slot-template", day, JsonOpts)).EnsureSuccessStatusCode();
		var lesson = await SaveAsync(_maja.Id, _erik.Id);
		var (vikarClient, vikar) = await _kit.TeacherAsync("staff-undo-vikar", "Vikar Et");
		await AssignAsync(await ReportAsync(_erik.Id), lesson.Id, vikar.Id);
		var tuesday = _monday.AddDays(1);
		var added = await TestDataBuilder.CreateSchemaSlotAsync(
			factory.Services, _kit.TenantId, _schemaId, _first.Id, _course, _maja.Id, DayOfWeek.Tuesday);
		await AssignAsync(await ReportAsync(_maja.Id, tuesday), added.Id, vikar.Id, tuesday);
		await Assert.That((await SubstitutionsAsync(vikarClient)).Count).IsEqualTo(2);

		var restore = await _admin.PostAsync("/api/v1/time-slot-template/restore", null);

		await Assert.That(await restore.Content.ReadFromJsonAsync<List<RemovedSubstituteDto>>(JsonOpts)).IsEquivalentTo(
			[new RemovedSubstituteDto("Vikar Et", _monday), new RemovedSubstituteDto("Vikar Et", tuesday)], CollectionOrdering.Matching);
		await Assert.That((await LessonsAsync(_classId, _schemaId)).Single().Staff.Single().Id).IsEqualTo(_maja.Id);
		await Assert.That(await SubstitutionsAsync(vikarClient)).IsEmpty();
	}

	[Test]
	public async Task MovingTheLesson_RemovesTheVikar_AndSaysSo()
	{
		var second = await TestDataBuilder.CreateTimeSlotAsync(factory.Services, _kit.TenantId, new(9, 0), new(9, 45), 2);
		var lesson = await SaveAsync(_maja.Id, _erik.Id);
		var (vikarClient, vikar) = await _kit.TeacherAsync("staff-moved-vikar", "Vikar Et");
		await AssignAsync(await ReportAsync(_erik.Id), lesson.Id, vikar.Id);

		var response = await _admin.PostAsJsonAsync($"/api/v1/classes/{_classId}/schemas/{_schemaId}/slots/{lesson.Id}/move",
			new MoveSlotRequest(second.Id, DayOfWeek.Tuesday), JsonOpts);

		var moved = (await response.Content.ReadFromJsonAsync<SavedSlotDto>(JsonOpts))!;
		await Assert.That(moved.RemovedSubstitutes).IsEquivalentTo([new RemovedSubstituteDto("Vikar Et", _monday)]);
		await Assert.That(moved.Slots.Single().Staff.Select(p => p.Id)).IsEquivalentTo([_maja.Id, _erik.Id]);
		await Assert.That(await SubstitutionsAsync(vikarClient)).IsEmpty();
	}

	[Test]
	[Arguments(false)]
	[Arguments(true)]
	public async Task CopyAndUndoOfTheSchoolDay_KeepTheStaffInOrder(bool isOldBackup)
	{
		Guid[] staffIds = [_maja.Id, _erik.Id];
		await SaveAsync(staffIds);
		var copyResponse = await _admin.PostAsJsonAsync(
			$"/api/v1/classes/{_classId}/schemas/{_schemaId}/copy", new CopySchemaRequest("Kopi", _monday.AddYears(1)), JsonOpts);
		var copy = (await copyResponse.Content.ReadFromJsonAsync<SchemaDto>(JsonOpts))!;
		await Assert.That((await LessonsAsync(_classId, copy.Id)).Single().Staff.Select(p => p.Id)).IsEquivalentTo(staffIds, CollectionOrdering.Matching);

		var day = new UpsertTimeSlotTemplateRequest(45, new(8, 0), new(8, 45), "1,2,3,4,5", []);
		(await _admin.PutAsJsonAsync("/api/v1/time-slot-template", day, JsonOpts)).EnsureSuccessStatusCode();
		if (isOldBackup)
		{
			await RewriteBackupAsync(lesson =>
			{
				(lesson["TeacherId"], lesson["AideId"]) = (_maja.Id, _erik.Id);
				lesson.Remove("StaffIds");
			});
		}

		await SaveAsync(_erik.Id);
		(await _admin.PostAsync("/api/v1/time-slot-template/restore", null)).EnsureSuccessStatusCode();

		await Assert.That((await LessonsAsync(_classId, _schemaId)).Single().Staff.Select(p => p.Id)).IsEquivalentTo(staffIds, CollectionOrdering.Matching);
	}

	[Test]
	public async Task UndoOfTheSchoolDay_WaitsForALessonBeingSaved()
	{
		await SaveAsync(_maja.Id);
		var day = new UpsertTimeSlotTemplateRequest(45, new(8, 0), new(8, 45), "1,2,3,4,5", []);
		(await _admin.PutAsJsonAsync("/api/v1/time-slot-template", day, JsonOpts)).EnsureSuccessStatusCode();
		var lesson = (await LessonsAsync(_classId, _schemaId)).Single();

		await using var scope = factory.Services.CreateAsyncScope();
		scope.ServiceProvider.GetRequiredService<HttpTenantContext>().UseBackgroundTenant(_kit.TenantId);
		var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
		await using var transaction = await db.Database.BeginTransactionAsync();
		await SchemaLocks.HoldAllAsync(db, _kit.TenantId, CancellationToken.None);
		var slot = await db.SchemaSlots.Include(s => s.Staff).SingleAsync(s => s.Id == lesson.Id);
		LessonStaff.Set(db, _kit.TenantId, slot, [_maja.Id, _erik.Id]);
		await db.SaveChangesAsync();

		var restore = _admin.PostAsync("/api/v1/time-slot-template/restore", null);
		await Task.WhenAny(restore, Task.Delay(TimeSpan.FromSeconds(1)));
		await Assert.That(restore.IsCompleted).IsFalse();
		await transaction.CommitAsync();
		(await restore).EnsureSuccessStatusCode();

		await Assert.That((await LessonsAsync(_classId, _schemaId)).Single().Staff.Single().Id).IsEqualTo(_maja.Id);
	}

	private async Task RewriteBackupAsync(Action<JsonObject> changeLesson)
	{
		await using var scope = factory.Services.CreateAsyncScope();
		var storage = scope.ServiceProvider.GetRequiredService<IObjectStorage>();
		var key = $"backups/{_kit.TenantId}/default-schedule-backup.json";
		JsonNode backup;
		await using (var stream = (await storage.OpenReadAsync(key))!)
		{
			backup = (await JsonNode.ParseAsync(stream))!;
		}

		foreach (var lesson in backup["SchemaSlots"]!.AsArray())
		{
			changeLesson(lesson!.AsObject());
		}

		using var changed = new MemoryStream(Encoding.UTF8.GetBytes(backup.ToJsonString()));
		await storage.UploadAsync(key, "application/json", changed);
	}

	private UpsertSlotRequest Request(params Guid[] staffIds) => new(_first.Id, DayOfWeek.Monday, _course, null, staffIds);

	private Task<HttpResponseMessage> AssignInUgeplanAsync(WeekPlanService.WeekPlanSlotDto lesson, Guid absentStaffId, Guid? substituteId) =>
		_admin.PutAsJsonAsync($"/api/v1/week-plans/{lesson.WeekPlanId}/slots/{lesson.Id}/substitute",
			new AssignSubstituteRequest(absentStaffId, substituteId), JsonOpts);

	private Task<HttpResponseMessage> SaveRawAsync(UpsertSlotRequest request) =>
		_admin.PutAsJsonAsync($"/api/v1/classes/{_classId}/schemas/{_schemaId}/slots", request, JsonOpts);

	/// <summary>Saves 7.a's only lektion, Monday at 8.</summary>
	private async Task<SchemaSlotDto> SaveAsync(params Guid[] staffIds)
	{
		var response = await SaveRawAsync(Request(staffIds));
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		return (await response.Content.ReadFromJsonAsync<SavedSlotDto>(JsonOpts))!.Slots.Single();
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

	private string WeekPlanUrl(string path = "", DateOnly? date = null)
	{
		var day = (date ?? _monday).ToDateTime(TimeOnly.MinValue);
		return $"/api/v1/classes/{_classId}/week-plan{path}?isoYear={ISOWeek.GetYear(day)}&isoWeek={ISOWeek.GetWeekOfYear(day)}";
	}

	private async Task<WeekPlanService.WeekPlanSlotDto> WeekPlanLessonAsync(Guid lessonId, DateOnly? date = null) =>
		(await _admin.GetFromJsonAsync<WeekPlanController.WeekPlanDto>(WeekPlanUrl(date: date), JsonOpts))!.Slots.Single(s => s.SchemaSlotId == lessonId);

	private async Task<IXLWorksheet> SheetAsync(string report)
	{
		var response = await _admin.GetAsync($"/api/v1/reports/{report}");
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		return new XLWorkbook(await response.Content.ReadAsStreamAsync()).Worksheets.Single();
	}
}
