using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Skoleoverblikket.Api.IntegrationTests.Infrastructure;
using Skoleoverblikket.Api.Services;

namespace Skoleoverblikket.Api.IntegrationTests;

/// <summary>
/// The CVR lookup on the signup form. cvrapi.dk is replaced by a stub handler. It must never block signup:
/// when it fails, the form gets a clear 503 and the admin types the fields.
/// </summary>
[ClassDataSource<ApiFactory>(Shared = SharedType.PerTestSession)]
public sealed class CompanyLookupTests(ApiFactory factory)
{
	private const string School = """
		{"vat":87654321,"name":"Opslag Friskole S/I","address":"Skolevej 1","zipcode":"5856","city":"Ryslinge","phone":null,"version":6}
		""";

	private WebApplicationFactory<Program> WithCvrApi(StubHandler stub) =>
		factory.WithWebHostBuilder(builder => builder.ConfigureServices(services => services
			.AddHttpClient(nameof(CompanyLookupService))
			.ConfigurePrimaryHttpMessageHandler(() => stub)));

	[Test]
	public async Task Name_ReturnsTheCompany_AndAsksTheRegisterOnce()
	{
		var stub = new StubHandler(HttpStatusCode.OK, School);
		await using var app = WithCvrApi(stub);
		// No test auth headers: the endpoint is used before the school exists.
		var client = app.CreateClient();

		var company = await client.GetFromJsonAsync<CompanyDto>("/api/v1/company-lookup?query=Opslag%20Friskole%20%26%20SFO");
		await client.GetFromJsonAsync<CompanyDto>("/api/v1/company-lookup?query=opslag%20friskole%20%26%20sfo");

		await Assert.That(company).IsEqualTo(new CompanyDto("Opslag Friskole S/I", "87654321", "Skolevej 1, 5856 Ryslinge"));
		await Assert.That(stub.Queries).IsEquivalentTo(["?country=dk&version=6&name=Opslag%20Friskole%20%26%20SFO"]);
	}

	[Test]
	public async Task CvrNumberWithSpaces_IsLookedUpAsANumber()
	{
		var stub = new StubHandler(HttpStatusCode.OK, School);
		await using var app = WithCvrApi(stub);

		await app.CreateClient().GetFromJsonAsync<CompanyDto>("/api/v1/company-lookup?query=87%2065%2043%2021");

		await Assert.That(stub.Queries).IsEquivalentTo(["?country=dk&version=6&vat=87654321"]);
	}

	/// <summary>cvrapi.dk answers 200 with an error code, also when nothing matches.</summary>
	[Test]
	[Arguments("NOT_FOUND", HttpStatusCode.NotFound)]
	[Arguments("INTERNAL_ERROR", HttpStatusCode.ServiceUnavailable)]
	public async Task ErrorCode_TellsNoMatchFromAFailure(string error, HttpStatusCode expected)
	{
		await using var app = WithCvrApi(new StubHandler(HttpStatusCode.OK, $$"""{"error":"{{error}}","t":0,"version":6}"""));

		var response = await app.CreateClient().GetAsync("/api/v1/company-lookup?query=Findes%20Ikke");

		await Assert.That(response.StatusCode).IsEqualTo(expected);
	}

	[Test]
	public async Task QuotaUsedUp_IsUnavailable_AndStopsAskingTheRegister()
	{
		var stub = new StubHandler(HttpStatusCode.Forbidden, """{"error":"QUOTA_EXCEEDED"}""");
		await using var app = WithCvrApi(stub);
		var client = app.CreateClient();

		var first = await client.GetAsync("/api/v1/company-lookup?query=En%20Skole");
		var second = await client.GetAsync("/api/v1/company-lookup?query=En%20Anden%20Skole");

		await Assert.That(first.StatusCode).IsEqualTo(HttpStatusCode.ServiceUnavailable);
		await Assert.That(second.StatusCode).IsEqualTo(HttpStatusCode.ServiceUnavailable);
		await Assert.That(stub.Queries.Count).IsEqualTo(1);
	}

	[Test]
	public async Task RegisterDown_IsUnavailable()
	{
		await using var app = WithCvrApi(new StubHandler(null, ""));

		var response = await app.CreateClient().GetAsync("/api/v1/company-lookup?query=En%20Skole");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.ServiceUnavailable);
	}

	/// <param name="status">Response status; null makes the register unreachable.</param>
	private sealed class StubHandler(HttpStatusCode? status, string json) : HttpMessageHandler
	{
		public List<string> Queries { get; } = [];

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			Queries.Add(request.RequestUri!.Query);
			return status is { } code
				? Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") })
				: throw new HttpRequestException("Connection refused");
		}
	}
}
