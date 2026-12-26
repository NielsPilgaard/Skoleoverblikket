using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Skoleoverblikket.Api.IntegrationTests.Infrastructure;
using Skoleoverblikket.Api.Services;

namespace Skoleoverblikket.Api.IntegrationTests;

/// <summary>
/// The CVR search on the signup form. apicvr.dk is replaced by a stub handler. It must never block signup:
/// when it fails, the form gets a clear 503 and the admin types the fields.
/// </summary>
[ClassDataSource<ApiFactory>(Shared = SharedType.PerTestSession)]
public sealed class CompanyLookupTests(ApiFactory factory)
{
	private static readonly string School = Company("22334455", "OPSLAG  FRISKOLE S/I", 852010);

	private const string NoMatch = """{"detail":{"error":"NOT_FOUND","status":404,"message":null}}""";

	private static readonly CompanyDto SchoolDto = new("OPSLAG FRISKOLE S/I", "22334455", "Skolevej 1, 5856 Ryslinge");

	private WebApplicationFactory<Program> WithRegister(StubHandler stub) =>
		factory.WithWebHostBuilder(builder => builder.ConfigureServices(services => services
			.AddHttpClient(nameof(CompanyLookupService))
			.ConfigurePrimaryHttpMessageHandler(() => stub)));

	[Test]
	public async Task Name_ReturnsActiveCompanies_SchoolsFirst()
	{
		var stub = new StubHandler(HttpStatusCode.OK, $"""
			[{Company("1", "Opslag Friskoles Venner", 949900)}, {Company("2", "Opslag Kommune", 841100)},
			 {Company("3", "Opslag Gamle Friskole", 852010, end: "2012-10-31")}, {School}, {Company("4", "Opslag Efterskole", 853110)}]
			""");
		await using var app = WithRegister(stub);

		// No test auth headers: the endpoint is used before the school exists.
		var matches = await app.CreateClient().GetFromJsonAsync<List<CompanyDto>>("/api/v1/company-lookup?query=Opslag");

		await Assert.That(matches![0]).IsEqualTo(SchoolDto);
		await Assert.That(string.Join('|', matches.Select(m => m.Name)))
			.IsEqualTo("OPSLAG FRISKOLE S/I|Opslag Efterskole|Opslag Kommune|Opslag Friskoles Venner");
	}

	/// <summary>The register also returns owners, email and phone. The endpoint is anonymous.</summary>
	[Test]
	public async Task Answer_HasOnlyNameNumberAndAddress()
	{
		await using var app = WithRegister(new StubHandler(HttpStatusCode.OK, $"[{School}]"));

		var json = await app.CreateClient().GetFromJsonAsync<List<Dictionary<string, object>>>("/api/v1/company-lookup?query=Opslag%20Friskole");

		await Assert.That(json![0].Keys).IsEquivalentTo(["name", "cvr", "address"]);
	}

	[Test]
	public async Task SameSearchTwice_AsksTheRegisterOnce()
	{
		var stub = new StubHandler(HttpStatusCode.OK, $"[{School}]");
		await using var app = WithRegister(stub);
		var client = app.CreateClient();

		await client.GetAsync("/api/v1/company-lookup?query=Opslag%20%26%20SFO");
		await client.GetAsync("/api/v1/company-lookup?query=opslag%20%20%26%20sfo%20");

		await Assert.That(stub.Requests).IsEquivalentTo(["/api/v1/search?name=Opslag%20%26%20SFO"]);
	}

	[Test]
	public async Task CvrNumberWithSpaces_IsLookedUpAsANumber()
	{
		var stub = new StubHandler(HttpStatusCode.OK, School);
		await using var app = WithRegister(stub);

		var matches = await app.CreateClient().GetFromJsonAsync<List<CompanyDto>>("/api/v1/company-lookup?query=22%2033%2044%2055");

		await Assert.That(matches).IsEquivalentTo([SchoolDto]);
		await Assert.That(stub.Requests).IsEquivalentTo(["/api/v1/22334455"]);
	}

	[Test]
	[Arguments("99999999", HttpStatusCode.NotFound, NoMatch)]
	[Arguments("Findes Ikke", HttpStatusCode.OK, "[]")]
	public async Task NoMatch_IsAnEmptyList(string query, HttpStatusCode status, string json)
	{
		await using var app = WithRegister(new StubHandler(status, json));

		var matches = await app.CreateClient().GetFromJsonAsync<List<CompanyDto>>($"/api/v1/company-lookup?query={Uri.EscapeDataString(query)}");

		await Assert.That(matches).IsEmpty();
	}

	[Test]
	[Arguments(null, "")]
	[Arguments(HttpStatusCode.TooManyRequests, "")]
	[Arguments(HttpStatusCode.OK, "<html>Vedligehold</html>")]
	public async Task RegisterFails_IsUnavailable_AndIsNotRetried(HttpStatusCode? status, string body)
	{
		var stub = new StubHandler(status, body);
		await using var app = WithRegister(stub);

		var response = await app.CreateClient().GetAsync("/api/v1/company-lookup?query=En%20Skole");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.ServiceUnavailable);
		await Assert.That(stub.Requests.Count).IsEqualTo(1);
	}

	private static string Company(string vat, string name, int industry, string? end = null) => $$"""
		{"vat":{{vat}},"name":"{{name}}","address":"Skolevej 1","zipcode":5856,"city":"Ryslinge","phone":"62000000",
		 "email":"kontor@opslag.dk","enddate":{{(end is null ? "null" : $"\"{end}\"")}},"industrycode":{{industry}},"ejere":[{"name":"Hanne"}]}
		""";

	/// <param name="status">Response status; null makes the register unreachable.</param>
	private sealed class StubHandler(HttpStatusCode? status, string json) : HttpMessageHandler
	{
		public List<string> Requests { get; } = [];

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			Requests.Add(request.RequestUri!.PathAndQuery);
			return status is { } code
				? Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") })
				: throw new HttpRequestException("Connection refused");
		}
	}
}
