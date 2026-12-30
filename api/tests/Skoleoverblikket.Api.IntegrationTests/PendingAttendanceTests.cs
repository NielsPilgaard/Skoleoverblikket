using System.Globalization;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Skoleoverblikket.Api.Controllers;
using Skoleoverblikket.Api.IntegrationTests.Infrastructure;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Services;
using Skoleoverblikket.Api.Tenancy;
using static Skoleoverblikket.Api.IntegrationTests.Infrastructure.AbsenceTestKit;

namespace Skoleoverblikket.Api.IntegrationTests;

/// <summary>
/// "Mangler fremmøde" for the signed-in teacher: which of their klasser still need fremmøde today,
/// with the klasse in front of them first. The API's clock is pinned to a Wednesday, so lektioner
/// can be placed before, during and after "now".
/// </summary>
[ClassDataSource<ApiFactory>(Shared = SharedType.PerTestSession)]
public sealed class PendingAttendanceTests(ApiFactory factory)
{
	private static readonly DateOnly Wednesday = new(2025, 11, 5);

	private AbsenceTestKit _kit = null!;
	private HttpClient _admin = null!;

	[Before(Test)]
	public async Task SetUp()
	{
		_kit = new AbsenceTestKit(factory);
		await _kit.InitAsync();
		_admin = await _kit.AdminAsync();
	}

	[Test]
	public async Task LektionGoingOnComesFirst_ThenNextUp_ThenFinished()
	{
		var (_, teacher) = await _kit.TeacherAsync("pending-order");
		var (_, colleague) = await _kit.TeacherAsync("pending-colleague", "Anden Lærer");
		await LessonAsync(await ClassAsync("3.a"), 8, "Dansk", teacher.Id);
		await LessonAsync(await ClassAsync("4.a"), 10, "Matematik", teacher.Id);
		await LessonAsync(await ClassAsync("5.a"), 12, "Engelsk", teacher.Id);
		await LessonAsync(await ClassAsync("6.a"), 10, "Natur/teknologi", teacher.Id, DayOfWeek.Thursday);
		await LessonAsync(await ClassAsync("2.a"), 10, "Musik", colleague.Id);

		var pending = await PendingAtAsync("pending-order", 10, 15);

		await Assert.That(Describe(pending)).IsEqualTo("4.a 10:00 Matematik (nu), 5.a 12:00 Engelsk, 3.a 08:00 Dansk");
		await Assert.That(pending.All(p => p.Checkpoint == AttendanceCheckpoint.StartOfDay)).IsTrue();
	}

	[Test]
	public async Task VikarIsAsked_TeacherTheyCoverIsNot()
	{
		var (_, teacher) = await _kit.TeacherAsync("pending-covered");
		var (_, vikar) = await _kit.TeacherAsync("pending-vikar", "Vikar Pedersen");
		var klass = await ClassAsync("4.b");
		var schemaSlotId = await LessonAsync(klass, 9, "Historie", teacher.Id);
		await CoverAsync(klass, schemaSlotId, teacher.Id, vikar.Id);

		var vikarPending = await PendingAtAsync("pending-vikar", 9, 10);
		var teacherPending = await PendingAtAsync("pending-covered", 9, 10);

		await Assert.That(Describe(vikarPending)).IsEqualTo("4.b 09:00 Historie (nu)");
		await Assert.That(teacherPending).IsEmpty();
	}

	[Test]
	public async Task EveryoneOnTheLessonIsAsked_UntilAVikarCoversThem()
	{
		var (_, main) = await _kit.TeacherAsync("pending-main");
		var (_, extra) = await _kit.TeacherAsync("pending-extra", "Ekstra Lærer");
		var (_, vikar) = await _kit.TeacherAsync("pending-extra-vikar", "Vikar Pedersen");
		var klass = await ClassAsync("4.c");
		var schemaSlotId = await LessonAsync(klass, 9, "Projekt", main.Id, otherStaffIds: extra.Id);
		await Assert.That(Describe(await PendingAtAsync("pending-extra", 9, 10))).IsEqualTo("4.c 09:00 Projekt (nu)");

		await using (var scope = factory.Services.CreateAsyncScope())
		{
			// The API only registers fravær up to 14 days back, and Wednesday is a fixed date.
			scope.ServiceProvider.GetRequiredService<HttpTenantContext>().UseBackgroundTenant(_kit.TenantId);
			var result = await scope.ServiceProvider.GetRequiredService<SubstituteService>().AssignForLessonAsync(
				Wednesday, schemaSlotId, extra.Id, vikar.Id, notify: false, CancellationToken.None);
			await Assert.That(result).IsEqualTo(AssignLessonResult.Assigned);
		}

		await Assert.That(Describe(await PendingAtAsync("pending-extra-vikar", 9, 10))).IsEqualTo("4.c 09:00 Projekt (nu)");
		await Assert.That(await PendingAtAsync("pending-extra", 9, 10)).IsEmpty();
		await Assert.That(await PendingAtAsync("pending-main", 9, 10)).Count().IsEqualTo(1);
	}

	[Test]
	public async Task EndOfDayShowsOnceLastLektionHasStarted_OnlyFromSeventhGrade()
	{
		var (_, teacher) = await _kit.TeacherAsync("pending-end");
		var eighth = await ClassAsync("8.a", gradeLevel: 8);
		await LessonAsync(eighth, 8, "Fysik", teacher.Id);
		await LessonAsync(eighth, 13, "Tysk", teacher.Id);
		var third = await ClassAsync("3.c", gradeLevel: 3);
		await LessonAsync(third, 13, "Billedkunst", teacher.Id);

		await NoteStartOfDayAtAsync(8, 10, eighth.ClassId, third.ClassId);

		await Assert.That(await PendingAtAsync("pending-end", 12, 0)).IsEmpty();

		var afternoon = await PendingAtAsync("pending-end", 13, 5);
		await Assert.That(Describe(afternoon)).IsEqualTo("8.a 13:00 Tysk (nu)");
		await Assert.That(afternoon[0].Checkpoint).IsEqualTo(AttendanceCheckpoint.EndOfDay);
	}

	[Test]
	public async Task NothingIsPendingOnAHoliday()
	{
		var (_, teacher) = await _kit.TeacherAsync("pending-holiday");
		await LessonAsync(await ClassAsync("5.b"), 10, "Dansk", teacher.Id);
		var response = await _admin.PostAsJsonAsync("/api/v1/calendar",
			new CalendarController.CreateCalendarEntryRequest("Lukkedag", CalendarEntryType.Lukkedag, Wednesday, Wednesday), JsonOpts);
		response.EnsureSuccessStatusCode();

		await Assert.That(await PendingAtAsync("pending-holiday", 10, 15)).IsEmpty();
	}

	// ── Helpers ──────────────────────────────────────────────────────────────────

	private static string Describe(IEnumerable<PendingAttendanceDto> pending) =>
		string.Join(", ", pending.Select(p => $"{p.ClassName} {p.LessonStart:HH\\:mm} {p.CourseName}{(p.IsNow ? " (nu)" : "")}"));

	/// <summary>The API with its clock stopped at <paramref name="hour"/>:<paramref name="minute"/> Danish time on <see cref="Wednesday"/>.</summary>
	private WebApplicationFactory<Program> At(int hour, int minute)
	{
		var at = new DateTimeOffset(Wednesday.ToDateTime(new TimeOnly(hour, minute)), TimeSpan.FromHours(1));
		return factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
		{
			services.RemoveAll<TimeProvider>();
			services.AddSingleton<TimeProvider>(new FixedTimeProvider(at));
		}));
	}

	private HttpClient Client(WebApplicationFactory<Program> app, string roles, string subject)
	{
		var client = app.CreateClient();
		client.DefaultRequestHeaders.Add("X-Test-TenantId", _kit.TenantId.ToString());
		client.DefaultRequestHeaders.Add("X-Test-Roles", roles);
		client.DefaultRequestHeaders.Add("X-Test-Subject", subject);
		return client;
	}

	private async Task<List<PendingAttendanceDto>> PendingAtAsync(string subject, int hour, int minute)
	{
		await using var app = At(hour, minute);
		using var client = Client(app, "user", subject);
		return (await client.GetFromJsonAsync<List<PendingAttendanceDto>>("/api/v1/attendance/mine/pending", JsonOpts))!;
	}

	private async Task NoteStartOfDayAtAsync(int hour, int minute, params Guid[] classIds)
	{
		await using var app = At(hour, minute);
		using var admin = Client(app, "admin", "absence-admin");
		foreach (var classId in classIds)
		{
			var response = await SaveAttendanceAsync(admin, classId, Wednesday, AttendanceCheckpoint.StartOfDay);
			response.EnsureSuccessStatusCode();
		}
	}

	/// <summary>A klasse with one student (empty klasser are never pending) and a schema with no date range.</summary>
	private async Task<(Guid ClassId, Guid SchemaId)> ClassAsync(string name, int? gradeLevel = null)
	{
		var classId = await _kit.CreateClassAsync(_admin, name, gradeLevel);
		await _kit.CreateStudentAsync(classId);
		var response = await _admin.PostAsJsonAsync($"/api/v1/classes/{classId}/schemas",
			new CreateSchemaRequest($"Skema {name}"), JsonOpts);
		response.EnsureSuccessStatusCode();
		var schema = await response.Content.ReadFromJsonAsync<SchemaDto>(JsonOpts);
		return (classId, schema!.Id);
	}

	/// <summary>A 45-minute lektion starting on the hour. Returns the schema slot id.</summary>
	private async Task<Guid> LessonAsync(
		(Guid ClassId, Guid SchemaId) klass, int hour, string courseName, Guid teacherId, DayOfWeek weekday = DayOfWeek.Wednesday,
		params Guid[] otherStaffIds)
	{
		var timeSlot = await TestDataBuilder.CreateTimeSlotAsync(factory.Services, _kit.TenantId,
			new TimeOnly(hour, 0), new TimeOnly(hour, 45), sortOrder: hour);
		var course = await TestDataBuilder.CreateCourseAsync(factory.Services, _kit.TenantId, courseName);
		var response = await _admin.PutAsJsonAsync($"/api/v1/classes/{klass.ClassId}/schemas/{klass.SchemaId}/slots",
			new UpsertSlotRequest(timeSlot.Id, weekday, course.Id, null, [teacherId, .. otherStaffIds]), JsonOpts);
		response.EnsureSuccessStatusCode();
		var slots = await response.Content.ReadFromJsonAsync<SlotsAndConflictsDto>(JsonOpts);
		return slots!.Slots.Single(s => s.TimeSlotId == timeSlot.Id && s.Weekday == weekday).Id;
	}

	/// <summary>Puts <paramref name="vikarId"/> on the lektion in <see cref="Wednesday"/>'s ugeplan.</summary>
	private async Task CoverAsync((Guid ClassId, Guid SchemaId) klass, Guid schemaSlotId, Guid absentStaffId, Guid vikarId)
	{
		var day = Wednesday.ToDateTime(TimeOnly.MinValue);
		var response = await _admin.PutAsJsonAsync(
			$"/api/v1/classes/{klass.ClassId}/week-plan/slots?isoYear={ISOWeek.GetYear(day)}&isoWeek={ISOWeek.GetWeekOfYear(day)}&schemaId={klass.SchemaId}",
			new WeekPlanController.UpsertWeekPlanSlotRequest(schemaSlotId, null, null, null), JsonOpts);
		response.EnsureSuccessStatusCode();
		var slot = await response.Content.ReadFromJsonAsync<WeekPlanController.WeekPlanSlotDto>(JsonOpts);

		var assign = await _admin.PutAsJsonAsync($"/api/v1/week-plans/{slot!.WeekPlanId}/slots/{slot.Id}/substitute",
			new AssignSubstituteRequest(absentStaffId, vikarId), JsonOpts);
		assign.EnsureSuccessStatusCode();
	}
}
