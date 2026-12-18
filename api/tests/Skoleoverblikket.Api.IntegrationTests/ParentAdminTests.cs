using System.Net;
using System.Net.Http.Json;
using Skoleoverblikket.Api.Controllers;
using Skoleoverblikket.Api.IntegrationTests.Infrastructure;

namespace Skoleoverblikket.Api.IntegrationTests;

/// <summary>
/// The admin's parent register at /api/v1/parents: linking and unlinking children,
/// editing a parent's contact details and address protection, and the co-parent on the detail view.
/// Inviting is covered by <see cref="ParentInvitationTests"/>; the parent's own contact edit by <see cref="ParentModuleTests"/>.
/// </summary>
[ClassDataSource<ApiFactory>(Shared = SharedType.PerTestSession)]
public sealed class ParentAdminTests(ApiFactory factory)
{
	private readonly ApiFactory _factory = factory;
	private readonly Guid _tenantId = Guid.NewGuid();
	private HttpClient _admin = null!;

	[Before(Test)]
	public async Task SetUp()
	{
		await TestDataBuilder.CreateSchoolAsync(_factory.Services, _tenantId);
		_admin = AdminClient(_tenantId);
	}

	[After(Test)]
	public void TearDown() => _admin.Dispose();

	[Test]
	public async Task LinkStudent_ShowsChildWithClassOnParent_AndRejectsDuplicateLink()
	{
		var student = await CreateStudentAsync(_admin, "Lars Larsen", "3.a");
		var parent = await TestDataBuilder.CreateParentAsync(_factory.Services, _tenantId, "link-parent", "Bente Larsen");

		var link = await _admin.PostAsync($"/api/v1/parents/{parent.Id}/students/{student.Id}", null);
		await Assert.That(link.StatusCode).IsEqualTo(HttpStatusCode.NoContent);

		var dto = await GetParentAsync(parent.Id);
		await Assert.That(dto.Students.Count).IsEqualTo(1);
		await Assert.That(dto.Students[0].Id).IsEqualTo(student.Id);
		await Assert.That(dto.Students[0].ClassName).IsEqualTo("3.a");

		var list = await _admin.GetFromJsonAsync<List<ParentsController.ParentSummaryDto>>("/api/v1/parents");
		await Assert.That(list!.Single(p => p.Id == parent.Id).Students.Select(s => s.Id)).Contains(student.Id);

		var again = await _admin.PostAsync($"/api/v1/parents/{parent.Id}/students/{student.Id}", null);
		await Assert.That(again.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
	}

	[Test]
	public async Task LinkStudent_Returns404_ForStudentAtAnotherSchool()
	{
		var otherTenant = Guid.NewGuid();
		await TestDataBuilder.CreateSchoolAsync(_factory.Services, otherTenant, adminSubject: "other-school-admin");
		using var otherAdmin = AdminClient(otherTenant, "other-school-admin");
		var foreignStudent = await CreateStudentAsync(otherAdmin, "Fremmed Elev", "5.b");
		var parent = await TestDataBuilder.CreateParentAsync(_factory.Services, _tenantId, "isolation-parent");

		var link = await _admin.PostAsync($"/api/v1/parents/{parent.Id}/students/{foreignStudent.Id}", null);

		await Assert.That(link.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
		await Assert.That((await GetParentAsync(parent.Id)).Students).IsEmpty();
	}

	[Test]
	public async Task UnlinkStudent_RemovesChild_AndReturns404WhenNotLinked()
	{
		var student = await CreateStudentAsync(_admin, "Mia Hansen", "1.a");
		var parent = await TestDataBuilder.CreateParentAsync(_factory.Services, _tenantId, "unlink-parent");
		(await _admin.PostAsync($"/api/v1/parents/{parent.Id}/students/{student.Id}", null)).EnsureSuccessStatusCode();

		var unlink = await _admin.DeleteAsync($"/api/v1/parents/{parent.Id}/students/{student.Id}");
		await Assert.That(unlink.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
		await Assert.That((await GetParentAsync(parent.Id)).Students).IsEmpty();

		var stillEnrolled = await _admin.GetAsync($"/api/v1/students/{student.Id}");
		await Assert.That(stillEnrolled.StatusCode).IsEqualTo(HttpStatusCode.OK);

		var again = await _admin.DeleteAsync($"/api/v1/parents/{parent.Id}/students/{student.Id}");
		await Assert.That(again.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task GetById_ShowsCoParent_WhenTwoParentsShareAChild()
	{
		var student = await CreateStudentAsync(_admin, "Emil Jensen", "2.a");
		var mother = await TestDataBuilder.CreateParentAsync(_factory.Services, _tenantId, "co-mother", "Anne Jensen");
		var father = await TestDataBuilder.CreateParentAsync(_factory.Services, _tenantId, "co-father", "Peter Jensen");
		var unrelated = await TestDataBuilder.CreateParentAsync(_factory.Services, _tenantId, "co-other", "Aase Andersen");
		(await _admin.PostAsync($"/api/v1/parents/{mother.Id}/students/{student.Id}", null)).EnsureSuccessStatusCode();
		(await _admin.PostAsync($"/api/v1/parents/{father.Id}/students/{student.Id}", null)).EnsureSuccessStatusCode();

		var dto = await GetParentAsync(mother.Id);
		await Assert.That(dto.CoParent).IsNotNull();
		await Assert.That(dto.CoParent!.Id).IsEqualTo(father.Id);
		await Assert.That(dto.CoParent.Name).IsEqualTo("Peter Jensen");

		await Assert.That((await GetParentAsync(unrelated.Id)).CoParent).IsNull();
	}

	[Test]
	public async Task GetById_Returns404_ForUnknownParent()
	{
		var response = await _admin.GetAsync($"/api/v1/parents/{Guid.NewGuid()}");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task UpdateContact_SavesTrimmedNameAndNormalizedPhone()
	{
		var parent = await TestDataBuilder.CreateParentAsync(_factory.Services, _tenantId, "contact-parent");

		var response = await _admin.PatchAsJsonAsync($"/api/v1/parents/{parent.Id}/contact",
			new ParentsController.UpdateParentContactRequest("  Karen Nielsen  ", "+45 12 34 56 78", "Skolevej 1", "8000", "Aarhus"));

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
		var dto = await GetParentAsync(parent.Id);
		await Assert.That(dto.Name).IsEqualTo("Karen Nielsen");
		await Assert.That(dto.Phone).IsEqualTo("+4512345678");
		await Assert.That(dto.Address).IsEqualTo("Skolevej 1");
		await Assert.That(dto.PostalCode).IsEqualTo("8000");
		await Assert.That(dto.City).IsEqualTo("Aarhus");
	}

	[Test]
	public async Task UpdateContact_Returns400AndKeepsData_WhenPhoneIsInvalid()
	{
		var parent = await TestDataBuilder.CreateParentAsync(_factory.Services, _tenantId, "bad-phone-parent", "Karen Forælder");

		var response = await _admin.PatchAsJsonAsync($"/api/v1/parents/{parent.Id}/contact",
			new ParentsController.UpdateParentContactRequest("Nyt Navn", "1234", null, null, null));

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
		await Assert.That((await GetParentAsync(parent.Id)).Name).IsEqualTo("Karen Forælder");
	}

	[Test]
	public async Task UpdateContact_Returns404_ForUnknownParent()
	{
		var response = await _admin.PatchAsJsonAsync($"/api/v1/parents/{Guid.NewGuid()}/contact",
			new ParentsController.UpdateParentContactRequest("Karen", null, null, null, null));

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task SetAdresseBeskyttelse_TurnsProtectionOnAndOff()
	{
		var parent = await TestDataBuilder.CreateParentAsync(_factory.Services, _tenantId, "protected-parent");

		var on = await _admin.PatchAsJsonAsync($"/api/v1/parents/{parent.Id}/adresse-beskyttelse",
			new ParentsController.AdresseBeskyttelseRequest(true));
		await Assert.That(on.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
		await Assert.That((await GetParentAsync(parent.Id)).AdresseBeskyttet).IsTrue();

		var off = await _admin.PatchAsJsonAsync($"/api/v1/parents/{parent.Id}/adresse-beskyttelse",
			new ParentsController.AdresseBeskyttelseRequest(false));
		await Assert.That(off.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
		await Assert.That((await GetParentAsync(parent.Id)).AdresseBeskyttet).IsFalse();
	}

	private HttpClient AdminClient(Guid tenantId, string subject = TestDataBuilder.DefaultSubject)
	{
		var client = _factory.CreateClient();
		client.DefaultRequestHeaders.Add("X-Test-TenantId", tenantId.ToString());
		client.DefaultRequestHeaders.Add("X-Test-Subject", subject);
		return client;
	}

	private async Task<ParentsController.ParentDto> GetParentAsync(Guid id) =>
		(await _admin.GetFromJsonAsync<ParentsController.ParentDto>($"/api/v1/parents/{id}"))!;

	private static async Task<StudentsController.StudentDto> CreateStudentAsync(HttpClient admin, string name, string className)
	{
		var classResponse = await admin.PostAsJsonAsync("/api/v1/classes", new ClassesController.UpsertClassRequest(className, null, null));
		classResponse.EnsureSuccessStatusCode();
		var klasse = (await classResponse.Content.ReadFromJsonAsync<ClassesController.ClassDto>())!;

		var studentResponse = await admin.PostAsJsonAsync("/api/v1/students",
			new StudentsController.UpsertStudentRequest(name, klasse.Id, IsEnrolledInSfo: false));
		studentResponse.EnsureSuccessStatusCode();
		return (await studentResponse.Content.ReadFromJsonAsync<StudentsController.StudentDto>())!;
	}
}
