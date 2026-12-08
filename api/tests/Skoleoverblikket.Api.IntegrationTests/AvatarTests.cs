using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Skoleoverblikket.Api.Controllers;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.IntegrationTests.Infrastructure;

namespace Skoleoverblikket.Api.IntegrationTests;

/// <summary>
/// Profile pictures for staff (/api/v1/staff/me/avatar) and parents (/api/v1/parents/me/avatar):
/// presign, storage PUT, confirm. Covers the allowed image types and size limit, and that a login can
/// only point its own avatar at an object under its own key, never at another person's picture.
/// </summary>
[ClassDataSource<ApiFactory>(Shared = SharedType.PerTestSession)]
public sealed class AvatarTests(ApiFactory factory)
{
	private const int Size = 16;
	private readonly Guid _tenantId = Guid.NewGuid();

	[Before(Test)]
	public async Task SetUp()
	{
		await TestDataBuilder.CreateSchoolAsync(factory.Services, _tenantId);
		await TestDataBuilder.CreateTrialSubscriptionAsync(factory.Services, _tenantId);
	}

	[Test]
	public async Task Staff_UploadsAvatar_AndItIsSavedOnTheirProfile()
	{
		var subject = $"avatar-staff-{_tenantId:N}";
		var staff = await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Thomas Lærer", keycloakSubject: subject);
		var client = Client(subject);

		var presign = await PresignAndUploadAsync(client, "/api/v1/staff/me/avatar/presign", "image/png");
		await Assert.That(presign.ObjectKey).IsEqualTo($"avatars/{_tenantId}/staff/{staff.Id}.png");

		var confirm = await client.PostAsJsonAsync("/api/v1/staff/me/avatar/confirm",
			new StaffMeController.AvatarConfirmRequest(presign.ObjectKey));
		await Assert.That(confirm.StatusCode).IsEqualTo(HttpStatusCode.NoContent);

		await Assert.That(await StaffAvatarUrlAsync(staff.Id)).Contains(presign.ObjectKey);
	}

	[Test]
	public async Task Staff_CannotUseAnotherStaffMembersAvatar()
	{
		var subject = $"avatar-staff-{_tenantId:N}";
		var staff = await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Thomas Lærer", keycloakSubject: subject);
		var colleague = await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Birgitte Pædagog");
		var client = Client(subject);

		var response = await client.PostAsJsonAsync("/api/v1/staff/me/avatar/confirm",
			new StaffMeController.AvatarConfirmRequest($"avatars/{_tenantId}/staff/{colleague.Id}.png"));

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
		await Assert.That(await StaffAvatarUrlAsync(staff.Id)).IsNull();
	}

	[Test]
	[Arguments("image/gif", Size)]
	[Arguments("application/pdf", Size)]
	[Arguments("image/png", 0)]
	[Arguments("image/jpeg", 5 * 1024 * 1024 + 1)]
	public async Task Staff_Presign_RejectsWrongTypeOrSize(string contentType, long fileSizeBytes)
	{
		var subject = $"avatar-staff-{_tenantId:N}";
		await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Thomas Lærer", keycloakSubject: subject);

		var response = await Client(subject).PostAsJsonAsync("/api/v1/staff/me/avatar/presign",
			new StaffMeController.AvatarPresignRequest(contentType, fileSizeBytes));

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
	}

	[Test]
	public async Task Parent_UploadsAvatar_AndSeesItOnTheirProfile()
	{
		var subject = $"avatar-parent-{_tenantId:N}";
		var parent = await TestDataBuilder.CreateParentAsync(factory.Services, _tenantId, subject);
		var client = Client(subject);

		var presign = await PresignAndUploadAsync(client, "/api/v1/parents/me/avatar/presign", "image/jpeg");
		await Assert.That(presign.ObjectKey).IsEqualTo($"avatars/{_tenantId}/parents/{parent.Id}.jpg");

		var confirm = await client.PostAsJsonAsync("/api/v1/parents/me/avatar/confirm",
			new ParentMeController.AvatarConfirmRequest(presign.ObjectKey));
		await Assert.That(confirm.StatusCode).IsEqualTo(HttpStatusCode.NoContent);

		var me = await client.GetFromJsonAsync<ParentMeController.ParentMeDto>("/api/v1/parents/me");
		await Assert.That(me!.AvatarUrl).Contains(presign.ObjectKey);
	}

	[Test]
	public async Task Parent_CannotUseAnotherParentsAvatar()
	{
		var subject = $"avatar-parent-{_tenantId:N}";
		await TestDataBuilder.CreateParentAsync(factory.Services, _tenantId, subject);
		var other = await TestDataBuilder.CreateParentAsync(factory.Services, _tenantId, $"avatar-other-{_tenantId:N}", "Bente Larsen");
		var client = Client(subject);

		var response = await client.PostAsJsonAsync("/api/v1/parents/me/avatar/confirm",
			new ParentMeController.AvatarConfirmRequest($"avatars/{_tenantId}/parents/{other.Id}.jpg"));
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);

		var me = await client.GetFromJsonAsync<ParentMeController.ParentMeDto>("/api/v1/parents/me");
		await Assert.That(me!.AvatarUrl).IsNull();
	}

	[Test]
	[Arguments("image/gif", Size)]
	[Arguments("image/webp", 0)]
	[Arguments("image/png", 5 * 1024 * 1024 + 1)]
	public async Task Parent_Presign_RejectsWrongTypeOrSize(string contentType, long fileSizeBytes)
	{
		var subject = $"avatar-parent-{_tenantId:N}";
		await TestDataBuilder.CreateParentAsync(factory.Services, _tenantId, subject);

		var response = await Client(subject).PostAsJsonAsync("/api/v1/parents/me/avatar/presign",
			new ParentMeController.AvatarPresignRequest(contentType, fileSizeBytes));

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
	}

	private HttpClient Client(string subject)
	{
		var client = factory.CreateClient();
		client.DefaultRequestHeaders.Add("X-Test-TenantId", _tenantId.ToString());
		client.DefaultRequestHeaders.Add("X-Test-Subject", subject);
		return client;
	}

	/// <summary>Presigns an avatar and PUTs it to storage the way the browser does.</summary>
	private static async Task<StaffMeController.AvatarPresignResponse> PresignAndUploadAsync(
		HttpClient client, string presignUrl, string contentType)
	{
		var response = await client.PostAsJsonAsync(presignUrl, new { contentType, fileSizeBytes = Size });
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var presign = (await response.Content.ReadFromJsonAsync<StaffMeController.AvatarPresignResponse>())!;

		using var storage = new HttpClient();
		var content = new ByteArrayContent(new byte[Size]);
		content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
		await Assert.That((await storage.PutAsync(presign.UploadUrl, content)).StatusCode).IsEqualTo(HttpStatusCode.OK);
		return presign;
	}

	private async Task<string?> StaffAvatarUrlAsync(Guid staffId)
	{
		// No HTTP request here, so no tenant context; filter on the id instead.
		using var scope = factory.Services.CreateScope();
		var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
		return await db.Staff.IgnoreQueryFilters().AsNoTracking()
			.Where(s => s.Id == staffId).Select(s => s.AvatarUrl).SingleAsync();
	}
}
