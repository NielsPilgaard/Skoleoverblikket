using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Skoleoverblikket.Api.Controllers;
using Skoleoverblikket.Api.IntegrationTests.Infrastructure;
using Skoleoverblikket.Api.Services;

namespace Skoleoverblikket.Api.IntegrationTests;

/// <summary>
/// The phone search in Mere (/api/v1/search) and the elev contact card it opens (/api/v1/students/{id}).
/// Admins find klasser, medarbejdere, lokaler and elever; staff find klasser, lokaler and the elever in
/// classes they may work with. Nobody, admins included, sees an AdresseBeskyttet parent's phone, email or address.
/// </summary>
[ClassDataSource<ApiFactory>(Shared = SharedType.PerTestSession)]
public sealed class RecordSearchTests(ApiFactory factory)
{
	private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
	{
		Converters = { new JsonStringEnumConverter() },
	};

	private readonly ApiFactory _factory = factory;
	private readonly Guid _tenantId = Guid.NewGuid();
	private HttpClient _adminClient = null!;

	[Before(Test)]
	public async Task SetUp()
	{
		await TestDataBuilder.CreateSchoolAsync(_factory.Services, _tenantId);
		_adminClient = CreateClient(_tenantId);
	}

	// ── Search ──────────────────────────────────────────────────────────────────

	[Test]
	public async Task Admin_FindsClassesStaffRoomsAndStudents()
	{
		var (klass, schema) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId, className: "7.A");
		var teacher = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId, "Anders Lærer");
		var room = await TestDataBuilder.CreateRoomAsync(_factory.Services, _tenantId, "Musiklokalet");
		var student = await CreateStudentAsync("Sofie Musik", klass.Id);

		foreach (var query in new[] { "7a", "7.a", "7 a" })
		{
			var classHits = await SearchAsync(_adminClient, query);
			var classHit = classHits.Single(h => h.Kind == SearchHitKind.Class);
			await Assert.That(classHit.Id).IsEqualTo(klass.Id);
			await Assert.That(classHit.SchemaId).IsEqualTo(schema.Id);
		}

		var byName = await SearchAsync(_adminClient, "anders");
		await Assert.That(byName.Any(h => h.Kind == SearchHitKind.Staff && h.Id == teacher.Id)).IsTrue();

		var byInitials = await SearchAsync(_adminClient, "AL");
		await Assert.That(byInitials.Any(h => h.Kind == SearchHitKind.Staff && h.Id == teacher.Id)).IsTrue();

		var music = await SearchAsync(_adminClient, "musik");
		await Assert.That(music.Any(h => h.Kind == SearchHitKind.Room && h.Id == room.Id)).IsTrue();
		var studentHit = music.Single(h => h.Kind == SearchHitKind.Student);
		await Assert.That(studentHit.Id).IsEqualTo(student.Id);
		await Assert.That(studentHit.Sublabel).IsEqualTo("7.A");
	}

	[Test]
	public async Task OneLetter_ReturnsNothing()
	{
		await TestDataBuilder.CreateRoomAsync(_factory.Services, _tenantId, "A-lokalet");

		var hits = await SearchAsync(_adminClient, "a");

		await Assert.That(hits.Count).IsEqualTo(0);
	}

	[Test]
	public async Task Staff_FindsStudentsInTheirOwnClassesOnly_AndNoColleagues()
	{
		const string subject = "search-teacher";
		var teacher = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId, "Thomas Lærer", keycloakSubject: subject);
		await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId, "Tove Kollega");
		var (openClass, _) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId, "1.a");
		var (ownClass, _) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId, "2.a");
		var (otherClass, _) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId, "3.a");
		await GrantAsync(ownClass.Id, teacher.Id);
		var colleague = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId, "Ulla Anden");
		await GrantAsync(otherClass.Id, colleague.Id);
		var inOpen = await CreateStudentAsync("Tobias Åben", openClass.Id);
		var inOwn = await CreateStudentAsync("Tilde Egen", ownClass.Id);
		await CreateStudentAsync("Toke Anden", otherClass.Id);
		await TestDataBuilder.CreateRoomAsync(_factory.Services, _tenantId, "Tegnelokalet");
		using var staffClient = CreateClient(_tenantId, subject);

		var hits = await SearchAsync(staffClient, "to");

		var studentIds = hits.Where(h => h.Kind == SearchHitKind.Student).Select(h => h.Id).ToList();
		await Assert.That(studentIds).Contains(inOpen.Id);
		await Assert.That(hits.Any(h => h.Label == "Toke Anden")).IsFalse();
		await Assert.That(hits.Any(h => h.Kind == SearchHitKind.Staff)).IsFalse();

		var own = await SearchAsync(staffClient, "tilde");
		await Assert.That(own.Single().Id).IsEqualTo(inOwn.Id);

		var rooms = await SearchAsync(staffClient, "tegne");
		await Assert.That(rooms.Single().Kind).IsEqualTo(SearchHitKind.Room);

		var classes = await SearchAsync(staffClient, "3a");
		await Assert.That(classes.Single().Id).IsEqualTo(otherClass.Id);
	}

	[Test]
	public async Task ParentAndBoard_AreForbidden()
	{
		await TestDataBuilder.CreateParentAsync(_factory.Services, _tenantId, "search-parent");
		await TestDataBuilder.CreateBoardMemberAsync(_factory.Services, _tenantId, "search-board");
		using var parent = CreateClient(_tenantId, "search-parent");
		using var board = CreateClient(_tenantId, "search-board");

		await Assert.That((await parent.GetAsync("/api/v1/search?q=ab")).StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
		await Assert.That((await board.GetAsync("/api/v1/search?q=ab")).StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
	}

	[Test]
	public async Task OtherSchoolsRecords_AreNeverFound()
	{
		var otherTenantId = Guid.NewGuid();
		await TestDataBuilder.CreateSchoolAsync(_factory.Services, otherTenantId, adminSubject: "search-other-admin");
		var (otherClass, _) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, otherTenantId, "9.Z");
		await TestDataBuilder.CreateStaffAsync(_factory.Services, otherTenantId, "Zenia Fremmed");
		await TestDataBuilder.CreateRoomAsync(_factory.Services, otherTenantId, "Zoolokalet");
		using var otherAdmin = CreateClient(otherTenantId, "search-other-admin");
		var response = await otherAdmin.PostAsJsonAsync("/api/v1/students",
			new StudentsController.UpsertStudentRequest("Zakarias Fremmed", otherClass.Id, IsEnrolledInSfo: false));
		response.EnsureSuccessStatusCode();

		var longer = await SearchAsync(_adminClient, "ze");
		var classHits = await SearchAsync(_adminClient, "9z");
		var students = await SearchAsync(_adminClient, "zakarias");
		var rooms = await SearchAsync(_adminClient, "zoo");

		await Assert.That(longer.Count + classHits.Count + students.Count + rooms.Count).IsEqualTo(0);
	}

	// ── Elev contact card ───────────────────────────────────────────────────────

	[Test]
	public async Task Admin_GetsStudentWithParents_ButNotProtectedParentsDetails()
	{
		var (klass, schema) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId, "4.b");
		var student = await CreateStudentAsync("Emil Elev", klass.Id);
		await AddParentAsync(student.Id, "card-parent-open", "Anna Åben", "12345678", protectedAddress: false);
		await AddParentAsync(student.Id, "card-parent-protected", "Bo Beskyttet", "87654321", protectedAddress: true);

		var card = await _adminClient.GetFromJsonAsync<StudentDetailDto>($"/api/v1/students/{student.Id}", JsonOpts);

		await Assert.That(card!.Name).IsEqualTo("Emil Elev");
		await Assert.That(card.ClassName).IsEqualTo("4.b");
		await Assert.That(card.ClassSchemaId).IsEqualTo(schema.Id);
		await Assert.That(card.Parents.Count).IsEqualTo(2);
		var open = card.Parents.Single(p => p.Name == "Anna Åben");
		await Assert.That(open.Phone).IsNotNull();
		await Assert.That(open.Address).IsEqualTo("Skolevej 1");
		var protectedParent = card.Parents.Single(p => p.Name == "Bo Beskyttet");
		await Assert.That(protectedParent.AdresseBeskyttet).IsTrue();
		await Assert.That(protectedParent.Phone).IsNull();
		await Assert.That(protectedParent.Email).IsNull();
		await Assert.That(protectedParent.Address).IsNull();
		await Assert.That(protectedParent.PostalCode).IsNull();
		await Assert.That(protectedParent.City).IsNull();
	}

	[Test]
	public async Task Staff_GetStudentsInOpenAndOwnClasses_ButNotOthers()
	{
		const string subject = "card-teacher";
		var teacher = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId, "Thomas Lærer", keycloakSubject: subject);
		var colleague = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId, "Ulla Anden");
		var (openClass, _) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId, "1.a");
		var (ownClass, _) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId, "2.a");
		var (otherClass, _) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId, "3.a");
		await GrantAsync(ownClass.Id, teacher.Id);
		await GrantAsync(otherClass.Id, colleague.Id);
		var inOpen = await CreateStudentAsync("Asta Åben", openClass.Id);
		var inOwn = await CreateStudentAsync("Egon Egen", ownClass.Id);
		var inOther = await CreateStudentAsync("Alma Anden", otherClass.Id);
		using var staffClient = CreateClient(_tenantId, subject);

		await Assert.That((await staffClient.GetAsync($"/api/v1/students/{inOpen.Id}")).StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That((await staffClient.GetAsync($"/api/v1/students/{inOwn.Id}")).StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That((await staffClient.GetAsync($"/api/v1/students/{inOther.Id}")).StatusCode).IsEqualTo(HttpStatusCode.NotFound);

		// The admin-only register stays admin-only.
		await Assert.That((await staffClient.GetAsync("/api/v1/students")).StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
	}

	[Test]
	public async Task Staff_DoNotGetProtectedParentsContactDetails()
	{
		const string subject = "card-teacher-protected";
		await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId, "Thomas Lærer", keycloakSubject: subject);
		var (klass, _) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId, "5.c");
		var student = await CreateStudentAsync("Ida Elev", klass.Id);
		await AddParentAsync(student.Id, "card-staff-open", "Anna Åben", "12345678", protectedAddress: false);
		await AddParentAsync(student.Id, "card-staff-protected", "Bo Beskyttet", "87654321", protectedAddress: true);
		using var staffClient = CreateClient(_tenantId, subject);

		var card = await staffClient.GetFromJsonAsync<StudentDetailDto>($"/api/v1/students/{student.Id}", JsonOpts);

		var open = card!.Parents.Single(p => p.Name == "Anna Åben");
		await Assert.That(open.Phone).IsNotNull();
		await Assert.That(open.Address).IsEqualTo("Skolevej 1");
		var hidden = card.Parents.Single(p => p.Name == "Bo Beskyttet");
		await Assert.That(hidden.AdresseBeskyttet).IsTrue();
		await Assert.That(hidden.Phone).IsNull();
		await Assert.That(hidden.Email).IsNull();
		await Assert.That(hidden.Address).IsNull();
		await Assert.That(hidden.PostalCode).IsNull();
		await Assert.That(hidden.City).IsNull();
	}

	[Test]
	public async Task StudentCard_ParentBoardForbidden_OtherSchoolNotFound()
	{
		var (klass, _) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, _tenantId, "6.d");
		var student = await CreateStudentAsync("Karl Elev", klass.Id);
		await TestDataBuilder.CreateParentAsync(_factory.Services, _tenantId, "card-parent");
		await TestDataBuilder.CreateBoardMemberAsync(_factory.Services, _tenantId, "card-board");
		using var parent = CreateClient(_tenantId, "card-parent");
		using var board = CreateClient(_tenantId, "card-board");

		await Assert.That((await parent.GetAsync($"/api/v1/students/{student.Id}")).StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
		await Assert.That((await board.GetAsync($"/api/v1/students/{student.Id}")).StatusCode).IsEqualTo(HttpStatusCode.Forbidden);

		var otherTenantId = Guid.NewGuid();
		await TestDataBuilder.CreateSchoolAsync(_factory.Services, otherTenantId, adminSubject: "card-other-admin");
		using var otherAdmin = CreateClient(otherTenantId, "card-other-admin");
		await Assert.That((await otherAdmin.GetAsync($"/api/v1/students/{student.Id}")).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
	}

	// ── Helpers ─────────────────────────────────────────────────────────────────

	private HttpClient CreateClient(Guid tenantId, string? subject = null)
	{
		var client = _factory.CreateClient();
		client.DefaultRequestHeaders.Add("X-Test-TenantId", tenantId.ToString());
		if (subject is not null)
		{
			client.DefaultRequestHeaders.Add("X-Test-Subject", subject);
		}

		return client;
	}

	private static async Task<List<SearchHitDto>> SearchAsync(HttpClient client, string query) =>
		(await client.GetFromJsonAsync<List<SearchHitDto>>($"/api/v1/search?q={Uri.EscapeDataString(query)}", JsonOpts))!;

	private async Task<StudentsController.StudentDto> CreateStudentAsync(string name, Guid classId)
	{
		var response = await _adminClient.PostAsJsonAsync("/api/v1/students",
			new StudentsController.UpsertStudentRequest(name, classId, IsEnrolledInSfo: false));
		response.EnsureSuccessStatusCode();
		return (await response.Content.ReadFromJsonAsync<StudentsController.StudentDto>())!;
	}

	private async Task GrantAsync(Guid classId, Guid staffId)
	{
		var response = await _adminClient.PostAsJsonAsync($"/api/v1/classes/{classId}/permissions", new { staffId });
		response.EnsureSuccessStatusCode();
	}

	private async Task AddParentAsync(Guid studentId, string subject, string name, string phone, bool protectedAddress)
	{
		var parent = await TestDataBuilder.CreateParentAsync(_factory.Services, _tenantId, subject, name);
		(await _adminClient.PostAsync($"/api/v1/parents/{parent.Id}/students/{studentId}", null)).EnsureSuccessStatusCode();
		(await _adminClient.PatchAsJsonAsync($"/api/v1/parents/{parent.Id}/contact",
			new ParentsController.UpdateParentContactRequest(name, phone, "Skolevej 1", "8000", "Aarhus"))).EnsureSuccessStatusCode();
		(await _adminClient.PatchAsJsonAsync($"/api/v1/parents/{parent.Id}/adresse-beskyttelse",
			new ParentsController.AdresseBeskyttelseRequest(protectedAddress))).EnsureSuccessStatusCode();
	}
}
