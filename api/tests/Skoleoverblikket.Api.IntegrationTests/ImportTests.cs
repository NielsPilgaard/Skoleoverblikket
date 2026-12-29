using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Skoleoverblikket.Api.Controllers;
using Skoleoverblikket.Api.IntegrationTests.Infrastructure;
using Skoleoverblikket.Api.Models;

namespace Skoleoverblikket.Api.IntegrationTests;

/// <summary>
/// The CSV imports (/api/v1/imports) Hanne uses to set up a school: classes, students with parents,
/// staff and rooms. A broken import means typing in 300 students by hand, and a non-idempotent one
/// fills the school with duplicates when she uploads the same sheet twice.
/// </summary>
[ClassDataSource<ApiFactory>(Shared = SharedType.PerTestSession)]
public sealed class ImportTests(ApiFactory factory)
{
	private static readonly JsonSerializerOptions JsonOpts = new()
	{
		Converters = { new JsonStringEnumConverter() },
		PropertyNameCaseInsensitive = true,
	};

	private readonly ApiFactory _factory = factory;
	private readonly Guid _tenantId = Guid.NewGuid();
	private HttpClient _adminClient = null!;

	[Before(Test)]
	public async Task SetUp()
	{
		await TestDataBuilder.CreateSchoolAsync(_factory.Services, _tenantId, adminSubject: null);
		await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId,
			name: "Hanne Sekretær", isAdmin: true, keycloakSubject: TestDataBuilder.DefaultSubject);
		await TestDataBuilder.CreateTrialSubscriptionAsync(_factory.Services, _tenantId);
		_adminClient = CreateClient(_tenantId, TestDataBuilder.DefaultSubject);
	}

	[Test]
	public async Task StudentsAndParents_CreatesClassesStudentsAndLinksSiblingsToOneParent()
	{
		var mor = new ImportsController.ImportParentRow("Mette Hansen", "mette@example.dk", "12345678", null, null, null);
		var far = new ImportsController.ImportParentRow("Jens Hansen", null, null, null, null, null);

		var result = await ImportStudentsAsync(
			new ImportsController.ImportStudentRow("1.a", "Emma Hansen", mor, far),
			new ImportsController.ImportStudentRow("3.b", "Oskar Hansen", mor, null));

		await Assert.That(result.ClassesCreated).IsEqualTo(2);
		await Assert.That(result.StudentsCreated).IsEqualTo(2);
		await Assert.That(result.ParentsCreated).IsEqualTo(2);
		await Assert.That(result.ParentsUpdated).IsEqualTo(1);
		await Assert.That(result.ParentStudentLinksCreated).IsEqualTo(3);
		// Jens has no e-mail, so he can't log in and isn't offered an invitation
		await Assert.That(result.Warnings.Single().Message).Contains("mangler e-mail");
		await Assert.That(result.UninvitedParents.Single().Email).IsEqualTo("mette@example.dk");

		var parents = await _adminClient.GetFromJsonAsync<List<ParentsController.ParentSummaryDto>>("/api/v1/parents");
		var mette = parents!.Single(p => p.Name == "Mette Hansen");
		await Assert.That(mette.Students.Select(s => s.Name).Order()).IsEquivalentTo(["Emma Hansen", "Oskar Hansen"]);
		await Assert.That(parents!.Count).IsEqualTo(2);
	}

	[Test]
	public async Task StudentsAndParents_ImportingSameSheetTwice_CreatesNoDuplicates()
	{
		var row = new ImportsController.ImportStudentRow("2.a", "Lars Larsen",
			new ImportsController.ImportParentRow("Pia Larsen", "Pia@Example.dk", null, null, null, null), null);
		await ImportStudentsAsync(row);

		var second = await ImportStudentsAsync(row with { ClassName = " 2.A ", StudentName = "lars larsen" });

		await Assert.That(second.ClassesCreated).IsEqualTo(0);
		await Assert.That(second.StudentsCreated).IsEqualTo(0);
		await Assert.That(second.StudentsSkipped).IsEqualTo(1);
		await Assert.That(second.ParentsCreated).IsEqualTo(0);
		await Assert.That(second.ParentStudentLinksCreated).IsEqualTo(0);

		var students = await _adminClient.GetFromJsonAsync<List<StudentsController.StudentDto>>("/api/v1/students");
		await Assert.That(students!.Count).IsEqualTo(1);
		var parents = await _adminClient.GetFromJsonAsync<List<ParentsController.ParentSummaryDto>>("/api/v1/parents");
		await Assert.That(parents!.Count).IsEqualTo(1);
	}

	[Test]
	public async Task StudentsAndParents_DoesNotMatchParentWithSameEmailAtAnotherSchool()
	{
		var otherTenantId = Guid.NewGuid();
		await TestDataBuilder.CreateSchoolAsync(_factory.Services, otherTenantId, "Anden Skole");
		await TestDataBuilder.CreateTrialSubscriptionAsync(_factory.Services, otherTenantId);
		var parent = new ImportsController.ImportParentRow("Mette Hansen", "mette@example.dk", null, null, null, null);
		await ImportStudentsAsync(new ImportsController.ImportStudentRow("1.a", "Emma Hansen", parent, null));

		var otherClient = CreateClient(otherTenantId, TestDataBuilder.DefaultSubject);
		var response = await otherClient.PostAsJsonAsync("/api/v1/imports/students-and-parents",
			new ImportsController.ImportStudentsAndParentsRequest(
				[new ImportsController.ImportStudentRow("1.a", "Emma Hansen", parent with { Name = "Mette H." }, null)]));
		var result = await response.Content.ReadFromJsonAsync<ImportsController.ImportStudentsAndParentsResponse>(JsonOpts);

		await Assert.That(result!.ClassesCreated).IsEqualTo(1);
		await Assert.That(result.StudentsCreated).IsEqualTo(1);
		await Assert.That(result.ParentsCreated).IsEqualTo(1);
		var ownParents = await _adminClient.GetFromJsonAsync<List<ParentsController.ParentSummaryDto>>("/api/v1/parents");
		await Assert.That(ownParents!.Single().Name).IsEqualTo("Mette Hansen");
	}

	[Test]
	public async Task Staff_CreatesThenUpdatesByEmail_AndParsesDanishRoles()
	{
		var first = await ImportStaffAsync(
			new ImportsController.ImportStaffRow("Karen Pædagog", "karen@skole.dk", null, "Pædagog", "nej"),
			new ImportsController.ImportStaffRow("Ole Lærer", null, null, "rektor", "ja"),
			new ImportsController.ImportStaffRow("Bad Mail", "ikke-en-mail", null, null, null));

		await Assert.That(first.StaffCreated).IsEqualTo(2);
		await Assert.That(first.StaffSkipped).IsEqualTo(1);
		await Assert.That(first.Warnings.Select(w => w.Row)).IsEquivalentTo([2, 3]);

		var second = await ImportStaffAsync(
			new ImportsController.ImportStaffRow("Karen Jensen", "KAREN@skole.dk", "87654321", "pædagog", null));
		await Assert.That(second.StaffCreated).IsEqualTo(0);
		await Assert.That(second.StaffUpdated).IsEqualTo(1);

		// Karen, Ole and the importing admin.
		var staff = await GetStaffAsync();
		await Assert.That(staff.Count).IsEqualTo(3);
		var karen = staff.Single(s => s.Email == "karen@skole.dk");
		await Assert.That(karen.Name).IsEqualTo("Karen Jensen");
		await Assert.That(karen.Phone).IsEqualTo("87654321");
		await Assert.That(karen.Role).IsEqualTo(StaffRole.Aide);
		var ole = staff.Single(s => s.Name == "Ole Lærer");
		await Assert.That(ole.Role).IsEqualTo(StaffRole.Teacher);
		await Assert.That(ole.IsAdmin).IsTrue();
	}

	[Test]
	public async Task Staff_CannotRemoveTheImportingAdminsOwnAdminRights()
	{
		var result = await ImportStaffAsync(
			new ImportsController.ImportStaffRow("Hanne Sekretær", null, null, null, "nej"));

		await Assert.That(result.StaffUpdated).IsEqualTo(1);
		await Assert.That(result.Warnings.Single().Message).Contains("din egen administratoradgang");
		var hanne = (await GetStaffAsync()).Single();
		await Assert.That(hanne.IsAdmin).IsTrue();
	}

	[Test]
	public async Task StudentsAndParents_ParentWithoutEmail_IsNotAddedAgainOnReimport()
	{
		var row = new ImportsController.ImportStudentRow("1.a", "Emma Hansen",
			new ImportsController.ImportParentRow("Jens Hansen", null, "12345678", null, null, null), null);
		var first = await ImportStudentsAsync(row);
		await Assert.That(first.ParentsCreated).IsEqualTo(1);

		var second = await ImportStudentsAsync(row);
		await Assert.That(second.ParentsCreated).IsEqualTo(0);
		await Assert.That(second.ParentsUpdated).IsEqualTo(1);
		await Assert.That(second.ParentStudentLinksCreated).IsEqualTo(0);

		// Another child's father with the same name may be someone else, so he gets his own row.
		var other = await ImportStudentsAsync(row with { StudentName = "Noah Hansen" });
		await Assert.That(other.ParentsCreated).IsEqualTo(1);
		await Assert.That((await GetParentsAsync()).Count).IsEqualTo(2);
	}

	[Test]
	public async Task StudentsAndParents_ParentRenamedEarlierInTheSheet_IsMatchedByTheNewName()
	{
		var row = new ImportsController.ImportStudentRow("1.a", "Emma Hansen",
			new ImportsController.ImportParentRow("Mette Hansen", "mette@example.dk", null, null, null, null), null);
		await ImportStudentsAsync(row with
		{
			Parent2 = new ImportsController.ImportParentRow("Mette Holm", "holm@example.dk", null, null, null, null),
		});
		await ImportStudentsAsync(row with
		{
			StudentName = "Oskar Hansen",
			Parent1 = new ImportsController.ImportParentRow("Jens Hansen", "jens@example.dk", null, null, null, null),
		});

		var result = await ImportStudentsAsync(
			// Emma now has two parents called Mette Holm, so the phone number could belong to either.
			row with
			{
				Parent1 = new ImportsController.ImportParentRow("Mette Holm", "mette@example.dk", null, null, null, null),
				Parent2 = new ImportsController.ImportParentRow("Mette Holm", null, "12345678", null, null, null),
			},
			// Oskar has one Jens Holm, so he isn't added again.
			row with
			{
				StudentName = "Oskar Hansen",
				Parent1 = new ImportsController.ImportParentRow("Jens Holm", "jens@example.dk", null, null, null, null),
				Parent2 = new ImportsController.ImportParentRow("Jens Holm", null, "87654321", null, null, null),
			});

		await Assert.That(result.ParentsCreated).IsEqualTo(0);
		await Assert.That(result.Warnings.Count(w => w.Message.Contains("matcher flere forældre"))).IsEqualTo(1);
		var parents = await GetParentsAsync();
		await Assert.That(parents.Count).IsEqualTo(3);
		await Assert.That(parents.Where(p => p.Name == "Mette Holm").All(p => p.Phone is null)).IsTrue();
		await Assert.That(parents.Single(p => p.Name == "Jens Holm").Phone).IsNotNull();
	}

	[Test]
	public async Task StudentsAndParents_TwoStudentsWithTheSameName_SkipsTheRowInsteadOfGuessing()
	{
		var klass = await TestDataBuilder.CreateClassAsync(_factory.Services, _tenantId, "1.a");
		await TestDataBuilder.CreateStudentAsync(_factory.Services, _tenantId, klass.Id, "Emma Hansen");
		await TestDataBuilder.CreateStudentAsync(_factory.Services, _tenantId, klass.Id, "Emma Hansen");

		var result = await ImportStudentsAsync(new ImportsController.ImportStudentRow("1.a", "Emma Hansen",
			new ImportsController.ImportParentRow("Mette Hansen", "mette@example.dk", null, null, null, null), null));

		await Assert.That(result.StudentsSkipped).IsEqualTo(1);
		await Assert.That(result.Warnings.Single().Message).Contains("findes flere gange");
		await Assert.That((await GetParentsAsync()).Count).IsEqualTo(0);
	}

	[Test]
	public async Task StudentsAndParents_BadPhoneAndPostalCode_WarnAndAreLeftOut()
	{
		await ImportStudentsAsync(new ImportsController.ImportStudentRow("1.a", "Emma Hansen",
			new ImportsController.ImportParentRow("Mette Hansen", "mette@example.dk", "+45 12 34 56 78", "Skolevej 1", " 8000 ", "Aarhus"), null));
		var mette = (await GetParentsAsync()).Single();
		await Assert.That(mette.Phone).IsEqualTo("+4512345678");
		await Assert.That(mette.PostalCode).IsEqualTo("8000");

		var result = await ImportStudentsAsync(new ImportsController.ImportStudentRow("1.b", "Oskar Hansen",
			new ImportsController.ImportParentRow("Mette Hansen", "mette@example.dk", "1234", null, "800", null),
			new ImportsController.ImportParentRow("Jens Hansen", "jens@example.dk", "ring til mor", null, "Aarhus", null)));

		await Assert.That(result.StudentsCreated).IsEqualTo(1);
		await Assert.That(result.Warnings.Count(w => w.Message.Contains("telefonnummer"))).IsEqualTo(2);
		await Assert.That(result.Warnings.Count(w => w.Message.Contains("postnummer"))).IsEqualTo(2);
		var parents = await GetParentsAsync();
		// A bad cell doesn't wipe the number we already have.
		await Assert.That(parents.Single(p => p.Name == "Mette Hansen").Phone).IsEqualTo("+4512345678");
		var jens = parents.Single(p => p.Name == "Jens Hansen");
		await Assert.That(jens.Phone).IsNull();
		await Assert.That(jens.PostalCode).IsNull();
	}

	[Test]
	public async Task Staff_ImportingSameSheetTwice_ChangesNothing()
	{
		ImportsController.ImportStaffRow[] rows =
		[
			new("Karen Pædagog", "karen@skole.dk", "+45 87 65 43 21", "Pædagog", "nej"),
			new("Ole Lærer", null, null, "lærer", "ja"),
		];
		await ImportStaffAsync(rows);
		var before = await GetStaffAsync();

		var second = await ImportStaffAsync(rows);

		await Assert.That(second.StaffCreated).IsEqualTo(0);
		await Assert.That(second.StaffUpdated).IsEqualTo(2);
		await Assert.That(await GetStaffAsync()).IsEquivalentTo(before);
	}

	[Test]
	public async Task Staff_NameWithoutEmail_MatchingTwoPeople_IsSkippedWithWarning()
	{
		await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId, "Mette Hansen");
		await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId, "Mette Hansen");

		var result = await ImportStaffAsync(new ImportsController.ImportStaffRow("mette hansen", null, "87654321", null, null));

		await Assert.That(result.StaffSkipped).IsEqualTo(1);
		await Assert.That(result.Warnings.Single().Message).Contains("matcher flere medarbejdere");
		await Assert.That((await GetStaffAsync()).Any(s => s.Phone is not null)).IsFalse();
	}

	[Test]
	public async Task Staff_KnownNameWithNewEmail_CreatesNewPersonAndLeavesTheOtherAlone()
	{
		await ImportStaffAsync(new ImportsController.ImportStaffRow("Mette Hansen", "mette1@skole.dk", "11111111", "Pædagog", null));

		var result = await ImportStaffAsync(new ImportsController.ImportStaffRow("Mette Hansen", "mette2@skole.dk", "22222222", "Lærer", null));

		await Assert.That(result.StaffCreated).IsEqualTo(1);
		var staff = await GetStaffAsync();
		var first = staff.Single(s => s.Email == "mette1@skole.dk");
		await Assert.That(first.Phone).IsEqualTo("11111111");
		await Assert.That(first.Role).IsEqualTo(StaffRole.Aide);
		await Assert.That(staff.Single(s => s.Email == "mette2@skole.dk").Phone).IsEqualTo("22222222");
	}

	[Test]
	public async Task Staff_BadPhoneWarns_AndEmptyCellsLeaveAnExistingPersonAsTheyWere()
	{
		await ImportStaffAsync(new ImportsController.ImportStaffRow("Karen Pædagog", "karen@skole.dk", "87654321", "Pædagog", "ja"));

		var result = await ImportStaffAsync(
			new ImportsController.ImportStaffRow(null, "karen@skole.dk", "8765", null, null),
			new ImportsController.ImportStaffRow("Ole Lærer", "ole@skole.dk", "ukendt", null, null));

		await Assert.That(result.Warnings.Select(w => w.Row)).IsEquivalentTo([1, 2]);
		await Assert.That(result.Warnings.All(w => w.Message.Contains("telefonnummer"))).IsTrue();
		var staff = await GetStaffAsync();
		var karen = staff.Single(s => s.Email == "karen@skole.dk");
		await Assert.That(karen.Name).IsEqualTo("Karen Pædagog");
		await Assert.That(karen.Phone).IsEqualTo("87654321");
		await Assert.That(karen.Role).IsEqualTo(StaffRole.Aide);
		await Assert.That(karen.IsAdmin).IsTrue();
		await Assert.That(staff.Single(s => s.Email == "ole@skole.dk").Phone).IsNull();
	}

	[Test]
	public async Task Onboarding_ShowsStepsAsDoneRightAfterImport()
	{
		// Loads the checklist into the cache first; without a refresh the import wouldn't show.
		var before = await GetOnboardingAsync();
		await Assert.That((before.StaffCount, before.ClassCount, before.RoomCount)).IsEqualTo((1, 0, 0));

		await ImportStaffAsync(new ImportsController.ImportStaffRow("Ole Lærer", null, null, null, null));
		await Assert.That((await GetOnboardingAsync()).StaffCount).IsEqualTo(2);

		await ImportClassesAsync(new ImportsController.ImportClassRow("5.a", null, "5"));
		await Assert.That((await GetOnboardingAsync()).ClassCount).IsEqualTo(1);

		(await _adminClient.PostAsJsonAsync("/api/v1/imports/rooms",
			new ImportsController.ImportRoomsRequest([new ImportsController.ImportRoomRow("Musiklokale", null, null)]))).EnsureSuccessStatusCode();
		await Assert.That((await GetOnboardingAsync()).RoomCount).IsEqualTo(1);

		await ImportStudentsAsync(new ImportsController.ImportStudentRow("6.a", "Emma Hansen", null, null));
		await Assert.That((await GetOnboardingAsync()).ClassCount).IsEqualTo(2);
	}

	[Test]
	public async Task BoardMembers_CreatesThenUpdatesByEmail_AndDoesNotTouchAnotherSchool()
	{
		var otherTenantId = Guid.NewGuid();
		await TestDataBuilder.CreateSchoolAsync(_factory.Services, otherTenantId, "Anden Skole");
		await TestDataBuilder.CreateTrialSubscriptionAsync(_factory.Services, otherTenantId);
		await ImportBoardMembersAsync(_adminClient, new ImportsController.ImportBoardMemberRow("Bente Bestyrelse", "Bente@Skole.dk", "ja"));

		var second = await ImportBoardMembersAsync(_adminClient,
			new ImportsController.ImportBoardMemberRow("Bente Nielsen", "bente@skole.dk", null),
			new ImportsController.ImportBoardMemberRow("Uden Mail", "ikke-en-mail", null));
		var other = await ImportBoardMembersAsync(CreateClient(otherTenantId, TestDataBuilder.DefaultSubject),
			new ImportsController.ImportBoardMemberRow("En Anden", "bente@skole.dk", "nej"));

		await Assert.That((second.BoardMembersCreated, second.BoardMembersUpdated, second.BoardMembersSkipped)).IsEqualTo((0, 1, 1));
		await Assert.That(other.BoardMembersCreated).IsEqualTo(1);
		var members = await _adminClient.GetFromJsonAsync<List<BoardMembersController.BoardMemberDto>>("/api/v1/board-members");
		var bente = members!.Single();
		await Assert.That(bente.Name).IsEqualTo("Bente Nielsen");
		await Assert.That(bente.CanAccessTeacherData).IsTrue();
		// Lower case is how an invitation finds the member again instead of adding a second one.
		await Assert.That(bente.Email).IsEqualTo("bente@skole.dk");
	}

	[Test]
	public async Task Rooms_NameThatExistsTwice_IsSkippedWithWarning()
	{
		await TestDataBuilder.CreateRoomAsync(_factory.Services, _tenantId, "Musiklokale");
		await TestDataBuilder.CreateRoomAsync(_factory.Services, _tenantId, "Musiklokale");

		var response = await _adminClient.PostAsJsonAsync("/api/v1/imports/rooms",
			new ImportsController.ImportRoomsRequest([new ImportsController.ImportRoomRow("musiklokale", null, "30")]));
		var result = await response.Content.ReadFromJsonAsync<ImportsController.ImportRoomsResponse>(JsonOpts);

		await Assert.That((result!.RoomsCreated, result.RoomsUpdated, result.RoomsSkipped)).IsEqualTo((0, 0, 1));
		await Assert.That(result.Warnings.Single().Message).Contains("findes flere gange");
	}

	[Test]
	public async Task Rooms_UpdatesExistingByNameAndWarnsOnBadCapacity()
	{
		await TestDataBuilder.CreateRoomAsync(_factory.Services, _tenantId, "Fysiklokale");

		var response = await _adminClient.PostAsJsonAsync("/api/v1/imports/rooms",
			new ImportsController.ImportRoomsRequest(
			[
				new ImportsController.ImportRoomRow("fysiklokale", "Med stinkskab", "24"),
				new ImportsController.ImportRoomRow("Gymnastiksal", null, "mange"),
				new ImportsController.ImportRoomRow(" ", null, null),
			]));
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var result = await response.Content.ReadFromJsonAsync<ImportsController.ImportRoomsResponse>(JsonOpts);

		await Assert.That(result!.RoomsCreated).IsEqualTo(1);
		await Assert.That(result.RoomsUpdated).IsEqualTo(1);
		await Assert.That(result.RoomsSkipped).IsEqualTo(1);
		await Assert.That(result.Warnings.Single().Row).IsEqualTo(2);

		var rooms = await _adminClient.GetFromJsonAsync<List<RoomsController.RoomDto>>("/api/v1/rooms");
		var fysik = rooms!.Single(r => r.Name == "Fysiklokale");
		await Assert.That(fysik.Capacity).IsEqualTo(24);
		await Assert.That(fysik.Description).IsEqualTo("Med stinkskab");
		await Assert.That(rooms!.Single(r => r.Name == "Gymnastiksal").Capacity).IsNull();
	}

	[Test]
	public async Task Classes_CreatesThenUpdatesGradeLevel()
	{
		var first = await ImportClassesAsync(new ImportsController.ImportClassRow("5.a", null, "5"));
		await Assert.That(first.ClassesCreated).IsEqualTo(1);

		var second = await ImportClassesAsync(
			new ImportsController.ImportClassRow("5.A", "Klasselærer: Ole", "6"),
			new ImportsController.ImportClassRow("6.a", null, "11"));

		await Assert.That(second.ClassesUpdated).IsEqualTo(1);
		await Assert.That(second.ClassesCreated).IsEqualTo(1);
		await Assert.That(second.Warnings.Single().Row).IsEqualTo(2);

		var classes = await _adminClient.GetFromJsonAsync<List<ClassesController.ClassDto>>("/api/v1/classes");
		var fifth = classes!.Single(c => c.Name == "5.a");
		await Assert.That(fifth.GradeLevel).IsEqualTo(6);
		await Assert.That(fifth.Description).IsEqualTo("Klasselærer: Ole");
		await Assert.That(classes!.Single(c => c.Name == "6.a").GradeLevel).IsNull();
	}

	[Test]
	public async Task NonAdminStaff_GetsForbidden()
	{
		await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId, keycloakSubject: "import-non-admin");
		var staffClient = CreateClient(_tenantId, "import-non-admin");

		var response = await staffClient.PostAsJsonAsync("/api/v1/imports/rooms",
			new ImportsController.ImportRoomsRequest([new ImportsController.ImportRoomRow("Musiklokale", null, null)]));

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
		var rooms = await _adminClient.GetFromJsonAsync<List<RoomsController.RoomDto>>("/api/v1/rooms");
		await Assert.That(rooms!.Count).IsEqualTo(0);
	}

	private async Task<ImportsController.ImportStudentsAndParentsResponse> ImportStudentsAsync(
		params ImportsController.ImportStudentRow[] rows)
	{
		var response = await _adminClient.PostAsJsonAsync("/api/v1/imports/students-and-parents",
			new ImportsController.ImportStudentsAndParentsRequest(rows));
		response.EnsureSuccessStatusCode();
		return (await response.Content.ReadFromJsonAsync<ImportsController.ImportStudentsAndParentsResponse>(JsonOpts))!;
	}

	private async Task<ImportsController.ImportStaffResponse> ImportStaffAsync(params ImportsController.ImportStaffRow[] rows)
	{
		var response = await _adminClient.PostAsJsonAsync("/api/v1/imports/staff", new ImportsController.ImportStaffRequest(rows));
		response.EnsureSuccessStatusCode();
		return (await response.Content.ReadFromJsonAsync<ImportsController.ImportStaffResponse>(JsonOpts))!;
	}

	private async Task<ImportsController.ImportClassesResponse> ImportClassesAsync(params ImportsController.ImportClassRow[] rows)
	{
		var response = await _adminClient.PostAsJsonAsync("/api/v1/imports/classes", new ImportsController.ImportClassesRequest(rows));
		response.EnsureSuccessStatusCode();
		return (await response.Content.ReadFromJsonAsync<ImportsController.ImportClassesResponse>(JsonOpts))!;
	}

	private static async Task<ImportsController.ImportBoardMembersResponse> ImportBoardMembersAsync(
		HttpClient client, params ImportsController.ImportBoardMemberRow[] rows)
	{
		var response = await client.PostAsJsonAsync("/api/v1/imports/board-members", new ImportsController.ImportBoardMembersRequest(rows));
		response.EnsureSuccessStatusCode();
		return (await response.Content.ReadFromJsonAsync<ImportsController.ImportBoardMembersResponse>(JsonOpts))!;
	}

	private async Task<List<ParentsController.ParentSummaryDto>> GetParentsAsync() =>
		(await _adminClient.GetFromJsonAsync<List<ParentsController.ParentSummaryDto>>("/api/v1/parents"))!;

	private async Task<SchoolsController.OnboardingStatusDto> GetOnboardingAsync() =>
		(await _adminClient.GetFromJsonAsync<SchoolsController.OnboardingStatusDto>("/api/v1/schools/onboarding-status"))!;

	private async Task<List<StaffController.StaffDto>> GetStaffAsync() =>
		(await _adminClient.GetFromJsonAsync<List<StaffController.StaffDto>>("/api/v1/staff", JsonOpts))!;

	private HttpClient CreateClient(Guid tenantId, string subject)
	{
		var client = _factory.CreateClient();
		client.DefaultRequestHeaders.Add("X-Test-TenantId", tenantId.ToString());
		client.DefaultRequestHeaders.Add("X-Test-Subject", subject);
		return client;
	}
}
