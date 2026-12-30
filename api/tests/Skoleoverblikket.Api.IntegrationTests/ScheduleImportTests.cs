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
using Skoleoverblikket.Api.IntegrationTests.Infrastructure;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Services;
using Skoleoverblikket.Api.Tenancy;
using TUnit.Assertions.Enums;

namespace Skoleoverblikket.Api.IntegrationTests;

/// <summary>
/// Importing the whole school's skema from Untis: reading the files, asking about unknown names, showing what
/// changes, and updating instead of duplicating when the school imports again. The files are made up.
/// </summary>
[ClassDataSource<ApiFactory>(Shared = SharedType.PerTestSession)]
public sealed class ScheduleImportTests(ApiFactory factory)
{
	private const string Url = "/api/v1/schedule-import";

	private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
	{
		Converters = { new JsonStringEnumConverter() },
	};

	private static readonly DateOnly Today = SchoolDayCalendar.Today();

	/// <summary>A Monday at least a week away, so the week before it is in the future too.</summary>
	private static readonly DateOnly LaterMonday = Today.AddDays(14 - (((int)Today.DayOfWeek + 6) % 7));

	private readonly Guid _tenantId = Guid.NewGuid();
	private HttpClient _admin = null!;
	private TimeSlotDto[] _times = null!;
	private Guid _dansk;
	private Guid _matematik;
	private Guid _mette;
	private Guid _lars;
	private Guid _class3A;

	[Before(Test)]
	public async Task SetUp()
	{
		await TestDataBuilder.CreateSchoolAsync(factory.Services, _tenantId, adminSubject: "admin-subject");
		_admin = Client(_tenantId, "admin-subject");
		_times =
		[
			await TestDataBuilder.CreateTimeSlotAsync(factory.Services, _tenantId, new(8, 0), new(8, 45), 1),
			await TestDataBuilder.CreateTimeSlotAsync(factory.Services, _tenantId, new(8, 45), new(9, 30), 2),
			await TestDataBuilder.CreateTimeSlotAsync(factory.Services, _tenantId, new(9, 50), new(10, 35), 3),
		];
		_dansk = (await TestDataBuilder.CreateCourseAsync(factory.Services, _tenantId, "Dansk")).Id;
		_matematik = (await TestDataBuilder.CreateCourseAsync(factory.Services, _tenantId, "Matematik")).Id;
		_mette = (await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Mette Holm Jensen")).Id;
		_lars = (await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Lars Krog")).Id;
		_class3A = (await TestDataBuilder.CreateClassAsync(factory.Services, _tenantId, "3.a")).Id;
	}

	[Test]
	public async Task Read_FindsNamesInTheOtherFiles_AndOnlyWhatLessonsUse()
	{
		var schedule = await ReadAsync(
			("GPU001.TXT", Latin1("""
				12,"3A","MHJ","DA","L1",1,1,,
				12,"3A","MHJ","DA","L1",1,1,,
				13,"3A","?","IDR","",5,3,,
				16,"3A","?-1","IDR","",5,4,,
				14,"","LK","MØDE","",2,2,,
				15,"3A","LK","MA","",0,0,,
				""")),
			("GPU003.TXT", Latin1("\"3A\",\"3. klasse A\"\n\"9Z\",\"Bruges ikke\"\n")),
			("GPU004.TXT", Latin1("\"MHJ\",\"Holm Jensen\"" + new string(',', 27) + "\"Mette\",,,,\"mette@skole.dk\"\n")),
			("GPU006.TXT", Latin1("\"IDR\",\"Idræt, \"\"ude\"\"\"\n")),
			("GPU002.TXT", Latin1("noget andet")));

		await Assert.That(schedule.Lessons).IsEquivalentTo(new[]
		{
			new ScheduleRow("untis:12", "3A", "MHJ", "DA", "L1", DayOfWeek.Monday, 1),
			new ScheduleRow("untis:13", "3A", null, "IDR", null, DayOfWeek.Friday, 3),
			new ScheduleRow("untis:16", "3A", null, "IDR", null, DayOfWeek.Friday, 4),
		});
		await Assert.That(schedule.SkippedRows).IsEqualTo(2);
		await Assert.That(schedule.Classes).IsEquivalentTo(new[] { new ScheduleItem("3A", "3. klasse A", null) });
		await Assert.That(schedule.Teachers).IsEquivalentTo(new[] { new ScheduleItem("MHJ", "Mette Holm Jensen", "mette@skole.dk") });
		await Assert.That(schedule.Courses).IsEquivalentTo(
			new[] { new ScheduleItem("DA", "DA", null), new ScheduleItem("IDR", "Idræt, \"ude\"", null) });
	}

	[Test]
	public async Task Read_KeepsClassesAndRoomsWithTheSameNameApart()
	{
		var schedule = await ReadAsync(
			("GPU001.TXT", Latin1("1,\"2A\",\"MHJ\",\"DA\",\"L1\",1,1\n2,\"2B\",\"LK\",\"DA\",\"L2\",1,1\n3,\"3A\",\"LK\",\"DA\",\"L3\",1,2\n")),
			("GPU003.TXT", Latin1("\"2A\",\"2. klasse\"\n\"2B\",\"2. klasse\"\n\"3A\",\"3. klasse\"\n")),
			("GPU005.TXT", Latin1("\"L1\",\"Klasselokale\"\n\"L2\",\"Klasselokale\"\n\"L3\",\"Musik\"\n")));

		await Assert.That(schedule.Classes.Select(c => c.Name)).IsEquivalentTo(new[] { "2A", "2B", "3. klasse" });
		await Assert.That(schedule.Rooms.Select(r => r.Name)).IsEquivalentTo(new[] { "L1", "L2", "Musik" });
	}

	[Test]
	[Arguments("Hansen", "Hans", "Hans Hansen")]
	[Arguments("Hansen, Hans", "Hans", "Hansen, Hans")]
	[Arguments("Anne Marie Holm", "Anne Marie", "Anne Marie Holm")]
	public async Task Read_AddsTheFirstName_OnlyWhenItIsMissing(string fullName, string firstName, string expected)
	{
		var schedule = await ReadAsync(
			("GPU001.TXT", Latin1("1,\"3A\",\"HH\",\"DA\",\"\",1,1")),
			("GPU004.TXT", Latin1($"\"HH\",\"{fullName}\"{new string(',', 27)}\"{firstName}\"")));

		await Assert.That(schedule.Teachers.Single().Name).IsEqualTo(expected);
	}

	[Test]
	public async Task Read_RefusesALessonNumberTooLongToCompare()
	{
		var response = await PostFilesAsync(_admin, ("GPU001.TXT", Latin1($"{new string('1', 95)},\"3A\",\"MHJ\",\"DA\",\"\",1,1")));

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.UnsupportedMediaType);
	}

	[Test]
	[Arguments(';')]
	[Arguments('\t')]
	public async Task Read_TakesOtherSeparators_AndARenamedTimetable(char separator)
	{
		var schedule = await ReadAsync(("skema.txt", Encoding.UTF8.GetBytes("12,'3Å','MHJ','DA','L1',1,2".Replace(',', separator))));

		await Assert.That(schedule.Lessons.Single())
			.IsEqualTo(new ScheduleRow("untis:12", "3Å", "MHJ", "DA", "L1", DayOfWeek.Monday, 2));
	}

	[Test]
	[Arguments("GPU010.TXT", 422, "elever")]
	[Arguments("gpu015.txt", 422, "elever")]
	[Arguments("GPU002.TXT", 422, "GPU001.TXT mangler")]
	[Arguments("skema.csv", 415, "kender ikke formatet")]
	public async Task Read_RefusesOtherFiles_AndSaysWhy(string fileName, int status, string message)
	{
		var response = await PostFilesAsync(_admin, (fileName, Latin1("\"EH\",\"Emma Hansen\",,,,,,\"Emma\"")));

		await Assert.That((int)response.StatusCode).IsEqualTo(status);
		await Assert.That((await response.Content.ReadFromJsonAsync<ProblemDetails>(Json))!.Detail!).Contains(message);
	}

	[Test]
	public async Task Import_CreatesWhatIsMissing_AndASkemaPerClass()
	{
		var schedule = Schedule(
			["12;3A;MHJ;DA;L1;1;1", "13;4B;NY;TY;L1;2;1", "14;4B;NY;TYS;;2;2"],
			teachers: [new("NY", "Nora Yde", "nora@skole.dk")],
			courses: [new("DA", "Dansk", null), new("TY", "Tysk", null), new("TYS", "Tysk", null)]);

		var first = await PreviewAsync(new(schedule, Today, []));
		await Assert.That(first.Items.Where(i => i.Action is null).Select(i => $"{i.Kind} {i.Key}"))
			.IsEquivalentTo(["Class 4B", "Course TY", "Course TYS", "Teacher NY", "Room L1"]);
		await Assert.That(first.Classes).IsEmpty();
		await Assert.That((await ApplyRawAsync(new(schedule, Today, []))).StatusCode).IsEqualTo(HttpStatusCode.UnprocessableEntity);

		var request = new ScheduleImportRequest(schedule, Today, [.. CreateAll(first)]);
		var preview = await PreviewAsync(request);
		await Assert.That(preview.Classes.Select(c => (c.ClassName, c.IsNew, c.Added.Count))).IsEquivalentTo([("3.a", false, 1), ("4B", true, 2)]);
		await Assert.That((await ClassesAsync()).Count).IsEqualTo(1);

		var result = await ApplyAsync(request);

		await Assert.That(result).IsEqualTo(new ScheduleImportResult(2, 3));
		var class4B = (await ClassesAsync()).Single(c => c.Name == "4B").Id;
		var lessons = await ActiveLessonsAsync(class4B);
		await Assert.That(lessons.Select(l => (l.Weekday, l.TimeSlotId, l.CourseName, l.Staff.Single().Name, l.RoomName))).IsEquivalentTo(
		[
			(DayOfWeek.Tuesday, _times[0].Id, "Tysk", "Nora Yde", (string?)"L1"),
			(DayOfWeek.Tuesday, _times[1].Id, "Tysk", "Nora Yde", null),
		]);
		await Assert.That(lessons.Select(l => l.CourseId).Distinct().Count()).IsEqualTo(1);
		var staff = await _admin.GetFromJsonAsync<List<StaffController.StaffDto>>("/api/v1/staff", Json);
		var nora = staff!.Single(s => s.Name == "Nora Yde");
		await Assert.That((nora.Email, nora.Role, nora.IsAdmin)).IsEqualTo(("nora@skole.dk", StaffRole.Teacher, false));
	}

	[Test]
	public async Task Import_TheSameFileAgain_ChangesNothing_AndAsksNothing()
	{
		var schedule = Schedule(["12;3A;XX;DA;;1;1", "13;3A;MHJ;KEM;;1;2", "14;3A;MHJ;MØD;;1;3"]);
		var choices = new List<ScheduleImportChoice>
		{
			Use(ScheduleImportKind.Teacher, "XX", _lars),
			new(ScheduleImportKind.Course, "KEM", ScheduleImportAction.Create, null),
			new(ScheduleImportKind.Course, "MØD", ScheduleImportAction.Skip, null),
		};
		await ApplyAsync(new(schedule, Today, choices));
		var before = await ActiveLessonsAsync(_class3A);

		var preview = await PreviewAsync(new(schedule, Today, []));
		await Assert.That(preview.Items.All(i => i.Action is not null)).IsTrue();
		var klasse = preview.Classes.Single();
		await Assert.That((klasse.Added.Count, klasse.Changed.Count, klasse.Removed.Count, klasse.UnchangedCount)).IsEqualTo((0, 0, 0, 2));
		await ApplyAsync(new(schedule, Today, []));

		var after = await ActiveLessonsAsync(_class3A);
		await Assert.That(after).IsEquivalentTo(before);
		await Assert.That((await SchemasAsync(_class3A)).Count).IsEqualTo(1);
		await Assert.That(after.Single(l => l.TimeSlotId == _times[0].Id).Staff.Single().Id).IsEqualTo(_lars);
	}

	[Test]
	public async Task Import_AChangedFile_UpdatesTheSameLessons_AndTheirUgeplanFollows()
	{
		await ApplyAsync(new(Schedule(["12;3A;MHJ;DA;;1;1", "13;3A;LK;MA;;2;1"]), Today, []));
		var before = await ActiveLessonsAsync(_class3A);
		var dansk = before.Single(l => l.CourseId == _dansk);
		var matematik = before.Single(l => l.CourseId == _matematik);
		await WriteWeekPlanAsync(_class3A, matematik.Id, LaterMonday, "Brøker");

		// Dansk gets another lærer, matematik another time.
		var request = new ScheduleImportRequest(Schedule(["12;3A;LK;DA;;1;1", "13;3A;LK;MA;;4;2"]), Today, []);
		var klasse = (await PreviewAsync(request)).Classes.Single();
		await Assert.That(klasse.Changed.Select(c => (c.Before.StaffNames.Single(), c.After.StaffNames.Single(), c.After.Weekday))).IsEquivalentTo(
			[("Mette Holm Jensen", "Lars Krog", DayOfWeek.Monday), ("Lars Krog", "Lars Krog", DayOfWeek.Thursday)]);
		await Assert.That(klasse.Added.Count + klasse.Removed.Count).IsEqualTo(0);
		await Assert.That(klasse.NewSchemaFrom).IsNull();
		await ApplyAsync(request);

		var after = await ActiveLessonsAsync(_class3A);
		await Assert.That(after.Single(l => l.Id == dansk.Id).Staff.Single().Id).IsEqualTo(_lars);
		var moved = after.Single(l => l.Id == matematik.Id);
		await Assert.That((moved.Weekday, moved.TimeSlotId)).IsEqualTo((DayOfWeek.Thursday, _times[1].Id));
		await Assert.That((await WeekPlanAsync(_class3A, LaterMonday)).Slots.Single(s => s.SchemaSlotId == matematik.Id).Description)
			.IsEqualTo("Brøker");
	}

	[Test]
	public async Task Import_TwoLessonsOfTheSameFagSwapTimes_AndEachKeepsItsUgeplan()
	{
		await ApplyAsync(new(Schedule(["12;3A;LK;MA;;1;1", "13;3A;LK;MA;;2;1"]), Today, []));
		var monday = (await ActiveLessonsAsync(_class3A)).Single(l => l.Weekday == DayOfWeek.Monday);
		await WriteWeekPlanAsync(_class3A, monday.Id, LaterMonday, "Brøker");

		await ApplyAsync(new(Schedule(["12;3A;LK;MA;;2;1", "13;3A;LK;MA;;1;1"]), Today, []));

		await Assert.That((await WeekPlanAsync(_class3A, LaterMonday)).Slots.Single(s => s.Description == "Brøker").Weekday)
			.IsEqualTo(DayOfWeek.Tuesday);
	}

	[Test]
	public async Task Import_ThatDeletesUgeplanOrVikar_SaysSo_AndNeedsAConfirmation()
	{
		await ApplyAsync(new(Schedule(["12;3A;MHJ;DA;;1;1", "13;3A;LK;MA;;2;1", "14;3A;LK;MA;;3;1"]), Today, []));
		var before = await ActiveLessonsAsync(_class3A);
		var removed = before.Single(l => l.CourseId == _dansk);
		var moved = before.Single(l => l.Weekday == DayOfWeek.Tuesday);
		var vikar = await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Vera Vikar", StaffRole.Substitute);
		await WriteWeekPlanAsync(_class3A, removed.Id, LaterMonday, "Læs kapitel 3");
		await WriteWeekPlanAsync(_class3A, removed.Id, Today.AddDays(-14), "Gammel plan");
		var weekPlanSlot = await WriteWeekPlanAsync(_class3A, moved.Id, LaterMonday, "Brøker");
		(await _admin.PutAsJsonAsync(
			$"/api/v1/week-plans/{weekPlanSlot.WeekPlanId}/slots/{weekPlanSlot.Id}/substitute", new AssignSubstituteRequest(weekPlanSlot.Staff.Single().Id, vikar.Id)))
			.EnsureSuccessStatusCode();

		var request = new ScheduleImportRequest(Schedule(["13;3A;LK;MA;;5;1", "14;3A;LK;MA;;3;1"]), Today, []);
		var lost = (await PreviewAsync(request)).Lost;
		await Assert.That(lost.Count).IsEqualTo(2);
		var lostDansk = lost.Single(l => l.CourseName == "Dansk");
		await Assert.That(lostDansk.Dates.Select(d => (d.Date, d.HasWeekPlan))).IsEquivalentTo([(LaterMonday, true)]);
		await Assert.That(lostDansk.EarlierWeeks).IsEqualTo(1);
		var lostVikar = lost.Single(l => l.CourseName == "Matematik").Dates.Single();
		await Assert.That((lostVikar.Date, lostVikar.HasWeekPlan, lostVikar.Substitutes.Single()))
			.IsEqualTo((LaterMonday.AddDays(1), false, "Vera Vikar"));

		await Assert.That((await ApplyRawAsync(request)).StatusCode).IsEqualTo(HttpStatusCode.Conflict);

		// Another week of the same lektion is written after the admin saw the list: still two lektioner, but not the same loss.
		var seen = (await PreviewAsync(request)).LostVersion;
		await WriteWeekPlanAsync(_class3A, removed.Id, LaterMonday.AddDays(7), "Læs kapitel 4");
		await Assert.That((await ApplyRawAsync(request, seen)).StatusCode).IsEqualTo(HttpStatusCode.Conflict);
		await Assert.That(await ActiveLessonsAsync(_class3A)).IsEquivalentTo(before);

		await ApplyAsync(request, (await PreviewAsync(request)).LostVersion);
		await Assert.That((await ActiveLessonsAsync(_class3A)).Select(l => l.Id)).DoesNotContain(removed.Id);
		var movedPlan = (await WeekPlanAsync(_class3A, LaterMonday)).Slots.Single(s => s.SchemaSlotId == moved.Id);
		await Assert.That((movedPlan.Description, movedPlan.SubstituteNames.Count)).IsEqualTo(("Brøker", 0));
	}

	[Test]
	public async Task Import_WaitsForAnUgeplanBeingSaved_AndDoesNotDeleteItUnseen()
	{
		await ApplyAsync(new(Schedule(["12;3A;MHJ;DA;;1;1", "13;3A;LK;MA;;2;1"]), Today, []));
		var removed = (await ActiveLessonsAsync(_class3A)).Single(l => l.CourseId == _dansk);
		var written = await WriteWeekPlanAsync(_class3A, removed.Id, LaterMonday, "");
		var request = new ScheduleImportRequest(Schedule(["13;3A;LK;MA;;2;1"]), Today, []);
		await Assert.That((await PreviewAsync(request)).Lost).IsEmpty();

		await using var scope = factory.Services.CreateAsyncScope();
		scope.ServiceProvider.GetRequiredService<HttpTenantContext>().UseBackgroundTenant(_tenantId);
		var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
		await using var transaction = await db.Database.BeginTransactionAsync();
		await db.WeekPlanSlots.Where(s => s.Id == written.Id).ExecuteUpdateAsync(set => set.SetProperty(s => s.Description, "Læs kapitel 3"));
		var import = ApplyRawAsync(request);
		var deadline = DateTime.UtcNow.AddSeconds(15);
		while (await db.Database.SqlQuery<int>(
			$"SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE pg_backend_pid() = ANY(pg_blocking_pids(pid))").SingleAsync() == 0)
		{
			await Assert.That(import.IsCompleted || DateTime.UtcNow > deadline).IsFalse().Because("the import should wait for the save");
			await Task.Delay(20);
		}

		await transaction.CommitAsync();

		await Assert.That((await import).StatusCode).IsEqualTo(HttpStatusCode.Conflict);
		await Assert.That((await WeekPlanAsync(_class3A, LaterMonday)).Slots.Single(s => s.SchemaSlotId == removed.Id).Description)
			.IsEqualTo("Læs kapitel 3");
	}

	[Test]
	public async Task Preview_SaysThatAMovedLessonLosesItsVikarFromThisMondayOn()
	{
		await ApplyAsync(new(Schedule(["12;3A;MHJ;DA;;1;1"]), Today, []));
		var thisMonday = Today.AddDays(-(((int)Today.DayOfWeek + 6) % 7));
		var vikar = await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Vera Vikar", StaffRole.Substitute);
		var slot = await WriteWeekPlanAsync(_class3A, (await ActiveLessonsAsync(_class3A)).Single().Id, thisMonday, "Diktat");
		(await _admin.PutAsJsonAsync($"/api/v1/week-plans/{slot.WeekPlanId}/slots/{slot.Id}/substitute", new AssignSubstituteRequest(slot.Staff.Single().Id, vikar.Id)))
			.EnsureSuccessStatusCode();

		var lost = (await PreviewAsync(new(Schedule(["12;3A;MHJ;DA;;5;1"]), Today, []))).Lost.Single();

		await Assert.That((lost.Dates.Single().Date, lost.Dates.Single().Substitutes.Single())).IsEqualTo((thisMonday, "Vera Vikar"));
	}

	[Test]
	public async Task Import_FromAWednesday_ShowsBothSkemaerInThatWeeksUgeplan()
	{
		await ApplyAsync(new(Schedule(["12;3A;MHJ;DA;;1;1", "13;3A;LK;MA;;4;1"]), Today, []));
		var thursday = (await ActiveLessonsAsync(_class3A)).Single(l => l.Weekday == DayOfWeek.Thursday);
		await WriteWeekPlanAsync(_class3A, thursday.Id, LaterMonday, "Brøker");

		await ApplyAsync(new(Schedule(["12;3A;LK;DA;;1;1", "13;3A;LK;MA;;4;1"]), LaterMonday.AddDays(2), []));

		var week = (await WeekPlanAsync(_class3A, LaterMonday)).Slots;
		var newSchema = (await SchemasAsync(_class3A)).Single(s => !s.ActiveToday);
		var newThursday = (await LessonsAsync(_class3A, newSchema.Id)).Single(l => l.Weekday == DayOfWeek.Thursday);
		var oldMonday = (await ActiveLessonsAsync(_class3A)).Single(l => l.Weekday == DayOfWeek.Monday);
		await Assert.That(week.Select(s => (s.SchemaSlotId, s.Description)))
			.IsEquivalentTo([(oldMonday.Id, (string?)null), (newThursday.Id, "Brøker")]);

		// And what is written for the new days is saved on the new skema.
		await WriteWeekPlanAsync(_class3A, newThursday.Id, LaterMonday, "Procent");
		var toOld = await _admin.PutAsJsonAsync(WeekPlanUrl(_class3A, LaterMonday, "/slots"),
			new WeekPlanController.UpsertWeekPlanSlotRequest(thursday.Id, "Væk", null, null), Json);
		await Assert.That(toOld.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
	}

	[Test]
	public async Task Import_FromALaterDate_MakesANewSkema_AndTheUgeplanFollowsFromThatDay()
	{
		await ApplyAsync(new(Schedule(["12;3A;MHJ;DA;;1;1", "13;3A;LK;MA;;2;1"]), Today, []));
		var old = await ActiveLessonsAsync(_class3A);
		var oldDansk = old.Single(l => l.CourseId == _dansk);
		await WriteWeekPlanAsync(_class3A, oldDansk.Id, LaterMonday.AddDays(-7), "Ugen før");
		await WriteWeekPlanAsync(_class3A, oldDansk.Id, LaterMonday, "Ugen efter");
		await WriteWeekPlanAsync(_class3A, old.Single(l => l.CourseId == _matematik).Id, LaterMonday, "Forsvinder");

		var request = new ScheduleImportRequest(Schedule(["12;3A;LK;DA;;1;1"]), LaterMonday, []);
		var preview = await PreviewAsync(request);
		await Assert.That(preview.Classes.Single().NewSchemaFrom).IsEqualTo(LaterMonday);
		await Assert.That(preview.Lost.Single().CourseName).IsEqualTo("Matematik");
		await ApplyAsync(request, preview.LostVersion);

		var schemas = await SchemasAsync(_class3A);
		await Assert.That(schemas.Count).IsEqualTo(2);
		var newSchema = schemas.Single(s => s.StartDate == LaterMonday);
		await Assert.That(schemas.Single(s => s.ActiveToday).EndDate).IsEqualTo(LaterMonday.AddDays(-1));
		await Assert.That(await ActiveLessonsAsync(_class3A)).IsEquivalentTo(old);
		var newDansk = (await LessonsAsync(_class3A, newSchema.Id)).Single();
		await Assert.That(newDansk.Staff.Single().Id).IsEqualTo(_lars);
		await Assert.That((await WeekPlanAsync(_class3A, LaterMonday)).Slots.Single(s => s.SchemaSlotId == newDansk.Id).Description)
			.IsEqualTo("Ugen efter");
		await Assert.That((await WeekPlanAsync(_class3A, LaterMonday.AddDays(-7))).Slots.Single(s => s.SchemaSlotId == oldDansk.Id).Description)
			.IsEqualTo("Ugen før");

		// A corrected file for the same day changes the new skema: a third one would never be followed.
		await ApplyAsync(new(Schedule(["12;3A;MHJ;DA;;1;1"]), LaterMonday, []));
		await Assert.That((await SchemasAsync(_class3A)).Count).IsEqualTo(2);
		var corrected = (await LessonsAsync(_class3A, newSchema.Id)).Single();
		await Assert.That((corrected.Id, corrected.Staff.Single().Id)).IsEqualTo((newDansk.Id, _mette));
	}

	[Test]
	public async Task Import_OverASkemaBuiltByHand_KeepsItsLessons_AndWhatTheFileDoesNotSay()
	{
		var schema = await TestDataBuilder.CreateSchemaAsync(factory.Services, _tenantId, _class3A, "Skema", null, null);
		var room = await TestDataBuilder.CreateRoomAsync(factory.Services, _tenantId, "Lokale 1");
		var aide = await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Pia Pædagog", StaffRole.Aide);
		(await _admin.PutAsJsonAsync($"/api/v1/classes/{_class3A}/schemas/{schema.Id}/slots",
			new UpsertSlotRequest(_times[0].Id, DayOfWeek.Monday, _dansk, room.Id, [_mette, aide.Id]))).EnsureSuccessStatusCode();
		var byHand = (await LessonsAsync(_class3A, schema.Id)).Single();

		await ApplyAsync(new(Schedule(["12;3A;LK;DA;;1;1"]), Today, []));

		var imported = (await LessonsAsync(_class3A, schema.Id)).Single();
		await Assert.That(imported).IsEqualTo(byHand with { Staff = imported.Staff });
		await Assert.That(imported.Staff.Select(p => p.Id)).IsEquivalentTo([_lars, aide.Id], CollectionOrdering.Matching);
	}

	[Test]
	public async Task Import_TakesAllTheTeachers_AndFollowsTheFileWhenOneLeaves()
	{
		var pia = await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Pia Pædagog", StaffRole.Aide);
		var two = Schedule(["12;3A;PP;DA;;1;1", "12;3A;MHJ;DA;;1;1", "12;3A;LK;DA;;1;1"]);
		await Assert.That((await PreviewAsync(new(two, Today, []))).Classes.Single().Added.Single().StaffNames)
			.IsEquivalentTo(["Mette Holm Jensen", "Lars Krog", "Pia Pædagog"], CollectionOrdering.Matching);

		await ApplyAsync(new(two, Today, []));
		var lesson = (await ActiveLessonsAsync(_class3A)).Single();
		await Assert.That(lesson.Staff.Select(t => t.Id)).IsEquivalentTo([_mette, _lars, pia.Id], CollectionOrdering.Matching);

		// Another order chosen here isn't a change, and the import leaves it.
		(await _admin.PutAsJsonAsync($"/api/v1/classes/{_class3A}/schemas/{(await SchemasAsync(_class3A)).Single().Id}/slots",
			new UpsertSlotRequest(lesson.TimeSlotId, lesson.Weekday, lesson.CourseId, null, [_lars, _mette, pia.Id]))).EnsureSuccessStatusCode();
		await Assert.That((await PreviewAsync(new(two, Today, []))).Classes.Single().UnchangedCount).IsEqualTo(1);

		await ApplyAsync(new(two, Today, []));
		await Assert.That((await ActiveLessonsAsync(_class3A)).Single().Staff[0].Id).IsEqualTo(_lars);

		// The file decides who the lærere are, but one that names no pædagog doesn't take her off.
		var one = Schedule(["12;3A;MHJ;DA;;1;1"]);
		var change = (await PreviewAsync(new(one, Today, []))).Classes.Single().Changed.Single();
		await Assert.That(change.Before.StaffNames).IsEquivalentTo(["Lars Krog", "Mette Holm Jensen", "Pia Pædagog"], CollectionOrdering.Matching);
		await Assert.That(change.After.StaffNames).IsEquivalentTo(["Mette Holm Jensen", "Pia Pædagog"], CollectionOrdering.Matching);
		await ApplyAsync(new(one, Today, []));
		await Assert.That((await ActiveLessonsAsync(_class3A)).Single().Staff.Select(p => p.Id)).IsEquivalentTo([_mette, pia.Id], CollectionOrdering.Matching);
	}

	[Test]
	public async Task Import_ThatNamesAnotherAide_ReplacesTheFirst_ButKeepsAVikarAddedHere()
	{
		var pia = await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Pia Pædagog", StaffRole.Aide);
		var bo = await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Bo Berg", StaffRole.Aide);
		var vera = await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Vera Vikar", StaffRole.Substitute);
		await ApplyAsync(new(Schedule(["12;3A;MHJ;DA;;1;1", "12;3A;PP;DA;;1;1"]), Today, []));
		var lesson = (await ActiveLessonsAsync(_class3A)).Single();
		(await _admin.PutAsJsonAsync($"/api/v1/classes/{_class3A}/schemas/{(await SchemasAsync(_class3A)).Single().Id}/slots",
			new UpsertSlotRequest(lesson.TimeSlotId, lesson.Weekday, lesson.CourseId, null, [_mette, pia.Id, vera.Id]))).EnsureSuccessStatusCode();

		await ApplyAsync(new(Schedule(["12;3A;MHJ;DA;;1;1", "12;3A;BB;DA;;1;1"]), Today, []));

		await Assert.That((await ActiveLessonsAsync(_class3A)).Single().Staff.Select(p => p.Id))
			.IsEquivalentTo([_mette, bo.Id, vera.Id], CollectionOrdering.Matching);
	}

	[Test]
	public async Task Import_TakingATeacherOffALesson_AsksBeforeTheirVikarGoes()
	{
		var both = Schedule(["12;3A;MHJ;DA;;1;1", "12;3A;LK;DA;;1;1"]);
		await ApplyAsync(new(both, Today, []));
		var lesson = (await ActiveLessonsAsync(_class3A)).Single();
		var vikars = new[] { ("Vera Vikar", _mette), ("Viggo Vikar", _lars) };
		var plan = await WriteWeekPlanAsync(_class3A, lesson.Id, LaterMonday, "Bliver stående");
		foreach (var (name, absentId) in vikars)
		{
			var vikar = await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, name, StaffRole.Substitute);
			(await _admin.PutAsJsonAsync($"/api/v1/week-plans/{plan.WeekPlanId}/slots/{plan.Id}/substitute",
				new AssignSubstituteRequest(absentId, vikar.Id))).EnsureSuccessStatusCode();
		}

		var request = new ScheduleImportRequest(Schedule(["12;3A;MHJ;DA;;1;1"]), Today, []);
		var preview = await PreviewAsync(request);
		var lost = preview.Lost.Single().Dates.Single();
		await Assert.That((lost.Date, lost.HasWeekPlan, lost.Substitutes.Single())).IsEqualTo((LaterMonday, false, "Viggo Vikar"));
		await Assert.That((await ApplyRawAsync(request)).StatusCode).IsEqualTo(HttpStatusCode.Conflict);
		await ApplyAsync(request, preview.LostVersion);

		var after = (await WeekPlanAsync(_class3A, LaterMonday)).Slots.Single(s => s.SchemaSlotId == lesson.Id);
		await Assert.That((after.Description, after.SubstituteNames.Single())).IsEqualTo(("Bliver stående", "Vera Vikar"));
	}

	[Test]
	public async Task Import_IntoANewSkema_TakesTheTeachersAlong()
	{
		await ApplyAsync(new(Schedule(["12;3A;MHJ;DA;;1;1"]), Today, []));
		await ApplyAsync(new(Schedule(["12;3A;MHJ;DA;;1;1", "12;3A;LK;DA;;1;1"]), LaterMonday, []));

		var later = (await SchemasAsync(_class3A)).Single(s => s.StartDate == LaterMonday);
		await Assert.That((await LessonsAsync(_class3A, later.Id)).Single().Staff.Select(t => t.Id)).IsEquivalentTo([_mette, _lars]);
		await Assert.That((await ActiveLessonsAsync(_class3A)).Single().Staff.Single().Id).IsEqualTo(_mette);
	}

	[Test]
	public async Task Preview_ListsSharedLessons_ButOnlyRealDoubleBookingsAsConflicts()
	{
		var other = await TestDataBuilder.CreateClassAsync(factory.Services, _tenantId, "5.c");
		var otherSchema = await TestDataBuilder.CreateSchemaAsync(factory.Services, _tenantId, other.Id, "Skema", null, null);
		await TestDataBuilder.CreateSchemaSlotAsync(
			factory.Services, _tenantId, otherSchema.Id, _times[2].Id, _dansk, _mette, DayOfWeek.Wednesday);
		var schedule = Schedule(
		[
			"12;3A;MHJ;DA;;1;1", "12;3B;MHJ;DA;;1;1", // together
			"13;3A;LK;MA;;2;1", "14;3B;LK;MA;;2;1", // double booked in the file
			"15;3A;MHJ;DA;;3;3", // double booked with 5.c, which isn't in the file
		]);

		var preview = await PreviewAsync(new(schedule, Today, [new(ScheduleImportKind.Class, "3B", ScheduleImportAction.Create, null)]));

		var shared = preview.Shared.Single();
		await Assert.That(shared.CourseName).IsEqualTo("Dansk");
		await Assert.That(shared.ClassNames).IsEquivalentTo(["3.a", "3B"]);
		await Assert.That(preview.Conflicts.Select(c => (c.ResourceName, c.Weekday, c.SlotAClassName, c.SlotBClassName))).IsEquivalentTo(
			[("Lars Krog", DayOfWeek.Tuesday, "3.a", "3B"), ("Mette Holm Jensen", DayOfWeek.Wednesday, "3.a", "5.c")]);
	}

	[Test]
	public async Task Preview_IgnoresSkemaerThatStartAfterThisOneEnds()
	{
		var end = Today.AddDays(30);
		await TestDataBuilder.CreateSchemaAsync(factory.Services, _tenantId, _class3A, "I år", null, end);
		var other = await TestDataBuilder.CreateClassAsync(factory.Services, _tenantId, "5.c");
		foreach (var (from, weekday) in new[] { (end, DayOfWeek.Monday), (end.AddDays(1), DayOfWeek.Tuesday) })
		{
			var schema = await TestDataBuilder.CreateSchemaAsync(factory.Services, _tenantId, other.Id, $"Fra {from}", from, null);
			await TestDataBuilder.CreateSchemaSlotAsync(factory.Services, _tenantId, schema.Id, _times[0].Id, _dansk, _mette, weekday);
		}

		var preview = await PreviewAsync(new(Schedule(["12;3A;MHJ;DA;;1;1", "13;3A;MHJ;DA;;2;1"]), Today, []));

		await Assert.That(preview.Conflicts.Select(c => c.Weekday)).IsEquivalentTo([DayOfWeek.Monday]);
	}

	[Test]
	public async Task Preview_ListsWhatASkemaCannotHold()
	{
		await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Pia Pædagog", StaffRole.Aide);
		var schedule = Schedule(
		[
			"12;3A;PP;DA;;1;1", "12;3A;MHJ;DA;;1;1", // pædagog and lærer
			"13;3A;LK;MA;;1;1", // at the same time
			"14;3A;;MA;;2;1", "15;3A;LK;;;2;2", "16;3A;LK;MA;;6;1",
		]);

		var preview = await PreviewAsync(new(schedule, Today, []));

		await Assert.That(preview.LeftOut.Select(l => (l.Reason, l.TeacherName))).IsEquivalentTo(
		[
			(LeftOutReason.Parallel, "Lars Krog"),
			(LeftOutReason.NoTeacher, null),
			(LeftOutReason.NoCourse, "Lars Krog"),
			(LeftOutReason.Weekend, (string?)"Lars Krog"),
		]);
		var lesson = preview.Classes.Single().Added.Single();
		await Assert.That((lesson.CourseName, string.Join(", ", lesson.StaffNames))).IsEqualTo(("Dansk", "Mette Holm Jensen, Pia Pædagog"));
	}

	[Test]
	public async Task Import_AsksAboutAPeriodTheSchoolDoesNotHave()
	{
		var schedule = Schedule(["12;3A;MHJ;DA;;1;1", "13;3A;LK;MA;;1;9"]);

		var preview = await PreviewAsync(new(schedule, Today, []));
		await Assert.That(preview.TimeSlots.Select(t => t.Id)).IsEquivalentTo(_times.Select(t => t.Id));
		await Assert.That(preview.Items.Single(i => i.Action is null).Key).IsEqualTo("9");

		await ApplyAsync(new(schedule, Today, [Use(ScheduleImportKind.Period, "9", _times[2].Id)]));
		await Assert.That((await ActiveLessonsAsync(_class3A)).Single(l => l.CourseId == _matematik).TimeSlotId).IsEqualTo(_times[2].Id);
	}

	[Test]
	public async Task Import_UsesTheClassOwnTimes()
	{
		// 3.a has its second lesson later than the rest of the school, and no third.
		(await _admin.PutAsJsonAsync($"/api/v1/classes/{_class3A}/time-slots", new[]
		{
			new UpsertTimeSlotRequest(1, new(8, 0), new(8, 45), null),
			new UpsertTimeSlotRequest(2, new(8, 55), new(9, 40), null),
		}, Json)).EnsureSuccessStatusCode();
		var schedule = Schedule(["12;3A;MHJ;DA;;1;2", "13;3A;LK;MA;;1;3"]);

		var preview = await PreviewAsync(new(schedule, Today, []));

		await Assert.That(preview.Classes.Single().Added.Single().StartTime).IsEqualTo(new TimeOnly(8, 55));
		await Assert.That(preview.LeftOut.Single().Reason).IsEqualTo(LeftOutReason.NoTime);
	}

	[Test]
	public async Task Import_DoesNotRememberWhichClassAShortNameWas()
	{
		// After årsrul the klasse "TRE" was picked for is 4.a, and TRE is another one.
		var schedule = Schedule(["12;TRE;MHJ;DA;;1;1", "13;VIK;LK;MA;;1;1"]);
		await ApplyAsync(new(schedule, Today,
			[Use(ScheduleImportKind.Class, "TRE", _class3A), new(ScheduleImportKind.Class, "VIK", ScheduleImportAction.Skip, null)]));

		var items = (await PreviewAsync(new(schedule, Today, []))).Items.Where(i => i.Kind == ScheduleImportKind.Class);

		await Assert.That(items.Select(i => (i.Key, i.Action))).IsEquivalentTo(
			new (string, ScheduleImportAction?)[] { ("TRE", null), ("VIK", ScheduleImportAction.Skip) });
	}

	[Test]
	public async Task Import_SeesOnlyItsOwnSchool()
	{
		var otherTenant = Guid.NewGuid();
		await TestDataBuilder.CreateSchoolAsync(factory.Services, otherTenant, "Anden Skole", adminSubject: "other-admin");
		await TestDataBuilder.CreateTimeSlotAsync(factory.Services, otherTenant, new(8, 0), new(8, 45));
		var schedule = Schedule(["12;3A;MHJ;DA;;1;1"]);
		var other = Client(otherTenant, "other-admin");

		// Nothing here is known there, although the first school has all of it.
		await ApplyAsync(new(schedule, Today, []));
		var preview = await PreviewAsync(new(schedule, Today, []), other);
		await Assert.That(preview.Items.Where(i => i.Action is null).Select(i => i.Kind))
			.IsEquivalentTo([ScheduleImportKind.Class, ScheduleImportKind.Course, ScheduleImportKind.Teacher]);

		// And an id from the first school can't be picked.
		var choices = CreateAll(preview).Where(c => c.Kind != ScheduleImportKind.Teacher).Append(Use(ScheduleImportKind.Teacher, "MHJ", _mette));
		var response = await ApplyRawAsync(new(schedule, Today, [.. choices]), client: other);
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.UnprocessableEntity);
		await Assert.That((await other.GetFromJsonAsync<List<ClassesController.ClassDto>>("/api/v1/classes", Json))!).IsEmpty();
	}

	[Test]
	public async Task OnlyAdminsCanImport()
	{
		await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Lise Lærer", keycloakSubject: $"teacher-{_tenantId}");
		await TestDataBuilder.CreateParentAsync(factory.Services, _tenantId, keycloakSubject: $"parent-{_tenantId}");
		await TestDataBuilder.CreateBoardMemberAsync(factory.Services, _tenantId, keycloakSubject: $"board-{_tenantId}");
		var request = new ScheduleImportRequest(Schedule(["12;3A;MHJ;DA;;1;1"]), Today, []);

		foreach (var role in new[] { "teacher", "parent", "board" })
		{
			var client = Client(_tenantId, $"{role}-{_tenantId}");
			await Assert.That((await PostFilesAsync(client, ("GPU001.TXT", Latin1("1,\"3A\",\"MHJ\",\"DA\",\"\",1,1")))).StatusCode)
				.IsEqualTo(HttpStatusCode.Forbidden);
			await Assert.That((await client.PostAsJsonAsync($"{Url}/preview", request, Json)).StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
			await Assert.That((await ApplyRawAsync(request, client: client)).StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
		}
	}

	/// <summary>Lines of "lesson;klasse;lærer;fag;lokale;day;period", with the names the file gives them.</summary>
	private static ImportedSchedule Schedule(
		string[] lines, ScheduleItem[]? teachers = null, ScheduleItem[]? courses = null)
	{
		var rows = lines.Select(line =>
		{
			var f = line.Split(';').Select(v => v.Length == 0 ? null : v).ToArray();
			return new ScheduleRow(
				$"untis:{f[0]}", f[1]!, f[2], f[3], f[4],
				(DayOfWeek)int.Parse(f[5]!, CultureInfo.InvariantCulture), int.Parse(f[6]!, CultureInfo.InvariantCulture));
		}).ToList();
		var known = new[] { new ScheduleItem("DA", "Dansk", null), new ScheduleItem("MA", "Matematik", null) };

		static List<ScheduleItem> Items(IEnumerable<string?> keys, IEnumerable<ScheduleItem> named) =>
			[.. keys.OfType<string>().Distinct().Select(k => named.FirstOrDefault(n => n.Key == k) ?? new ScheduleItem(k, k, null))];

		return new ImportedSchedule(
			Items(rows.Select(r => r.ClassKey), []),
			Items(rows.Select(r => r.CourseKey), courses ?? known),
			Items(rows.Select(r => r.TeacherKey), teachers ?? []),
			Items(rows.Select(r => r.RoomKey), []),
			rows,
			SkippedRows: 0);
	}

	private static ScheduleImportChoice Use(ScheduleImportKind kind, string key, Guid targetId) =>
		new(kind, key, ScheduleImportAction.Use, targetId);

	private static IEnumerable<ScheduleImportChoice> CreateAll(ScheduleImportPreview preview) =>
		preview.Items.Where(i => i.Action is null).Select(i => new ScheduleImportChoice(i.Kind, i.Key, ScheduleImportAction.Create, null));

	private async Task<ImportedSchedule> ReadAsync(params (string Name, byte[] Content)[] files)
	{
		var response = await PostFilesAsync(_admin, files);
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		return (await response.Content.ReadFromJsonAsync<ImportedSchedule>(Json))!;
	}

	private static async Task<HttpResponseMessage> PostFilesAsync(HttpClient client, params (string Name, byte[] Content)[] files)
	{
		using var form = new MultipartFormDataContent();
		foreach (var (name, content) in files)
		{
			form.Add(new ByteArrayContent(content), "files", name);
		}

		return await client.PostAsync($"{Url}/read", form);
	}

	private async Task<ScheduleImportPreview> PreviewAsync(ScheduleImportRequest request, HttpClient? client = null)
	{
		var response = await (client ?? _admin).PostAsJsonAsync($"{Url}/preview", request, Json);
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		return (await response.Content.ReadFromJsonAsync<ScheduleImportPreview>(Json))!;
	}

	private Task<HttpResponseMessage> ApplyRawAsync(ScheduleImportRequest request, string? confirmedLosses = null, HttpClient? client = null) =>
		(client ?? _admin).PostAsJsonAsync($"{Url}/apply", new ApplyScheduleImportRequest(request, confirmedLosses), Json);

	private async Task<ScheduleImportResult> ApplyAsync(ScheduleImportRequest request, string? confirmedLosses = null)
	{
		var response = await ApplyRawAsync(request, confirmedLosses);
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		return (await response.Content.ReadFromJsonAsync<ScheduleImportResult>(Json))!;
	}

	private async Task<List<ClassesController.ClassDto>> ClassesAsync() =>
		(await _admin.GetFromJsonAsync<List<ClassesController.ClassDto>>("/api/v1/classes", Json))!;

	private async Task<List<SchemaDto>> SchemasAsync(Guid classId) =>
		(await _admin.GetFromJsonAsync<List<SchemaDto>>($"/api/v1/classes/{classId}/schemas", Json))!;

	private async Task<List<SchemaSlotDto>> LessonsAsync(Guid classId, Guid schemaId) =>
		(await _admin.GetFromJsonAsync<List<SchemaSlotDto>>($"/api/v1/classes/{classId}/schemas/{schemaId}/slots", Json))!;

	private async Task<List<SchemaSlotDto>> ActiveLessonsAsync(Guid classId) =>
		await LessonsAsync(classId, (await SchemasAsync(classId)).Single(s => s.ActiveToday).Id);

	private static string WeekPlanUrl(Guid classId, DateOnly date, string path = "")
	{
		var day = date.ToDateTime(TimeOnly.MinValue);
		return $"/api/v1/classes/{classId}/week-plan{path}?isoYear={ISOWeek.GetYear(day)}&isoWeek={ISOWeek.GetWeekOfYear(day)}";
	}

	private async Task<WeekPlanController.WeekPlanDto> WeekPlanAsync(Guid classId, DateOnly date) =>
		(await _admin.GetFromJsonAsync<WeekPlanController.WeekPlanDto>(WeekPlanUrl(classId, date), Json))!;

	private async Task<WeekPlanService.WeekPlanSlotDto> WriteWeekPlanAsync(Guid classId, Guid slotId, DateOnly date, string text)
	{
		var response = await _admin.PutAsJsonAsync(
			WeekPlanUrl(classId, date, "/slots"), new WeekPlanController.UpsertWeekPlanSlotRequest(slotId, text, null, null), Json);
		response.EnsureSuccessStatusCode();
		return (await response.Content.ReadFromJsonAsync<WeekPlanService.WeekPlanSlotDto>(Json))!;
	}

	private HttpClient Client(Guid tenantId, string subject)
	{
		var client = factory.CreateClient();
		client.DefaultRequestHeaders.Add("X-Test-TenantId", tenantId.ToString());
		client.DefaultRequestHeaders.Add("X-Test-Subject", subject);
		return client;
	}

	private static byte[] Latin1(string text) => Encoding.Latin1.GetBytes(text);
}
