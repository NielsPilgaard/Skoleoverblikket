using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Skoleoverblikket.Api.Controllers;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.IntegrationTests.Infrastructure;
using Skoleoverblikket.Api.Models;

namespace Skoleoverblikket.Api.IntegrationTests;

/// <summary>
/// Integration tests for ContactDirectoryController.
/// Covers the ShareContactInfo consent filtering rules:
///   - Admin sees all parents regardless of ShareContactInfo.
///   - Staff (non-admin, non-parent) sees only parents with ShareContactInfo=true.
///   - Parent sees only co-class parents with ShareContactInfo=true.
///   - Parent with no co-class parents that have consent gets an empty list.
/// </summary>
[ClassDataSource<ApiFactory>(Shared = SharedType.PerTestSession)]
public sealed class ContactDirectoryTests(ApiFactory factory)
{
	private readonly ApiFactory _factory = factory;
	private readonly Guid _tenantId = Guid.NewGuid();
	private HttpClient _adminClient = null!;

	[Before(Test)]
	public async Task SetUp()
	{
		await TestDataBuilder.CreateSchoolAsync(_factory.Services, _tenantId, adminSubject: "kontakt-admin-subject");
		_adminClient = _factory.CreateClient();
		_adminClient.DefaultRequestHeaders.Add("X-Test-TenantId", _tenantId.ToString());
		_adminClient.DefaultRequestHeaders.Add("X-Test-Subject", "kontakt-admin-subject");
	}

	// ── Private helpers ───────────────────────────────────────────────────────────

	private async Task<HttpClient> CreateStaffClientAsync(string subject)
	{
		await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId, "Thomas Lærer", keycloakSubject: subject);
		var client = _factory.CreateClient();
		client.DefaultRequestHeaders.Add("X-Test-TenantId", _tenantId.ToString());
		client.DefaultRequestHeaders.Add("X-Test-Subject", subject);
		return client;
	}

	private HttpClient CreateParentClient(string subject)
	{
		var client = _factory.CreateClient();
		client.DefaultRequestHeaders.Add("X-Test-TenantId", _tenantId.ToString());
		client.DefaultRequestHeaders.Add("X-Test-Subject", subject);
		return client;
	}

	/// <summary>
	/// Creates a Parent with a Student linked to the given class.
	/// </summary>
	private async Task<Parent> CreateParentWithStudentAsync(
		string subject,
		Guid classId,
		bool shareContactInfo,
		string name)
	{
		var student = await TestDataBuilder.CreateStudentAsync(_factory.Services, _tenantId, classId, $"{name} Junior");
		return await TestDataBuilder.CreateParentAsync(
			_factory.Services, _tenantId, subject, name, $"{subject}@test.dk", shareContactInfo, student.Id);
	}

	/// <summary>
	/// Creates a Parent without any linked students.
	/// </summary>
	private Task<Parent> CreateParentAsync(
		string subject,
		bool shareContactInfo,
		string name) =>
		TestDataBuilder.CreateParentAsync(_factory.Services, _tenantId, subject, name, $"{subject}@test.dk", shareContactInfo);

	// ── Tests ─────────────────────────────────────────────────────────────────────

	[Test]
	public async Task GetDirectory_Admin_SeesAllParents()
	{
		// Arrange: one parent with consent, one without
		var (klass, _) = await TestDataBuilder.CreateClassWithSchemaAsync(
			_factory.Services, _tenantId, "admin-sees-all-1a");

		var consentingParent = await CreateParentWithStudentAsync(
			"admin-test-consenting-parent", klass.Id, shareContactInfo: true, "Annette Ja");
		var nonConsentingParent = await CreateParentWithStudentAsync(
			"admin-test-nonconsenting-parent", klass.Id, shareContactInfo: false, "Boris Nej");

		// Act
		var response = await _adminClient.GetAsync("/api/v1/contact-directory");

		// Assert: admin sees both
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var list = await response.Content.ReadFromJsonAsync<List<ContactDirectoryController.ContactDirectoryParentDto>>();
		await Assert.That(list).IsNotNull();
		await Assert.That(list!.Any(p => p.Id == consentingParent.Id)).IsTrue();
		await Assert.That(list.Any(p => p.Id == nonConsentingParent.Id)).IsTrue();
	}

	[Test]
	public async Task GetDirectory_Staff_SeesOnlyConsentingParents()
	{
		// Arrange: one parent with consent, one without
		var (klass, _) = await TestDataBuilder.CreateClassWithSchemaAsync(
			_factory.Services, _tenantId, "staff-consent-filter-2a");

		var consentingParent = await CreateParentWithStudentAsync(
			"staff-test-consenting-parent", klass.Id, shareContactInfo: true, "Charlotte Ja");
		var nonConsentingParent = await CreateParentWithStudentAsync(
			"staff-test-nonconsenting-parent", klass.Id, shareContactInfo: false, "Dennis Nej");

		// Act
		using var staffClient = await CreateStaffClientAsync("staff-test-caller");
		var response = await staffClient.GetAsync("/api/v1/contact-directory");

		// Assert: staff sees only the consenting parent
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var list = await response.Content.ReadFromJsonAsync<List<ContactDirectoryController.ContactDirectoryParentDto>>();
		await Assert.That(list).IsNotNull();
		await Assert.That(list!.Any(p => p.Id == consentingParent.Id)).IsTrue();
		await Assert.That(list.Any(p => p.Id == nonConsentingParent.Id)).IsFalse();
	}

	[Test]
	public async Task GetDirectory_Parent_SeesOnlyCoClassConsentingParents()
	{
		// Arrange:
		//   - requesting parent + student in class A
		//   - co-class parent with consent in class A  → should appear
		//   - co-class parent without consent in class A → should NOT appear
		//   - parent in a different class with consent → should NOT appear
		var (classA, _) = await TestDataBuilder.CreateClassWithSchemaAsync(
			_factory.Services, _tenantId, "parent-coclass-3a");
		var (classB, _) = await TestDataBuilder.CreateClassWithSchemaAsync(
			_factory.Services, _tenantId, "parent-coclass-3b");

		// The requesting parent is in class A
		await CreateParentWithStudentAsync(
			"parent-coclass-requester", classA.Id, shareContactInfo: true, "Eva Requester");

		// Co-class parent with consent — should be visible
		var coClassConsenting = await CreateParentWithStudentAsync(
			"parent-coclass-consenting", classA.Id, shareContactInfo: true, "Freja Ja");

		// Co-class parent without consent — should NOT be visible
		var coClassNonConsenting = await CreateParentWithStudentAsync(
			"parent-coclass-nonconsenting", classA.Id, shareContactInfo: false, "Georg Nej");

		// Parent in a different class with consent — should NOT be visible
		var differentClassParent = await CreateParentWithStudentAsync(
			"parent-coclass-otherclass", classB.Id, shareContactInfo: true, "Hanne Anden");

		// Act
		using var parentClient = CreateParentClient("parent-coclass-requester");
		var response = await parentClient.GetAsync("/api/v1/contact-directory");

		// Assert
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var list = await response.Content.ReadFromJsonAsync<List<ContactDirectoryController.ContactDirectoryParentDto>>();
		await Assert.That(list).IsNotNull();
		await Assert.That(list!.Any(p => p.Id == coClassConsenting.Id)).IsTrue();
		await Assert.That(list.Any(p => p.Id == coClassNonConsenting.Id)).IsFalse();
		await Assert.That(list.Any(p => p.Id == differentClassParent.Id)).IsFalse();
	}

	[Test]
	public async Task GetDirectory_Parent_NoCoClassParentsWithConsent_ReturnsEmpty()
	{
		// Arrange: requesting parent in class, one co-class parent but without consent
		var (klass, _) = await TestDataBuilder.CreateClassWithSchemaAsync(
			_factory.Services, _tenantId, "parent-empty-result-4a");

		await CreateParentWithStudentAsync(
			"parent-empty-requester", klass.Id, shareContactInfo: false, "Ida Requester");
		await CreateParentWithStudentAsync(
			"parent-empty-coclass-noconsent", klass.Id, shareContactInfo: false, "Jens Nej");

		// Act
		using var parentClient = CreateParentClient("parent-empty-requester");
		var response = await parentClient.GetAsync("/api/v1/contact-directory");

		// Assert: 200 with empty list — no co-class parents have consent
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var list = await response.Content.ReadFromJsonAsync<List<ContactDirectoryController.ContactDirectoryParentDto>>();
		await Assert.That(list).IsNotNull();
		await Assert.That(list!.Count).IsEqualTo(0);
	}

	[Test]
	public async Task GetDirectory_Parent_SeesOnlyCoClassChildrenOfAnotherParent()
	{
		// Arrange: a consenting parent has one child in the caller's class and one in another class
		var (classA, _) = await TestDataBuilder.CreateClassWithSchemaAsync(
			_factory.Services, _tenantId, "parent-children-5a");
		var (classB, _) = await TestDataBuilder.CreateClassWithSchemaAsync(
			_factory.Services, _tenantId, "parent-children-5b");

		await CreateParentWithStudentAsync(
			"parent-children-requester", classA.Id, shareContactInfo: false, "Karl Requester");

		var sharedChild = await TestDataBuilder.CreateStudentAsync(_factory.Services, _tenantId, classA.Id, "Lise Samme");
		var otherChild = await TestDataBuilder.CreateStudentAsync(_factory.Services, _tenantId, classB.Id, "Mads Anden");
		var contact = await TestDataBuilder.CreateParentAsync(
			_factory.Services, _tenantId, "parent-children-contact", "Lone To Børn", "parent-children-contact@test.dk",
			shareContactInfo: true, sharedChild.Id, otherChild.Id);

		// Act
		using var parentClient = CreateParentClient("parent-children-requester");
		var list = await parentClient.GetFromJsonAsync<List<ContactDirectoryController.ContactDirectoryParentDto>>("/api/v1/contact-directory");

		// Assert: only the child in the shared class is shown
		var entry = list!.Single(p => p.Id == contact.Id);
		await Assert.That(entry.Students.Select(s => s.Id)).IsEquivalentTo([sharedChild.Id]);
		await Assert.That(entry.StudentNames).IsEquivalentTo(["Lise Samme"]);
	}

	[Test]
	public async Task GetDirectory_AddressProtectedParent_HidesDetailsFromStaffButNotAdmin()
	{
		// Arrange
		var (klass, _) = await TestDataBuilder.CreateClassWithSchemaAsync(
			_factory.Services, _tenantId, "protected-6a");
		var parent = await CreateParentWithStudentAsync(
			"protected-parent", klass.Id, shareContactInfo: true, "Nina Beskyttet");
		var protect = await _adminClient.PatchAsJsonAsync(
			$"/api/v1/parents/{parent.Id}/adresse-beskyttelse",
			new ParentsController.AdresseBeskyttelseRequest(true));
		await Assert.That(protect.StatusCode).IsEqualTo(HttpStatusCode.NoContent);

		// Act
		using var staffClient = await CreateStaffClientAsync("protected-staff-caller");
		var staffList = await staffClient.GetFromJsonAsync<List<ContactDirectoryController.ContactDirectoryParentDto>>("/api/v1/contact-directory");
		var adminList = await _adminClient.GetFromJsonAsync<List<ContactDirectoryController.ContactDirectoryParentDto>>("/api/v1/contact-directory");

		// Assert: staff sees the name and child, not the email; admin sees the email
		var staffEntry = staffList!.Single(p => p.Id == parent.Id);
		await Assert.That(staffEntry.Email).IsNull();
		await Assert.That(staffEntry.StudentNames).IsEquivalentTo(["Nina Beskyttet Junior"]);
		var adminEntry = adminList!.Single(p => p.Id == parent.Id);
		await Assert.That(adminEntry.Email).IsEqualTo("protected-parent@test.dk");
	}
}
