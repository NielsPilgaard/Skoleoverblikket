using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using Skoleoverblikket.Api.IntegrationTests.Infrastructure;

namespace Skoleoverblikket.Api.IntegrationTests;

/// <summary>
/// The public /book-demo form emails our inbox. With emne=flytning it asks for free migration help and
/// names the school's current system. The endpoint allows 5 requests per 15 minutes per IP, so this file
/// stays under that.
/// </summary>
[ClassDataSource<ApiFactory>(Shared = SharedType.PerTestSession)]
public sealed class DemoRequestTests(ApiFactory factory)
{
	private const string Inbox = "kontakt@skoleoverblikket.dk";

	[Test]
	public async Task Migration_request_names_the_current_system_in_subject_and_body()
	{
		var school = $"Flytteskolen {Guid.NewGuid():N}";
		var response = await factory.CreateClient().PostAsJsonAsync("/api/v1/demo-request", new
		{
			navn = "Hanne Nielsen",
			skole = school,
			email = "hanne@example.test",
			topic = "Migration",
			currentSystem = "Skoleintra",
		});

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var mail = factory.Emails.To(Inbox).Single(m => m.PlainTextBody!.Contains(school));
		await Assert.That(mail.Subject).IsEqualTo($"Flyttehjælp: {school} (fra Skoleintra)");
		await Assert.That(mail.PlainTextBody).Contains("Nuværende system: Skoleintra");
	}

	[Test]
	public async Task Too_many_requests_get_a_message_to_show()
	{
		using var client = factory.CreateClient();
		client.DefaultRequestHeaders.Add("X-Forwarded-For", "203.0.113.7"); // Its own limit, not the other tests'.
		for (var i = 0; i < 5; i++)
		{
			var allowed = await client.PostAsJsonAsync("/api/v1/demo-request", new { });
			await Assert.That(allowed.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
		}

		var response = await client.PostAsJsonAsync("/api/v1/demo-request", new { });

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.TooManyRequests);
		await Assert.That(response.Content.Headers.ContentType?.MediaType).IsEqualTo("application/problem+json");
		await Assert.That((await response.Content.ReadFromJsonAsync<ProblemDetails>())!.Detail).Contains("prøv igen");
	}

	[Test]
	public async Task Request_without_topic_is_a_demo_request()
	{
		var school = $"Demoskolen {Guid.NewGuid():N}";
		var response = await factory.CreateClient().PostAsJsonAsync("/api/v1/demo-request", new
		{
			navn = "Hanne Nielsen",
			skole = school,
			email = "hanne@example.test",
			besked = "Vi er 300 elever.",
		});

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var mail = factory.Emails.To(Inbox).Single(m => m.PlainTextBody!.Contains(school));
		await Assert.That(mail.Subject).IsEqualTo($"Demo-forespørgsel fra {school}");
		await Assert.That(mail.PlainTextBody).DoesNotContain("Nuværende system");
	}

	[Test]
	public async Task Line_breaks_never_reach_the_subject()
	{
		var id = Guid.NewGuid().ToString("N");
		var response = await factory.CreateClient().PostAsJsonAsync("/api/v1/demo-request", new
		{
			navn = "Hanne Nielsen",
			skole = $"Linjeskolen {id}\r\nBcc: x@example.test",
			email = "hanne@example.test",
			topic = "Migration",
			currentSystem = "Excel\nBcc: y@example.test",
		});

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var mail = factory.Emails.To(Inbox).Single(m => m.PlainTextBody!.Contains(id));
		await Assert.That(mail.Subject).DoesNotContain("\n");
		await Assert.That(mail.Subject).DoesNotContain("\r");
	}

	[Test]
	public async Task Current_system_over_200_characters_is_rejected()
	{
		var response = await factory.CreateClient().PostAsJsonAsync("/api/v1/demo-request", new
		{
			navn = "Hanne Nielsen",
			skole = "Langskolen",
			email = "hanne@example.test",
			topic = "Migration",
			currentSystem = new string('x', 201),
		});

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
	}
}
