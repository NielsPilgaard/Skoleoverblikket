using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Models;
using Stripe;
using Stripe.Checkout;
using LocalSubscription = Skoleoverblikket.Api.Models.Subscription;
using StripeSubscription = Stripe.Subscription;

namespace Skoleoverblikket.Api.Services;

/// <summary>
/// Thrown when subscription/module operations fail due to missing or inconsistent
/// server-side configuration or data (e.g. unconfigured Stripe prices, missing Stripe
/// subscription items) rather than an invalid client request.
/// </summary>
public sealed class SubscriptionConfigurationException(string message) : Exception(message);

public enum FreeAccessResult
{
	Granted,
	SchoolNotFound,
	LastDayInPast,
	PaidSubscriptionActive,
}

public sealed class SubscriptionService(
	AppDbContext db,
	IOptions<StripeOptions> stripeOptions,
	ILogger<SubscriptionService> logger,
	CustomerService customerService,
	SessionService sessionService,
	Stripe.BillingPortal.SessionService billingPortalSessionService,
	SubscriptionItemService subscriptionItemService,
	Stripe.SubscriptionService stripeSubscriptionService,
	PartnerService partners)
{
	public const int TrialDays = 30;

	/// <summary>
	/// True when the school may make changes: a paid subscription, a running trial, or free access
	/// from a superadmin. <see cref="Tenancy.SubscriptionAccessFilter"/> enforces this on every write.
	/// </summary>
	public static bool HasAccess(LocalSubscription sub, DateTimeOffset now) =>
		sub.Status == SubscriptionStatus.Active || IsTrialing(sub, now) || HasFreeAccess(sub, now);

	public static bool IsTrialing(LocalSubscription sub, DateTimeOffset now) =>
		sub.Status == SubscriptionStatus.Trialing && sub.TrialEnd > now;

	public static bool HasFreeAccess(LocalSubscription sub, DateTimeOffset now) =>
		sub.FreeAccessGrantedAt is not null
		&& (sub.FreeAccessLastDay is not { } lastDay || SchoolDayCalendar.DanishDate(now) <= lastDay);

	/// <summary>
	/// True when the school pays for its subscription, also when it subscribed early and the first charge is
	/// still ahead. False on a trial or free access.
	/// </summary>
	public Task<bool> IsPayingAsync(Guid schoolId, CancellationToken cancellationToken = default) =>
		db.Subscriptions.AnyAsync(s => s.SchoolId == schoolId && s.Status == SubscriptionStatus.Active, cancellationToken);

	// Midnight UTC after the last day: close enough for Stripe's first charge and a 90-day clock.
	private static DateTimeOffset FreeAccessEnd(DateOnly lastDay) =>
		new(lastDay.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

	/// <summary>
	/// Gives the school free base access through <paramref name="lastDay"/> (null: no end date),
	/// replacing any earlier grant. Modules are not included. Refused while the school has a Stripe
	/// subscription that isn't canceled (paying, past due or in a Stripe trial), so free access never
	/// runs alongside a paid subscription.
	/// </summary>
	public async Task<FreeAccessResult> GrantFreeAccessAsync(Guid schoolId, DateOnly? lastDay, CancellationToken cancellationToken = default)
	{
		var now = DateTimeOffset.UtcNow;
		if (lastDay < SchoolDayCalendar.DanishDate(now))
		{
			return FreeAccessResult.LastDayInPast;
		}

		// Superadmin acts across tenants, so the school is looked up outside the tenant filter.
		if (!await db.Schools.IgnoreQueryFilters().AnyAsync(s => s.Id == schoolId, cancellationToken))
		{
			return FreeAccessResult.SchoolNotFound;
		}

		await GetOrCreateAsync(schoolId, cancellationToken);
		await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
		var sub = await LockSubscriptionForUpdateAsync(schoolId, cancellationToken);
		if (sub is null)
		{
			return FreeAccessResult.SchoolNotFound; // Deleted since the check above.
		}

		if (sub.Status == SubscriptionStatus.Active
			|| (sub.StripeSubscriptionId is not null && sub.Status != SubscriptionStatus.Canceled))
		{
			return FreeAccessResult.PaidSubscriptionActive;
		}

		sub.FreeAccessGrantedAt = now;
		sub.FreeAccessLastDay = lastDay;

		// The data retention clock (SchoolDeletionService) of a canceled school or an ended trial
		// restarts when the free access ends.
		if (sub.Status == SubscriptionStatus.Canceled || sub.CanceledAt is not null)
		{
			sub.CanceledAt = lastDay is { } day ? FreeAccessEnd(day) : null;
			sub.DeletionWarningSentAt = null;
		}

		sub.UpdatedAt = now;
		await db.SaveChangesAsync(cancellationToken);
		await transaction.CommitAsync(cancellationToken);
		return FreeAccessResult.Granted;
	}

	/// <summary>Ends the school's free access now. False when the school has no subscription.</summary>
	public async Task<bool> RevokeFreeAccessAsync(Guid schoolId, CancellationToken cancellationToken = default)
	{
		await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
		var sub = await LockSubscriptionForUpdateAsync(schoolId, cancellationToken);
		if (sub is null)
		{
			return false;
		}

		var now = DateTimeOffset.UtcNow;
		if ((sub.Status == SubscriptionStatus.Canceled || sub.CanceledAt is not null) && HasFreeAccess(sub, now))
		{
			sub.CanceledAt = now;
			sub.DeletionWarningSentAt = null;
		}

		sub.FreeAccessGrantedAt = null;
		sub.FreeAccessLastDay = null;
		sub.UpdatedAt = now;
		await db.SaveChangesAsync(cancellationToken);
		await transaction.CommitAsync(cancellationToken);
		return true;
	}

	/// <summary>
	/// Starts the data retention clock (<see cref="SchoolDeletionService"/>) for schools whose trial
	/// ended without a subscription. The clock starts when this first sees the ended trial, never at
	/// the old trial end, so a school always gets the full retention period. Spans every school:
	/// <see cref="LocalSubscription"/> is not tenant-scoped.
	/// </summary>
	public async Task<int> StartEndedTrialClocksAsync(DateTimeOffset now, CancellationToken cancellationToken)
	{
		var utcNow = now.ToUniversalTime();
		var today = SchoolDayCalendar.DanishDate(now);
		return await db.Subscriptions
			.Where(s => s.CanceledAt == null
				&& s.Status == SubscriptionStatus.Trialing
				&& s.StripeSubscriptionId == null
				&& s.FirstPaidAt == null
				&& s.TrialEnd <= utcNow
				&& (s.FreeAccessGrantedAt == null || s.FreeAccessLastDay < today))
			.ExecuteUpdateAsync(set => set.SetProperty(s => s.CanceledAt, utcNow), cancellationToken);
	}

	/// <summary>
	/// A new school's trial: <see cref="TrialDays"/>, or longer through a partner's link. Signup saves it
	/// with the school; the caller adds it.
	/// </summary>
	public static LocalSubscription NewTrial(Guid schoolId, int? trialDays = null) => new()
	{
		Id = Guid.NewGuid(),
		SchoolId = schoolId,
		Status = SubscriptionStatus.Trialing,
		TrialEnd = DateTimeOffset.UtcNow.AddDays(trialDays ?? TrialDays),
	};

	/// <summary>
	/// Returns the subscription for the given school, creating a Trialing record if none exists.
	/// </summary>
	public async Task<LocalSubscription> GetOrCreateAsync(Guid schoolId, CancellationToken cancellationToken = default)
	{
		var sub = await db.Subscriptions.FirstOrDefaultAsync(s => s.SchoolId == schoolId, cancellationToken);
		if (sub is not null)
		{
			return sub;
		}

		var school = await db.Schools.IgnoreQueryFilters().FirstOrDefaultAsync(s => s.Id == schoolId, cancellationToken)
					 ?? throw new InvalidOperationException($"School {schoolId} not found");

		sub = NewTrial(schoolId);

		db.Subscriptions.Add(sub);

		try
		{
			await db.SaveChangesAsync(cancellationToken);
			return sub;
		}
		catch (DbUpdateException)
		{
			// Race condition: another request created the subscription. Fetch and return it.
			var existingSub = await db.Subscriptions.FirstOrDefaultAsync(s => s.SchoolId == schoolId, cancellationToken);
			if (existingSub is not null)
			{
				return existingSub;
			}

			throw;
		}
	}

	/// <summary>
	/// Creates a Stripe Checkout session for the given school.
	/// </summary>
	public async Task<string> CreateCheckoutSessionAsync(
		Guid schoolId,
		BillingInterval interval,
		string successUrl,
		string cancelUrl,
		CancellationToken cancellationToken = default)
	{
		var sub = await GetOrCreateAsync(schoolId, cancellationToken);
		var school = await db.Schools.IgnoreQueryFilters().FirstAsync(s => s.Id == schoolId, cancellationToken);

		var priceId = interval switch
		{
			BillingInterval.Monthly => stripeOptions.Value.BasePriceIdMonthly,
			BillingInterval.Yearly => stripeOptions.Value.BasePriceIdYearly,
			_ => throw new ArgumentOutOfRangeException(nameof(interval), interval, "Unsupported billing interval."),
		};

		// Interval is persisted only once checkout completes (HandleCheckoutCompletedAsync),
		// verified against the actual Stripe subscription price rather than trusted from
		// session metadata — writing it here would leave a stale Interval if the customer
		// abandons checkout. Metadata still carries "interval" for dashboard debugging only.

		// Ensure Stripe customer exists
		var customerId = sub.StripeCustomerId;
		if (customerId is null)
		{
			var customer = await customerService.CreateAsync(new CustomerCreateOptions
			{
				Email = school.ContactEmail,
				Name = school.Name,
				Metadata = new Dictionary<string, string> { ["school_id"] = schoolId.ToString() },
			}, cancellationToken: cancellationToken);
			customerId = customer.Id;
			sub.StripeCustomerId = customerId;
			await db.SaveChangesAsync(cancellationToken);
		}

		var options = new SessionCreateOptions
		{
			Customer = customerId,
			Mode = "subscription",
			LineItems =
			[
				new SessionLineItemOptions
				{
					Price = priceId,
					Quantity = 1,
				},
			],
			SuccessUrl = successUrl,
			CancelUrl = cancelUrl,
			Metadata = new Dictionary<string, string>
			{
				["school_id"] = schoolId.ToString(),
				["interval"] = interval.ToString(),
			},
			PaymentMethodCollection = "always",
			SubscriptionData = FirstChargeAt(sub, DateTimeOffset.UtcNow) is { } firstCharge
				? new SessionSubscriptionDataOptions
				{
					TrialEnd = firstCharge.UtcDateTime,
					Metadata = new Dictionary<string, string> { ["school_id"] = schoolId.ToString() },
				}
				: null,
		};

		var session = await sessionService.CreateAsync(options, cancellationToken: cancellationToken);

		return session.Url ?? throw new InvalidOperationException("Stripe session URL is null");
	}

	// A school that subscribes during its trial or dated free access isn't charged until the later
	// of the two ends. Stripe needs a trial_end at least 2 days and at most 730 days out; an end
	// sooner is charged right away, later is capped. No-end-date free access alone is charged right
	// away, since the school has chosen to pay.
	private static DateTimeOffset? FirstChargeAt(LocalSubscription sub, DateTimeOffset now)
	{
		DateTimeOffset? end = IsTrialing(sub, now) ? sub.TrialEnd : null;
		if (HasFreeAccess(sub, now) && sub.FreeAccessLastDay is { } lastDay
			&& (end is null || FreeAccessEnd(lastDay) > end))
		{
			end = FreeAccessEnd(lastDay);
		}

		if (end is not { } firstCharge || firstCharge < now.AddDays(2))
		{
			return null;
		}

		var latest = now.AddDays(730);
		return firstCharge < latest ? firstCharge : latest;
	}

	/// <summary>
	/// Switches a school's subscription (base plan + all active module items) to the target
	/// billing interval in one Stripe update call. Replaces reliance on Stripe Portal's native
	/// plan-switch UI, which only targets a single subscription item — with our base+module-items
	/// model that would silently leave module items on the old interval (verified in task 42).
	///
	/// Stripe cannot change an item's recurring interval without resetting the billing cycle
	/// anchor to now (confirmed against the real Stripe test API, see BillingProrationTests.cs —
	/// the API rejects BillingCycleAnchor="unchanged" for an interval change), so this always
	/// invoices the customer immediately for the new interval. ProrationBehavior="create_prorations"
	/// (not "none") makes that immediate invoice fair: it credits the unused time already paid on
	/// the old plan and only charges the difference — e.g. switching monthly->yearly on day 3 of
	/// the month charges the yearly price minus a credit for the ~27 unused days on the old monthly
	/// plan, not the full yearly amount. The renewal date still moves to "now + new interval";
	/// callers must not assume it's preserved.
	/// </summary>
	public async Task SwitchIntervalAsync(Guid schoolId, BillingInterval targetInterval, CancellationToken cancellationToken = default)
	{
		await using var lockTransaction = await db.Database.BeginTransactionAsync(cancellationToken);

		var sub = await LockSubscriptionForUpdateAsync(schoolId, cancellationToken)
			?? throw new InvalidOperationException($"Subscription not found for school {schoolId}.");
		await db.Entry(sub).Collection(s => s.ActiveModules).LoadAsync(cancellationToken);

		if (sub.Status != SubscriptionStatus.Active)
		{
			throw new InvalidOperationException("School does not have an active paid subscription.");
		}

		if (sub.StripeSubscriptionId is null)
		{
			throw new InvalidOperationException("School does not have an active Stripe subscription.");
		}

		if (sub.Interval == targetInterval)
		{
			return;
		}

		var targetBasePriceId = targetInterval switch
		{
			BillingInterval.Monthly => stripeOptions.Value.BasePriceIdMonthly,
			BillingInterval.Yearly => stripeOptions.Value.BasePriceIdYearly,
			_ => throw new ArgumentOutOfRangeException(nameof(targetInterval), targetInterval, "Unsupported billing interval."),
		};

		var stripeSub = await stripeSubscriptionService.GetAsync(sub.StripeSubscriptionId, cancellationToken: cancellationToken);
		var baseItem = stripeSub.Items?.Data?.FirstOrDefault(i =>
			i.Price?.Id == stripeOptions.Value.BasePriceIdMonthly || i.Price?.Id == stripeOptions.Value.BasePriceIdYearly)
			?? throw new SubscriptionConfigurationException($"No base-plan item found on Stripe subscription {sub.StripeSubscriptionId}.");

		var items = new List<SubscriptionItemOptions>
		{
			new() { Id = baseItem.Id, Price = targetBasePriceId },
		};

		foreach (var moduleItem in sub.ActiveModules.Where(m => !m.IsAdminOverride))
		{
			var modulePriceId = ResolveModulePriceId(moduleItem.Module, targetInterval);

			if (string.IsNullOrEmpty(moduleItem.StripeSubscriptionItemId))
			{
				throw new SubscriptionConfigurationException($"Module {moduleItem.Module} on subscription {sub.Id} has no Stripe subscription item ID — cannot switch interval.");
			}

			items.Add(new SubscriptionItemOptions { Id = moduleItem.StripeSubscriptionItemId, Price = modulePriceId });
		}

		// create_prorations (not "none"): switching interval always resets the billing cycle to
		// now (Stripe has no way to change an item's recurring interval and keep the cycle
		// unchanged), which would otherwise invoice the customer for the full new-interval price
		// today with no credit for time already paid on the old plan. Prorating credits that
		// unused time so the immediate invoice only charges the difference.
		var updated = await stripeSubscriptionService.UpdateAsync(sub.StripeSubscriptionId, new SubscriptionUpdateOptions
		{
			Items = items,
			ProrationBehavior = "create_prorations",
		}, cancellationToken: cancellationToken);

		ApplyIntervalFromBasePlan(sub, updated);
		sub.UpdatedAt = DateTimeOffset.UtcNow;
		await db.SaveChangesAsync(cancellationToken);
		await lockTransaction.CommitAsync(cancellationToken);
	}

	// Postgres row lock (SELECT ... FOR UPDATE) on the single Subscription row, held for the
	// duration of the caller's transaction. Serializes SwitchIntervalAsync against AddModuleAsync
	// so a concurrent module add can't read a stale sub.Interval mid-switch and price the new
	// Stripe item on the interval that's about to change out from under it. Webhooks and free access
	// take the same lock: a decision made on an old copy of the row could start the deletion clock of
	// a school that just paid, or stop it for one that just canceled.
	private Task<LocalSubscription?> LockSubscriptionForUpdateAsync(Guid schoolId, CancellationToken cancellationToken) =>
		LockAsync($"SELECT * FROM \"Subscriptions\" WHERE \"SchoolId\" = {schoolId} FOR UPDATE", cancellationToken);

	// Null when the school has replaced this Stripe subscription, also while this waited for the lock.
	private Task<LocalSubscription?> LockByStripeSubscriptionAsync(string stripeSubscriptionId, CancellationToken cancellationToken) =>
		LockAsync($"SELECT * FROM \"Subscriptions\" WHERE \"StripeSubscriptionId\" = {stripeSubscriptionId} FOR UPDATE", cancellationToken);

	private async Task<LocalSubscription?> LockAsync(FormattableString query, CancellationToken cancellationToken)
	{
		var sub = await db.Subscriptions.FromSqlInterpolated(query).FirstOrDefaultAsync(cancellationToken);
		if (sub is not null)
		{
			// EF keeps the values of a row it read before the lock.
			await db.Entry(sub).ReloadAsync(cancellationToken);
		}

		return sub;
	}

	/// <summary>
	/// Creates a Stripe billing portal session for the given school. Plan/interval switching
	/// must stay disabled on the Portal configuration (Dashboard → Settings → Billing → Customer
	/// portal) — see SwitchIntervalAsync for why, and use that endpoint for interval changes
	/// instead. Portal here is for payment method updates and cancellation only.
	/// </summary>
	public async Task<string> CreateBillingPortalSessionAsync(
		Guid schoolId,
		string returnUrl,
		CancellationToken cancellationToken = default)
	{
		var sub = await GetOrCreateAsync(schoolId, cancellationToken);

		if (sub.StripeCustomerId is null)
		{
			throw new InvalidOperationException("No Stripe customer for this school — subscribe first.");
		}

		var session = await billingPortalSessionService.CreateAsync(new Stripe.BillingPortal.SessionCreateOptions
		{
			Customer = sub.StripeCustomerId,
			ReturnUrl = returnUrl,
		}, cancellationToken: cancellationToken);

		return session.Url ?? throw new InvalidOperationException("Stripe billing portal session URL is null");
	}

	/// <summary>
	/// Returns the active module names for the given school's subscription.
	/// During a valid trial, all modules are returned so schools can evaluate every feature.
	/// ModuleAccessFilter enforces this list server side.
	/// </summary>
	public async Task<IReadOnlyList<string>> GetActiveModulesAsync(Guid schoolId, CancellationToken cancellationToken = default)
	{
		var sub = await db.Subscriptions
			.Include(s => s.ActiveModules)
			.FirstOrDefaultAsync(s => s.SchoolId == schoolId, cancellationToken);

		// No row yet: the school hasn't opened billing, and GetOrCreateAsync would start a fresh trial.
		if (sub is null)
		{
			return Enum.GetNames<SubscriptionModule>();
		}

		var now = DateTimeOffset.UtcNow;
		if (IsTrialing(sub, now))
		{
			return Enum.GetNames<SubscriptionModule>();
		}

		// Free access covers the base plan only, so modules come from admin overrides. Stripe items
		// left over from a canceled subscription don't count.
		var freeAccessOnly = sub.Status != SubscriptionStatus.Active && HasFreeAccess(sub, now);
		return sub.ActiveModules
			.Where(m => !freeAccessOnly || m.IsAdminOverride)
			.Select(m => m.Module.ToString())
			.ToList();
	}

	public async Task<bool> IsModuleActiveAsync(Guid schoolId, SubscriptionModule module, CancellationToken cancellationToken = default) =>
		(await GetActiveModulesAsync(schoolId, cancellationToken)).Contains(module.ToString());

	/// <summary>
	/// Adds a module to the school's subscription via Stripe, then records it in DB.
	/// </summary>
	public async Task AddModuleAsync(Guid schoolId, SubscriptionModule module, CancellationToken cancellationToken = default)
	{
		await using var lockTransaction = await db.Database.BeginTransactionAsync(cancellationToken);

		var sub = await LockSubscriptionForUpdateAsync(schoolId, cancellationToken)
			?? throw new InvalidOperationException($"Subscription not found for school {schoolId}.");
		await db.Entry(sub).Collection(s => s.ActiveModules).LoadAsync(cancellationToken);

		if (sub.Status != SubscriptionStatus.Active)
		{
			throw new InvalidOperationException("School does not have an active paid subscription. Modules can only be added to an active subscription.");
		}

		if (sub.StripeSubscriptionId is null)
		{
			throw new InvalidOperationException("School does not have an active Stripe subscription.");
		}

		var priceId = ResolveModulePriceId(module, sub.Interval);

		if (sub.ActiveModules.Any(m => m.Module == module))
		{
			return;
		}

		var item = await subscriptionItemService.CreateAsync(new SubscriptionItemCreateOptions
		{
			Subscription = sub.StripeSubscriptionId,
			Price = priceId,
			Quantity = 1,
		}, cancellationToken: cancellationToken);

		db.SubscriptionModuleItems.Add(new SubscriptionModuleItem
		{
			Id = Guid.NewGuid(),
			SubscriptionId = sub.Id,
			Module = module,
			StripeSubscriptionItemId = item.Id,
		});

		try
		{
			await db.SaveChangesAsync(cancellationToken);
			await lockTransaction.CommitAsync(cancellationToken);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			// Compensate: remove the Stripe item so billing matches DB state.
			// Catches CommitAsync failures too, not just DbUpdateException from SaveChangesAsync —
			// either leaves the Stripe item created with no matching DB row.
			logger.LogWarning(ex, "AddModuleAsync: DB save/commit failed after Stripe item {ItemId} created for school {SchoolId}, module {Module}. Removing Stripe item.", item.Id, schoolId, module);
			try
			{
				await subscriptionItemService.DeleteAsync(item.Id, new SubscriptionItemDeleteOptions(), cancellationToken: cancellationToken);
			}
			catch (Exception stripeEx)
			{
				logger.LogError(stripeEx, "AddModuleAsync: compensation delete of Stripe item {ItemId} also failed — manual cleanup required.", item.Id);
			}

			throw;
		}
	}

	/// <summary>
	/// Removes a module from the school's subscription via Stripe, then removes it from DB.
	/// </summary>
	public async Task RemoveModuleAsync(Guid schoolId, SubscriptionModule module, CancellationToken cancellationToken = default)
	{
		var sub = await db.Subscriptions
			.Include(s => s.ActiveModules)
			.FirstOrDefaultAsync(s => s.SchoolId == schoolId, cancellationToken)
			?? throw new InvalidOperationException($"Subscription not found for school {schoolId}.");

		var moduleItem = sub.ActiveModules.FirstOrDefault(m => m.Module == module);
		if (moduleItem is null)
		{
			return;
		}

		var stripeItemId = (!moduleItem.IsAdminOverride) ? moduleItem.StripeSubscriptionItemId : null;

		db.SubscriptionModuleItems.Remove(moduleItem);
		await db.SaveChangesAsync(cancellationToken);

		if (stripeItemId is not null)
		{
			await subscriptionItemService.DeleteAsync(
				stripeItemId,
				new SubscriptionItemDeleteOptions(),
				cancellationToken: cancellationToken);
		}
	}

	/// <summary>
	/// Grants a module to a school via admin override — no Stripe charge.
	/// </summary>
	public async Task GrantModuleOverrideAsync(Guid schoolId, SubscriptionModule module, CancellationToken cancellationToken = default)
	{
		var sub = await db.Subscriptions
			.Include(s => s.ActiveModules)
			.FirstOrDefaultAsync(s => s.SchoolId == schoolId, cancellationToken)
			?? await GetOrCreateAsync(schoolId, cancellationToken);

		// Re-fetch with modules if GetOrCreateAsync was called
		if (!db.Entry(sub).Collection(s => s.ActiveModules).IsLoaded)
		{
			await db.Entry(sub).Collection(s => s.ActiveModules).LoadAsync(cancellationToken);
		}

		if (sub.ActiveModules.Any(m => m.Module == module))
		{
			return;
		}

		db.SubscriptionModuleItems.Add(new SubscriptionModuleItem
		{
			Id = Guid.NewGuid(),
			SubscriptionId = sub.Id,
			Module = module,
			IsAdminOverride = true,
		});

		try
		{
			await db.SaveChangesAsync(cancellationToken);
		}
		catch (DbUpdateException)
		{
			// Concurrent request inserted the same module — treat as no-op.
			var alreadyExists = await db.SubscriptionModuleItems
				.AnyAsync(m => m.SubscriptionId == sub.Id && m.Module == module, cancellationToken);
			if (!alreadyExists)
			{
				throw;
			}

			logger.LogDebug("GrantModuleOverrideAsync: duplicate insert for school {SchoolId}, module {Module} — ignored", schoolId, module);
		}
	}

	/// <summary>
	/// Processes a Stripe webhook event and updates the local subscription record.
	/// </summary>
	public async Task HandleWebhookAsync(Event stripeEvent, CancellationToken cancellationToken = default)
	{
		switch (stripeEvent.Type)
		{
			case EventTypes.CheckoutSessionCompleted:
				{
					if (stripeEvent.Data.Object is Session session)
					{
						await HandleCheckoutCompletedAsync(session, cancellationToken);
					}

					break;
				}

			case EventTypes.CustomerSubscriptionUpdated:
			case EventTypes.CustomerSubscriptionDeleted:
				{
					if (stripeEvent.Data.Object is StripeSubscription stripeSub)
					{
						await HandleSubscriptionChangedAsync(stripeSub, cancellationToken);
					}

					break;
				}

			case EventTypes.InvoicePaymentSucceeded:
				{
					if (stripeEvent.Data.Object is Invoice invoice)
					{
						await HandleInvoicePaymentSucceededAsync(invoice, stripeEvent.Created, cancellationToken);
					}

					break;
				}

			case EventTypes.InvoicePaymentFailed:
				{
					if (stripeEvent.Data.Object is Invoice failedInvoice)
					{
						await HandleInvoicePaymentFailedAsync(failedInvoice, cancellationToken);
					}

					break;
				}

			case EventTypes.ChargeRefunded:
				{
					if (stripeEvent.Data.Object is Charge { InvoiceId: not null } charge)
					{
						await partners.RecordRefundAsync(
							charge.InvoiceId, charge.Amount, charge.AmountRefunded, ToUtc(stripeEvent.Created), cancellationToken);
					}

					break;
				}

			default:
				logger.LogDebug("Unhandled Stripe event type: {Type}", stripeEvent.Type);
				break;
		}
	}

	private async Task HandleCheckoutCompletedAsync(Session session, CancellationToken cancellationToken)
	{
		if (!session.Metadata.TryGetValue("school_id", out var schoolIdStr)
			|| !Guid.TryParse(schoolIdStr, out var schoolId))
		{
			logger.LogWarning("CheckoutSessionCompleted missing school_id metadata");
			return;
		}

		// Asked before the lock, so a slow answer from Stripe doesn't hold the row.
		var stripeSub = session.SubscriptionId is null
			? null
			: await stripeSubscriptionService.GetAsync(session.SubscriptionId, cancellationToken: cancellationToken);

		await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
		var sub = await LockSubscriptionForUpdateAsync(schoolId, cancellationToken);
		if (sub is null)
		{
			logger.LogWarning("SubscriptionService.HandleCheckoutCompletedAsync: Subscription not found for SchoolId {SchoolId}, SessionId {SessionId}", schoolId, session.Id);
			return;
		}

		sub.StripeCustomerId ??= session.CustomerId;
		sub.StripeSubscriptionId = session.SubscriptionId;
		SetStatus(sub, SubscriptionStatus.Active);

		if (stripeSub is not null)
		{
			ApplyIntervalFromBasePlan(sub, stripeSub);
		}

		sub.UpdatedAt = DateTimeOffset.UtcNow;
		await db.SaveChangesAsync(cancellationToken);
		await transaction.CommitAsync(cancellationToken);
	}

	private string ResolveModulePriceId(SubscriptionModule module, BillingInterval interval)
	{
		if (!stripeOptions.Value.ModulePriceIds.TryGetValue(module.ToString(), out var intervalPrices)
			|| !intervalPrices.TryGetValue(interval.ToString(), out var priceId)
			|| string.IsNullOrEmpty(priceId))
		{
			throw new SubscriptionConfigurationException($"No Stripe price configured for module {module} ({interval}).");
		}

		return priceId;
	}

	// Detects billing cadence from the base-plan line item specifically (matched by price ID) —
	// not "any recurring item" — since a module item could otherwise be mistaken for the base
	// plan and make later AddModuleAsync calls buy the wrong-interval module Price.
	private void ApplyIntervalFromBasePlan(LocalSubscription sub, StripeSubscription stripeSub)
	{
		var basePriceIds = stripeSub.Items?.Data?.Select(i => i.Price?.Id);
		if (basePriceIds?.Contains(stripeOptions.Value.BasePriceIdYearly) == true)
		{
			sub.Interval = BillingInterval.Yearly;
		}
		else if (basePriceIds?.Contains(stripeOptions.Value.BasePriceIdMonthly) == true)
		{
			sub.Interval = BillingInterval.Monthly;
		}
		else
		{
			// Logged as an error, not a warning: this means BasePriceIdMonthly/BasePriceIdYearly in
			// config no longer match any item on a real Stripe subscription — likely a price ID
			// rotation that wasn't updated in config. Every call site (checkout, interval switch,
			// webhook) hits this silently otherwise, freezing Interval as stale with no other signal.
			logger.LogError("SubscriptionService.ApplyIntervalFromBasePlan: no base-plan price item found for StripeSubscriptionId {StripeSubscriptionId} — Interval left stale at {Interval}. Check Stripe:BasePriceIdMonthly/BasePriceIdYearly config against the actual Stripe subscription items.", stripeSub.Id, sub.Interval);
		}
	}

	private async Task HandleSubscriptionChangedAsync(StripeSubscription stripeSub, CancellationToken cancellationToken)
	{
		await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
		var sub = await LockByStripeSubscriptionAsync(stripeSub.Id, cancellationToken);
		if (sub is null)
		{
			logger.LogWarning("SubscriptionService.HandleSubscriptionChangedAsync: Subscription not found for StripeSubscriptionId {StripeSubscriptionId}", stripeSub.Id);
			return;
		}

		var newStatus = stripeSub.Status switch
		{
			"active" => SubscriptionStatus.Active,
			"trialing" => SubscriptionStatus.Trialing,
			"past_due" => SubscriptionStatus.PastDue,
			"canceled" => SubscriptionStatus.Canceled,
			"unpaid" => SubscriptionStatus.Unpaid,
			_ => sub.Status,
		};

		// Never downgrade Active to Trialing via a subscription.updated event —
		// Stripe keeps the subscription in "trialing" state when adding items mid-trial,
		// which would undo the Active status written by checkout.session.completed.
		if (sub.Status == SubscriptionStatus.Active && newStatus == SubscriptionStatus.Trialing)
		{
			newStatus = SubscriptionStatus.Active;
		}

		SetStatus(sub, newStatus);

		ApplyIntervalFromBasePlan(sub, stripeSub);

		// Stripe SDK returns DateTime.MinValue when unset — treat that as null
		sub.CurrentPeriodEnd = stripeSub.CurrentPeriodEnd > DateTime.UnixEpoch
			? stripeSub.CurrentPeriodEnd
			: null;
		sub.UpdatedAt = DateTimeOffset.UtcNow;
		await db.SaveChangesAsync(cancellationToken);
		await transaction.CommitAsync(cancellationToken);
	}

	private static DateTimeOffset ToUtc(DateTime stripeTime) => new(DateTime.SpecifyKind(stripeTime, DateTimeKind.Utc));

	/// <summary>
	/// What the school paid without VAT, in øre. AmountPaid, not the invoice total: credit from an earlier
	/// invoice was already counted when it was paid. Our prices include 25 % VAT, and Stripe only splits it
	/// out when tax is set up there.
	/// </summary>
	private static long PaidExVat(Invoice invoice) =>
		invoice.TotalExcludingTax is { } exVat && exVat != invoice.Total && invoice.Total > 0
			? (long)Math.Round((decimal)invoice.AmountPaid * exVat / invoice.Total, MidpointRounding.AwayFromZero)
			: (long)Math.Round(invoice.AmountPaid / 1.25m, MidpointRounding.AwayFromZero);

	/// <summary>
	/// Marks the school's first payment and adds the partner's commission. The caller saves both together,
	/// so a webhook Stripe resends after a failure starts over.
	/// </summary>
	private async Task RecordPaymentAsync(LocalSubscription sub, Invoice invoice, DateTime eventCreated, CancellationToken cancellationToken)
	{
		if (invoice.AmountPaid <= 0)
		{
			return;
		}

		var paidAt = ToUtc(invoice.StatusTransitions?.PaidAt ?? eventCreated);
		if (sub.FirstPaidAt is not { } firstPaidAt || paidAt < firstPaidAt)
		{
			sub.FirstPaidAt = firstPaidAt = paidAt;
		}

		await partners.AddCommissionAsync(sub.SchoolId, invoice.Id, PaidExVat(invoice), paidAt, firstPaidAt, cancellationToken);
	}

	private async Task HandleInvoicePaymentSucceededAsync(Invoice invoice, DateTime eventCreated, CancellationToken cancellationToken)
	{
		if (invoice.SubscriptionId is null)
		{
			return;
		}

		await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
		var sub = await LockByStripeSubscriptionAsync(invoice.SubscriptionId, cancellationToken);
		if (sub is null)
		{
			// The first payment can arrive before checkout.session.completed has linked the Stripe
			// subscription. The customer is saved before checkout, so the payment is still counted. The
			// status waits for the checkout event.
			var byCustomer = invoice.CustomerId is null
				? null
				: await LockAsync($"SELECT * FROM \"Subscriptions\" WHERE \"StripeCustomerId\" = {invoice.CustomerId} FOR UPDATE", cancellationToken);
			if (byCustomer is not null)
			{
				await RecordPaymentAsync(byCustomer, invoice, eventCreated, cancellationToken);
				await db.SaveChangesAsync(cancellationToken);
				await transaction.CommitAsync(cancellationToken);
				return;
			}

			logger.LogWarning("SubscriptionService.HandleInvoicePaymentSucceededAsync: Subscription not found for StripeSubscriptionId {StripeSubscriptionId}, InvoiceId {InvoiceId}", invoice.SubscriptionId, invoice.Id);
			return;
		}

		await RecordPaymentAsync(sub, invoice, eventCreated, cancellationToken);
		// Stripe never reopens a canceled subscription, so this invoice is late or an old one. It was still paid.
		if (sub.Status == SubscriptionStatus.Canceled)
		{
			await db.SaveChangesAsync(cancellationToken);
			await transaction.CommitAsync(cancellationToken);
			return;
		}

		SetStatus(sub, SubscriptionStatus.Active);
		sub.UpdatedAt = DateTimeOffset.UtcNow;
		await db.SaveChangesAsync(cancellationToken);
		await transaction.CommitAsync(cancellationToken);
	}

	private async Task HandleInvoicePaymentFailedAsync(Invoice invoice, CancellationToken cancellationToken)
	{
		if (invoice.SubscriptionId is null)
		{
			return;
		}

		await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
		var sub = await LockByStripeSubscriptionAsync(invoice.SubscriptionId, cancellationToken);
		if (sub is null)
		{
			logger.LogWarning("SubscriptionService.HandleInvoicePaymentFailedAsync: Subscription not found for StripeSubscriptionId {StripeSubscriptionId}, InvoiceId {InvoiceId}", invoice.SubscriptionId, invoice.Id);
			return;
		}

		// As above: a canceled subscription stays canceled.
		if (sub.Status == SubscriptionStatus.Canceled)
		{
			return;
		}

		SetStatus(sub, SubscriptionStatus.PastDue);
		sub.UpdatedAt = DateTimeOffset.UtcNow;
		await db.SaveChangesAsync(cancellationToken);
		await transaction.CommitAsync(cancellationToken);
	}

	// CanceledAt starts the data retention clock (SchoolDeletionService). Only a return to a paying
	// or trial state stops it: a late past_due/unpaid event for the old Stripe subscription must not
	// make a canceled school keep its data forever. Unpaid means Stripe has given up collecting, so it
	// starts the clock too; past_due is still being retried and does not. Canceling during dated free access starts the
	// clock when that access ends, as when free access is given to a canceled school.
	private void SetStatus(LocalSubscription sub, SubscriptionStatus status)
	{
		if (status is SubscriptionStatus.Canceled or SubscriptionStatus.Unpaid)
		{
			var now = DateTimeOffset.UtcNow;
			sub.CanceledAt ??= HasFreeAccess(sub, now) && sub.FreeAccessLastDay is { } lastDay
				? FreeAccessEnd(lastDay)
				: now;
		}
		else if (status is SubscriptionStatus.Active or SubscriptionStatus.Trialing)
		{
			sub.CanceledAt = null;
			sub.DeletionWarningSentAt = null;
		}

		sub.Status = status;
	}
}
