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
using TUnit.Assertions.Enums;

namespace Skoleoverblikket.Api.IntegrationTests;

[ClassDataSource<ApiFactory>(Shared = SharedType.PerTestSession)]
public sealed class WeekPlanTests(ApiFactory factory)
{
	// The API serializes enums as strings; use the same options when deserializing responses.
	private static readonly JsonSerializerOptions JsonOpts = new()
	{
		Converters = { new JsonStringEnumConverter() },
		PropertyNameCaseInsensitive = true,
	};

	private readonly ApiFactory _factory = factory;
	private readonly Guid _tenantId = Guid.NewGuid();
	private HttpClient _client = null!;

	// A fixed ISO week well away from year boundaries
	private const int TestYear = 2025;
	private const int TestWeek = 10;

	[Before(Test)]
	public async Task SetUp()
	{
		await TestDataBuilder.CreateSchoolAsync(_factory.Services, _tenantId);
		_client = _factory.CreateClient();
		_client.DefaultRequestHeaders.Add("X-Test-TenantId", _tenantId.ToString());
	}

	[Test]
	public async Task GetWeekPlan_NoActiveSchema_ReturnsEmptySlots()
	{
		// A class with no schema at all
		_ = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId, "1.a", "Skema");
		var noSchemaClass = await TestDataBuilder.CreateClassAsync(_factory.Services, _tenantId, "NoSchema");

		var response = await _client.GetAsync($"/api/v1/classes/{noSchemaClass.Id}/week-plan?isoYear={TestYear}&isoWeek={TestWeek}");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var dto = await response.Content.ReadFromJsonAsync<WeekPlanController.WeekPlanDto>(JsonOpts);
		await Assert.That(dto).IsNotNull();
		await Assert.That(dto!.Slots.Count).IsEqualTo(0);
		await Assert.That(dto.IsHolidayWeek).IsFalse();
	}

	[Test]
	public async Task GetWeekPlan_WithActiveSchema_ReturnsSlotCount()
	{
		var timeSlot = await TestDataBuilder.CreateTimeSlotAsync(_factory.Services, _tenantId,
			new TimeOnly(8, 0), new TimeOnly(8, 45), sortOrder: 1);
		var teacher = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId);
		var course = await TestDataBuilder.CreateCourseAsync(_factory.Services, _tenantId);
		var (klass, schema) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId);

		// Add a schema slot via the API
		await _client.PutAsJsonAsync($"/api/v1/classes/{klass.Id}/schemas/{schema.Id}/slots",
			new { timeSlotId = timeSlot.Id, weekday = (int)DayOfWeek.Monday, courseId = course.Id, staffIds = new[] { teacher.Id } });

		var response = await _client.GetAsync($"/api/v1/classes/{klass.Id}/week-plan?isoYear={TestYear}&isoWeek={TestWeek}");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var dto = await response.Content.ReadFromJsonAsync<WeekPlanController.WeekPlanDto>(JsonOpts);
		await Assert.That(dto!.Slots.Count).IsEqualTo(1);
		await Assert.That(dto.Slots[0].CourseName).IsEqualTo(course.Name);
	}

	[Test]
	public async Task GetWeekPlan_DraftWithoutDates_DoesNotReplaceTheDatedSchema()
	{
		var timeSlot = await TestDataBuilder.CreateTimeSlotAsync(_factory.Services, _tenantId,
			new TimeOnly(8, 0), new TimeOnly(8, 45), sortOrder: 1);
		var teacher = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId);
		var real = await TestDataBuilder.CreateCourseAsync(_factory.Services, _tenantId, "Dansk");
		var drafted = await TestDataBuilder.CreateCourseAsync(_factory.Services, _tenantId, "Tysk");
		var (klass, schema) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId);
		var draft = await TestDataBuilder.CreateSchemaAsync(_factory.Services, _tenantId, klass.Id, "Kladde", null, null);
		await TestDataBuilder.CreateSchemaSlotAsync(_factory.Services, _tenantId, schema.Id, timeSlot.Id, real.Id, teacher.Id);
		await TestDataBuilder.CreateSchemaSlotAsync(_factory.Services, _tenantId, draft.Id, timeSlot.Id, drafted.Id, teacher.Id);

		var dto = await _client.GetFromJsonAsync<WeekPlanController.WeekPlanDto>(
			$"/api/v1/classes/{klass.Id}/week-plan?isoYear={TestYear}&isoWeek={TestWeek}", JsonOpts);

		await Assert.That(dto!.Slots.Select(s => s.CourseName)).IsEquivalentTo(["Dansk"]);
	}

	[Test]
	public async Task GetWeekPlan_AnEarlierWeek_ShowsTheSchemaFollowedThen()
	{
		var timeSlot = await TestDataBuilder.CreateTimeSlotAsync(_factory.Services, _tenantId,
			new TimeOnly(8, 0), new TimeOnly(8, 45), sortOrder: 1);
		var teacher = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId);
		var before = await TestDataBuilder.CreateCourseAsync(_factory.Services, _tenantId, "Dansk");
		var now = await TestDataBuilder.CreateCourseAsync(_factory.Services, _tenantId, "Tysk");
		var klass = await TestDataBuilder.CreateClassAsync(_factory.Services, _tenantId);
		// Followed until the Tuesday of the test week, Mon = 2025-03-03.
		var old = await TestDataBuilder.CreateSchemaAsync(_factory.Services, _tenantId, klass.Id, "Før", null, new DateOnly(2025, 3, 4));
		var current = await TestDataBuilder.CreateSchemaAsync(_factory.Services, _tenantId, klass.Id, "Nu", new DateOnly(2025, 3, 5), null);
		foreach (var weekday in new[] { DayOfWeek.Tuesday, DayOfWeek.Wednesday })
		{
			await TestDataBuilder.CreateSchemaSlotAsync(_factory.Services, _tenantId, old.Id, timeSlot.Id, before.Id, teacher.Id, weekday);
			await TestDataBuilder.CreateSchemaSlotAsync(_factory.Services, _tenantId, current.Id, timeSlot.Id, now.Id, teacher.Id, weekday);
		}

		var dto = await _client.GetFromJsonAsync<WeekPlanController.WeekPlanDto>(
			$"/api/v1/classes/{klass.Id}/week-plan?isoYear={TestYear}&isoWeek={TestWeek}", JsonOpts);

		await Assert.That(dto!.Slots.Select(s => (s.Weekday, s.CourseName)))
			.IsEquivalentTo([(DayOfWeek.Tuesday, "Dansk"), (DayOfWeek.Wednesday, "Tysk")]);
	}

	[Test]
	public async Task GetWeekPlan_HolidayWeek_IsHolidayWeekTrue()
	{
		var (klass, _) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId);

		// Seed a Ferie entry spanning TestYear week TestWeek (Mon = 2025-03-03, Fri = 2025-03-07)
		var weekMon = new DateOnly(2025, 3, 3);
		var weekFri = new DateOnly(2025, 3, 7);
		await TestDataBuilder.CreateCalendarEntryAsync(
			_factory.Services, _tenantId,
			CalendarEntryType.Ferie, "Vinterferie", weekMon, weekFri);

		var response = await _client.GetAsync($"/api/v1/classes/{klass.Id}/week-plan?isoYear={TestYear}&isoWeek={TestWeek}");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var dto = await response.Content.ReadFromJsonAsync<WeekPlanController.WeekPlanDto>(JsonOpts);
		await Assert.That(dto!.IsHolidayWeek).IsTrue();
		await Assert.That(dto.HolidayTitle).IsEqualTo("Vinterferie");
	}

	[Test]
	public async Task GetWeekPlan_MissingParams_Returns400()
	{
		var (klass, _) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId);
		var response = await _client.GetAsync($"/api/v1/classes/{klass.Id}/week-plan");
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
	}

	[Test]
	public async Task UpsertSlot_CreatesDescription_AndReturnsMergedSlot()
	{
		var timeSlot = await TestDataBuilder.CreateTimeSlotAsync(_factory.Services, _tenantId,
			new TimeOnly(9, 0), new TimeOnly(9, 45), sortOrder: 2);
		var teacher = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId);
		var course = await TestDataBuilder.CreateCourseAsync(_factory.Services, _tenantId);
		var (klass, schema) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId);

		var upsertSlotResponse = await _client.PutAsJsonAsync(
			$"/api/v1/classes/{klass.Id}/schemas/{schema.Id}/slots",
			new { timeSlotId = timeSlot.Id, weekday = (int)DayOfWeek.Tuesday, courseId = course.Id, staffIds = new[] { teacher.Id } });
		upsertSlotResponse.EnsureSuccessStatusCode();

		// Get the schemaSlotId from the GET response
		var getResponse = await _client.GetAsync($"/api/v1/classes/{klass.Id}/week-plan?isoYear={TestYear}&isoWeek={TestWeek}");
		var planDto = await getResponse.Content.ReadFromJsonAsync<WeekPlanController.WeekPlanDto>(JsonOpts);
		var schemaSlotId = planDto!.Slots[0].SchemaSlotId;

		var putResponse = await _client.PutAsJsonAsync(
			$"/api/v1/classes/{klass.Id}/week-plan/slots?isoYear={TestYear}&isoWeek={TestWeek}",
			new WeekPlanController.UpsertWeekPlanSlotRequest(schemaSlotId, "Vi læser kapitel 3", null, null));

		await Assert.That(putResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var slotDto = await putResponse.Content.ReadFromJsonAsync<WeekPlanController.WeekPlanSlotDto>(JsonOpts);
		await Assert.That(slotDto!.Description).IsEqualTo("Vi læser kapitel 3");
		await Assert.That(slotDto.CourseName).IsEqualTo(course.Name);
		await Assert.That(slotDto.OriginalCourseId).IsNull();
	}

	[Test]
	public async Task UpsertSlot_WithOverrideCourse_ReturnsOverriddenCourseName()
	{
		var timeSlot = await TestDataBuilder.CreateTimeSlotAsync(_factory.Services, _tenantId,
			new TimeOnly(10, 0), new TimeOnly(10, 45), sortOrder: 3);
		var teacher = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId);
		var originalCourse = await TestDataBuilder.CreateCourseAsync(_factory.Services, _tenantId, "Dansk");
		var swapCourse = await TestDataBuilder.CreateCourseAsync(_factory.Services, _tenantId, "Matematik");
		var (klass, schema) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId);

		await _client.PutAsJsonAsync($"/api/v1/classes/{klass.Id}/schemas/{schema.Id}/slots",
			new { timeSlotId = timeSlot.Id, weekday = (int)DayOfWeek.Wednesday, courseId = originalCourse.Id, staffIds = new[] { teacher.Id } });

		var getResponse = await _client.GetAsync($"/api/v1/classes/{klass.Id}/week-plan?isoYear={TestYear}&isoWeek={TestWeek}");
		var planDto = await getResponse.Content.ReadFromJsonAsync<WeekPlanController.WeekPlanDto>(JsonOpts);
		var schemaSlotId = planDto!.Slots[0].SchemaSlotId;

		var putResponse = await _client.PutAsJsonAsync(
			$"/api/v1/classes/{klass.Id}/week-plan/slots?isoYear={TestYear}&isoWeek={TestWeek}",
			new WeekPlanController.UpsertWeekPlanSlotRequest(schemaSlotId, null, null, swapCourse.Id));

		await Assert.That(putResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var slotDto = await putResponse.Content.ReadFromJsonAsync<WeekPlanController.WeekPlanSlotDto>(JsonOpts);
		await Assert.That(slotDto!.CourseName).IsEqualTo("Matematik");
		await Assert.That(slotDto.OriginalCourseName).IsEqualTo("Dansk");
		await Assert.That(slotDto.OriginalCourseId).IsEqualTo(originalCourse.Id);
	}

	[Test]
	public async Task UpsertSlot_UnknownSchemaSlot_Returns400()
	{
		var (klass, _) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId);
		var response = await _client.PutAsJsonAsync(
			$"/api/v1/classes/{klass.Id}/week-plan/slots?isoYear={TestYear}&isoWeek={TestWeek}",
			new WeekPlanController.UpsertWeekPlanSlotRequest(Guid.NewGuid(), null, null, null));
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
	}

	private async Task<(Guid classId, Guid schemaSlotId)> SetupClassWithSlotAsync(string className = "2.b")
	{
		var timeSlot = await TestDataBuilder.CreateTimeSlotAsync(_factory.Services, _tenantId,
			new TimeOnly(11, 0), new TimeOnly(11, 45), sortOrder: 4);
		var teacher = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId);
		var course = await TestDataBuilder.CreateCourseAsync(_factory.Services, _tenantId);
		var (klass, schema) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId, className);

		await _client.PutAsJsonAsync($"/api/v1/classes/{klass.Id}/schemas/{schema.Id}/slots",
			new { timeSlotId = timeSlot.Id, weekday = (int)DayOfWeek.Thursday, courseId = course.Id, staffIds = new[] { teacher.Id } });

		var getResponse = await _client.GetAsync($"/api/v1/classes/{klass.Id}/week-plan?isoYear={TestYear}&isoWeek={TestWeek}");
		var planDto = await getResponse.Content.ReadFromJsonAsync<WeekPlanController.WeekPlanDto>(JsonOpts);
		var schemaSlotId = planDto!.Slots[0].SchemaSlotId;

		return (klass.Id, schemaSlotId);
	}

	private async Task<Guid> UpsertWeekPlanSlotAndGetId(Guid classId, Guid schemaSlotId)
	{
		var putResponse = await _client.PutAsJsonAsync(
			$"/api/v1/classes/{classId}/week-plan/slots?isoYear={TestYear}&isoWeek={TestWeek}",
			new WeekPlanController.UpsertWeekPlanSlotRequest(schemaSlotId, "test", null, null));
		putResponse.EnsureSuccessStatusCode();
		var slotDto = await putResponse.Content.ReadFromJsonAsync<WeekPlanController.WeekPlanSlotDto>(JsonOpts);
		return slotDto!.Id;
	}

	[Test]
	public async Task UpdateNotes_RecordsAuthorAndTime_AndClearingRemovesThem()
	{
		var (classId, _) = await SetupClassWithSlotAsync("3.n");
		await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId, "Thomas Nielsen", keycloakSubject: "notes-author");
		_client.DefaultRequestHeaders.Add("X-Test-Subject", "notes-author");
		var url = $"/api/v1/classes/{classId}/week-plan/notes?isoYear={TestYear}&isoWeek={TestWeek}";

		var put = await _client.PutAsJsonAsync(url, new WeekPlanController.UpdateNotesRequest("Tur fredag"));
		await Assert.That(put.StatusCode).IsEqualTo(HttpStatusCode.OK);

		var plan = await _client.GetFromJsonAsync<WeekPlanController.WeekPlanDto>(
			$"/api/v1/classes/{classId}/week-plan?isoYear={TestYear}&isoWeek={TestWeek}", JsonOpts);
		await Assert.That(plan!.Notes).IsEqualTo("Tur fredag");
		await Assert.That(plan.NotesUpdatedBy).IsEqualTo("Thomas Nielsen");
		await Assert.That(plan.NotesUpdatedAt).IsNotNull();

		await _client.PutAsJsonAsync(url, new WeekPlanController.UpdateNotesRequest(null));
		var cleared = await _client.GetFromJsonAsync<WeekPlanController.WeekPlanDto>(
			$"/api/v1/classes/{classId}/week-plan?isoYear={TestYear}&isoWeek={TestWeek}", JsonOpts);
		await Assert.That(cleared!.NotesUpdatedBy).IsNull();
		await Assert.That(cleared.NotesUpdatedAt).IsNull();
	}

	[Test]
	public async Task RecentFiles_AreTheCallersOwnAttachments_NewestFirstAndOnce()
	{
		var (classId, schemaSlotId) = await SetupClassWithSlotAsync("3.r");
		var slotId = await UpsertWeekPlanSlotAndGetId(classId, schemaSlotId);
		var older = await TestDataBuilder.CreateSchoolFileAsync(_factory.Services, _tenantId, "aeldre.pdf");
		var newer = await TestDataBuilder.CreateSchoolFileAsync(_factory.Services, _tenantId, "nyere.pdf");
		var filesUrl = $"/api/v1/classes/{classId}/week-plan/slots/{slotId}/files";

		await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId, "Rikke Lærer", keycloakSubject: "recent-user");
		await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId, "Ole Lærer", keycloakSubject: "other-user");
		_client.DefaultRequestHeaders.Add("X-Test-Subject", "recent-user");
		await _client.PostAsJsonAsync(filesUrl, new WeekPlanController.AddFileToSlotRequest(older.Id));
		await _client.PostAsJsonAsync(filesUrl, new WeekPlanController.AddFileToSlotRequest(newer.Id));

		var mine = await _client.GetFromJsonAsync<List<WeekPlanService.RecentFileDto>>("/api/v1/files/recent", JsonOpts);
		await Assert.That(mine!.Select(f => f.FileName)).IsEquivalentTo(["nyere.pdf", "aeldre.pdf"], CollectionOrdering.Matching);

		var someoneElse = _factory.CreateClient();
		someoneElse.DefaultRequestHeaders.Add("X-Test-TenantId", _tenantId.ToString());
		someoneElse.DefaultRequestHeaders.Add("X-Test-Subject", "other-user");
		var theirs = await someoneElse.GetFromJsonAsync<List<WeekPlanService.RecentFileDto>>("/api/v1/files/recent", JsonOpts);
		await Assert.That(theirs!).IsEmpty();

		var otherTenant = _factory.CreateClient();
		var otherTenantId = Guid.NewGuid();
		await TestDataBuilder.CreateSchoolAsync(_factory.Services, otherTenantId, adminSubject: "recent-user");
		otherTenant.DefaultRequestHeaders.Add("X-Test-TenantId", otherTenantId.ToString());
		otherTenant.DefaultRequestHeaders.Add("X-Test-Subject", "recent-user");
		var acrossTenants = await otherTenant.GetFromJsonAsync<List<WeekPlanService.RecentFileDto>>("/api/v1/files/recent", JsonOpts);
		await Assert.That(acrossTenants!).IsEmpty();
	}

	[Test]
	public async Task AddFile_ThenRemoveFile_RoundTrips()
	{
		var (classId, schemaSlotId) = await SetupClassWithSlotAsync("3.a");
		var file = await TestDataBuilder.CreateSchoolFileAsync(_factory.Services, _tenantId, "opgave.pdf");
		var slotId = await UpsertWeekPlanSlotAndGetId(classId, schemaSlotId);

		// Add file
		var addResponse = await _client.PostAsJsonAsync(
			$"/api/v1/classes/{classId}/week-plan/slots/{slotId}/files",
			new WeekPlanController.AddFileToSlotRequest(file.Id));

		await Assert.That(addResponse.StatusCode).IsEqualTo(HttpStatusCode.Created);
		var fileDto = await addResponse.Content.ReadFromJsonAsync<WeekPlanService.WeekPlanSlotFileDto>();
		await Assert.That(fileDto!.FileName).IsEqualTo("opgave.pdf");

		// Verify it appears in GET
		var getResponse = await _client.GetAsync($"/api/v1/classes/{classId}/week-plan?isoYear={TestYear}&isoWeek={TestWeek}");
		var planDto = await getResponse.Content.ReadFromJsonAsync<WeekPlanController.WeekPlanDto>(JsonOpts);
		var slot = planDto!.Slots.First(s => s.Id == slotId);
		await Assert.That(slot.Files.Count).IsEqualTo(1);

		// Remove file
		var deleteResponse = await _client.DeleteAsync(
			$"/api/v1/classes/{classId}/week-plan/slots/{slotId}/files/{fileDto.Id}");
		await Assert.That(deleteResponse.StatusCode).IsEqualTo(HttpStatusCode.NoContent);

		// Verify removed
		var getResponse2 = await _client.GetAsync($"/api/v1/classes/{classId}/week-plan?isoYear={TestYear}&isoWeek={TestWeek}");
		var planDto2 = await getResponse2.Content.ReadFromJsonAsync<WeekPlanController.WeekPlanDto>(JsonOpts);
		var slot2 = planDto2!.Slots.First(s => s.Id == slotId);
		await Assert.That(slot2.Files.Count).IsEqualTo(0);
	}

	[Test]
	public async Task AddFile_Duplicate_Returns409()
	{
		var (classId, schemaSlotId) = await SetupClassWithSlotAsync("4.a");
		var file = await TestDataBuilder.CreateSchoolFileAsync(_factory.Services, _tenantId, "duplikat.pdf");
		var slotId = await UpsertWeekPlanSlotAndGetId(classId, schemaSlotId);

		var addRequest = new WeekPlanController.AddFileToSlotRequest(file.Id);

		var first = await _client.PostAsJsonAsync(
			$"/api/v1/classes/{classId}/week-plan/slots/{slotId}/files", addRequest);
		await Assert.That(first.StatusCode).IsEqualTo(HttpStatusCode.Created);

		var second = await _client.PostAsJsonAsync(
			$"/api/v1/classes/{classId}/week-plan/slots/{slotId}/files", addRequest);
		await Assert.That(second.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
	}

	[Test]
	public async Task TenantIsolation_WeekPlanNotVisibleToOtherTenant()
	{
		var timeSlot = await TestDataBuilder.CreateTimeSlotAsync(_factory.Services, _tenantId,
			new TimeOnly(12, 0), new TimeOnly(12, 45), sortOrder: 5);
		var teacher = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId);
		var course = await TestDataBuilder.CreateCourseAsync(_factory.Services, _tenantId);
		var (klass, schema) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId);

		// Create a schema slot and upsert a week plan slot as tenant A
		await _client.PutAsJsonAsync($"/api/v1/classes/{klass.Id}/schemas/{schema.Id}/slots",
			new { timeSlotId = timeSlot.Id, weekday = (int)DayOfWeek.Friday, courseId = course.Id, staffIds = new[] { teacher.Id } });

		var getResponse = await _client.GetAsync($"/api/v1/classes/{klass.Id}/week-plan?isoYear={TestYear}&isoWeek={TestWeek}");
		var planDto = await getResponse.Content.ReadFromJsonAsync<WeekPlanController.WeekPlanDto>(JsonOpts);
		var schemaSlotId = planDto!.Slots[0].SchemaSlotId;

		await _client.PutAsJsonAsync(
			$"/api/v1/classes/{klass.Id}/week-plan/slots?isoYear={TestYear}&isoWeek={TestWeek}",
			new WeekPlanController.UpsertWeekPlanSlotRequest(schemaSlotId, "Tenant A beskrivelse", null, null));

		// Switch to tenant B — use shared factory with a different X-Test-TenantId header
		var secondTenantId = Guid.NewGuid();
		await TestDataBuilder.CreateSchoolAsync(_factory.Services, secondTenantId, "Anden skole");
		using var clientB = _factory.CreateClient();
		clientB.DefaultRequestHeaders.Add("X-Test-TenantId", secondTenantId.ToString());

		// Tenant B cannot see tenant A's class
		var responseTenantB = await clientB.GetAsync($"/api/v1/classes/{klass.Id}/week-plan?isoYear={TestYear}&isoWeek={TestWeek}");
		await Assert.That(responseTenantB.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
	}
}
