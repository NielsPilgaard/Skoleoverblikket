using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Skoleoverblikket.Api.Auth;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.IntegrationTests.Infrastructure;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Services;

namespace Skoleoverblikket.Api.IntegrationTests;

/// <summary>
/// The founder's personal welcome email, sent by <see cref="WelcomeEmailJob"/> a day after self-serve
/// signup. Covers: nothing at signup or before the day is up, then one plain email to the new admin
/// with Niels's reply-to and the automated-sending disclosure, never twice, and no email when signup
/// fails because the email already has a login. Keycloak is replaced by <see cref="FakeKeycloak"/>.
/// </summary>
[ClassDataSource<ApiFactory>(Shared = SharedType.PerTestSession)]
// The job sends every due school's email, so two tests running it at once could both send one.
[NotInParallel(nameof(SchoolSignupWelcomeEmailTests))]
public sealed class SchoolSignupWelcomeEmailTests(ApiFactory factory)
{
	private readonly FakeKeycloak _keycloak = new();

	private WebApplicationFactory<Program> SignupFactory() =>
		factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
		{
			services.RemoveAll<IKeycloakAdminApi>();
			services.RemoveAll<IKeycloakTokenApi>();
			services.AddSingleton<IKeycloakAdminApi>(_keycloak);
			services.AddSingleton<IKeycloakTokenApi>(_keycloak);
		}));

	private static CreateTenantRequest Signup(string email) => new(
		Name: "Velkomst Friskole",
		AdminEmail: email,
		AdminFirstName: "Hanne",
		AdminLastName: "Kontor",
		AdminPassword: "hemmeligt-123",
		LegalName: "Den Selvejende Institution Rolle Friskole",
		Cvr: "12345678",
		AcceptDataProcessingAgreement: true);

	/// <summary>Welcome emails only: other tests may email every school (sub-processor notice).</summary>
	private List<Email.EmailMessage> Welcomes(string address) =>
		[.. factory.Emails.To(address).Where(m => m.FromName == "Niels Pilgaard")];

	private Task RunJobAsync(TimeSpan afterSignup) =>
		WelcomeEmailJob.RunAsync(factory.Services.GetRequiredService<IServiceScopeFactory>(), NullLogger.Instance,
			DateTimeOffset.UtcNow + afterSignup, CancellationToken.None);

	[Test]
	public async Task Signup_StartsTheTrial_AndRecordsWhoTheAgreementIsWith()
	{
		await using var signupFactory = SignupFactory();
		var response = await signupFactory.CreateClient().PostAsJsonAsync("/api/v1/tenants", Signup($"trial-{Guid.NewGuid():N}@skole.dk"));
		var school = (await response.Content.ReadFromJsonAsync<TenantCreatedDto>())!;

		using var scope = factory.Services.CreateScope();
		var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
		// No tenant in this scope, so the filters are skipped and the school is named.
		var sub = await db.Subscriptions.AsNoTracking().SingleAsync(s => s.SchoolId == school.Id);
		await Assert.That(sub.Status).IsEqualTo(SubscriptionStatus.Trialing);
		await Assert.That(sub.TrialEnd).IsGreaterThan(DateTimeOffset.UtcNow.AddDays(29));
		var acceptance = await db.DataProcessingAgreementAcceptances.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.TenantId == school.Id);
		await Assert.That(acceptance.LegalName).IsEqualTo("Den Selvejende Institution Rolle Friskole");
		await Assert.That(acceptance.Cvr).IsEqualTo("12345678");
	}

	[Test]
	public async Task Signup_SendsOnePersonalWelcomeEmailToAdminADayLater()
	{
		var email = $"welcome-{Guid.NewGuid():N}@skole.dk";
		await using var signupFactory = SignupFactory();

		var response = await signupFactory.CreateClient().PostAsJsonAsync("/api/v1/tenants", Signup(email));

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(Welcomes(email).Count).IsEqualTo(0);

		await RunJobAsync(TimeSpan.FromHours(23));
		await Assert.That(Welcomes(email).Count).IsEqualTo(0);

		await RunJobAsync(TimeSpan.FromHours(25));
		await RunJobAsync(TimeSpan.FromHours(26));
		var sent = Welcomes(email);
		await Assert.That(sent.Count).IsEqualTo(1);
		var welcome = sent[0];
		await Assert.That(welcome.FromAddress).IsEqualTo("niels@skoleoverblikket.dk");
		await Assert.That(welcome.FromName).IsEqualTo("Niels Pilgaard");
		await Assert.That(welcome.Subject).Contains("Hanne");
		await Assert.That(welcome.PlainTextBody!).Contains("Hej Hanne,");
		await Assert.That(welcome.PlainTextBody!).Contains("Velkomst Friskole");
		await Assert.That(welcome.PlainTextBody!).Contains("sendt automatisk");

		// Looks typed in a mail client: none of EmailTemplate's branded markup.
		await Assert.That(welcome.HtmlBody).DoesNotContain("<style");
		await Assert.That(welcome.HtmlBody).DoesNotContain("<img");
		await Assert.That(welcome.HtmlBody).DoesNotContain("class=\"btn");
	}

	[Test]
	public async Task ChangedContactEmail_StillWelcomesAdminAtSignupEmail()
	{
		var email = $"founder-{Guid.NewGuid():N}@skole.dk";
		var office = $"kontor-{Guid.NewGuid():N}@skole.dk";
		await using var signupFactory = SignupFactory();

		var response = await signupFactory.CreateClient().PostAsJsonAsync("/api/v1/tenants", Signup(email));
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var created = await response.Content.ReadFromJsonAsync<TenantCreatedDto>();

		var admin = factory.CreateClient();
		admin.DefaultRequestHeaders.Add("X-Test-TenantId", created!.Id.ToString());
		admin.DefaultRequestHeaders.Add("X-Test-Subject", _keycloak.SubjectFor(email));
		var update = await admin.PutAsJsonAsync("/api/v1/schools/settings",
			new { name = "Velkomst Friskole", contactEmail = office });
		await Assert.That(update.StatusCode).IsEqualTo(HttpStatusCode.OK);

		await RunJobAsync(TimeSpan.FromHours(25));

		await Assert.That(Welcomes(email).Count).IsEqualTo(1);
		await Assert.That(Welcomes(office).Count).IsEqualTo(0);
	}

	[Test]
	public async Task Signup_WithEmailThatAlreadyHasLogin_SendsNoWelcomeEmail()
	{
		var email = $"taken-{Guid.NewGuid():N}@skole.dk";
		_keycloak.AddExistingUser(email);
		await using var signupFactory = SignupFactory();

		var response = await signupFactory.CreateClient().PostAsJsonAsync("/api/v1/tenants", Signup(email));

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
		await RunJobAsync(TimeSpan.FromHours(25));
		await Assert.That(Welcomes(email).Count).IsEqualTo(0);
	}
}
