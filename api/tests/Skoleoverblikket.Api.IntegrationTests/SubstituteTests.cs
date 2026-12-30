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

[ClassDataSource<ApiFactory>(Shared = SharedType.PerTestSession)]
public sealed class SubstituteTests(ApiFactory factory)
{
	private static readonly JsonSerializerOptions JsonOpts = new()
	{
		Converters = { new JsonStringEnumConverter() },
		PropertyNameCaseInsensitive = true,
	};

	private readonly ApiFactory _factory = factory;
	private readonly Guid _tenantId = Guid.NewGuid();
	private HttpClient _client = null!;

	// Busy checks use the schema active on the lektion's date, so test a week inside the test
	// schema's range (TestDataBuilder schemas run from a month ago to 11 months ahead).
	private static readonly DateTime NextWeek = DateTime.UtcNow.Date.AddDays(7);
	private static readonly int TestYear = System.Globalization.ISOWeek.GetYear(NextWeek);
	private static readonly int TestWeek = System.Globalization.ISOWeek.GetWeekOfYear(NextWeek);

	[Before(Test)]
	public async Task SetUp()
	{
		await TestDataBuilder.CreateSchoolAsync(_factory.Services, _tenantId);
		_client = _factory.CreateClient();
		_client.DefaultRequestHeaders.Add("X-Test-TenantId", _tenantId.ToString());
	}

	/// <summary>
	/// Staff assigned as teacher on an active schema slot appear in Busy;
	/// unassigned staff appear in Available.
	/// </summary>
	[Test]
	public async Task GetAvailable_StaffBusyOnSchemaSlot_AppearsInBusy()
	{
		var timeSlot = await TestDataBuilder.CreateTimeSlotAsync(_factory.Services, _tenantId,
			new TimeOnly(8, 0), new TimeOnly(8, 45), sortOrder: 1);
		var busyTeacher = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId, "Optaget Lærer");
		var freeTeacher = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId, "Ledig Lærer");
		var course = await TestDataBuilder.CreateCourseAsync(_factory.Services, _tenantId);
		var (_, schema) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId);

		await TestDataBuilder.CreateSchemaSlotAsync(_factory.Services, _tenantId,
			schema.Id, timeSlot.Id, course.Id, busyTeacher.Id, DayOfWeek.Monday);

		var response = await _client.GetAsync(
			$"/api/v1/staff/available?isoYear={TestYear}&isoWeek={TestWeek}&weekday=1&timeSlotId={timeSlot.Id}");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var dto = await response.Content.ReadFromJsonAsync<StaffAvailabilityDto>(JsonOpts);
		await Assert.That(dto).IsNotNull();
		await Assert.That(dto!.Available.Any(s => s.Id == freeTeacher.Id)).IsTrue();
		await Assert.That(dto.Busy.Any(s => s.Id == busyTeacher.Id)).IsTrue();
	}

	/// <summary>
	/// After assigning a substitute to a WeekPlanSlot, a subsequent call to
	/// GET /staff/available shows that substitute as Busy.
	/// </summary>
	[Test]
	public async Task GetAvailable_AfterSubstituteAssigned_SubstituteAppearsBusy()
	{
		var timeSlot = await TestDataBuilder.CreateTimeSlotAsync(_factory.Services, _tenantId,
			new TimeOnly(9, 0), new TimeOnly(9, 45), sortOrder: 2);
		var regularTeacher = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId, "Fast Lærer");
		var substituteStaff = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId, "Vikar Hansen", StaffRole.Substitute);
		var course = await TestDataBuilder.CreateCourseAsync(_factory.Services, _tenantId, "Matematik");
		var (klass, schema) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId, "2.a");

		// Create schema slot with regular teacher
		await _client.PutAsJsonAsync($"/api/v1/classes/{klass.Id}/schemas/{schema.Id}/slots",
			new { timeSlotId = timeSlot.Id, weekday = (int)DayOfWeek.Tuesday, courseId = course.Id, staffIds = new[] { regularTeacher.Id } });

		// Get the schema slot id
		var planResponse = await _client.GetAsync(
			$"/api/v1/classes/{klass.Id}/week-plan?isoYear={TestYear}&isoWeek={TestWeek}");
		var planDto = await planResponse.Content.ReadFromJsonAsync<WeekPlanController.WeekPlanDto>(JsonOpts);
		var schemaSlotId = planDto!.Slots[0].SchemaSlotId;

		// Upsert week plan slot to get a real slot row
		var upsertResponse = await _client.PutAsJsonAsync(
			$"/api/v1/classes/{klass.Id}/week-plan/slots?isoYear={TestYear}&isoWeek={TestWeek}",
			new WeekPlanController.UpsertWeekPlanSlotRequest(schemaSlotId, null, null, null));
		upsertResponse.EnsureSuccessStatusCode();
		var slotDto = await upsertResponse.Content.ReadFromJsonAsync<WeekPlanController.WeekPlanSlotDto>(JsonOpts);
		var weekPlanSlotId = slotDto!.Id;
		var weekPlanId = slotDto.WeekPlanId;

		// Assign substitute
		var assignResponse = await _client.PutAsJsonAsync(
			$"/api/v1/week-plans/{weekPlanId}/slots/{weekPlanSlotId}/substitute",
			new AssignSubstituteRequest(regularTeacher.Id, substituteStaff.Id));
		await Assert.That(assignResponse.StatusCode).IsEqualTo(HttpStatusCode.NoContent);

		// Now check availability — substitute should be busy
		var availResponse = await _client.GetAsync(
			$"/api/v1/staff/available?isoYear={TestYear}&isoWeek={TestWeek}&weekday=2&timeSlotId={timeSlot.Id}");
		await Assert.That(availResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var availability = await availResponse.Content.ReadFromJsonAsync<StaffAvailabilityDto>(JsonOpts);
		await Assert.That(availability!.Busy.Any(s => s.Id == substituteStaff.Id)).IsTrue();
		await Assert.That(availability.Available.Any(s => s.Id == substituteStaff.Id)).IsFalse();
	}

	/// <summary>
	/// After assigning a substitute, GET /week-plan returns the substitute name and id on the slot.
	/// </summary>
	[Test]
	public async Task AssignSubstitute_ThenGetUgeplan_ReturnsSubstituteOnSlot()
	{
		var timeSlot = await TestDataBuilder.CreateTimeSlotAsync(_factory.Services, _tenantId,
			new TimeOnly(10, 0), new TimeOnly(10, 45), sortOrder: 3);
		var teacher = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId, "Klassens Lærer");
		var substitute = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId, "Vikar Pedersen", StaffRole.Substitute);
		var course = await TestDataBuilder.CreateCourseAsync(_factory.Services, _tenantId, "Dansk");
		var (klass, schema) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId, "3.b");

		await _client.PutAsJsonAsync($"/api/v1/classes/{klass.Id}/schemas/{schema.Id}/slots",
			new { timeSlotId = timeSlot.Id, weekday = (int)DayOfWeek.Wednesday, courseId = course.Id, staffIds = new[] { teacher.Id } });

		var planResponse1 = await _client.GetAsync(
			$"/api/v1/classes/{klass.Id}/week-plan?isoYear={TestYear}&isoWeek={TestWeek}");
		var planDto1 = await planResponse1.Content.ReadFromJsonAsync<WeekPlanController.WeekPlanDto>(JsonOpts);
		var schemaSlotId = planDto1!.Slots[0].SchemaSlotId;

		var upsertResponse = await _client.PutAsJsonAsync(
			$"/api/v1/classes/{klass.Id}/week-plan/slots?isoYear={TestYear}&isoWeek={TestWeek}",
			new WeekPlanController.UpsertWeekPlanSlotRequest(schemaSlotId, null, null, null));
		upsertResponse.EnsureSuccessStatusCode();
		var slotDto = await upsertResponse.Content.ReadFromJsonAsync<WeekPlanController.WeekPlanSlotDto>(JsonOpts);

		// Assign substitute
		var assignResponse = await _client.PutAsJsonAsync(
			$"/api/v1/week-plans/{slotDto!.WeekPlanId}/slots/{slotDto.Id}/substitute",
			new AssignSubstituteRequest(teacher.Id, substitute.Id));
		await Assert.That(assignResponse.StatusCode).IsEqualTo(HttpStatusCode.NoContent);

		// GET week-plan — substitute should be visible on the slot
		var planResponse2 = await _client.GetAsync(
			$"/api/v1/classes/{klass.Id}/week-plan?isoYear={TestYear}&isoWeek={TestWeek}");
		var planDto2 = await planResponse2.Content.ReadFromJsonAsync<WeekPlanController.WeekPlanDto>(JsonOpts);
		var slot = planDto2!.Slots.First(s => s.SchemaSlotId == schemaSlotId);
		await Assert.That(slot.SubstituteNames).IsEquivalentTo(["Vikar Pedersen"]);
		await Assert.That(slot.Staff.Single()).IsEqualTo(new WeekPlanController.WeekPlanPersonDto(
			teacher.Id, "Klassens Lærer", new LessonPersonDto(substitute.Id, "Vikar Pedersen"), HasLeft: false));
	}

	/// <summary>
	/// A vikar for someone who isn't on the lektion returns 409: the page showing them is out of date.
	/// </summary>
	[Test]
	public async Task AssignSubstitute_ForSomeoneNotOnTheLesson_Returns409()
	{
		var timeSlot = await TestDataBuilder.CreateTimeSlotAsync(_factory.Services, _tenantId,
			new TimeOnly(11, 0), new TimeOnly(11, 45), sortOrder: 4);
		var teacher = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId, "Lærer");
		var substitute = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId, "Vikar");
		var course = await TestDataBuilder.CreateCourseAsync(_factory.Services, _tenantId);
		var (klass, schema) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId, "4.c");

		await _client.PutAsJsonAsync($"/api/v1/classes/{klass.Id}/schemas/{schema.Id}/slots",
			new { timeSlotId = timeSlot.Id, weekday = (int)DayOfWeek.Thursday, courseId = course.Id, staffIds = new[] { teacher.Id } });

		var planResponse = await _client.GetAsync(
			$"/api/v1/classes/{klass.Id}/week-plan?isoYear={TestYear}&isoWeek={TestWeek}");
		var planDto = await planResponse.Content.ReadFromJsonAsync<WeekPlanController.WeekPlanDto>(JsonOpts);
		var schemaSlotId = planDto!.Slots[0].SchemaSlotId;

		var upsertResponse = await _client.PutAsJsonAsync(
			$"/api/v1/classes/{klass.Id}/week-plan/slots?isoYear={TestYear}&isoWeek={TestWeek}",
			new WeekPlanController.UpsertWeekPlanSlotRequest(schemaSlotId, null, null, null));
		upsertResponse.EnsureSuccessStatusCode();
		var slotDto = await upsertResponse.Content.ReadFromJsonAsync<WeekPlanController.WeekPlanSlotDto>(JsonOpts);

		var response = await _client.PutAsJsonAsync(
			$"/api/v1/week-plans/{slotDto!.WeekPlanId}/slots/{slotDto.Id}/substitute",
			new AssignSubstituteRequest(Guid.NewGuid(), substitute.Id));

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
	}

	/// <summary>
	/// Clearing a substitute (null) removes it from the slot.
	/// </summary>
	[Test]
	public async Task AssignSubstitute_Clear_RemovesSubstitute()
	{
		var timeSlot = await TestDataBuilder.CreateTimeSlotAsync(_factory.Services, _tenantId,
			new TimeOnly(12, 0), new TimeOnly(12, 45), sortOrder: 5);
		var teacher = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId, "Lærer B");
		var substitute = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId, "Vikar B", StaffRole.Substitute);
		var course = await TestDataBuilder.CreateCourseAsync(_factory.Services, _tenantId, "Natur/teknik");
		var (klass, schema) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId, "5.a");

		await _client.PutAsJsonAsync($"/api/v1/classes/{klass.Id}/schemas/{schema.Id}/slots",
			new { timeSlotId = timeSlot.Id, weekday = (int)DayOfWeek.Friday, courseId = course.Id, staffIds = new[] { teacher.Id } });

		var planResponse = await _client.GetAsync(
			$"/api/v1/classes/{klass.Id}/week-plan?isoYear={TestYear}&isoWeek={TestWeek}");
		var planDto = await planResponse.Content.ReadFromJsonAsync<WeekPlanController.WeekPlanDto>(JsonOpts);
		var schemaSlotId = planDto!.Slots[0].SchemaSlotId;

		var upsertResponse = await _client.PutAsJsonAsync(
			$"/api/v1/classes/{klass.Id}/week-plan/slots?isoYear={TestYear}&isoWeek={TestWeek}",
			new WeekPlanController.UpsertWeekPlanSlotRequest(schemaSlotId, null, null, null));
		upsertResponse.EnsureSuccessStatusCode();
		var slotDto = await upsertResponse.Content.ReadFromJsonAsync<WeekPlanController.WeekPlanSlotDto>(JsonOpts);

		// Assign
		var assignResponse = await _client.PutAsJsonAsync(
			$"/api/v1/week-plans/{slotDto!.WeekPlanId}/slots/{slotDto.Id}/substitute",
			new AssignSubstituteRequest(teacher.Id, substitute.Id));
		await Assert.That(assignResponse.StatusCode).IsEqualTo(HttpStatusCode.NoContent);

		// Clear
		var clearResponse = await _client.PutAsJsonAsync(
			$"/api/v1/week-plans/{slotDto.WeekPlanId}/slots/{slotDto.Id}/substitute",
			new AssignSubstituteRequest(teacher.Id, null));
		await Assert.That(clearResponse.StatusCode).IsEqualTo(HttpStatusCode.NoContent);

		// Verify cleared in GET
		var planResponse2 = await _client.GetAsync(
			$"/api/v1/classes/{klass.Id}/week-plan?isoYear={TestYear}&isoWeek={TestWeek}");
		var planDto2 = await planResponse2.Content.ReadFromJsonAsync<WeekPlanController.WeekPlanDto>(JsonOpts);
		var slot = planDto2!.Slots.First(s => s.SchemaSlotId == schemaSlotId);
		await Assert.That(slot.SubstituteNames).IsEmpty();
		await Assert.That(slot.Staff.Single().Substitute).IsNull();
	}

	/// <summary>
	/// Assigning someone who teaches an overlapping lektion in another klasse is rejected with 409.
	/// </summary>
	[Test]
	public async Task AssignSubstitute_StaffTeachingOverlappingLesson_Returns409()
	{
		var timeSlot = await TestDataBuilder.CreateTimeSlotAsync(_factory.Services, _tenantId,
			new TimeOnly(13, 0), new TimeOnly(13, 45), sortOrder: 6);
		var teacher = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId, "Lærer C");
		var busy = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId, "Optaget C");
		var course = await TestDataBuilder.CreateCourseAsync(_factory.Services, _tenantId, "Engelsk");
		var (klass, schema) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId, "6.c");
		var (_, otherSchema) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId, "7.c");

		await _client.PutAsJsonAsync($"/api/v1/classes/{klass.Id}/schemas/{schema.Id}/slots",
			new { timeSlotId = timeSlot.Id, weekday = (int)DayOfWeek.Monday, courseId = course.Id, staffIds = new[] { teacher.Id } });
		await TestDataBuilder.CreateSchemaSlotAsync(_factory.Services, _tenantId,
			otherSchema.Id, timeSlot.Id, course.Id, busy.Id, DayOfWeek.Monday);

		var planResponse = await _client.GetAsync(
			$"/api/v1/classes/{klass.Id}/week-plan?isoYear={TestYear}&isoWeek={TestWeek}");
		var planDto = await planResponse.Content.ReadFromJsonAsync<WeekPlanController.WeekPlanDto>(JsonOpts);
		var schemaSlotId = planDto!.Slots[0].SchemaSlotId;

		var upsertResponse = await _client.PutAsJsonAsync(
			$"/api/v1/classes/{klass.Id}/week-plan/slots?isoYear={TestYear}&isoWeek={TestWeek}",
			new WeekPlanController.UpsertWeekPlanSlotRequest(schemaSlotId, null, null, null));
		upsertResponse.EnsureSuccessStatusCode();
		var slotDto = await upsertResponse.Content.ReadFromJsonAsync<WeekPlanController.WeekPlanSlotDto>(JsonOpts);

		var response = await _client.PutAsJsonAsync(
			$"/api/v1/week-plans/{slotDto!.WeekPlanId}/slots/{slotDto.Id}/substitute",
			new AssignSubstituteRequest(teacher.Id, busy.Id));

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
	}

	[Test]
	public async Task GetAvailable_AsParent_Returns403()
	{
		var timeSlot = await TestDataBuilder.CreateTimeSlotAsync(_factory.Services, _tenantId,
			new TimeOnly(13, 0), new TimeOnly(13, 45), sortOrder: 6);
		await TestDataBuilder.CreateParentAsync(_factory.Services, _tenantId, "parent-sub-available");
		using var parent = _factory.CreateClient();
		parent.DefaultRequestHeaders.Add("X-Test-TenantId", _tenantId.ToString());
		parent.DefaultRequestHeaders.Add("X-Test-Subject", "parent-sub-available");

		var response = await parent.GetAsync(
			$"/api/v1/staff/available?isoYear={TestYear}&isoWeek={TestWeek}&weekday=1&timeSlotId={timeSlot.Id}");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
	}

	[Test]
	public async Task AssignSubstitute_AsParent_Returns403()
	{
		var timeSlot = await TestDataBuilder.CreateTimeSlotAsync(_factory.Services, _tenantId,
			new TimeOnly(14, 0), new TimeOnly(14, 45), sortOrder: 7);
		var teacher = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId, "Lærer C");
		var substitute = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId, "Vikar C", StaffRole.Substitute);
		var course = await TestDataBuilder.CreateCourseAsync(_factory.Services, _tenantId, "Musik");
		var (klass, schema) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId, "6.a");
		await TestDataBuilder.CreateSchemaSlotAsync(_factory.Services, _tenantId,
			schema.Id, timeSlot.Id, course.Id, teacher.Id, DayOfWeek.Monday);

		var planResponse = await _client.GetAsync(
			$"/api/v1/classes/{klass.Id}/week-plan?isoYear={TestYear}&isoWeek={TestWeek}");
		var planDto = await planResponse.Content.ReadFromJsonAsync<WeekPlanController.WeekPlanDto>(JsonOpts);
		var upsertResponse = await _client.PutAsJsonAsync(
			$"/api/v1/classes/{klass.Id}/week-plan/slots?isoYear={TestYear}&isoWeek={TestWeek}",
			new WeekPlanController.UpsertWeekPlanSlotRequest(planDto!.Slots[0].SchemaSlotId, null, null, null));
		var slotDto = await upsertResponse.Content.ReadFromJsonAsync<WeekPlanController.WeekPlanSlotDto>(JsonOpts);

		await TestDataBuilder.CreateParentAsync(_factory.Services, _tenantId, "parent-sub-substitute");
		using var parent = _factory.CreateClient();
		parent.DefaultRequestHeaders.Add("X-Test-TenantId", _tenantId.ToString());
		parent.DefaultRequestHeaders.Add("X-Test-Subject", "parent-sub-substitute");

		var response = await parent.PutAsJsonAsync(
			$"/api/v1/week-plans/{slotDto!.WeekPlanId}/slots/{slotDto.Id}/substitute",
			new AssignSubstituteRequest(teacher.Id, substitute.Id));

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
	}
}
