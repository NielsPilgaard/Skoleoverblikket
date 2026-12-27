using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Skoleoverblikket.Api.Controllers;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Data.Migrations;
using Skoleoverblikket.Api.IntegrationTests.Infrastructure;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Services;

namespace Skoleoverblikket.Api.IntegrationTests;

/// <summary>A lektion may only use a time slot its skema uses: the skema's own, else the klasse's, else the school's.</summary>
[ClassDataSource<ApiFactory>(Shared = SharedType.PerTestSession)]
public sealed class SchemaCopyAndDeleteTests(ApiFactory factory)
{
	private static readonly TimeOnly Eight = new(8, 0);
	private static readonly TimeOnly Nine = new(9, 0);

	private readonly Guid _tenantId = Guid.NewGuid();
	private HttpClient _client = null!;
	private Guid _classId;
	private Guid _schemaId;
	private Guid _courseId;
	private Guid _teacherId;

	private sealed record TimeSlotRow(Guid Id, TimeOnly StartTime);
	private sealed record SlotRow(Guid Id, Guid TimeSlotId);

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

		await SetTimeSlotsAsync(SchemaPath(_classId, _schemaId), new TimeOnly(10, 0));
		await AssertLessonsAtAsync(_classId, copyId, Nine);
	}

	[Test]
	public async Task Copy_WithInheritedTimeSlots_KeepsInheriting()
	{
		var shared = await SetTimeSlotsAsync($"/api/v1/classes/{_classId}", Eight);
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
		var classSlots = await SetTimeSlotsAsync($"/api/v1/classes/{_classId}", Eight, Nine);
		await PlaceLessonAsync(_schemaId, classSlots[1].Id);
		var targetId = await CreateClassAsync();

		var copyId = await CopyAsync($"copy-to/{targetId}");
		await AssertLessonsAtAsync(targetId, copyId, Nine);

		await SetTimeSlotsAsync($"/api/v1/classes/{_classId}", new TimeOnly(10, 0));
		await AssertLessonsAtAsync(targetId, copyId, Nine);
	}

	[Test]
	public async Task CopyToClass_WhenOnlyTheTargetHasClassTimeSlots_GivesTheCopyItsOwn()
	{
		var school = await TestDataBuilder.CreateTimeSlotAsync(factory.Services, _tenantId, Eight, new TimeOnly(8, 45));
		await PlaceLessonAsync(_schemaId, school.Id);
		var targetId = await CreateClassAsync();
		await SetTimeSlotsAsync($"/api/v1/classes/{targetId}", Nine);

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
		await SetTimeSlotsAsync($"/api/v1/classes/{_classId}", Eight);
		var own = await SetTimeSlotsAsync(SchemaPath(_classId, _schemaId), Eight);
		await PlaceLessonAsync(_schemaId, own[0].Id);

		var response = await _client.DeleteAsync($"/api/v1/classes/{_classId}");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
	}

	/// <summary>The migration's repair, run on the rows the old copy left behind.</summary>
	[Test]
	public async Task Repair_MovesLessonsToTheirOwnSchemasTimeSlot_AndKeepsTheRest()
	{
		var original = await SetTimeSlotsAsync(SchemaPath(_classId, _schemaId), Eight, Nine, new TimeOnly(10, 0));
		var (otherClass, copy) = await TestDataBuilder.CreateClassWithSchemaAsync(factory.Services, _tenantId, "3.c");
		var own = await SetTimeSlotsAsync(SchemaPath(otherClass.Id, copy.Id), Eight, Nine);

		var matched = await PlaceMisplacedLessonAsync(copy.Id, original[0].Id, DayOfWeek.Monday);
		var cellTaken = await PlaceMisplacedLessonAsync(copy.Id, original[1].Id, DayOfWeek.Monday);
		var reentered = await PlaceMisplacedLessonAsync(copy.Id, own[1].Id, DayOfWeek.Monday);
		var noMatch = await PlaceMisplacedLessonAsync(copy.Id, original[2].Id, DayOfWeek.Monday);

		// Second case: the copy inherits from its class, the lesson sits on the other class's time slot.
		var (thirdClass, inheriting) = await TestDataBuilder.CreateClassWithSchemaAsync(factory.Services, _tenantId, "4.c");
		var thirdClassSlots = await SetTimeSlotsAsync($"/api/v1/classes/{thirdClass.Id}", Eight);
		var sourceClassSlots = await SetTimeSlotsAsync($"/api/v1/classes/{_classId}", Eight);
		var fromClass = await PlaceMisplacedLessonAsync(inheriting.Id, sourceClassSlots[0].Id, DayOfWeek.Friday);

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

	private static string SchemaPath(Guid classId, Guid schemaId) => $"/api/v1/classes/{classId}/schemas/{schemaId}";

	private async Task<Guid> CreateClassAsync() =>
		(await TestDataBuilder.CreateClassWithSchemaAsync(factory.Services, _tenantId, "3.b")).klass.Id;

	/// <summary>Replaces the lektionsstruktur of a class or schema with 45-minute lessons.</summary>
	private async Task<List<TimeSlotRow>> SetTimeSlotsAsync(string ownerPath, params TimeOnly[] starts)
	{
		var response = await _client.PutAsJsonAsync($"{ownerPath}/time-slots", starts.Select((start, i) =>
			new { sortOrder = i + 1, startTime = start, endTime = start.AddMinutes(45), label = $"{i + 1}.", isBreak = false }));
		response.EnsureSuccessStatusCode();
		return (await response.Content.ReadFromJsonAsync<List<TimeSlotRow>>())!;
	}

	private async Task PlaceLessonAsync(Guid schemaId, Guid timeSlotId)
	{
		var response = await _client.PutAsJsonAsync($"{SchemaPath(_classId, schemaId)}/slots",
			new { timeSlotId, weekday = (int)DayOfWeek.Monday, courseId = _courseId, teacherId = _teacherId });
		response.EnsureSuccessStatusCode();
	}

	private async Task<Guid> PlaceMisplacedLessonAsync(Guid schemaId, Guid timeSlotId, DayOfWeek weekday) =>
		(await TestDataBuilder.CreateSchemaSlotAsync(
			factory.Services, _tenantId, schemaId, timeSlotId, _courseId, _teacherId, weekday)).Id;

	private async Task<Guid> CopyAsync(string action)
	{
		var response = await _client.PostAsJsonAsync($"{SchemaPath(_classId, _schemaId)}/{action}", new { name = "Kopi" });
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Created);
		return (await response.Content.ReadFromJsonAsync<SchemaDto>())!.Id;
	}

	private async Task<List<TimeSlotRow>> GetTimeSlotsAsync(Guid classId, Guid schemaId) =>
		(await _client.GetFromJsonAsync<List<TimeSlotRow>>($"{SchemaPath(classId, schemaId)}/time-slots"))!;

	private async Task<List<SlotRow>> GetSlotsAsync(Guid classId, Guid schemaId) =>
		(await _client.GetFromJsonAsync<List<SlotRow>>($"{SchemaPath(classId, schemaId)}/slots"))!;

	/// <summary>The start times of the lessons that show in the schema's own grid.</summary>
	private async Task AssertLessonsAtAsync(Guid classId, Guid schemaId, params TimeOnly[] expected)
	{
		var grid = (await GetTimeSlotsAsync(classId, schemaId)).ToDictionary(s => s.Id, s => s.StartTime);
		var lessons = await GetSlotsAsync(classId, schemaId);

		await Assert.That(lessons.Where(l => grid.ContainsKey(l.TimeSlotId)).Select(l => grid[l.TimeSlotId])).IsEquivalentTo(expected);
		await Assert.That(lessons.Count).IsEqualTo(expected.Length);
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
