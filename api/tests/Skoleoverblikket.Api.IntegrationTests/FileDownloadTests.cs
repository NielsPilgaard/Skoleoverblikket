using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Skoleoverblikket.Api.Controllers;
using Skoleoverblikket.Api.IntegrationTests.Infrastructure;

namespace Skoleoverblikket.Api.IntegrationTests;

/// <summary>
/// The bucket is private, so the URL a file list returns must be a signed, expiring link the
/// browser can open (preview, download) without the API's login. A plain bucket URL fails there.
/// </summary>
[ClassDataSource<ApiFactory>(Shared = SharedType.PerTestSession)]
public sealed class FileDownloadTests(ApiFactory factory)
{
	private static readonly JsonSerializerOptions JsonOpts = new()
	{
		Converters = { new JsonStringEnumConverter() },
		PropertyNameCaseInsensitive = true,
	};

	private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 0xFF, 0xD9];

	private readonly Guid _tenantId = Guid.NewGuid();
	private HttpClient _admin = null!;

	[Before(Test)]
	public async Task SetUp()
	{
		await TestDataBuilder.CreateSchoolAsync(factory.Services, _tenantId);
		await TestDataBuilder.CreateTrialSubscriptionAsync(factory.Services, _tenantId);
		_admin = factory.CreateClient();
		_admin.DefaultRequestHeaders.Add("X-Test-TenantId", _tenantId.ToString());
	}

	[Test]
	public async Task StaffFile_ListedUrl_DownloadsTheImage()
	{
		var presignResponse = await _admin.PostAsJsonAsync("/api/v1/files/presign",
			new FilesController.PresignRequest("Klassefoto.JPG", Jpeg.Length, null, null));
		await Assert.That(presignResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var presign = (await presignResponse.Content.ReadFromJsonAsync<FilesController.PresignResponse>(JsonOpts))!;
		await PutAsync(presign.UploadUrl, presign.ContentType);

		var confirm = await _admin.PostAsJsonAsync("/api/v1/files/confirm", new FilesController.ConfirmRequest(presign.ConfirmToken));
		await Assert.That(confirm.StatusCode).IsEqualTo(HttpStatusCode.Created);

		var list = (await _admin.GetFromJsonAsync<FilesController.FilesResponseDto>("/api/v1/files", JsonOpts))!;
		var file = list.Files.Single(f => f.Id == presign.FileId);
		await Assert.That(file.ContentType).IsEqualTo("image/jpeg");
		await AssertDownloadsAsync(file.Url);
	}

	[Test]
	public async Task BoardFile_ListedUrl_DownloadsTheImage()
	{
		var presignResponse = await _admin.PostAsJsonAsync("/api/v1/board-files/presign",
			new BoardFilesController.PresignRequest("bestyrelse.jpg", Jpeg.Length, null));
		await Assert.That(presignResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var presign = (await presignResponse.Content.ReadFromJsonAsync<BoardFilesController.PresignResponse>(JsonOpts))!;
		await PutAsync(presign.UploadUrl, presign.ContentType);

		var confirm = await _admin.PostAsJsonAsync("/api/v1/board-files/confirm", new BoardFilesController.ConfirmRequest(presign.ConfirmToken));
		await Assert.That(confirm.StatusCode).IsEqualTo(HttpStatusCode.Created);

		var list = (await _admin.GetFromJsonAsync<BoardFilesController.BoardFilesResponseDto>("/api/v1/board-files", JsonOpts))!;
		await AssertDownloadsAsync(list.Files.Single(f => f.Id == presign.FileId).Url);
	}

	private static async Task PutAsync(string uploadUrl, string contentType)
	{
		using var storage = new HttpClient();
		var content = new ByteArrayContent(Jpeg);
		content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
		await Assert.That((await storage.PutAsync(uploadUrl, content)).StatusCode).IsEqualTo(HttpStatusCode.OK);
	}

	/// <summary>Fetches the link as a browser would: straight from storage, with no API login.</summary>
	private static async Task AssertDownloadsAsync(string url)
	{
		await Assert.That(url).Contains("X-Amz-Expires=");

		using var browser = new HttpClient();
		var response = await browser.GetAsync(url);
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(response.Content.Headers.ContentType?.MediaType).IsEqualTo("image/jpeg");
		await Assert.That(await response.Content.ReadAsByteArrayAsync()).IsEquivalentTo(Jpeg);
	}
}
