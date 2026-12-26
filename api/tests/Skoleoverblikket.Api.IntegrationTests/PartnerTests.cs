using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Skoleoverblikket.Api.Auth;
using Skoleoverblikket.Api.Controllers;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.IntegrationTests.Infrastructure;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Services;

namespace Skoleoverblikket.Api.IntegrationTests;

/// <summary>
/// Sales partners. Covers: trial length and referral through a partner's link, the partner's login and what
/// it can and can't see, setting the partner by hand, and commission from signed Stripe webhooks (resent
/// webhook, 0 kr, the end of the period, refunds, changed terms, school deleted). Names, rates and months
/// are made up. Keycloak is replaced by <see cref="FakeKeycloak"/>.
/// </summary>
[ClassDataSource<ApiFactory>(Shared = SharedType.PerTestSession)]
public sealed class PartnerTests(ApiFactory factory)
{
	private const string ChosenPassword = "mit-eget-kodeord";

	/// <summary>499 kr. including VAT is 399,20 kr. without, so 20 % is 79,84 kr.</summary>
	private const long MonthlyPrice = 49_900;
	private const long MonthlyCommission = 7_984;

	private static readonly DateTimeOffset FirstPayment = DateTimeOffset.UtcNow.AddDays(1);

	private static readonly JsonSerializerOptions JsonOpts = new()
	{
		Converters = { new JsonStringEnumConverter() },
		PropertyNameCaseInsensitive = true,
	};

	private readonly FakeKeycloak _keycloak = new();
	private WebApplicationFactory<Program> _app = null!;
	private HttpClient _superAdmin = null!;
	private HttpClient _anonymous = null!;

	[Before(Test)]
	public void SetUp()
	{
		_app = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
		{
			services.RemoveAll<IKeycloakAdminApi>();
			services.RemoveAll<IKeycloakTokenApi>();
			services.AddSingleton<IKeycloakAdminApi>(_keycloak);
			services.AddSingleton<IKeycloakTokenApi>(_keycloak);
		}));
		_superAdmin = ClientFor($"superadmin-{Guid.NewGuid():N}");
		_superAdmin.DefaultRequestHeaders.Add("X-Test-Roles", "superadmin");
		_anonymous = _app.CreateClient();
	}

	[After(Test)]
	public async Task TearDown() => await _app.DisposeAsync();

	// ── Signup through the link ──────────────────────────────────────────────────

	[Test]
	public async Task ValidCode_GivesTheTrialThePartnerChose_AndTiesTheSchoolToThem()
	{
		var partner = await CreatePartnerAsync(maxTrialDays: 180);

		// Typed by hand from a slide, so case and spaces must not matter.
		var typedCode = $" {partner.Code.ToLowerInvariant()} ";
		var shownDays = await TrialDaysAsync(typedCode, 75);
		var schoolId = await SignUpAsync("Partner Friskole", typedCode, 75);

		await Assert.That(shownDays).IsEqualTo(75);
		await Assert.That(await TrialDaysLeftAsync(schoolId)).IsBetween(74, 75);
		await Assert.That((await SchoolPartnerAsync(schoolId))?.PartnerId).IsEqualTo(partner.Id);
	}

	/// <summary>The days are in the link, so a school can change them.</summary>
	[Test]
	[Arguments(9999, 120)]
	[Arguments(121, 120)]
	[Arguments(120, 120)]
	[Arguments(1, 30)]
	[Arguments(-5, 30)]
	[Arguments(null, 30)]
	public async Task ChangedTrialLength_StaysWithinWhatThePartnerMayGive(int? days, int expected)
	{
		var partner = await CreatePartnerAsync(maxTrialDays: 120);

		var shownDays = await TrialDaysAsync(partner.Code, days);
		var schoolId = await SignUpAsync("Ændret Link Friskole", partner.Code, days);

		await Assert.That(shownDays).IsEqualTo(expected);
		await Assert.That(await TrialDaysLeftAsync(schoolId)).IsBetween(expected - 1, expected);
	}

	[Test]
	[Arguments("FINDES-IKKE")]
	[Arguments("en meget lang kode, som nogen har fået klistret ind ved en fejl: %20%20%20")]
	[Arguments("")]
	[Arguments(null)]
	public async Task UnknownCode_NeverBlocksSignup_AndGivesTheNormalTrial(string? code)
	{
		var shownDays = await TrialDaysAsync(code, 90);
		var schoolId = await SignUpAsync("Uden Partner Friskole", code, 90);

		await Assert.That(shownDays).IsEqualTo(30);
		await Assert.That(await TrialDaysLeftAsync(schoolId)).IsBetween(29, 30);
		await Assert.That(await SchoolPartnerAsync(schoolId)).IsNull();
	}

	[Test]
	public async Task InactivePartnersCode_GivesTheNormalTrial_AndNoReferral()
	{
		var partner = await CreatePartnerAsync(maxTrialDays: 90);
		await UpdatePartnerAsync(partner, isActive: false);

		var shownDays = await TrialDaysAsync(partner.Code, 90);
		var schoolId = await SignUpAsync("Inaktiv Partner Friskole", partner.Code, 90);

		await Assert.That(shownDays).IsEqualTo(30);
		await Assert.That(await TrialDaysLeftAsync(schoolId)).IsBetween(29, 30);
		await Assert.That(await SchoolPartnerAsync(schoolId)).IsNull();
	}

	// ── The partner's login ──────────────────────────────────────────────────────

	[Test]
	public async Task InvitedPartner_ChoosesAPassword_AndTheLinkWorksOnce()
	{
		var partner = await CreatePartnerAsync();
		await InviteAsync(partner);
		var token = InvitationToken(partner);

		var preview = await _anonymous.GetFromJsonAsync<PartnerInvitationPreview>($"/api/v1/partner-invitations/preview?token={token}", JsonOpts);
		var emailAsPassword = await SetPasswordAsync(token, partner.Email);
		var chosen = await SetPasswordAsync(token, ChosenPassword);
		var again = await SetPasswordAsync(token, "et-andet-kodeord");
		var me = await PartnerClient(partner).GetFromJsonAsync<MeController.MeDto>("/api/v1/me", JsonOpts);

		await Assert.That(preview!.Email).IsEqualTo(partner.Email);
		await Assert.That(emailAsPassword.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
		await Assert.That(chosen.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(again.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
		await Assert.That(_keycloak.PasswordOf(_keycloak.SubjectFor(partner.Email))).IsEqualTo(ChosenPassword);
		await Assert.That(me!.IsPartner).IsTrue();
		await Assert.That(me.IsSuperAdmin).IsFalse();
		await Assert.That(me.Roles).IsEmpty();
	}

	[Test]
	public async Task ResendingTheInvitation_ReplacesTheLink_UntilThePartnerHasAPassword()
	{
		var partner = await CreatePartnerAsync();
		await InviteAsync(partner);
		var first = InvitationToken(partner);
		await InviteAsync(partner);
		var second = InvitationToken(partner);

		var withOldLink = await SetPasswordAsync(first, ChosenPassword);
		var withNewLink = await SetPasswordAsync(second, ChosenPassword);
		var afterwards = await _superAdmin.PostAsync($"/api/v1/admin/partners/{partner.Id}/invitation", null);

		await Assert.That(withOldLink.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
		await Assert.That(withNewLink.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(afterwards.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
	}

	[Test]
	public async Task ASchoolsLogin_CannotBecomeAPartner()
	{
		var partner = await CreatePartnerAsync();
		_keycloak.AddExistingUser(partner.Email, tenantId: Guid.NewGuid());

		var response = await _superAdmin.PostAsync($"/api/v1/admin/partners/{partner.Id}/invitation", null);

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
		await Assert.That(factory.Emails.To(partner.Email)).IsEmpty();
	}

	[Test]
	public async Task PartnersLoginWithASchool_HasNoPartnerRole()
	{
		var partner = await CreateInvitedPartnerAsync();
		var schoolId = await CreateSchoolAsync("Skole Med Login");

		using var client = ClientFor(_keycloak.SubjectFor(partner.Email), schoolId.ToString());
		var response = await client.GetAsync("/api/v1/partner/schools");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
	}

	[Test]
	public async Task DeactivatedPartner_LosesAccessAtOnce()
	{
		var partner = await CreateInvitedPartnerAsync();
		using var client = PartnerClient(partner);
		var before = await client.GetAsync("/api/v1/partner/schools");

		await UpdatePartnerAsync(partner, isActive: false);
		var after = await client.GetAsync("/api/v1/partner/schools");

		await Assert.That(before.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(after.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
	}

	[Test]
	public async Task MineSkoler_ShowsOnlyThePartnersOwnSchools_AndNoContactDetails()
	{
		var mine = await CreateInvitedPartnerAsync();
		var other = await CreateInvitedPartnerAsync();
		await SignUpAsync("Min Friskole", mine.Code);
		await SignUpAsync("En Andens Friskole", other.Code);

		using var client = PartnerClient(mine);
		var json = await client.GetStringAsync("/api/v1/partner/schools");
		var overview = JsonSerializer.Deserialize<PartnerOverviewDto>(json, JsonOpts)!;

		await Assert.That(overview.Code).IsEqualTo(mine.Code);
		await Assert.That(overview.Schools.Select(s => s.Name)).IsEquivalentTo(["Min Friskole"]);
		await Assert.That(overview.Schools[0].Status).IsEqualTo(PartnerSchoolStatus.Trial);
		await Assert.That(overview.Schools[0].TrialEnd).IsNotNull();
		await Assert.That(json).DoesNotContain("@");
	}

	[Test]
	[Arguments("/api/v1/admin/partners")]
	[Arguments("/api/v1/admin/tenants")]
	[Arguments("/api/v1/staff")]
	[Arguments("/api/v1/students")]
	[Arguments("/api/v1/billing/subscription")]
	public async Task Partner_IsRefusedInTheBackofficeAndInSchools(string path)
	{
		using var client = PartnerClient(await CreateInvitedPartnerAsync());
		var response = await client.GetAsync(path);
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
	}

	[Test]
	public async Task SchoolAdmin_IsRefusedOnPartnerEndpoints()
	{
		var schoolId = Guid.NewGuid();
		await TestDataBuilder.CreateSchoolAsync(factory.Services, schoolId, adminSubject: $"admin-{schoolId:N}");
		using var admin = ClientFor($"admin-{schoolId:N}", schoolId.ToString());

		foreach (var path in new[] { "/api/v1/partner/schools", "/api/v1/admin/partners", $"/api/v1/admin/tenants/{schoolId}/partner" })
		{
			var response = await admin.GetAsync(path);
			await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Forbidden).Because(path);
		}
	}

	// ── Backoffice ───────────────────────────────────────────────────────────────

	[Test]
	public async Task CodeAndEmail_MustBeUnique()
	{
		var partner = await CreatePartnerAsync();

		var sameCode = await _superAdmin.PostAsJsonAsync("/api/v1/admin/partners", NewPartner(code: partner.Code.ToLowerInvariant()));
		var sameEmail = await _superAdmin.PostAsJsonAsync("/api/v1/admin/partners", NewPartner() with { Email = partner.Email.ToUpperInvariant() });

		await Assert.That(sameCode.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
		await Assert.That(sameEmail.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
	}

	[Test]
	public async Task Email_IsLocked_OnceThePartnerHasALogin()
	{
		var partner = await CreateInvitedPartnerAsync();
		var response = await _superAdmin.PutAsJsonAsync($"/api/v1/admin/partners/{partner.Id}",
			new UpdatePartnerRequest(partner.Name, $"ny-{partner.Email}", 90, 20, 12, IsActive: true));
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
	}

	[Test]
	public async Task PartnerSetByHand_LeavesTheTrial_AndCanBeChangedAndRemoved()
	{
		var first = await CreatePartnerAsync();
		var second = await CreatePartnerAsync();
		var inactive = await CreatePartnerAsync();
		await UpdatePartnerAsync(inactive, isActive: false);
		var schoolId = await SignUpAsync("Tilmeldt Selv Friskole", code: null);

		await SetSchoolPartnerAsync(schoolId, first.Id);
		var afterSet = await SchoolPartnerAsync(schoolId);
		await SetSchoolPartnerAsync(schoolId, second.Id);
		var afterChange = await SchoolPartnerAsync(schoolId);
		var toInactive = await _superAdmin.PutAsJsonAsync($"/api/v1/admin/tenants/{schoolId}/partner", new { partnerId = inactive.Id });
		await SetSchoolPartnerAsync(schoolId, null);
		var afterRemove = await SchoolPartnerAsync(schoolId);
		var unknownSchool = await _superAdmin.PutAsJsonAsync($"/api/v1/admin/tenants/{Guid.NewGuid()}/partner", new { partnerId = first.Id });

		await Assert.That(afterSet?.PartnerId).IsEqualTo(first.Id);
		await Assert.That(afterChange?.PartnerId).IsEqualTo(second.Id);
		await Assert.That(toInactive.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
		await Assert.That(afterRemove).IsNull();
		await Assert.That(unknownSchool.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
		await Assert.That(await TrialDaysLeftAsync(schoolId)).IsBetween(29, 30);
	}

	// ── Commission ───────────────────────────────────────────────────────────────

	[Test]
	public async Task PaidInvoice_GivesCommissionWithoutVat_OnceForAResentWebhook()
	{
		var partner = await CreatePartnerAsync(percent: 20);
		var schoolId = await PayingSchoolAsync(partner);

		await PayAsync(schoolId, "a", MonthlyPrice, FirstPayment);
		await PayAsync(schoolId, "a", MonthlyPrice, FirstPayment);

		var overview = await OverviewAsync(partner);
		await Assert.That(overview.CommissionTotal).IsEqualTo(MonthlyCommission);
		await Assert.That(overview.CommissionMonths.Single().Month)
			.IsEqualTo(SchoolDayCalendar.DanishDate(FirstPayment).ToString("yyyy-MM"));
		await Assert.That(overview.Schools.Single().Status).IsEqualTo(PartnerSchoolStatus.Paying);
	}

	[Test]
	public async Task VatSplitOutByStripe_IsUsedAsIs()
	{
		var partner = await CreatePartnerAsync(percent: 20);
		var schoolId = await PayingSchoolAsync(partner);

		await PayAsync(schoolId, "a", MonthlyPrice, FirstPayment, totalExcludingTax: 39_920);

		await Assert.That((await OverviewAsync(partner)).CommissionTotal).IsEqualTo(MonthlyCommission);
	}

	[Test]
	public async Task ZeroInvoice_GivesNothing_AndDoesNotStartThePeriod()
	{
		var partner = await CreatePartnerAsync(percent: 20, months: 1);
		var schoolId = await PayingSchoolAsync(partner);

		await PayAsync(schoolId, "trial", 0, FirstPayment);
		var afterZero = await CommissionRowsAsync(partner);
		// Two months after the 0 kr. invoice: only inside the period if that invoice didn't start it.
		await PayAsync(schoolId, "a", MonthlyPrice, FirstPayment.AddMonths(2));

		await Assert.That(afterZero).IsEqualTo(0);
		await Assert.That((await OverviewAsync(partner)).CommissionTotal).IsEqualTo(MonthlyCommission);
	}

	[Test]
	public async Task Period_RunsFromTheFirstPaidInvoice_AndExcludesItsEnd()
	{
		var partner = await CreatePartnerAsync(percent: 20, months: 24);
		var schoolId = await PayingSchoolAsync(partner);
		var periodEnd = WholeSeconds(FirstPayment).AddMonths(24);

		await PayAsync(schoolId, "first", MonthlyPrice, FirstPayment);
		await PayAsync(schoolId, "last-inside", MonthlyPrice, periodEnd.AddSeconds(-1));
		await PayAsync(schoolId, "first-outside", MonthlyPrice, periodEnd);

		await Assert.That((await OverviewAsync(partner)).CommissionTotal).IsEqualTo(2 * MonthlyCommission);
	}

	[Test]
	public async Task FirstPaymentBeforeTheCheckoutEvent_StillCounts()
	{
		var partner = await CreatePartnerAsync(percent: 20);
		var schoolId = await SignUpAsync("Hurtig Friskole", partner.Code);
		await SetStripeCustomerAsync(schoolId);

		await PayAsync(schoolId, "a", MonthlyPrice, FirstPayment);

		await Assert.That((await OverviewAsync(partner)).CommissionTotal).IsEqualTo(MonthlyCommission);
	}

	[Test]
	public async Task Refunds_TakeBackTheirShare_AlsoWhenResentOrInTwoParts()
	{
		var partner = await CreatePartnerAsync(percent: 20);
		var schoolId = await PayingSchoolAsync(partner);
		await PayAsync(schoolId, "a", MonthlyPrice, FirstPayment);
		await PayAsync(schoolId, "b", MonthlyPrice, FirstPayment.AddMonths(1));

		await RefundAsync(schoolId, "a", refundedTotal: 9_980);
		await RefundAsync(schoolId, "a", refundedTotal: 9_980);
		var afterPart = (await OverviewAsync(partner)).CommissionTotal;
		await RefundAsync(schoolId, "a", refundedTotal: MonthlyPrice);
		var afterFull = (await OverviewAsync(partner)).CommissionTotal;

		// A fifth of 79,84 kr. is 15,97 kr.
		await Assert.That(afterPart).IsEqualTo(2 * MonthlyCommission - 1_597);
		await Assert.That(afterFull).IsEqualTo(MonthlyCommission);
	}

	[Test]
	public async Task RefundsAtTheSameTime_TakeBackTheirShareOnce()
	{
		var partner = await CreatePartnerAsync(percent: 20);
		var schoolId = await PayingSchoolAsync(partner);
		await PayAsync(schoolId, "a", MonthlyPrice, FirstPayment);

		// Hold the payment row until both refunds wait for it.
		await using var scope = factory.Services.CreateAsyncScope();
		var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
		await using var transaction = await db.Database.BeginTransactionAsync();
		await db.PartnerCommissions.Where(c => c.StripeInvoiceId == $"in_{schoolId:N}_a")
			.ExecuteUpdateAsync(set => set.SetProperty(c => c.RefundedTotal, 0));
		var refunds = Task.WhenAll(RefundAsync(schoolId, "a", MonthlyPrice / 5), RefundAsync(schoolId, "a", MonthlyPrice));
		var deadline = DateTime.UtcNow.AddSeconds(15);
		// The second in line waits for the first, so follow the chain.
		while (await db.Database.SqlQuery<int>($"""
			SELECT count(*)::int AS "Value" FROM pg_stat_activity a
			WHERE pg_backend_pid() = ANY(pg_blocking_pids(a.pid))
				OR EXISTS (SELECT 1 FROM unnest(pg_blocking_pids(a.pid)) b WHERE pg_backend_pid() = ANY(pg_blocking_pids(b)))
			""").SingleAsync() < 2)
		{
			await Assert.That(refunds.IsCompleted || DateTime.UtcNow > deadline).IsFalse().Because("both refunds should wait for the payment row");
			await Task.Delay(20);
		}

		await transaction.CommitAsync();
		await refunds;

		await Assert.That((await OverviewAsync(partner)).CommissionTotal).IsEqualTo(0);
	}

	[Test]
	public async Task ChangedTerms_ApplyOnlyToNewSchools()
	{
		var partner = await CreatePartnerAsync(percent: 20, months: 24);
		var early = await PayingSchoolAsync(partner);
		await UpdatePartnerAsync(partner, percent: 10, months: 1);
		var late = await PayingSchoolAsync(partner);

		await PayAsync(early, "a", MonthlyPrice, FirstPayment);
		await PayAsync(early, "b", MonthlyPrice, FirstPayment.AddMonths(12));
		await PayAsync(late, "a", MonthlyPrice, FirstPayment);
		await PayAsync(late, "b", MonthlyPrice, FirstPayment.AddMonths(12));

		await Assert.That((await OverviewAsync(partner)).CommissionTotal).IsEqualTo(2 * MonthlyCommission + MonthlyCommission / 2);
	}

	[Test]
	public async Task DeactivatedPartner_KeepsEarningOnSchoolsAlreadyLanded()
	{
		var partner = await CreatePartnerAsync(percent: 20);
		var schoolId = await PayingSchoolAsync(partner);
		await UpdatePartnerAsync(partner, isActive: false);

		await PayAsync(schoolId, "a", MonthlyPrice, FirstPayment);

		await Assert.That((await OverviewAsync(partner)).CommissionTotal).IsEqualTo(MonthlyCommission);
	}

	[Test]
	public async Task PartnerSetOnAPayingSchool_EarnsOnLaterInvoicesOnly_InThePeriodFromItsFirstPayment()
	{
		var partner = await CreatePartnerAsync(percent: 20, months: 12);
		var schoolId = await PayingSchoolAsync(partner: null);
		var firstPaid = WholeSeconds(DateTimeOffset.UtcNow.AddMonths(-6));
		await PayAsync(schoolId, "before", MonthlyPrice, firstPaid);

		await SetSchoolPartnerAsync(schoolId, partner.Id);
		await PayAsync(schoolId, "before", MonthlyPrice, firstPaid); // Resent after the partner was set.
		await PayAsync(schoolId, "after", MonthlyPrice, firstPaid.AddMonths(7));
		await PayAsync(schoolId, "outside", MonthlyPrice, firstPaid.AddMonths(12));

		await Assert.That((await OverviewAsync(partner)).CommissionTotal).IsEqualTo(MonthlyCommission);
	}

	[Test]
	public async Task ChangingThePartner_LeavesEarnedCommissionWithTheFirst()
	{
		var first = await CreatePartnerAsync(percent: 20);
		var second = await CreatePartnerAsync(percent: 20);
		var schoolId = await PayingSchoolAsync(partner: null);
		await SetSchoolPartnerAsync(schoolId, first.Id);
		await PayAsync(schoolId, "a", MonthlyPrice, DateTimeOffset.UtcNow.AddSeconds(1));

		await Task.Delay(TimeSpan.FromSeconds(2)); // Stripe's timestamps are whole seconds.
		await SetSchoolPartnerAsync(schoolId, second.Id);
		await PayAsync(schoolId, "b", MonthlyPrice, FirstPayment);

		await Assert.That((await OverviewAsync(first)).CommissionTotal).IsEqualTo(MonthlyCommission);
		await Assert.That((await OverviewAsync(first)).Schools).IsEmpty();
		await Assert.That((await OverviewAsync(second)).CommissionTotal).IsEqualTo(MonthlyCommission);
	}

	[Test]
	public async Task DeletedSchool_KeepsItsReferralAndCommission()
	{
		var partner = await CreatePartnerAsync(percent: 20);
		var schoolId = await PayingSchoolAsync(partner, "Slettet Friskole");
		await PayAsync(schoolId, "a", MonthlyPrice, FirstPayment);
		await PostWebhookAsync("customer.subscription.deleted", $$"""
			{ "id": "sub_{{schoolId:N}}", "object": "subscription", "status": "canceled", "items": { "object": "list", "data": [] } }
			""", DateTimeOffset.UtcNow);

		var deletion = await _superAdmin.PostAsJsonAsync($"/api/v1/admin/tenants/{schoolId}/deletion", new { confirmSchoolName = "Slettet Friskole" });

		await Assert.That(deletion.IsSuccessStatusCode).IsTrue();
		var overview = await OverviewAsync(partner);
		await Assert.That(overview.Schools.Single().Name).IsEqualTo("Slettet Friskole");
		await Assert.That(overview.Schools.Single().Status).IsEqualTo(PartnerSchoolStatus.Stopped);
		await Assert.That(overview.CommissionTotal).IsEqualTo(MonthlyCommission);
	}

	// ── Helpers ──────────────────────────────────────────────────────────────────

	private HttpClient ClientFor(string subject, string tenantId = TestAuthHandler.NoTenant)
	{
		var client = _app.CreateClient();
		client.DefaultRequestHeaders.Add("X-Test-Subject", subject);
		client.DefaultRequestHeaders.Add("X-Test-TenantId", tenantId);
		return client;
	}

	private HttpClient PartnerClient(PartnerDto partner) => ClientFor(_keycloak.SubjectFor(partner.Email));

	private static CreatePartnerRequest NewPartner(string? code = null, int maxTrialDays = 60, decimal percent = 20, int months = 12)
	{
		var unique = Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
		return new CreatePartnerRequest($"Testpartner {unique}", $"partner-{unique}@eksempel.dk".ToLowerInvariant(), code ?? $"T-{unique}", maxTrialDays, percent, months);
	}

	private async Task<PartnerDto> CreatePartnerAsync(int maxTrialDays = 60, decimal percent = 20, int months = 12)
	{
		var request = NewPartner(maxTrialDays: maxTrialDays, percent: percent, months: months);
		var response = await _superAdmin.PostAsJsonAsync("/api/v1/admin/partners", request);
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
		var all = await _superAdmin.GetFromJsonAsync<List<PartnerDto>>("/api/v1/admin/partners", JsonOpts);
		return all!.Single(p => p.Code == request.Code);
	}

	private async Task<PartnerDto> CreateInvitedPartnerAsync()
	{
		var partner = await CreatePartnerAsync();
		await InviteAsync(partner);
		return partner;
	}

	private async Task UpdatePartnerAsync(PartnerDto partner, bool isActive = true, decimal percent = 20, int months = 12)
	{
		var response = await _superAdmin.PutAsJsonAsync($"/api/v1/admin/partners/{partner.Id}",
			new UpdatePartnerRequest(partner.Name, partner.Email, partner.MaxTrialDays, percent, months, isActive));
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
	}

	private async Task InviteAsync(PartnerDto partner)
	{
		var response = await _superAdmin.PostAsync($"/api/v1/admin/partners/{partner.Id}/invitation", null);
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
	}

	private string InvitationToken(PartnerDto partner) => factory.Emails.LastInvitationToken(partner.Email, "partner-invitation");

	private Task<HttpResponseMessage> SetPasswordAsync(string token, string password) =>
		_anonymous.PostAsJsonAsync("/api/v1/partner-invitations/password", new SetInvitationPasswordRequest(token, password));

	private async Task<int> TrialDaysAsync(string? code, int? days = null) =>
		(await _anonymous.GetFromJsonAsync<TenantsController.SignupTrialDto>($"/api/v1/tenants/trial?ref={Uri.EscapeDataString(code ?? "")}&days={days}"))!.Days;

	private async Task<Guid> SignUpAsync(string name, string? code, int? days = null)
	{
		var response = await _anonymous.PostAsJsonAsync("/api/v1/tenants", new CreateTenantRequest(
			Name: name,
			AdminEmail: $"partner-skole-{Guid.NewGuid():N}@skole.dk",
			AdminFirstName: "Hanne",
			AdminLastName: "Kontor",
			AdminPassword: "hemmeligt-123",
			LegalName: name,
			Cvr: "12345678",
			AcceptDataProcessingAgreement: true,
			ReferralCode: code,
			ReferralTrialDays: days));
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		return (await response.Content.ReadFromJsonAsync<TenantCreatedDto>())!.Id;
	}

	private async Task<Guid> CreateSchoolAsync(string name)
	{
		var schoolId = Guid.NewGuid();
		await TestDataBuilder.CreateSchoolAsync(factory.Services, schoolId, name, adminSubject: null);
		return schoolId;
	}

	/// <summary>A school that signed up (through the partner's link) and finished Stripe checkout.</summary>
	private async Task<Guid> PayingSchoolAsync(PartnerDto? partner, string name = "Betalende Friskole")
	{
		var schoolId = await SignUpAsync(name, partner?.Code);
		// No "subscription" in the session, so the API doesn't ask Stripe for its price. It is linked below.
		await SetStripeCustomerAsync(schoolId, linkSubscription: true);
		return schoolId;
	}

	private async Task SetStripeCustomerAsync(Guid schoolId, bool linkSubscription = false)
	{
		using var scope = factory.Services.CreateScope();
		var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
		await db.Subscriptions.Where(s => s.SchoolId == schoolId).ExecuteUpdateAsync(set => set
			.SetProperty(s => s.StripeCustomerId, $"cus_{schoolId:N}")
			.SetProperty(s => s.StripeSubscriptionId, linkSubscription ? $"sub_{schoolId:N}" : null));
	}

	private async Task SetSchoolPartnerAsync(Guid schoolId, Guid? partnerId)
	{
		var response = await _superAdmin.PutAsJsonAsync($"/api/v1/admin/tenants/{schoolId}/partner", new { partnerId });
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
	}

	private async Task<SchoolPartnerDto?> SchoolPartnerAsync(Guid schoolId) =>
		(await _superAdmin.GetFromJsonAsync<SuperAdminPartnersController.SchoolPartnerResponse>($"/api/v1/admin/tenants/{schoolId}/partner", JsonOpts))!.Partner;

	private async Task<int> TrialDaysLeftAsync(Guid schoolId)
	{
		var tenant = await _superAdmin.GetFromJsonAsync<TenantDetailDto>($"/api/v1/admin/tenants/{schoolId}", JsonOpts);
		return (int)Math.Round((tenant!.TrialEnd - DateTimeOffset.UtcNow).TotalDays);
	}

	private async Task<PartnerOverviewDto> OverviewAsync(PartnerDto partner) =>
		(await _superAdmin.GetFromJsonAsync<PartnerOverviewDto>($"/api/v1/admin/partners/{partner.Id}/overview", JsonOpts))!;

	private async Task<int> CommissionRowsAsync(PartnerDto partner) => (await OverviewAsync(partner)).CommissionMonths.Count;

	private static DateTimeOffset WholeSeconds(DateTimeOffset time) => DateTimeOffset.FromUnixTimeSeconds(time.ToUnixTimeSeconds());

	private Task PayAsync(Guid schoolId, string invoice, long amount, DateTimeOffset paidAt, long? totalExcludingTax = null) =>
		PostWebhookAsync("invoice.payment_succeeded", $$"""
			{ "id": "in_{{schoolId:N}}_{{invoice}}", "object": "invoice", "subscription": "sub_{{schoolId:N}}", "customer": "cus_{{schoolId:N}}",
			  "amount_paid": {{amount}}, "total": {{amount}}, "total_excluding_tax": {{totalExcludingTax ?? amount}},
			  "status_transitions": { "paid_at": {{paidAt.ToUnixTimeSeconds()}} } }
			""", paidAt);

	private Task RefundAsync(Guid schoolId, string invoice, long refundedTotal) =>
		PostWebhookAsync("charge.refunded", $$"""
			{ "id": "ch_{{schoolId:N}}_{{invoice}}", "object": "charge", "invoice": "in_{{schoolId:N}}_{{invoice}}",
			  "amount": {{MonthlyPrice}}, "amount_refunded": {{refundedTotal}} }
			""", FirstPayment.AddMonths(2));

	private async Task PostWebhookAsync(string eventType, string dataObject, DateTimeOffset created)
	{
		var payload = $$"""
			{ "id": "evt_{{Guid.NewGuid():N}}", "object": "event", "type": "{{eventType}}", "created": {{created.ToUnixTimeSeconds()}},
			  "request": null, "data": { "object": {{dataObject}} } }
			""";
		var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
		var signature = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes("whsec_stub"), Encoding.UTF8.GetBytes($"{timestamp}.{payload}")));
		using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/stripe/webhook")
		{
			Content = new StringContent(payload, Encoding.UTF8, "application/json"),
		};
		request.Headers.Add("Stripe-Signature", $"t={timestamp},v1={signature}");
		var response = await _anonymous.SendAsync(request);
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK).Because(eventType);
	}
}
