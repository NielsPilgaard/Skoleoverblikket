using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Skoleoverblikket.Api.Controllers;
using Skoleoverblikket.Api.IntegrationTests.Infrastructure;
using Skoleoverblikket.Api.Services;

namespace Skoleoverblikket.Api.IntegrationTests;

/// <summary>
/// Tests for the conflict detection pipeline via the HTTP API.
/// Conflict detection must catch teacher / room double-bookings
/// when the same resource is assigned to overlapping time slots.
/// </summary>
[ClassDataSource<ApiFactory>(Shared = SharedType.PerTestSession)]
public sealed class ConflictDetectionTests(ApiFactory factory)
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

	[Test]
	public async Task NoConflicts_WhenTeacherAssignedToNonOverlappingSlots()
	{
		var slot1 = await TestDataBuilder.CreateTimeSlotAsync(_factory.Services,
																  _tenantId,
																  new TimeOnly(8, 0),
																  new TimeOnly(8, 45),
																  sortOrder: 1);

		var slot2 = await TestDataBuilder.CreateTimeSlotAsync(_factory.Services,
																  _tenantId,
																  new TimeOnly(9, 0),
																  new TimeOnly(9, 45),
																  sortOrder: 2);

		var teacher = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId, "Anders Andersen");
		var course = await TestDataBuilder.CreateCourseAsync(_factory.Services, _tenantId);
		var (klass, schema) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId);

		await UpsertSlotAsync(klass.Id, schema.Id, slot1.Id, weekday: DayOfWeek.Monday, course.Id, teacher.Id);

		var response = await UpsertSlotAsync(klass.Id,
											 schema.Id,
											 slot2.Id,
											 weekday: DayOfWeek.Monday,
											 course.Id,
											 teacher.Id);

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);

		var result = await response.Content.ReadFromJsonAsync<SlotsAndConflictsDto>(JsonOpts);
		await Assert.That(result!.Conflicts.Count).IsEqualTo(0);
	}

	[Test]
	public async Task TeacherDoubleBooked_WhenAssignedToTwoOverlappingSlots()
	{
		var slot1 = await TestDataBuilder.CreateTimeSlotAsync(_factory.Services,
																  _tenantId,
																  new TimeOnly(10, 0),
																  new TimeOnly(10, 45),
																  sortOrder: 3);

		var slot2 = await TestDataBuilder.CreateTimeSlotAsync(_factory.Services,
																  _tenantId,
																  new TimeOnly(10, 0),
																  new TimeOnly(10, 45),
																  sortOrder: 4);

		var teacher = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId, "Birthe Bjerg");
		var course = await TestDataBuilder.CreateCourseAsync(_factory.Services, _tenantId, "Matematik");
		var (klass, schema) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId, "3.a");

		await UpsertSlotAsync(klass.Id, schema.Id, slot1.Id, weekday: DayOfWeek.Tuesday, course.Id, teacher.Id);

		var response = await UpsertSlotAsync(klass.Id,
											 schema.Id,
											 slot2.Id,
											 weekday: DayOfWeek.Tuesday,
											 course.Id,
											 teacher.Id);

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);

		var result = await response.Content.ReadFromJsonAsync<SlotsAndConflictsDto>(JsonOpts);
		await Assert.That(result!.Conflicts.Count).IsGreaterThan(0);

		var conflict = result.Conflicts[0];
		await Assert.That(conflict.Type).IsEqualTo(ConflictType.TeacherDoubleBooked);
		await Assert.That(conflict.ResourceId).IsEqualTo(teacher.Id);
	}

	[Test]
	public async Task RoomDoubleBooked_WhenSameRoomAssignedToOverlappingSlots()
	{
		var slot1 = await TestDataBuilder.CreateTimeSlotAsync(_factory.Services,
																  _tenantId,
																  new TimeOnly(11, 0),
																  new TimeOnly(11, 45),
																  sortOrder: 5);

		var slot2 = await TestDataBuilder.CreateTimeSlotAsync(_factory.Services,
																  _tenantId,
																  new TimeOnly(11, 0),
																  new TimeOnly(11, 45),
																  sortOrder: 6);

		var teacher1 = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId, "Carl Carlsen");
		var teacher2 = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId, "Dorte Dam");
		var course = await TestDataBuilder.CreateCourseAsync(_factory.Services, _tenantId, "Idræt");
		var room = await CreateRoomAsync("Sportshal");
		var (klass, schema) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId, "4.b");

		await UpsertSlotAsync(klass.Id,
							  schema.Id,
							  slot1.Id,
							  weekday: DayOfWeek.Wednesday,
							  course.Id,
							  teacher1.Id,
							  roomId: room.Id);

		var response = await UpsertSlotAsync(klass.Id,
											 schema.Id,
											 slot2.Id,
											 weekday: DayOfWeek.Wednesday,
											 course.Id,
											 teacher2.Id,
											 roomId: room.Id);

		var result = await response.Content.ReadFromJsonAsync<SlotsAndConflictsDto>(JsonOpts);

		await Assert.That(result!.Conflicts.Any(c => c.Type == ConflictType.RoomDoubleBooked)).IsTrue();
		await Assert.That(result.Conflicts.First(c => c.Type == ConflictType.RoomDoubleBooked).ResourceId)
					.IsEqualTo(room.Id);
	}

	// ── Skemaer in different periods ──────────────────────────────────────────────

	private static readonly DateOnly NextAugust = new(DateTime.UtcNow.Year + 1, 8, 1);
	private static readonly DateOnly NextJune = new(DateTime.UtcNow.Year + 2, 6, 30);

	[Test]
	public async Task Conflict_WhenBothSkemaerRunInTheSameFuturePeriod() =>
		await Assert.That(await CountConflictsAsync((NextAugust, NextJune), (NextAugust, NextJune))).IsEqualTo(1);

	[Test]
	public async Task NoConflict_WhenTheOtherSkemaEndsBeforeThisOneStarts() =>
		await Assert.That(await CountConflictsAsync(
			(DateOnly.FromDateTime(DateTime.UtcNow).AddMonths(-1), NextAugust.AddDays(-1)), (NextAugust, NextJune))).IsEqualTo(0);

	[Test]
	public async Task Conflict_WhenThePeriodsShareOneDay() =>
		await Assert.That(await CountConflictsAsync(
			(DateOnly.FromDateTime(DateTime.UtcNow).AddMonths(-1), NextAugust), (NextAugust, NextJune))).IsEqualTo(1);

	[Test]
	public async Task MissingDates_AreOpenEnded()
	{
		var dayBefore = NextAugust.AddDays(-1);
		await Assert.That(await CountConflictsAsync((null, null), (NextAugust, NextJune))).IsEqualTo(1);
		await Assert.That(await CountConflictsAsync((NextAugust, NextJune), (null, null))).IsEqualTo(1);
		await Assert.That(await CountConflictsAsync((null, null), (null, null))).IsEqualTo(1);
		await Assert.That(await CountConflictsAsync((null, NextAugust), (NextAugust, null))).IsEqualTo(1);
		await Assert.That(await CountConflictsAsync((null, dayBefore), (NextAugust, null))).IsEqualTo(0);
		await Assert.That(await CountConflictsAsync((NextAugust, null), (null, dayBefore))).IsEqualTo(0);
	}

	[Test]
	public async Task NoConflict_BetweenSkemaerForTheSameClass()
	{
		var (timeSlot, course, teacher) = await CreateLessonPartsAsync();
		var (klass, current) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId, "5.a");
		var draft = await TestDataBuilder.CreateSchemaAsync(_factory.Services, _tenantId, klass.Id, "Kladde", null, null);

		await UpsertSlotAsync(klass.Id, current.Id, timeSlot, DayOfWeek.Monday, course, teacher);
		await UpsertSlotAsync(klass.Id, draft.Id, timeSlot, DayOfWeek.Monday, course, teacher);

		await Assert.That((await GetConflictsAsync(klass.Id, draft.Id)).Count).IsEqualTo(0);
		await Assert.That((await GetConflictsAsync(klass.Id, current.Id)).Count).IsEqualTo(0);
	}

	[Test]
	public async Task ChangingTheDates_ChangesTheConflicts()
	{
		var (timeSlot, course, teacher) = await CreateLessonPartsAsync();
		var (first, firstSchema) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId, "6.a");
		var (second, secondSchema) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId, "6.b");
		await UpsertSlotAsync(first.Id, firstSchema.Id, timeSlot, DayOfWeek.Monday, course, teacher);
		await UpsertSlotAsync(second.Id, secondSchema.Id, timeSlot, DayOfWeek.Monday, course, teacher);
		await Assert.That((await GetConflictsAsync(second.Id, secondSchema.Id)).Count).IsEqualTo(1);

		var response = await _client.PutAsJsonAsync(
			$"/api/v1/classes/{second.Id}/schemas/{secondSchema.Id}/daterange",
			new SetDateRangeRequest(firstSchema.EndDate!.Value.AddDays(1), null));
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);

		await Assert.That((await GetConflictsAsync(second.Id, secondSchema.Id)).Count).IsEqualTo(0);
	}

	[Test]
	public async Task NoConflict_WithADraftTheOtherClassDoesNotFollow()
	{
		var (timeSlot, course, teacher) = await CreateLessonPartsAsync();
		var (other, _) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId, "8.b");
		var draft = await TestDataBuilder.CreateSchemaAsync(_factory.Services, _tenantId, other.Id, "Kladde", null, null);
		var (edited, editedSchema) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId, "8.a");

		await UpsertSlotAsync(other.Id, draft.Id, timeSlot, DayOfWeek.Monday, course, teacher);
		await UpsertSlotAsync(edited.Id, editedSchema.Id, timeSlot, DayOfWeek.Monday, course, teacher);

		await Assert.That((await GetConflictsAsync(edited.Id, editedSchema.Id)).Count).IsEqualTo(0);
	}

	/// <summary>
	/// Conflicts in the second of two classes' skemaer that have the same teacher on the same weekday and time.
	/// Every call has its own teacher, so earlier calls don't add conflicts.
	/// </summary>
	private async Task<int> CountConflictsAsync(
		(DateOnly? Start, DateOnly? End) other, (DateOnly? Start, DateOnly? End) edited)
	{
		var (timeSlot, course, teacher) = await CreateLessonPartsAsync();
		var otherClass = await CreateClassAsync();
		var otherSchema = await TestDataBuilder.CreateSchemaAsync(
			_factory.Services, _tenantId, otherClass, "Skema", other.Start, other.End);
		var editedClass = await CreateClassAsync();
		var editedSchema = await TestDataBuilder.CreateSchemaAsync(
			_factory.Services, _tenantId, editedClass, "Skema", edited.Start, edited.End);

		await UpsertSlotAsync(otherClass, otherSchema.Id, timeSlot, DayOfWeek.Monday, course, teacher);
		await UpsertSlotAsync(editedClass, editedSchema.Id, timeSlot, DayOfWeek.Monday, course, teacher);
		return (await GetConflictsAsync(editedClass, editedSchema.Id)).Count;
	}

	private async Task<(Guid TimeSlotId, Guid CourseId, Guid TeacherId)> CreateLessonPartsAsync()
	{
		var timeSlot = await TestDataBuilder.CreateTimeSlotAsync(
			_factory.Services, _tenantId, new TimeOnly(8, 0), new TimeOnly(8, 45));
		var course = await TestDataBuilder.CreateCourseAsync(_factory.Services, _tenantId);
		var teacher = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId, "Else Eg");
		return (timeSlot.Id, course.Id, teacher.Id);
	}

	private async Task<Guid> CreateClassAsync()
	{
		var response = await _client.PostAsJsonAsync(
			"/api/v1/classes", new ClassesController.UpsertClassRequest($"K {Guid.NewGuid():N}"[..12], null, null));
		response.EnsureSuccessStatusCode();
		return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
	}

	private async Task<IReadOnlyList<ConflictInfoDto>> GetConflictsAsync(Guid classId, Guid schemaId) =>
		(await _client.GetFromJsonAsync<SlotsAndConflictsDto>($"/api/v1/classes/{classId}/schemas/{schemaId}", JsonOpts))!.Conflicts;

	private async Task<HttpResponseMessage> UpsertSlotAsync(
		Guid classId, Guid schemaId, Guid timeSlotId, DayOfWeek weekday,
		Guid courseId, Guid teacherId, Guid? roomId = null, Guid? aideId = null)
	{
		return await _client.PutAsJsonAsync(
				   $"/api/v1/classes/{classId}/schemas/{schemaId}/slots",
				   new { timeSlotId, weekday, courseId, teacherId, roomId, aideId });
	}

	private async Task<RoomsController.RoomDto> CreateRoomAsync(string name)
	{
		var response = await _client.PostAsJsonAsync("/api/v1/rooms",
													 new RoomsController.UpsertRoomRequest(name, null, null));

		response.EnsureSuccessStatusCode();
		return (await response.Content.ReadFromJsonAsync<RoomsController.RoomDto>())!;
	}

	// Local DTOs for deserializing the response — avoids coupling to internal controller types
	private record SlotsAndConflictsDto(
		IReadOnlyList<SlotDto> Slots,
		IReadOnlyList<ConflictInfoDto> Conflicts);

	private record SlotDto(
		Guid Id,
		Guid TimeSlotId,
		DayOfWeek Weekday,
		Guid CourseId,
		string CourseName,
		Guid TeacherId,
		string TeacherName,
		Guid? RoomId,
		string? RoomName,
		Guid? AideId,
		string? AideName);

	private record ConflictInfoDto(
		ConflictType Type,
		Guid SlotAId,
		Guid SlotBId,
		Guid ResourceId,
		string ResourceName,
		DayOfWeek Weekday,
		TimeOnly StartTime,
		TimeOnly EndTime);
}
