using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Skoleoverblikket.Api.Controllers;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.IntegrationTests.Infrastructure;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Services;

namespace Skoleoverblikket.Api.IntegrationTests;

/// <summary>
/// Integration tests for SchedulesController.
/// Covers class schedule and staff schedule endpoints, including active/inactive
/// schema filtering and 404 behaviour for unknown resources.
/// </summary>
[ClassDataSource<ApiFactory>(Shared = SharedType.PerTestSession)]
public sealed class SchedulesTests(ApiFactory factory)
{
	private static readonly JsonSerializerOptions JsonOpts = new()
	{
		Converters = { new JsonStringEnumConverter() },
		PropertyNameCaseInsensitive = true,
	};

	private readonly ApiFactory _factory = factory;
	private readonly Guid _tenantId = Guid.NewGuid();
	private HttpClient _client = null!;

	[Before(Test)]
	public async Task SetUp()
	{
		await TestDataBuilder.CreateSchoolAsync(_factory.Services, _tenantId);
		_client = _factory.CreateClient();
		_client.DefaultRequestHeaders.Add("X-Test-TenantId", _tenantId.ToString());
	}

	// ── GET /api/v1/classes/{classId}/schedule ────────────────────────────────────

	[Test]
	public async Task GetClassSchedule_WithActiveSchema_ReturnsSlots()
	{
		// Arrange — class with an active schema (StartDate = today-1m, EndDate = today+11m)
		var (klass, schema) = await TestDataBuilder.CreateClassWithSchemaAsync(
			_factory.Services, _tenantId, "1.a");

		var timeSlot = await TestDataBuilder.CreateTimeSlotAsync(
			_factory.Services, _tenantId,
			new TimeOnly(8, 0), new TimeOnly(8, 45), sortOrder: 1);

		var course = await TestDataBuilder.CreateCourseAsync(
			_factory.Services, _tenantId, "Matematik");

		var staff = await TestDataBuilder.CreateStaffAsync(
			_factory.Services, _tenantId, "Lone Lærer");

		await TestDataBuilder.CreateSchemaSlotAsync(
			_factory.Services, _tenantId,
			schema.Id, timeSlot.Id, course.Id, staff.Id,
			weekday: DayOfWeek.Monday);

		// Act
		var response = await _client.GetAsync($"/api/v1/classes/{klass.Id}/schedule");

		// Assert
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var slots = await response.Content.ReadFromJsonAsync<List<SchedulesController.ScheduleSlotDto>>(JsonOpts);
		await Assert.That(slots).IsNotNull();
		await Assert.That(slots!.Count).IsEqualTo(1);

		var slot = slots[0];
		await Assert.That(slot.Weekday).IsEqualTo(DayOfWeek.Monday);
		await Assert.That(slot.StartTime).IsEqualTo("08:00");
		await Assert.That(slot.EndTime).IsEqualTo("08:45");
		await Assert.That(slot.CourseName).IsEqualTo("Matematik");
		await Assert.That(slot.ClassName).IsEqualTo("1.a");
		await Assert.That(slot.ClassId).IsEqualTo(klass.Id);
		await Assert.That(slot.SchemaId).IsEqualTo(schema.Id);
		await Assert.That(slot.TeacherId).IsEqualTo(staff.Id);
		await Assert.That(slot.TeacherName).IsEqualTo("Lone Lærer");
	}

	[Test]
	public async Task GetClassSchedule_ClassNotFound_Returns404()
	{
		// Act — unknown classId
		var response = await _client.GetAsync($"/api/v1/classes/{Guid.NewGuid()}/schedule");

		// Assert
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task GetClassSchedule_NoActiveSchema_ReturnsEmpty()
	{
		// Arrange — class with a schema whose date range ended in the past
		using var scope = _factory.Services.CreateScope();
		var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

		var klass = new Class
		{
			Id = Guid.NewGuid(),
			TenantId = _tenantId,
			Name = "2.b",
		};
		db.Classes.Add(klass);

		await db.SaveChangesAsync();

		// Ended in the past → not active today
		var today = DateOnly.FromDateTime(DateTime.UtcNow);
		await TestDataBuilder.CreateSchemaAsync(
			_factory.Services, _tenantId, klass.Id, "Gammelt skema", today.AddMonths(-6), today.AddMonths(-1));

		// Act
		var response = await _client.GetAsync($"/api/v1/classes/{klass.Id}/schedule");

		// Assert — class exists but no active schema → empty list
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var slots = await response.Content.ReadFromJsonAsync<List<SchedulesController.ScheduleSlotDto>>(JsonOpts);
		await Assert.That(slots).IsNotNull();
		await Assert.That(slots!.Count).IsEqualTo(0);
	}

	/// <summary>A class follows one skema a day, so a copy waiting for its period doesn't count twice.</summary>
	[Test]
	public async Task CopyOfTheSkema_DoesNotCountUntilItsPeriodStarts()
	{
		var timeSlot = await TestDataBuilder.CreateTimeSlotAsync(
			_factory.Services, _tenantId, new TimeOnly(8, 0), new TimeOnly(8, 45));
		var course = await TestDataBuilder.CreateCourseAsync(_factory.Services, _tenantId, "Dansk");
		var teacher = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId, "Kim Kopi");
		var (klass, schema) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId, "7.a");
		await TestDataBuilder.CreateSchemaSlotAsync(
			_factory.Services, _tenantId, schema.Id, timeSlot.Id, course.Id, teacher.Id, DayOfWeek.Monday);
		var copyPath = $"/api/v1/classes/{klass.Id}/schemas/{schema.Id}/copy";

		var nextYear = new CopySchemaRequest("Næste år", schema.EndDate!.Value.AddDays(1), schema.EndDate.Value.AddYears(1));
		var copy = await (await _client.PostAsJsonAsync(copyPath, nextYear)).Content.ReadFromJsonAsync<SchemaDto>(JsonOpts);
		var sameStart = new CopySchemaRequest("Samme start", schema.StartDate, null);
		(await _client.PostAsJsonAsync(copyPath, sameStart)).EnsureSuccessStatusCode();
		(await _client.PostAsJsonAsync(copyPath, new CopySchemaRequest("Uden datoer"))).EnsureSuccessStatusCode();

		await Assert.That(copy!.StartDate).IsEqualTo(nextYear.StartDate);
		await Assert.That(copy.ActiveToday).IsFalse();
		var schedule = await _client.GetFromJsonAsync<List<SchedulesController.ScheduleSlotDto>>(
			$"/api/v1/staff/{teacher.Id}/schedule", JsonOpts);
		await Assert.That(schedule!.Select(s => s.SchemaId)).IsEquivalentTo([schema.Id]);
		var list = await _client.GetFromJsonAsync<List<SchemaDto>>($"/api/v1/classes/{klass.Id}/schemas", JsonOpts);
		await Assert.That(list!.Where(s => s.ActiveToday).Select(s => s.Id)).IsEquivalentTo([schema.Id]);
	}

	[Test]
	public async Task Copy_StartAfterEnd_Returns422()
	{
		var (klass, schema) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId, "7.b");
		var start = DateOnly.FromDateTime(DateTime.UtcNow);

		var response = await _client.PostAsJsonAsync(
			$"/api/v1/classes/{klass.Id}/schemas/{schema.Id}/copy", new CopySchemaRequest("Kopi", start, start.AddDays(-1)));

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.UnprocessableEntity);
	}

	[Test]
	public async Task SkemaWithoutDates_RunsEverywhere()
	{
		var timeSlot = await TestDataBuilder.CreateTimeSlotAsync(
			_factory.Services, _tenantId, new TimeOnly(8, 0), new TimeOnly(8, 45));
		var course = await TestDataBuilder.CreateCourseAsync(_factory.Services, _tenantId, "Dansk");
		var teacher = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId, "Inge Ingendato");
		var (klass, dated) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId, "4.a");
		(await _client.DeleteAsync($"/api/v1/classes/{klass.Id}/schemas/{dated.Id}")).EnsureSuccessStatusCode();
		var undated = await TestDataBuilder.CreateSchemaAsync(_factory.Services, _tenantId, klass.Id, "Uden datoer", null, null);
		await TestDataBuilder.CreateSchemaSlotAsync(
			_factory.Services, _tenantId, undated.Id, timeSlot.Id, course.Id, teacher.Id, DayOfWeek.Monday);

		// The teacher's skema
		var schedule = await _client.GetFromJsonAsync<List<SchedulesController.ScheduleSlotDto>>(
			$"/api/v1/staff/{teacher.Id}/schedule", JsonOpts);
		await Assert.That(schedule!.Select(s => s.SchemaId)).IsEquivalentTo([undated.Id]);

		// Vikardækning and the ugeplan
		var nextWeek = DateTime.UtcNow.AddDays(7);
		var week = $"isoYear={ISOWeek.GetYear(nextWeek)}&isoWeek={ISOWeek.GetWeekOfYear(nextWeek)}";
		var available = await _client.GetFromJsonAsync<StaffAvailabilityDto>(
			$"/api/v1/staff/available?{week}&weekday=1&timeSlotId={timeSlot.Id}", JsonOpts);
		await Assert.That(available!.Busy.Any(s => s.Id == teacher.Id)).IsTrue();
		var weekPlan = await _client.GetFromJsonAsync<WeekPlanController.WeekPlanDto>(
			$"/api/v1/classes/{klass.Id}/week-plan?{week}", JsonOpts);
		await Assert.That(weekPlan!.Slots.Count).IsEqualTo(1);

		// Conflicts in another class's skema
		var (other, otherSchema) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId, "4.b");
		await TestDataBuilder.CreateSchemaSlotAsync(
			_factory.Services, _tenantId, otherSchema.Id, timeSlot.Id, course.Id, teacher.Id, DayOfWeek.Monday);
		var detail = await _client.GetFromJsonAsync<JsonElement>($"/api/v1/classes/{other.Id}/schemas/{otherSchema.Id}");
		await Assert.That(detail.GetProperty("conflicts").GetArrayLength()).IsEqualTo(1);
	}

	// ── GET /api/v1/staff/{staffId}/schedule ──────────────────────────────────────

	[Test]
	public async Task GetStaffSchedule_WithSlots_ReturnsSlots()
	{
		// Arrange — staff is the teacher in an active schema slot
		var staff = await TestDataBuilder.CreateStaffAsync(
			_factory.Services, _tenantId, "Peter Lærer");

		var (klass, schema) = await TestDataBuilder.CreateClassWithSchemaAsync(
			_factory.Services, _tenantId, "3.a");

		var timeSlot = await TestDataBuilder.CreateTimeSlotAsync(
			_factory.Services, _tenantId,
			new TimeOnly(9, 0), new TimeOnly(9, 45), sortOrder: 2);

		var course = await TestDataBuilder.CreateCourseAsync(
			_factory.Services, _tenantId, "Dansk");

		await TestDataBuilder.CreateSchemaSlotAsync(
			_factory.Services, _tenantId,
			schema.Id, timeSlot.Id, course.Id, staff.Id,
			weekday: DayOfWeek.Tuesday);

		// Act
		var response = await _client.GetAsync($"/api/v1/staff/{staff.Id}/schedule");

		// Assert
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var slots = await response.Content.ReadFromJsonAsync<List<SchedulesController.ScheduleSlotDto>>(JsonOpts);
		await Assert.That(slots).IsNotNull();
		await Assert.That(slots!.Count).IsEqualTo(1);

		var slot = slots[0];
		await Assert.That(slot.Weekday).IsEqualTo(DayOfWeek.Tuesday);
		await Assert.That(slot.StartTime).IsEqualTo("09:00");
		await Assert.That(slot.EndTime).IsEqualTo("09:45");
		await Assert.That(slot.CourseName).IsEqualTo("Dansk");
		await Assert.That(slot.ClassName).IsEqualTo("3.a");
		await Assert.That(slot.ClassId).IsEqualTo(klass.Id);
		await Assert.That(slot.TeacherId).IsEqualTo(staff.Id);
		await Assert.That(slot.TeacherName).IsEqualTo("Peter Lærer");
	}

	[Test]
	public async Task GetStaffSchedule_StaffNotFound_Returns404()
	{
		// Act — unknown staffId
		var response = await _client.GetAsync($"/api/v1/staff/{Guid.NewGuid()}/schedule");

		// Assert
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
	}
}
