using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Skoleoverblikket.Api.Controllers;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Data.Migrations;
using Skoleoverblikket.Api.IntegrationTests.Infrastructure;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Services;
using Skoleoverblikket.Api.Storage;
using Skoleoverblikket.Api.Tenancy;

namespace Skoleoverblikket.Api.IntegrationTests;

/// <summary>A lektion may only use a time slot its skema uses: the skema's own, else the klasse's, else the school's.</summary>
[ClassDataSource<ApiFactory>(Shared = SharedType.PerTestSession)]
public sealed class SchemaTimeSlotTests(ApiFactory factory)
{
	private static readonly TimeOnly Eight = new(8, 0);
	private static readonly TimeOnly Nine = new(9, 0);
	private static readonly TimeOnly Ten = new(10, 0);

	private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

	private static readonly string ThisWeek = Week(SchoolDayCalendar.Today());
	private static readonly string LastWeek = Week(SchoolDayCalendar.Today().AddDays(-7));
	private static readonly string NextWeek = Week(SchoolDayCalendar.Today().AddDays(7));

	private readonly Guid _tenantId = Guid.NewGuid();
	private HttpClient _client = null!;
	private Guid _classId;
	private Guid _schemaId;
	private Guid _courseId;
	private Guid _teacherId;

	private sealed record TimeSlotRow(Guid Id, TimeOnly StartTime);
	private sealed record SlotRow(Guid Id, Guid TimeSlotId, DayOfWeek Weekday);

	[Before(Test)]
	public async Task SetUp()
	{
		await TestDataBuilder.CreateSchoolAsync(factory.Services, _tenantId);
		_client = factory.CreateClient();
		_client.DefaultRequestHeaders.Add("X-Test-TenantId", _tenantId.ToString());

		var (klass, schema) = await TestDataBuilder.CreateClassWithSchemaAsync(factory.Services, _tenantId);
		(_classId, _schemaId) = (klass.Id, schema.Id);
		_courseId = (await TestDataBuilder.CreateCourseAsync(factory.Services, _tenantId)).Id;
		_teacherId = (await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Lærer")).Id;
	}

	[Test]
	public async Task Copy_WithOwnTimeSlots_ShowsLessonsAndSurvivesEditsToTheOriginal()
	{
		var own = await SetTimeSlotsAsync(SchemaPath(_classId, _schemaId), Eight, Nine);
		await PlaceLessonAsync(_schemaId, own[1].Id);

		var copyId = await CopyAsync("copy");
		await AssertLessonsAtAsync(_classId, copyId, Nine);

		await SetTimeSlotsDeletingLessonsAsync(SchemaPath(_classId, _schemaId), Ten);
		await AssertLessonsAtAsync(_classId, copyId, Nine);
	}

	[Test]
	public async Task Copy_WithInheritedTimeSlots_KeepsInheriting()
	{
		var shared = await SetTimeSlotsAsync(ClassPath(_classId), Eight);
		await PlaceLessonAsync(_schemaId, shared[0].Id);

		var copyId = await CopyAsync("copy");

		await AssertLessonsAtAsync(_classId, copyId, Eight);
		await Assert.That((await GetTimeSlotsAsync(_classId, copyId)).Single().Id).IsEqualTo(shared[0].Id);
	}

	[Test]
	public async Task CopyToClass_WithOwnTimeSlots_ShowsLessons()
	{
		var own = await SetTimeSlotsAsync(SchemaPath(_classId, _schemaId), Eight, Nine);
		await PlaceLessonAsync(_schemaId, own[1].Id);
		var targetId = await CreateClassAsync();

		var copyId = await CopyAsync($"copy-to/{targetId}");

		await AssertLessonsAtAsync(targetId, copyId, Nine);
	}

	[Test]
	public async Task CopyToClass_WhenTheSourceUsesItsClassTimeSlots_GivesTheCopyItsOwn()
	{
		var classSlots = await SetTimeSlotsAsync(ClassPath(_classId), Eight, Nine);
		await PlaceLessonAsync(_schemaId, classSlots[1].Id);
		var targetId = await CreateClassAsync();

		var copyId = await CopyAsync($"copy-to/{targetId}");
		await AssertLessonsAtAsync(targetId, copyId, Nine);

		await SetTimeSlotsDeletingLessonsAsync(ClassPath(_classId), Ten);
		await AssertLessonsAtAsync(targetId, copyId, Nine);
	}

	[Test]
	public async Task CopyToClass_WhenOnlyTheTargetHasClassTimeSlots_GivesTheCopyItsOwn()
	{
		var school = await TestDataBuilder.CreateTimeSlotAsync(factory.Services, _tenantId, Eight, new TimeOnly(8, 45));
		await PlaceLessonAsync(_schemaId, school.Id);
		var targetId = await CreateClassAsync();
		await SetTimeSlotsAsync(ClassPath(targetId), Nine);

		var copyId = await CopyAsync($"copy-to/{targetId}");

		await AssertLessonsAtAsync(targetId, copyId, Eight);
	}

	[Test]
	public async Task Copy_FromAnotherSchool_Returns404()
	{
		using var other = await CreateOtherSchoolClientAsync();

		var copy = await other.PostAsJsonAsync($"{SchemaPath(_classId, _schemaId)}/copy", new { name = "Kopi" });
		var delete = await other.DeleteAsync(SchemaPath(_classId, _schemaId));

		await Assert.That(copy.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
		await Assert.That(delete.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task Delete_WithOwnTimeSlots_LeavesOtherSchemasAlone()
	{
		var own = await SetTimeSlotsAsync(SchemaPath(_classId, _schemaId), Eight);
		await PlaceLessonAsync(_schemaId, own[0].Id);
		var copyId = await CopyAsync("copy");

		var response = await _client.DeleteAsync(SchemaPath(_classId, _schemaId));

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
		await Assert.That((await _client.GetAsync(SchemaPath(_classId, _schemaId))).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
		await AssertLessonsAtAsync(_classId, copyId, Eight);
	}

	[Test]
	public async Task DeleteClass_WithOwnTimeSlots_Returns204()
	{
		await SetTimeSlotsAsync(ClassPath(_classId), Eight);
		var own = await SetTimeSlotsAsync(SchemaPath(_classId, _schemaId), Eight);
		await PlaceLessonAsync(_schemaId, own[0].Id);

		var response = await _client.DeleteAsync($"/api/v1/classes/{_classId}");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
	}

	/// <summary>The migration's repair, run on the rows the old copy left behind.</summary>
	[Test]
	public async Task Repair_MovesLessonsToTheirOwnSchemasTimeSlot_AndKeepsTheRest()
	{
		var original = await SetTimeSlotsAsync(SchemaPath(_classId, _schemaId), Eight, Nine, Ten);
		var (otherClass, copy) = await TestDataBuilder.CreateClassWithSchemaAsync(factory.Services, _tenantId, "3.c");
		var own = await SetTimeSlotsAsync(SchemaPath(otherClass.Id, copy.Id), Eight, Nine);

		var matched = await PlaceMisplacedLessonAsync(otherClass.Id, copy.Id, original[0].Id, DayOfWeek.Monday);
		var cellTaken = await PlaceMisplacedLessonAsync(otherClass.Id, copy.Id, original[1].Id, DayOfWeek.Monday);
		var reentered = await PlaceLessonAsync(otherClass.Id, copy.Id, own[1].Id, DayOfWeek.Monday);
		var noMatch = await PlaceMisplacedLessonAsync(otherClass.Id, copy.Id, original[2].Id, DayOfWeek.Monday);

		// Second case: the copy inherits from its class, the lesson sits on the other class's time slot.
		var (thirdClass, inheriting) = await TestDataBuilder.CreateClassWithSchemaAsync(factory.Services, _tenantId, "4.c");
		var thirdClassSlots = await SetTimeSlotsAsync(ClassPath(thirdClass.Id), Eight);
		var sourceClassSlots = await SetTimeSlotsAsync(ClassPath(_classId), Eight);
		var fromClass = await PlaceMisplacedLessonAsync(thirdClass.Id, inheriting.Id, sourceClassSlots[0].Id, DayOfWeek.Friday);

		await using (var scope = factory.Services.CreateAsyncScope())
		{
			var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
			await db.Database.ExecuteSqlRawAsync(Repair_Copied_Schema_TimeSlots.RepairSql);
		}

		var lessons = (await GetSlotsAsync(otherClass.Id, copy.Id)).ToDictionary(s => s.Id, s => s.TimeSlotId);
		await Assert.That(lessons[matched]).IsEqualTo(own[0].Id);
		await Assert.That(lessons[cellTaken]).IsEqualTo(original[1].Id);
		await Assert.That(lessons[reentered]).IsEqualTo(own[1].Id);
		await Assert.That(lessons[noMatch]).IsEqualTo(original[2].Id);
		await Assert.That((await GetSlotsAsync(thirdClass.Id, inheriting.Id)).Single(s => s.Id == fromClass).TimeSlotId)
			.IsEqualTo(thirdClassSlots[0].Id);
	}

	[Test]
	public async Task PlaceLesson_OutsideTheSchemasGrid_Returns422()
	{
		var inherited = await SetTimeSlotsAsync(ClassPath(_classId), Eight);
		var own = await ReadTimeSlotsAsync(await _client.PutAsJsonAsync($"{SchemaPath(_classId, _schemaId)}/time-slots", new[]
		{
			new UpsertTimeSlotRequest(1, Eight, new TimeOnly(8, 45), null),
			new UpsertTimeSlotRequest(2, new TimeOnly(8, 45), Nine, "Pause", IsBreak: true),
		}));

		foreach (var timeSlotId in new[] { inherited[0].Id, own[1].Id, Guid.NewGuid() })
		{
			var response = await PutLessonAsync(_classId, _schemaId, timeSlotId, DayOfWeek.Monday);
			await AssertProblemAsync(response, HttpStatusCode.UnprocessableEntity, "lektionsstruktur");
		}

		await Assert.That(await GetSlotsAsync(_classId, _schemaId)).IsEmpty();
	}

	[Test]
	public async Task EditTimeSlots_KeepsLessonsOnUnchangedTimes()
	{
		var before = await SetTimeSlotsAsync(SchemaPath(_classId, _schemaId), Eight, Nine);
		var lessonId = await PlaceLessonAsync(_schemaId, before[1].Id);

		var after = await SetTimeSlotsAsync(SchemaPath(_classId, _schemaId), Nine, Ten);

		await Assert.That(after[0].Id).IsEqualTo(before[1].Id);
		await Assert.That((await GetSlotsAsync(_classId, _schemaId)).Single().Id).IsEqualTo(lessonId);
		await Assert.That((await GetTimeSlotsAsync(_classId, _schemaId)).Select(s => s.StartTime)).IsEquivalentTo([Nine, Ten]);
	}

	[Test]
	public async Task EditTimeSlots_ThatLosesLessons_SavesOnlyWhenConfirmed()
	{
		var path = SchemaPath(_classId, _schemaId);
		var own = await SetTimeSlotsAsync(path, Eight, Nine, Ten);
		foreach (var slot in own)
		{
			await PlaceLessonAsync(_schemaId, slot.Id);
		}

		await AssertProblemAsync(await PutTimeSlotsAsync(path, [Nine]), HttpStatusCode.Conflict, "2 lektioner");
		await AssertLessonsAtAsync(_classId, _schemaId, Eight, Nine, Ten);

		// The user agreed to lose one, but by now it is two, so ask again.
		await AssertProblemAsync(await PutTimeSlotsAsync(path, [Nine], "?deleteLessons=1"), HttpStatusCode.Conflict, "2 lektioner");
		await AssertLessonsAtAsync(_classId, _schemaId, Eight, Nine, Ten);

		(await PutTimeSlotsAsync(path, [Nine], "?deleteLessons=2")).EnsureSuccessStatusCode();
		await AssertLessonsAtAsync(_classId, _schemaId, Nine);
	}

	[Test]
	public async Task EditTimeSlots_WhenALessonBecomesABreak_AsksFirst()
	{
		var own = await SetTimeSlotsAsync(SchemaPath(_classId, _schemaId), Eight);
		await PlaceLessonAsync(_schemaId, own[0].Id);

		var response = await _client.PutAsJsonAsync($"{SchemaPath(_classId, _schemaId)}/time-slots",
			new[] { new UpsertTimeSlotRequest(1, Eight, new TimeOnly(8, 45), "Pause", IsBreak: true) });

		await AssertProblemAsync(response, HttpStatusCode.Conflict, "1 lektion ");
	}

	[Test]
	public async Task SchemaTimeSlots_FirstOwnAndReset_MoveTheLessonsAlong()
	{
		var path = SchemaPath(_classId, _schemaId);
		var inherited = await SetTimeSlotsAsync(ClassPath(_classId), Eight, Nine);
		var lessonId = await PlaceLessonAsync(_schemaId, inherited[1].Id);

		await SetTimeSlotsAsync(path, Nine, Ten);
		await AssertLessonsAtAsync(_classId, _schemaId, Nine);

		await SetTimeSlotsAsync(path);
		await AssertLessonsAtAsync(_classId, _schemaId, Nine);
		var lesson = (await GetSlotsAsync(_classId, _schemaId)).Single();
		await Assert.That(lesson.Id).IsEqualTo(lessonId);
		await Assert.That(lesson.TimeSlotId).IsEqualTo(inherited[1].Id);
	}

	[Test]
	public async Task SchemaTimeSlots_FirstOwnAndReset_AskBeforeLosingLessons()
	{
		var path = SchemaPath(_classId, _schemaId);
		var inherited = await SetTimeSlotsAsync(ClassPath(_classId), Eight, Nine);
		await PlaceLessonAsync(_schemaId, inherited[0].Id);
		await PlaceLessonAsync(_schemaId, inherited[1].Id);

		await AssertProblemAsync(await PutTimeSlotsAsync(path, [Nine, Ten]), HttpStatusCode.Conflict, "1 lektion ");
		await AssertLessonsAtAsync(_classId, _schemaId, Eight, Nine);
		var own = await SetTimeSlotsDeletingLessonsAsync(path, Nine, Ten);
		await AssertLessonsAtAsync(_classId, _schemaId, Nine);

		await PlaceLessonAsync(_schemaId, own[1].Id);
		await AssertProblemAsync(await PutTimeSlotsAsync(path, []), HttpStatusCode.Conflict, "1 lektion ");
		await AssertLessonsAtAsync(_classId, _schemaId, Nine, Ten);
		await SetTimeSlotsDeletingLessonsAsync(path);
		await AssertLessonsAtAsync(_classId, _schemaId, Nine);
	}

	/// <summary>A change on the class covers every schema that inherits from it, and only those.</summary>
	[Test]
	public async Task ClassTimeSlots_FirstOwnAndReset_MoveEveryInheritingSchemasLessons()
	{
		(await SaveSchoolDayAsync(Nine, new TimeOnly(9, 45))).EnsureSuccessStatusCode();
		var school = await GetSchoolTimeSlotsAsync();
		var today = DateOnly.FromDateTime(DateTime.UtcNow);
		var second = await TestDataBuilder.CreateSchemaAsync(
			factory.Services, _tenantId, _classId, "Forår", today.AddYears(1), today.AddYears(2));
		var withOwn = await TestDataBuilder.CreateSchemaAsync(
			factory.Services, _tenantId, _classId, "Eget", today.AddYears(3), today.AddYears(4));
		var (otherClass, otherSchema) = await TestDataBuilder.CreateClassWithSchemaAsync(factory.Services, _tenantId, "3.b");
		await PlaceLessonAsync(_schemaId, school[0].Id);
		await PlaceLessonAsync(second.Id, school[0].Id);
		await PlaceLessonAsync(otherClass.Id, otherSchema.Id, school[0].Id, DayOfWeek.Monday);
		await PlaceLessonAsync(withOwn.Id, (await SetTimeSlotsAsync(SchemaPath(_classId, withOwn.Id), Ten))[0].Id);

		await AssertProblemAsync(await PutTimeSlotsAsync(ClassPath(_classId), [Eight]), HttpStatusCode.Conflict, "2 lektioner");

		foreach (var starts in new TimeOnly[][] { [Eight, Nine], [] })
		{
			await SetTimeSlotsAsync(ClassPath(_classId), starts);

			await AssertLessonsAtAsync(_classId, _schemaId, Nine);
			await AssertLessonsAtAsync(_classId, second.Id, Nine);
			await AssertLessonsAtAsync(_classId, withOwn.Id, Ten);
			await AssertLessonsAtAsync(otherClass.Id, otherSchema.Id, Nine);
		}
	}

	/// <summary>A lesson that was already outside the grid isn't seen by anyone, so it isn't deleted or counted.</summary>
	[Test]
	public async Task EditTimeSlots_LeavesMisplacedLessonsAlone()
	{
		var inherited = await SetTimeSlotsAsync(ClassPath(_classId), Eight, Nine);
		var own = await SetTimeSlotsAsync(SchemaPath(_classId, _schemaId), Eight, Ten);
		var shown = await PlaceLessonAsync(_schemaId, own[0].Id);
		var cellTaken = await PlaceMisplacedLessonAsync(_classId, _schemaId, inherited[0].Id, DayOfWeek.Monday);
		var noMatch = await PlaceMisplacedLessonAsync(_classId, _schemaId, inherited[1].Id, DayOfWeek.Tuesday);

		await SetTimeSlotsAsync(SchemaPath(_classId, _schemaId), Eight);

		var lessons = (await GetSlotsAsync(_classId, _schemaId)).ToDictionary(s => s.Id, s => s.TimeSlotId);
		await Assert.That(lessons[shown]).IsEqualTo(own[0].Id);
		await Assert.That(lessons[cellTaken]).IsEqualTo(inherited[0].Id);
		await Assert.That(lessons[noMatch]).IsEqualTo(inherited[1].Id);
	}

	[Test]
	public async Task EditTimeSlots_FromAnotherSchool_Returns404()
	{
		var own = await SetTimeSlotsAsync(SchemaPath(_classId, _schemaId), Eight);
		await PlaceLessonAsync(_schemaId, own[0].Id);
		using var other = await CreateOtherSchoolClientAsync();

		var schema = await other.PutAsJsonAsync(
			$"{SchemaPath(_classId, _schemaId)}/time-slots?deleteLessons=1", Array.Empty<UpsertTimeSlotRequest>());
		var klass = await other.PutAsJsonAsync(
			$"{ClassPath(_classId)}/time-slots?deleteLessons=1", Array.Empty<UpsertTimeSlotRequest>());

		await Assert.That(schema.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
		await Assert.That(klass.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
		await AssertLessonsAtAsync(_classId, _schemaId, Eight);
	}

	[Test]
	public async Task SchoolDay_KeepsLessons_AndUndoBringsBackTheDeletedOnes()
	{
		var tenThirty = new TimeOnly(10, 30);
		(await SaveSchoolDayAsync(Nine, tenThirty)).EnsureSuccessStatusCode();
		var school = await GetSchoolTimeSlotsAsync();
		var kept = await PlaceLessonAsync(_schemaId, school[0].Id);
		var deleted = await PlaceLessonAsync(_schemaId, school[1].Id);
		var (ownClass, ownSchema) = await TestDataBuilder.CreateClassWithSchemaAsync(factory.Services, _tenantId, "3.b");
		var classSlots = await SetTimeSlotsAsync(ClassPath(ownClass.Id), Ten);
		await PlaceLessonAsync(ownClass.Id, ownSchema.Id, classSlots[0].Id, DayOfWeek.Monday);
		await SetWeekPlanAsync(kept, "Vi læser kapitel 3");

		await AssertProblemAsync(await SaveSchoolDayAsync(Nine, new TimeOnly(9, 45)), HttpStatusCode.Conflict, "1 lektion ");
		await AssertLessonsAtAsync(_classId, _schemaId, Nine, new TimeOnly(9, 45));

		(await SaveSchoolDayAsync(Nine, new TimeOnly(9, 45), "?deleteLessons=1")).EnsureSuccessStatusCode();
		await AssertLessonsAtAsync(_classId, _schemaId, Nine);
		await AssertLessonsAtAsync(ownClass.Id, ownSchema.Id, Ten);

		var restore = await _client.PostAsync("/api/v1/time-slot-template/restore", null);
		await Assert.That(restore.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
		await AssertLessonsAtAsync(_classId, _schemaId, Nine, new TimeOnly(9, 45));
		await AssertLessonsAtAsync(ownClass.Id, ownSchema.Id, Ten);
		await Assert.That((await GetSlotsAsync(_classId, _schemaId)).Select(s => s.Id)).IsEquivalentTo([kept, deleted]);
		await Assert.That(await GetWeekPlanAsync(kept)).IsEqualTo("Vi læser kapitel 3");
	}

	[Test]
	public async Task RestoreSchoolDay_ThatFails_ReturnsAFixedMessage()
	{
		var none = await _client.PostAsync("/api/v1/time-slot-template/restore", null);
		await AssertProblemAsync(none, HttpStatusCode.NotFound, "ingen sikkerhedskopi");

		(await SaveSchoolDayAsync(Eight, Nine)).EnsureSuccessStatusCode();
		await PlaceLessonAsync(_schemaId, (await GetSchoolTimeSlotsAsync())[0].Id);
		(await SaveSchoolDayAsync(Eight, Ten)).EnsureSuccessStatusCode();
		(await _client.DeleteAsync(SchemaPath(_classId, _schemaId))).EnsureSuccessStatusCode();
		var schemaGone = await _client.PostAsync("/api/v1/time-slot-template/restore", null);
		await AssertProblemAsync(schemaGone, HttpStatusCode.InternalServerError, "Ændringen kunne ikke fortrydes. Der kan være slettet et skema, et fag eller en medarbejder siden.");

		await using (var scope = factory.Services.CreateAsyncScope())
		{
			using var broken = new MemoryStream(Encoding.UTF8.GetBytes("{ not json"));
			await scope.ServiceProvider.GetRequiredService<IObjectStorage>()
				.UploadAsync($"backups/{_tenantId}/default-schedule-backup.json", "application/json", broken);
		}

		var unreadable = await _client.PostAsync("/api/v1/time-slot-template/restore", null);
		await AssertProblemAsync(unreadable, HttpStatusCode.UnprocessableEntity, "Sikkerhedskopien kunne ikke læses.");
	}

	[Test]
	public async Task MoveLesson_ToAnEmptyCell_TakesItsUgeplanAlongButNotItsUpcomingVikar()
	{
		var own = await SetTimeSlotsAsync(SchemaPath(_classId, _schemaId), Eight, Nine);
		var lessonId = await PlaceLessonAsync(_schemaId, own[0].Id);
		await SetWeekPlanAsync(lessonId, "Vi læser kapitel 3");
		await SetSubstituteAsync(lessonId, ThisWeek);
		await SetSubstituteAsync(lessonId, LastWeek);
		await SetSubstituteAsync(lessonId, NextWeek);

		var response = await MoveLessonAsync(_client, lessonId, own[1].Id, DayOfWeek.Friday);

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var moved = (await response.Content.ReadFromJsonAsync<SavedSlotDto>(Json))!;
		var lesson = moved.Slots.Single();
		await Assert.That((lesson.Id, lesson.TimeSlotId, lesson.Weekday)).IsEqualTo((lessonId, own[1].Id, DayOfWeek.Friday));
		var thisWeek = await GetWeekPlanSlotAsync(lessonId, ThisWeek);
		await Assert.That(thisWeek.Description).IsEqualTo("Vi læser kapitel 3");
		await Assert.That(thisWeek.SubstituteNames).IsEmpty();
		await Assert.That((await GetWeekPlanSlotAsync(lessonId, NextWeek)).SubstituteNames).IsEmpty();
		// The admin is told about the days still to come, on the old weekday. This week's Monday only counts on a Monday.
		var today = SchoolDayCalendar.Today();
		var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
		await Assert.That(moved.RemovedSubstitutes).IsEquivalentTo(
			new[] { monday, monday.AddDays(7) }.Where(d => d >= today).Select(d => new RemovedSubstituteDto("Vikar", d)));
		await Assert.That((await GetWeekPlanSlotAsync(lessonId, LastWeek)).SubstituteNames).IsNotEmpty();
	}

	[Test]
	public async Task MoveLesson_ToATakenCell_SwapsThem()
	{
		var own = await SetTimeSlotsAsync(SchemaPath(_classId, _schemaId), Eight, Nine);
		var first = await PlaceLessonAsync(_classId, _schemaId, own[0].Id, DayOfWeek.Monday);
		var second = await PlaceLessonAsync(_classId, _schemaId, own[1].Id, DayOfWeek.Tuesday);
		await SetWeekPlanAsync(first, "Første");
		await SetWeekPlanAsync(second, "Anden");
		await SetSubstituteAsync(second, ThisWeek);

		(await MoveLessonAsync(_client, first, own[1].Id, DayOfWeek.Tuesday)).EnsureSuccessStatusCode();

		var lessons = (await GetSlotsAsync(_classId, _schemaId)).ToDictionary(s => s.Id, s => (s.TimeSlotId, s.Weekday));
		await Assert.That(lessons.Count).IsEqualTo(2);
		await Assert.That(lessons[first]).IsEqualTo((own[1].Id, DayOfWeek.Tuesday));
		await Assert.That(lessons[second]).IsEqualTo((own[0].Id, DayOfWeek.Monday));
		await Assert.That(await GetWeekPlanAsync(first)).IsEqualTo("Første");
		await Assert.That(await GetWeekPlanAsync(second)).IsEqualTo("Anden");
		await Assert.That((await GetWeekPlanSlotAsync(second, ThisWeek)).SubstituteNames).IsEmpty();
	}

	/// <summary>Two admins drag onto the same lesson at once. Two lessons in one cell would hide one of them.</summary>
	[Test]
	public async Task MoveLesson_TwoAtOnceOntoTheSameCell_NeverPutsTwoLessonsInOneCell()
	{
		var own = await SetTimeSlotsAsync(SchemaPath(_classId, _schemaId), Eight, Nine);
		var first = await PlaceLessonAsync(_classId, _schemaId, own[0].Id, DayOfWeek.Monday);
		await PlaceLessonAsync(_classId, _schemaId, own[0].Id, DayOfWeek.Tuesday);
		var third = await PlaceLessonAsync(_classId, _schemaId, own[0].Id, DayOfWeek.Wednesday);

		foreach (var target in new[] { DayOfWeek.Tuesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Tuesday, DayOfWeek.Thursday })
		{
			var responses = await Task.WhenAll(
				MoveLessonAsync(_client, first, own[0].Id, target), MoveLessonAsync(_client, third, own[0].Id, target));

			await Assert.That(responses.Select(r => r.StatusCode)).IsEquivalentTo([HttpStatusCode.OK, HttpStatusCode.OK]);
			var cells = (await GetSlotsAsync(_classId, _schemaId)).Select(s => (s.TimeSlotId, s.Weekday)).ToList();
			await Assert.That(cells.Distinct().Count()).IsEqualTo(3);
		}
	}

	[Test]
	public async Task MoveLesson_IntoAnotherClassesLesson_ReturnsTheConflict()
	{
		var own = await SetTimeSlotsAsync(SchemaPath(_classId, _schemaId), Eight, Nine);
		var lessonId = await PlaceLessonAsync(_schemaId, own[0].Id);
		var (otherClass, otherSchema) = await TestDataBuilder.CreateClassWithSchemaAsync(factory.Services, _tenantId, "3.b");
		var others = await SetTimeSlotsAsync(SchemaPath(otherClass.Id, otherSchema.Id), Nine);
		await PlaceLessonAsync(otherClass.Id, otherSchema.Id, others[0].Id, DayOfWeek.Monday);

		var response = await MoveLessonAsync(_client, lessonId, own[1].Id, DayOfWeek.Monday);

		var conflict = (await response.Content.ReadFromJsonAsync<SlotsAndConflictsDto>(Json))!.Conflicts.Single();
		await Assert.That(conflict.Type).IsEqualTo(ConflictType.StaffDoubleBooked);
	}

	[Test]
	public async Task MoveLesson_OutsideTheGrid_Returns422AndLeavesItInPlace()
	{
		var inherited = await SetTimeSlotsAsync(ClassPath(_classId), Eight);
		var own = await ReadTimeSlotsAsync(await _client.PutAsJsonAsync($"{SchemaPath(_classId, _schemaId)}/time-slots", new[]
		{
			new UpsertTimeSlotRequest(1, Eight, new TimeOnly(8, 45), null),
			new UpsertTimeSlotRequest(2, new TimeOnly(8, 45), Nine, "Pause", IsBreak: true),
		}));
		var lessonId = await PlaceLessonAsync(_schemaId, own[0].Id);

		foreach (var timeSlotId in new[] { inherited[0].Id, own[1].Id, Guid.NewGuid() })
		{
			await AssertProblemAsync(
				await MoveLessonAsync(_client, lessonId, timeSlotId, DayOfWeek.Friday), HttpStatusCode.UnprocessableEntity, "lektionsstruktur");
		}

		// A lesson outside the grid can't push a visible one out of it.
		var misplaced = await PlaceMisplacedLessonAsync(_classId, _schemaId, inherited[0].Id, DayOfWeek.Tuesday);
		await AssertProblemAsync(
			await MoveLessonAsync(_client, misplaced, own[0].Id, DayOfWeek.Monday), HttpStatusCode.UnprocessableEntity, "lektionsstruktur");

		var lesson = (await GetSlotsAsync(_classId, _schemaId)).Single(s => s.Id == lessonId);
		await Assert.That((lesson.TimeSlotId, lesson.Weekday)).IsEqualTo((own[0].Id, DayOfWeek.Monday));
	}

	/// <summary>The grid shows Monday to Friday, so a lesson on any other day would vanish. No weekday binds to Sunday.</summary>
	[Test]
	public async Task PlaceOrMoveLesson_WithoutASchoolDay_Returns400AndChangesNothing()
	{
		var own = await SetTimeSlotsAsync(SchemaPath(_classId, _schemaId), Eight, Nine);
		var lessonId = await PlaceLessonAsync(_schemaId, own[0].Id);
		var slots = $"{SchemaPath(_classId, _schemaId)}/slots";
		var timeSlotId = own[1].Id;

		foreach (var response in new[]
		{
			await _client.PostAsJsonAsync($"{slots}/{lessonId}/move", new { timeSlotId }),
			await _client.PostAsJsonAsync($"{slots}/{lessonId}/move", new { timeSlotId, weekday = "Saturday" }),
			await _client.PostAsJsonAsync($"{slots}/{lessonId}/move", new { timeSlotId, weekday = 9 }),
			await _client.PutAsJsonAsync(slots, new { timeSlotId, courseId = _courseId, staffIds = new[] { _teacherId } }),
		})
		{
			await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
		}

		await AssertLessonsAtAsync(_classId, _schemaId, Eight);
	}

	[Test]
	public async Task MoveLesson_IsForThoseWhoMayEditTheClass()
	{
		var own = await SetTimeSlotsAsync(SchemaPath(_classId, _schemaId), Eight, Nine);
		var lessonId = await PlaceLessonAsync(_schemaId, own[0].Id);
		var (otherClass, otherSchema) = await TestDataBuilder.CreateClassWithSchemaAsync(factory.Services, _tenantId, "3.b");
		var editor = await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Klasselærer", keycloakSubject: $"editor-{_tenantId}");
		await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Anden lærer", keycloakSubject: $"other-{_tenantId}");
		(await _client.PostAsJsonAsync($"{ClassPath(_classId)}/permissions", new { staffId = editor.Id })).EnsureSuccessStatusCode();
		await TestDataBuilder.CreateParentAsync(factory.Services, _tenantId, $"parent-{_tenantId}");
		await TestDataBuilder.CreateBoardMemberAsync(factory.Services, _tenantId, keycloakSubject: $"board-{_tenantId}");
		using var otherSchool = await CreateOtherSchoolClientAsync();
		using var teacher = CreateClient($"other-{_tenantId}");
		using var parent = CreateClient($"parent-{_tenantId}");
		using var board = CreateClient($"board-{_tenantId}");
		using var allowed = CreateClient($"editor-{_tenantId}");

		await Assert.That((await MoveLessonAsync(otherSchool, lessonId, own[1].Id, DayOfWeek.Monday)).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
		foreach (var client in new[] { teacher, parent, board })
		{
			await Assert.That((await MoveLessonAsync(client, lessonId, own[1].Id, DayOfWeek.Monday)).StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
		}

		// Through a class the caller may edit, but the lesson isn't in.
		var wrongClass = await _client.PostAsJsonAsync(
			$"{SchemaPath(otherClass.Id, otherSchema.Id)}/slots/{lessonId}/move", new { timeSlotId = own[1].Id, weekday = "Monday" });
		await Assert.That(wrongClass.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
		await AssertLessonsAtAsync(_classId, _schemaId, Eight);

		await Assert.That((await MoveLessonAsync(allowed, lessonId, own[1].Id, DayOfWeek.Monday)).StatusCode).IsEqualTo(HttpStatusCode.OK);
	}

	private static string SchemaPath(Guid classId, Guid schemaId) => $"/api/v1/classes/{classId}/schemas/{schemaId}";

	private async Task<Guid> CreateClassAsync() =>
		(await TestDataBuilder.CreateClassWithSchemaAsync(factory.Services, _tenantId, "3.b")).klass.Id;

	private static string Week(DateOnly date) =>
		$"isoYear={ISOWeek.GetYear(date.ToDateTime(default))}&isoWeek={ISOWeek.GetWeekOfYear(date.ToDateTime(default))}";

	private static string ClassPath(Guid classId) => $"/api/v1/classes/{classId}";

	/// <summary>Replaces the lektionsstruktur of a class or schema with 45-minute lessons.</summary>
	private async Task<List<TimeSlotRow>> SetTimeSlotsAsync(string ownerPath, params TimeOnly[] starts) =>
		await ReadTimeSlotsAsync(await PutTimeSlotsAsync(ownerPath, starts));

	/// <summary>Agrees to delete one lesson.</summary>
	private async Task<List<TimeSlotRow>> SetTimeSlotsDeletingLessonsAsync(string ownerPath, params TimeOnly[] starts) =>
		await ReadTimeSlotsAsync(await PutTimeSlotsAsync(ownerPath, starts, "?deleteLessons=1"));

	private Task<HttpResponseMessage> PutTimeSlotsAsync(string ownerPath, TimeOnly[] starts, string query = "") =>
		_client.PutAsJsonAsync($"{ownerPath}/time-slots{query}", starts.Select((start, i) =>
			new { sortOrder = i + 1, startTime = start, endTime = start.AddMinutes(45), label = $"{i + 1}.", isBreak = false }));

	private static async Task<List<TimeSlotRow>> ReadTimeSlotsAsync(HttpResponseMessage response)
	{
		response.EnsureSuccessStatusCode();
		return (await response.Content.ReadFromJsonAsync<List<TimeSlotRow>>())!;
	}

	/// <summary>Saves the school day as 45-minute lessons without breaks.</summary>
	private Task<HttpResponseMessage> SaveSchoolDayAsync(TimeOnly start, TimeOnly end, string query = "") =>
		_client.PutAsJsonAsync($"/api/v1/time-slot-template{query}", new UpsertTimeSlotTemplateRequest(45, start, end, "1,2,3,4,5", []));

	private async Task<List<TimeSlotRow>> GetSchoolTimeSlotsAsync() =>
		(await _client.GetFromJsonAsync<List<TimeSlotRow>>("/api/v1/time-slots"))!;

	private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string detail)
	{
		await Assert.That(response.StatusCode).IsEqualTo(status);
		await Assert.That((await response.Content.ReadFromJsonAsync<ProblemDetails>())!.Detail!).Contains(detail);
	}

	private Task<Guid> PlaceLessonAsync(Guid schemaId, Guid timeSlotId) =>
		PlaceLessonAsync(_classId, schemaId, timeSlotId, DayOfWeek.Monday);

	private async Task<Guid> PlaceLessonAsync(Guid classId, Guid schemaId, Guid timeSlotId, DayOfWeek weekday)
	{
		var response = await PutLessonAsync(classId, schemaId, timeSlotId, weekday);
		response.EnsureSuccessStatusCode();
		return (await GetSlotsAsync(classId, schemaId)).Single(s => s.TimeSlotId == timeSlotId && s.Weekday == weekday).Id;
	}

	private Task<HttpResponseMessage> PutLessonAsync(Guid classId, Guid schemaId, Guid timeSlotId, DayOfWeek weekday) =>
		_client.PutAsJsonAsync($"{SchemaPath(classId, schemaId)}/slots",
			new { timeSlotId, weekday = (int)weekday, courseId = _courseId, staffIds = new[] { _teacherId } });

	/// <summary>A lesson outside its schema's grid, as old copies left them. No endpoint makes one any more.</summary>
	private async Task<Guid> PlaceMisplacedLessonAsync(Guid classId, Guid schemaId, Guid timeSlotId, DayOfWeek weekday)
	{
		var valid = (await GetTimeSlotsAsync(classId, schemaId))[0];
		var lessonId = (await TestDataBuilder.CreateSchemaSlotAsync(
			factory.Services, _tenantId, schemaId, valid.Id, _courseId, _teacherId, DayOfWeek.Sunday)).Id;

		await using var scope = factory.Services.CreateAsyncScope();
		scope.ServiceProvider.GetRequiredService<HttpTenantContext>().UseBackgroundTenant(_tenantId);
		await scope.ServiceProvider.GetRequiredService<AppDbContext>().SchemaSlots
			.Where(s => s.Id == lessonId)
			.ExecuteUpdateAsync(set => set.SetProperty(s => s.TimeSlotId, timeSlotId).SetProperty(s => s.Weekday, weekday));
		return lessonId;
	}

	private async Task<Guid> CopyAsync(string action)
	{
		var response = await _client.PostAsJsonAsync($"{SchemaPath(_classId, _schemaId)}/{action}", new { name = "Kopi" });
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Created);
		return (await response.Content.ReadFromJsonAsync<SchemaDto>())!.Id;
	}

	private async Task<List<TimeSlotRow>> GetTimeSlotsAsync(Guid classId, Guid schemaId) =>
		(await _client.GetFromJsonAsync<List<TimeSlotRow>>($"{SchemaPath(classId, schemaId)}/time-slots"))!;

	private async Task<List<SlotRow>> GetSlotsAsync(Guid classId, Guid schemaId) =>
		(await _client.GetFromJsonAsync<List<SlotRow>>($"{SchemaPath(classId, schemaId)}/slots", Json))!;

	/// <summary>The start times of the lessons that show in the schema's own grid.</summary>
	private async Task AssertLessonsAtAsync(Guid classId, Guid schemaId, params TimeOnly[] expected)
	{
		var grid = (await GetTimeSlotsAsync(classId, schemaId)).ToDictionary(s => s.Id, s => s.StartTime);
		var lessons = await GetSlotsAsync(classId, schemaId);

		await Assert.That(lessons.Where(l => grid.ContainsKey(l.TimeSlotId)).Select(l => grid[l.TimeSlotId])).IsEquivalentTo(expected);
		await Assert.That(lessons.Count).IsEqualTo(expected.Length);
	}

	private Task<HttpResponseMessage> MoveLessonAsync(HttpClient client, Guid lessonId, Guid timeSlotId, DayOfWeek weekday) =>
		client.PostAsJsonAsync($"{SchemaPath(_classId, _schemaId)}/slots/{lessonId}/move", new { timeSlotId, weekday = weekday.ToString() });

	private Task SetWeekPlanAsync(Guid lessonId, string description) => PutWeekPlanSlotAsync(lessonId, ThisWeek, description);

	private async Task<WeekPlanController.WeekPlanSlotDto> PutWeekPlanSlotAsync(Guid lessonId, string week, string description)
	{
		var response = await _client.PutAsJsonAsync($"{ClassPath(_classId)}/week-plan/slots?{week}",
			new WeekPlanController.UpsertWeekPlanSlotRequest(lessonId, description, null, null));
		response.EnsureSuccessStatusCode();
		return (await response.Content.ReadFromJsonAsync<WeekPlanController.WeekPlanSlotDto>(Json))!;
	}

	private async Task SetSubstituteAsync(Guid lessonId, string week)
	{
		var slot = await PutWeekPlanSlotAsync(lessonId, week, (await GetWeekPlanSlotAsync(lessonId, week)).Description ?? "");
		var substitute = await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Vikar");
		(await _client.PutAsJsonAsync($"/api/v1/week-plans/{slot.WeekPlanId}/slots/{slot.Id}/substitute",
			new { absentStaffId = _teacherId, substituteId = substitute.Id })).EnsureSuccessStatusCode();
		await Assert.That((await GetWeekPlanSlotAsync(lessonId, week)).SubstituteNames).IsEquivalentTo([substitute.Name]);
	}

	private async Task<string?> GetWeekPlanAsync(Guid lessonId) => (await GetWeekPlanSlotAsync(lessonId, ThisWeek)).Description;

	private async Task<WeekPlanController.WeekPlanSlotDto> GetWeekPlanSlotAsync(Guid lessonId, string week) =>
		(await _client.GetFromJsonAsync<WeekPlanController.WeekPlanDto>($"{ClassPath(_classId)}/week-plan?{week}", Json))!
			.Slots.Single(s => s.SchemaSlotId == lessonId);

	private HttpClient CreateClient(string subject)
	{
		var client = factory.CreateClient();
		client.DefaultRequestHeaders.Add("X-Test-TenantId", _tenantId.ToString());
		client.DefaultRequestHeaders.Add("X-Test-Subject", subject);
		return client;
	}

	private async Task<HttpClient> CreateOtherSchoolClientAsync()
	{
		var otherTenantId = Guid.NewGuid();
		await TestDataBuilder.CreateSchoolAsync(factory.Services, otherTenantId, "Anden skole", "other-school-admin");
		var client = factory.CreateClient();
		client.DefaultRequestHeaders.Add("X-Test-TenantId", otherTenantId.ToString());
		client.DefaultRequestHeaders.Add("X-Test-Subject", "other-school-admin");
		return client;
	}
}
