using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Skoleoverblikket.Api.Controllers;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.IntegrationTests.Infrastructure;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Services;
using Skoleoverblikket.Api.Storage;

namespace Skoleoverblikket.Api.IntegrationTests;

/// <summary>
/// School data retention after cancellation (privacy policy: 90 days, then permanent deletion).
/// The subscription is canceled through signed Stripe webhooks, then <see cref="SchoolRetentionJob"/>
/// runs with a future "now". Covers: warning email 7 days ahead, nothing deleted before 90 days or
/// before the warning is 7 days old, every row and file of the school deleted afterwards, other
/// schools untouched, resubscribing stops the clock, superadmin free access restarts or stops it,
/// failed login-account deletion keeps the data, and
/// a deleted school leaves one <see cref="SchoolDeletionRecord"/> until it is out of every backup.
/// Also a superadmin deleting a school now, and every guard that refuses it.
/// </summary>
[ClassDataSource<ApiFactory>(Shared = SharedType.PerTestSession)]
[NotInParallel(nameof(SchoolRetentionTests))]
public sealed class SchoolRetentionTests(ApiFactory factory)
{
	private static readonly TimeSpan Day = TimeSpan.FromDays(1);

	/// <summary>Creates a school with data in many tables and a file under every storage prefix.</summary>
	private async Task<(Guid SchoolId, string AdminEmail)> SeedSchoolAsync()
	{
		var schoolId = Guid.NewGuid();
		var adminEmail = $"admin-{schoolId:N}@skole.dk";
		var services = factory.Services;

		await TestDataBuilder.CreateSchoolAsync(services, schoolId, "Retention Friskole", adminSubject: null);
		var admin = await TestDataBuilder.CreateStaffAsync(services, schoolId, "Hanne Kontor", isAdmin: true);
		var teacher = await TestDataBuilder.CreateStaffAsync(services, schoolId, "Thomas Lærer");
		var course = await TestDataBuilder.CreateCourseAsync(services, schoolId);
		var timeSlot = await TestDataBuilder.CreateTimeSlotAsync(services, schoolId, new TimeOnly(8, 0), new TimeOnly(8, 45));
		var (klass, schema) = await TestDataBuilder.CreateClassWithSchemaAsync(services, schoolId);
		await TestDataBuilder.CreateSchemaSlotAsync(services, schoolId, schema.Id, timeSlot.Id, course.Id, teacher.Id);
		await TestDataBuilder.CreateRoomAsync(services, schoolId);
		await TestDataBuilder.CreateCalendarEntryAsync(services, schoolId, CalendarEntryType.Ferie, "Vinterferie",
			new DateOnly(2026, 2, 9), new DateOnly(2026, 2, 13));
		await TestDataBuilder.CreateSchoolFileAsync(services, schoolId);

		using (var scope = services.CreateScope())
		{
			var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
			db.Staff.Attach(admin).Entity.Email = adminEmail;

			// Student references its class with ON DELETE RESTRICT, a reply references its message.
			db.Students.Add(new Student { Id = Guid.NewGuid(), TenantId = schoolId, Name = "Mikkel Elev", ClassId = klass.Id });
			var first = NewMessage(schoolId, admin.Id, teacher.Id, null);
			db.Messages.AddRange(first, NewMessage(schoolId, teacher.Id, admin.Id, first.Id));
			await db.SaveChangesAsync();

			var storage = scope.ServiceProvider.GetRequiredService<IObjectStorage>();
			foreach (var prefix in SchoolDeletionService.StoragePrefixes(schoolId))
			{
				using var content = new MemoryStream([1, 2, 3]);
				await storage.UploadAsync($"{prefix}{(prefix.EndsWith('/') ? "test.pdf" : ".png")}", "application/octet-stream", content);
			}
		}

		using (var scope = services.CreateScope())
		{
			await scope.ServiceProvider.GetRequiredService<SubscriptionService>().GetOrCreateAsync(schoolId);
		}

		await PostWebhookAsync("checkout.session.completed", $$"""
			{ "id": "cs_test_{{schoolId:N}}", "object": "checkout.session", "customer": "cus_{{schoolId:N}}",
			  "subscription": "sub_{{schoolId:N}}", "metadata": { "school_id": "{{schoolId}}" } }
			""", schoolId);
		return (schoolId, adminEmail);
	}

	private static Message NewMessage(Guid schoolId, Guid from, Guid to, Guid? inReplyTo) => new()
	{
		Id = Guid.NewGuid(),
		TenantId = schoolId,
		SenderId = from,
		SenderType = RecipientType.Staff,
		RecipientId = to,
		RecipientType = RecipientType.Staff,
		Subject = "Skema",
		Body = "Hej",
		SentAt = DateTimeOffset.UtcNow,
		InReplyToId = inReplyTo,
	};

	private Task CancelAsync(Guid schoolId) => SubscriptionEventAsync(schoolId, "customer.subscription.deleted", "canceled");

	private Task SubscriptionEventAsync(Guid schoolId, string eventType, string status) => PostWebhookAsync(eventType, $$"""
		{ "id": "sub_{{schoolId:N}}", "object": "subscription", "status": "{{status}}", "items": { "object": "list", "data": [] } }
		""", schoolId);

	private async Task PostWebhookAsync(string eventType, string dataObject, Guid schoolId)
	{
		var payload = $$"""
			{ "id": "evt_{{Guid.NewGuid():N}}", "object": "event", "type": "{{eventType}}", "request": null,
			  "data": { "object": {{dataObject}} } }
			""";
		var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
		using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes("whsec_stub"));
		var signature = Convert.ToHexStringLower(hmac.ComputeHash(Encoding.UTF8.GetBytes($"{timestamp}.{payload}")));

		using var client = factory.CreateClient();
		using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/stripe/webhook")
		{
			Content = new StringContent(payload, Encoding.UTF8, "application/json"),
		};
		request.Headers.Add("Stripe-Signature", $"t={timestamp},v1={signature}");
		var response = await client.SendAsync(request);
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK).Because($"webhook {eventType} for {schoolId}");
	}

	/// <summary>Deletion warnings only: other tests may email every school (sub-processor notice).</summary>
	private List<Email.EmailMessage> Warnings(string address) =>
		[.. factory.Emails.To(address).Where(m => m.Subject == "Skolens data slettes om 7 dage")];

	private Task RunAsync(DateTimeOffset now) =>
		SchoolRetentionJob.RunAsync(factory.Services.GetRequiredService<IServiceScopeFactory>(), NullLogger.Instance, now, CancellationToken.None);

	/// <summary>Rows left for the school across every table with a TenantId, plus its subscription.</summary>
	private async Task<int> RowCountAsync(Guid schoolId)
	{
		using var scope = factory.Services.CreateScope();
		var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
		var total = await db.Subscriptions.CountAsync(s => s.SchoolId == schoolId);
		total += await db.Schools.IgnoreQueryFilters().CountAsync(s => s.Id == schoolId);

		foreach (var entityType in SchoolDeletionService.DeletionOrder(db.Model))
		{
			var table = entityType.GetTableName();
			var column = entityType.FindProperty(nameof(ITenantScoped.TenantId))!
				.GetColumnName(StoreObjectIdentifier.Table(table!, entityType.GetSchema()));
			// Table and column names come from the EF model, not user input; identifiers can't be parameters.
#pragma warning disable EF1002
			total += await db.Database
				.SqlQueryRaw<int>($"SELECT count(*)::int AS \"Value\" FROM \"{table}\" WHERE \"{column}\" = {{0}}", schoolId)
				.SingleAsync();
#pragma warning restore EF1002
		}

		return total;
	}

	private async Task<int> FileCountAsync(Guid schoolId)
	{
		using var scope = factory.Services.CreateScope();
		var storage = scope.ServiceProvider.GetRequiredService<IObjectStorage>();
		var count = 0;
		foreach (var prefix in SchoolDeletionService.StoragePrefixes(schoolId))
		{
			count += await storage.GetObjectSizeAsync($"{prefix}{(prefix.EndsWith('/') ? "test.pdf" : ".png")}") is null ? 0 : 1;
		}

		return count;
	}

	private async Task<Subscription> SubscriptionAsync(Guid schoolId)
	{
		using var scope = factory.Services.CreateScope();
		var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
		return await db.Subscriptions.AsNoTracking().SingleAsync(s => s.SchoolId == schoolId);
	}

	[Test]
	public async Task CancelWebhook_StartsClock_AndResubscribing_StopsIt()
	{
		var (schoolId, adminEmail) = await SeedSchoolAsync();
		await Assert.That((await SubscriptionAsync(schoolId)).CanceledAt).IsNull();

		var before = DateTimeOffset.UtcNow;
		await CancelAsync(schoolId);
		await Assert.That((await SubscriptionAsync(schoolId)).CanceledAt).IsNotNull().And.IsGreaterThanOrEqualTo(before.AddSeconds(-1));

		await SubscriptionEventAsync(schoolId, "customer.subscription.updated", "active");
		await Assert.That((await SubscriptionAsync(schoolId)).CanceledAt).IsNull();

		await RunAsync(DateTimeOffset.UtcNow + 400 * Day);
		await Assert.That(await RowCountAsync(schoolId)).IsGreaterThan(0);
		await Assert.That(Warnings(adminEmail).Count).IsEqualTo(0);
	}

	[Test]
	public async Task Unpaid_StartsClock_PastDueDoesNot()
	{
		var (schoolId, _) = await SeedSchoolAsync();

		await SubscriptionEventAsync(schoolId, "customer.subscription.updated", "past_due");
		await Assert.That((await SubscriptionAsync(schoolId)).CanceledAt).IsNull();

		await SubscriptionEventAsync(schoolId, "customer.subscription.updated", "unpaid");
		await Assert.That((await SubscriptionAsync(schoolId)).CanceledAt).IsNotNull();

		// Paying after all keeps the data.
		await SubscriptionEventAsync(schoolId, "customer.subscription.updated", "active");
		await Assert.That((await SubscriptionAsync(schoolId)).CanceledAt).IsNull();
	}

	/// <summary>A school that never subscribed, with its trial ended <paramref name="daysAgo"/> days ago (negative: still running).</summary>
	private async Task<Guid> SeedTrialSchoolAsync(int daysAgo)
	{
		var schoolId = Guid.NewGuid();
		await TestDataBuilder.CreateSchoolAsync(factory.Services, schoolId, "Prøve Friskole", adminSubject: null);
		await TestDataBuilder.CreateTrialSubscriptionAsync(factory.Services, schoolId);
		await using var scope = factory.Services.CreateAsyncScope();
		// No endpoint ages a trial.
		await scope.ServiceProvider.GetRequiredService<AppDbContext>().Subscriptions.Where(s => s.SchoolId == schoolId)
			.ExecuteUpdateAsync(set => set.SetProperty(s => s.TrialEnd, DateTimeOffset.UtcNow.AddDays(-daysAgo)));
		return schoolId;
	}

	/// <summary>
	/// Runs what the job does first in each pass. It covers every school, so clocks it started for other tests'
	/// schools are cleared again: this class deletes schools with a running clock.
	/// </summary>
	private async Task StartEndedTrialClocksAsync(params Guid[] mine)
	{
		await using var scope = factory.Services.CreateAsyncScope();
		await scope.ServiceProvider.GetRequiredService<SubscriptionService>().StartEndedTrialClocksAsync(DateTimeOffset.UtcNow, CancellationToken.None);
		await scope.ServiceProvider.GetRequiredService<AppDbContext>().Subscriptions
			.Where(s => s.Status == SubscriptionStatus.Trialing && s.CanceledAt != null && !mine.Contains(s.SchoolId))
			.ExecuteUpdateAsync(set => set.SetProperty(s => s.CanceledAt, (DateTimeOffset?)null));
	}

	[Test]
	public async Task EndedTrial_StartsClockWhenSeen_NeverAtTheOldTrialEnd()
	{
		var ended = await SeedTrialSchoolAsync(daysAgo: 400);
		var running = await SeedTrialSchoolAsync(daysAgo: -5);
		var free = await SeedTrialSchoolAsync(daysAgo: 400);
		await GrantFreeAccessAsync(free, null);
		var before = DateTimeOffset.UtcNow.AddSeconds(-1);

		await StartEndedTrialClocksAsync(ended, running, free);

		// A school whose trial ended long ago still gets the full 90 days.
		await Assert.That((await SubscriptionAsync(ended)).CanceledAt).IsNotNull().And.IsGreaterThanOrEqualTo(before);
		await Assert.That((await SubscriptionAsync(running)).CanceledAt).IsNull();
		await Assert.That((await SubscriptionAsync(free)).CanceledAt).IsNull();

		// Free access given afterwards stops the clock until it is taken away.
		await GrantFreeAccessAsync(ended, null);
		await Assert.That((await SubscriptionAsync(ended)).CanceledAt).IsNull();
	}

	[Test]
	public async Task EndedTrial_KeepsNoClock_WhenTheJobRunsWhileTheSchoolPaysOrGetsFreeAccess()
	{
		var pays = await SeedTrialSchoolAsync(daysAgo: 1);
		var free = await SeedTrialSchoolAsync(daysAgo: 1);

		await using var scope = factory.Services.CreateAsyncScope();
		var subscriptions = scope.ServiceProvider.GetRequiredService<SubscriptionService>();
		await subscriptions.GetOrCreateAsync(pays);
		await subscriptions.GetOrCreateAsync(free);

		// The scope above has read both rows and doesn't see these clocks, like a request that is already running.
		await StartEndedTrialClocksAsync(pays, free);
		await Assert.That((await SubscriptionAsync(pays)).CanceledAt).IsNotNull();
		await Assert.That((await SubscriptionAsync(free)).CanceledAt).IsNotNull();

		await subscriptions.HandleWebhookAsync(new Stripe.Event
		{
			Type = "checkout.session.completed",
			Data = new Stripe.EventData
			{
				Object = new Stripe.Checkout.Session { Metadata = new() { ["school_id"] = pays.ToString() } },
			},
		});
		await subscriptions.GrantFreeAccessAsync(free, null);

		await Assert.That((await SubscriptionAsync(pays)).Status).IsEqualTo(SubscriptionStatus.Active);
		await Assert.That((await SubscriptionAsync(pays)).CanceledAt).IsNull();
		await Assert.That((await SubscriptionAsync(free)).CanceledAt).IsNull();
	}

	[Test]
	public async Task EndedTrial_IsNotDeleted_WhenItsPaymentArrivesBeforeTheCheckoutEvent()
	{
		var schoolId = await SeedTrialSchoolAsync(daysAgo: 1);
		await using (var scope = factory.Services.CreateAsyncScope())
		{
			// Starting checkout saves the customer.
			await scope.ServiceProvider.GetRequiredService<AppDbContext>().Subscriptions.Where(s => s.SchoolId == schoolId)
				.ExecuteUpdateAsync(set => set.SetProperty(s => s.StripeCustomerId, $"cus_{schoolId:N}"));
		}

		await StartEndedTrialClocksAsync(schoolId);
		await RunAsync(DateTimeOffset.UtcNow + 84 * Day);
		await Assert.That((await SubscriptionAsync(schoolId)).DeletionWarningSentAt).IsNotNull();

		await PostWebhookAsync("invoice.payment_succeeded", $$"""
			{ "id": "in_{{schoolId:N}}", "object": "invoice", "subscription": "sub_{{schoolId:N}}", "customer": "cus_{{schoolId:N}}",
			  "amount_paid": 49900, "total": 49900, "status_transitions": { "paid_at": {{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}} } }
			""", schoolId);
		await RunAsync(DateTimeOffset.UtcNow + 200 * Day);

		await Assert.That(await RowCountAsync(schoolId)).IsGreaterThan(0);
	}

	/// <summary>
	/// Runs <paramref name="request"/> while another request, which changes the row with <paramref name="change"/>,
	/// holds the subscription. The change is saved once the first one waits for it.
	/// </summary>
	private async Task WhileRowChangesAsync(
		Guid schoolId, Func<IQueryable<Subscription>, Task<int>> change, Func<SubscriptionService, Task> request)
	{
		await using var other = factory.Services.CreateAsyncScope();
		var db = other.ServiceProvider.GetRequiredService<AppDbContext>();
		await using var transaction = await db.Database.BeginTransactionAsync();
		await change(db.Subscriptions.Where(s => s.SchoolId == schoolId));

		await using var scope = factory.Services.CreateAsyncScope();
		var running = request(scope.ServiceProvider.GetRequiredService<SubscriptionService>());
		var deadline = DateTime.UtcNow.AddSeconds(15);
		while (await db.Database
			.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE pg_backend_pid() = ANY(pg_blocking_pids(pid))")
			.SingleAsync() == 0)
		{
			await Assert.That(running.IsCompleted || DateTime.UtcNow > deadline).IsFalse().Because("the request should wait for the row");
			await Task.Delay(20);
		}

		await transaction.CommitAsync();
		await running;
	}

	[Test]
	public async Task PaidInvoice_KeepsTheClock_WhenTheSchoolIsCanceledMeanwhile()
	{
		var (schoolId, _) = await SeedSchoolAsync();

		await WhileRowChangesAsync(
			schoolId,
			row => row.ExecuteUpdateAsync(set => set
				.SetProperty(s => s.Status, SubscriptionStatus.Canceled)
				.SetProperty(s => s.CanceledAt, DateTimeOffset.UtcNow)),
			subscriptions => subscriptions.HandleWebhookAsync(new Stripe.Event
			{
				Type = "invoice.payment_succeeded",
				Data = new Stripe.EventData { Object = new Stripe.Invoice { SubscriptionId = $"sub_{schoolId:N}" } },
			}));

		await Assert.That((await SubscriptionAsync(schoolId)).Status).IsEqualTo(SubscriptionStatus.Canceled);
		await Assert.That((await SubscriptionAsync(schoolId)).CanceledAt).IsNotNull();
	}

	[Test]
	[Arguments("invoice.payment_succeeded")]
	[Arguments("invoice.payment_failed")]
	public async Task LateInvoice_LeavesACanceledSchoolCanceled(string eventType)
	{
		var (schoolId, _) = await SeedSchoolAsync();
		await CancelAsync(schoolId);

		await PostWebhookAsync(eventType, $$"""{ "id": "in_{{schoolId:N}}", "object": "invoice", "subscription": "sub_{{schoolId:N}}" }""", schoolId);

		await Assert.That((await SubscriptionAsync(schoolId)).Status).IsEqualTo(SubscriptionStatus.Canceled);
		await Assert.That((await SubscriptionAsync(schoolId)).CanceledAt).IsNotNull();
	}

	[Test]
	public async Task UnpaidOldSubscription_StartsNoClock_WhenTheSchoolReplacesItMeanwhile()
	{
		var (schoolId, _) = await SeedSchoolAsync();

		await WhileRowChangesAsync(
			schoolId,
			row => row.ExecuteUpdateAsync(set => set.SetProperty(s => s.StripeSubscriptionId, $"sub_new_{schoolId:N}")),
			subscriptions => subscriptions.HandleWebhookAsync(new Stripe.Event
			{
				Type = "customer.subscription.updated",
				Data = new Stripe.EventData { Object = new Stripe.Subscription { Id = $"sub_{schoolId:N}", Status = "unpaid" } },
			}));

		await Assert.That((await SubscriptionAsync(schoolId)).Status).IsEqualTo(SubscriptionStatus.Active);
		await Assert.That((await SubscriptionAsync(schoolId)).CanceledAt).IsNull();
	}

	[Test]
	public async Task FreeAccess_IsRefusedAndStartsNoClock_WhenTheSchoolPaysMeanwhile()
	{
		var schoolId = await SeedTrialSchoolAsync(daysAgo: 1);
		await StartEndedTrialClocksAsync(schoolId);
		var result = FreeAccessResult.Granted;

		await WhileRowChangesAsync(
			schoolId,
			row => row.ExecuteUpdateAsync(set => set
				.SetProperty(s => s.Status, SubscriptionStatus.Active)
				.SetProperty(s => s.CanceledAt, (DateTimeOffset?)null)),
			async subscriptions => result = await subscriptions.GrantFreeAccessAsync(schoolId, SchoolDayCalendar.Today().AddDays(10)));

		await Assert.That(result).IsEqualTo(FreeAccessResult.PaidSubscriptionActive);
		await Assert.That((await SubscriptionAsync(schoolId)).CanceledAt).IsNull();
	}

	[Test]
	public async Task EndedTrial_IsWarnedAndDeleted_LikeACanceledSchool()
	{
		var schoolId = await SeedTrialSchoolAsync(daysAgo: 1);
		await StartEndedTrialClocksAsync(schoolId);
		var endedAt = (await SubscriptionAsync(schoolId)).CanceledAt!.Value;

		await RunAsync(endedAt + 82 * Day);
		await Assert.That((await SubscriptionAsync(schoolId)).DeletionWarningSentAt).IsNull();
		await RunAsync(endedAt + 84 * Day);
		await Assert.That((await SubscriptionAsync(schoolId)).DeletionWarningSentAt).IsNotNull();
		await RunAsync(endedAt + 92 * Day);
		await Assert.That(await RowCountAsync(schoolId)).IsEqualTo(0);
	}

	private async Task GrantFreeAccessAsync(Guid schoolId, DateOnly? lastDay)
	{
		using var client = factory.CreateClient();
		client.DefaultRequestHeaders.Add("X-Test-TenantId", Guid.NewGuid().ToString());
		client.DefaultRequestHeaders.Add("X-Test-Roles", "superadmin");
		var response = await client.PutAsJsonAsync(
			$"/api/v1/admin/tenants/{schoolId}/free-access",
			new SuperAdminFreeAccessController.GrantFreeAccessRequest(lastDay));
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
	}

	[Test]
	public async Task FreeAccess_RestartsClock_WhenItEnds()
	{
		var (schoolId, adminEmail) = await SeedSchoolAsync();
		await CancelAsync(schoolId);
		var lastDay = SchoolDayCalendar.Today().AddDays(10);
		await GrantFreeAccessAsync(schoolId, lastDay);
		var rows = await RowCountAsync(schoolId);

		// 90 days after cancellation, but only ~79 after the free access ended: nothing happens yet.
		await RunAsync(DateTimeOffset.UtcNow + 90 * Day);
		await Assert.That(Warnings(adminEmail).Count).IsEqualTo(0);
		await Assert.That(await RowCountAsync(schoolId)).IsEqualTo(rows);

		// 84 days after the free access ended: the warning goes out.
		await RunAsync(DateTimeOffset.UtcNow + 95 * Day);
		await Assert.That(Warnings(adminEmail).Count).IsEqualTo(1);
	}

	[Test]
	public async Task CancelDuringDatedFreeAccess_StartsClock_WhenFreeAccessEnds()
	{
		var (schoolId, _) = await SeedSchoolAsync();
		await CancelAsync(schoolId);
		var lastDay = SchoolDayCalendar.Today().AddDays(10);
		await GrantFreeAccessAsync(schoolId, lastDay);

		// The school subscribes during the free access, then cancels again.
		await SubscriptionEventAsync(schoolId, "customer.subscription.updated", "active");
		await CancelAsync(schoolId);

		var freeAccessEnd = new DateTimeOffset(lastDay.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
		await Assert.That((await SubscriptionAsync(schoolId)).CanceledAt).IsEqualTo(freeAccessEnd);
	}

	[Test]
	public async Task FreeAccessWithoutEndDate_KeepsCanceledSchool_EvenAfterLateCancelEvent()
	{
		var (schoolId, adminEmail) = await SeedSchoolAsync();
		await CancelAsync(schoolId);
		await GrantFreeAccessAsync(schoolId, null);
		await Assert.That((await SubscriptionAsync(schoolId)).CanceledAt).IsNull();

		// Stripe resends the cancellation after the grant, which starts the clock again.
		await CancelAsync(schoolId);
		await RunAsync(DateTimeOffset.UtcNow + 400 * Day);
		await RunAsync(DateTimeOffset.UtcNow + 410 * Day);

		await Assert.That(await RowCountAsync(schoolId)).IsGreaterThan(0);
		await Assert.That(Warnings(adminEmail).Count).IsEqualTo(0);
	}

	[Test]
	public async Task Warns7DaysAhead_ThenDeletesEverything_AfterRetentionPeriod()
	{
		var (schoolId, adminEmail) = await SeedSchoolAsync();
		var (otherSchoolId, otherAdminEmail) = await SeedSchoolAsync();
		await CancelAsync(schoolId);
		var canceledAt = (await SubscriptionAsync(schoolId)).CanceledAt!.Value;
		var rows = await RowCountAsync(schoolId);
		var otherRows = await RowCountAsync(otherSchoolId);

		// Day 82: too early for anything.
		await RunAsync(canceledAt + 82 * Day);
		await Assert.That(Warnings(adminEmail).Count).IsEqualTo(0);

		// Day 84: warning to the school's contact email and its admins, once.
		await RunAsync(canceledAt + 84 * Day);
		await RunAsync(canceledAt + 85 * Day);
		var warnings = Warnings(adminEmail);
		await Assert.That(warnings.Count).IsEqualTo(1);
		await Assert.That(warnings[0].Subject).IsEqualTo("Skolens data slettes om 7 dage");
		await Assert.That(warnings[0].HtmlBody).Contains("/eksporter").And.Contains("kontakt@skoleoverblikket.dk");

		// Day 89: warned, but the 90 days are not over.
		await RunAsync(canceledAt + 89 * Day);
		await Assert.That(await RowCountAsync(schoolId)).IsEqualTo(rows);
		await Assert.That(await FileCountAsync(schoolId)).IsEqualTo(SchoolDeletionService.StoragePrefixes(schoolId).Count);

		// Day 91: 90 days since cancellation and 7 since the warning. Everything goes.
		await RunAsync(canceledAt + 91 * Day);
		await Assert.That(await RowCountAsync(schoolId)).IsEqualTo(0);
		await Assert.That(await FileCountAsync(schoolId)).IsEqualTo(0);

		// The other school is untouched and was never warned.
		await Assert.That(await RowCountAsync(otherSchoolId)).IsEqualTo(otherRows);
		await Assert.That(await FileCountAsync(otherSchoolId)).IsEqualTo(SchoolDeletionService.StoragePrefixes(otherSchoolId).Count);
		await Assert.That(Warnings(otherAdminEmail).Count).IsEqualTo(0);

		// The backup console's ledger knows the school was deleted, until it is out of every backup.
		var records = await DeletionRecordsAsync(schoolId);
		await Assert.That(records.Count).IsEqualTo(1);
		await Assert.That(records[0].SchoolName).IsEqualTo("Retention Friskole");
		await Assert.That(await DeletionRecordsAsync(otherSchoolId)).IsEmpty();

		await RunAsync(canceledAt + 91 * Day + SchoolDeletionRecord.BackupRetention - Day);
		await Assert.That((await DeletionRecordsAsync(schoolId)).Count).IsEqualTo(1);
		await RunAsync(canceledAt + 92 * Day + SchoolDeletionRecord.BackupRetention);
		await Assert.That(await DeletionRecordsAsync(schoolId)).IsEmpty();
	}

	private async Task<List<SchoolDeletionRecord>> DeletionRecordsAsync(Guid schoolId)
	{
		using var scope = factory.Services.CreateScope();
		var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
		return await db.SchoolDeletionRecords.AsNoTracking().Where(r => r.SchoolId == schoolId).ToListAsync();
	}

	[Test]
	public async Task NeverWarned_IsWarnedFirst_AndKeptFor7MoreDays()
	{
		var (schoolId, adminEmail) = await SeedSchoolAsync();
		await CancelAsync(schoolId);
		var canceledAt = (await SubscriptionAsync(schoolId)).CanceledAt!.Value;
		var rows = await RowCountAsync(schoolId);

		// The job was down for months: the first pass only warns.
		await RunAsync(canceledAt + 200 * Day);
		await RunAsync(canceledAt + 206 * Day);
		await Assert.That(Warnings(adminEmail).Count).IsEqualTo(1);
		await Assert.That(await RowCountAsync(schoolId)).IsEqualTo(rows);

		await RunAsync(canceledAt + 207 * Day);
		await Assert.That(await RowCountAsync(schoolId)).IsEqualTo(0);
	}

	[Test]
	public async Task LoginAccountDeletionFails_KeepsTheData()
	{
		var (schoolId, _) = await SeedSchoolAsync();

		// No Keycloak runs in tests, so deleting this login fails.
		await TestDataBuilder.CreateStaffAsync(factory.Services, schoolId, "Birgitte", keycloakSubject: $"kc-{schoolId:N}");
		await CancelAsync(schoolId);
		var canceledAt = (await SubscriptionAsync(schoolId)).CanceledAt!.Value;
		var rows = await RowCountAsync(schoolId);

		await RunAsync(canceledAt + 84 * Day);
		await RunAsync(canceledAt + 91 * Day);

		await Assert.That(await RowCountAsync(schoolId)).IsEqualTo(rows);
	}

	private HttpClient SuperAdminClient(string subject = "superadmin-subject", string roles = "superadmin")
	{
		var client = factory.CreateClient();
		client.DefaultRequestHeaders.Add("X-Test-TenantId", Guid.NewGuid().ToString());
		client.DefaultRequestHeaders.Add("X-Test-Roles", roles);
		client.DefaultRequestHeaders.Add("X-Test-Subject", subject);
		return client;
	}

	private static Task<HttpResponseMessage> DeleteNowAsync(HttpClient client, Guid schoolId, string name) =>
		client.PostAsJsonAsync(
			$"/api/v1/admin/tenants/{schoolId}/deletion",
			new SuperAdminSchoolDeletionController.DeleteSchoolRequest(name));

	[Test]
	public async Task SuperAdmin_DeletesCanceledSchoolNow_AndNothingElse()
	{
		var (schoolId, _) = await SeedSchoolAsync();
		var (otherSchoolId, _) = await SeedSchoolAsync();
		await CancelAsync(schoolId);
		var otherRows = await RowCountAsync(otherSchoolId);

		using var client = SuperAdminClient();
		var response = await DeleteNowAsync(client, schoolId, "  Retention Friskole ");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
		await Assert.That(await RowCountAsync(schoolId)).IsEqualTo(0);
		await Assert.That(await FileCountAsync(schoolId)).IsEqualTo(0);
		await Assert.That((await DeletionRecordsAsync(schoolId)).Count).IsEqualTo(1);
		await Assert.That(await RowCountAsync(otherSchoolId)).IsEqualTo(otherRows);
		await Assert.That(await FileCountAsync(otherSchoolId)).IsEqualTo(SchoolDeletionService.StoragePrefixes(otherSchoolId).Count);

		// Already gone.
		var again = await DeleteNowAsync(client, schoolId, "Retention Friskole");
		await Assert.That(again.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task SuperAdmin_DeletesTrialSchoolWithoutStripe()
	{
		var schoolId = Guid.NewGuid();
		await TestDataBuilder.CreateSchoolAsync(factory.Services, schoolId, "Prøve Friskole", adminSubject: null);
		await TestDataBuilder.CreateTrialSubscriptionAsync(factory.Services, schoolId);

		using var client = SuperAdminClient();
		var response = await DeleteNowAsync(client, schoolId, "Prøve Friskole");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
		await Assert.That(await RowCountAsync(schoolId)).IsEqualTo(0);
	}

	[Test]
	public async Task DeleteNow_IsRefused_UnlessEveryGuardPasses()
	{
		var (schoolId, _) = await SeedSchoolAsync();
		var rows = await RowCountAsync(schoolId);
		using var superAdmin = SuperAdminClient();

		// Only a superadmin.
		using (var admin = SuperAdminClient(roles: "admin"))
		{
			var response = await DeleteNowAsync(admin, schoolId, "Retention Friskole");
			await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
		}

		// Stripe still bills the school.
		var live = await DeleteNowAsync(superAdmin, schoolId, "Retention Friskole");
		await Assert.That(live.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
		await Assert.That(await live.Content.ReadAsStringAsync()).Contains("Stripe");

		await CancelAsync(schoolId);

		// The typed name must match exactly.
		foreach (var name in new[] { "", "retention friskole", "Retention", "Retention Friskole!" })
		{
			var response = await DeleteNowAsync(superAdmin, schoolId, name);
			await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest).Because($"name '{name}'");
		}

		// Free access must be revoked first.
		await GrantFreeAccessAsync(schoolId, null);
		var free = await DeleteNowAsync(superAdmin, schoolId, "Retention Friskole");
		await Assert.That(free.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
		await Assert.That(await free.Content.ReadAsStringAsync()).Contains("gratis adgang");

		// The superadmin cannot delete a school they have a login in.
		var subject = $"kc-super-{schoolId:N}";
		await TestDataBuilder.CreateStaffAsync(factory.Services, schoolId, "Niels Super", keycloakSubject: subject);
		using (var member = SuperAdminClient(subject))
		{
			var response = await DeleteNowAsync(member, schoolId, "Retention Friskole");
			await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
			await Assert.That(await response.Content.ReadAsStringAsync()).Contains("login");
		}

		// Unknown school.
		var unknown = await DeleteNowAsync(superAdmin, Guid.NewGuid(), "Retention Friskole");
		await Assert.That(unknown.StatusCode).IsEqualTo(HttpStatusCode.NotFound);

		await Assert.That(await RowCountAsync(schoolId)).IsEqualTo(rows + 1);
		await Assert.That(await FileCountAsync(schoolId)).IsEqualTo(SchoolDeletionService.StoragePrefixes(schoolId).Count);
		await Assert.That(await DeletionRecordsAsync(schoolId)).IsEmpty();
	}
}
