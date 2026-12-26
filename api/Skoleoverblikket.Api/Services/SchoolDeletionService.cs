using System.Globalization;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Options;
using Skoleoverblikket.Api.Auth;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Email;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Storage;
using Skoleoverblikket.Api.Tenancy;

namespace Skoleoverblikket.Api.Services;

/// <summary>
/// Enforces the privacy policy's promise: a school's data is kept for
/// <see cref="RetentionPeriod"/> after its subscription ends, then permanently deleted. Ended means
/// canceled, given up on as unpaid, or a trial that never became a subscription.
/// Admins are emailed <see cref="WarningNotice"/> before, and deletion never happens until that
/// email has gone out at least <see cref="WarningNotice"/> ago.
///
/// This is the one writer that deletes every feature's rows. That breaks the "owning service is
/// the only writer" rule on purpose: deleting a whole school is not a feature operation, and going
/// through 20 services would leave the wipe half done whenever one of them is skipped.
///
/// The job pins the scope to the school with <see cref="HttpTenantContext.UseBackgroundTenant"/>
/// (see <see cref="SchoolRetentionJob"/>). <see cref="DeleteNowAsync"/> runs in a superadmin's
/// request instead, so the deletion itself names the school in every query.
/// </summary>
public sealed class SchoolDeletionService(
	AppDbContext db,
	ITenantContext tenant,
	IObjectStorage storage,
	KeycloakAdminService keycloak,
	IEmailSender email,
	IOptions<ApplicationOptions> appOptions,
	ILogger<SchoolDeletionService> logger)
{
	/// <summary>Matches "Opbevaring og sletning" in the privacy policy (PrivacyPolicyPage.tsx).</summary>
	public static readonly TimeSpan RetentionPeriod = TimeSpan.FromDays(90);

	public static readonly TimeSpan WarningNotice = TimeSpan.FromDays(7);

	private static readonly CultureInfo Danish = CultureInfo.GetCultureInfo("da-DK");

	public enum Outcome
	{
		NotDue,
		WarningSent,
		StorageFailed,
		AccountsFailed,
		Deleted,
	}

	/// <summary>
	/// Schools whose cancellation is old enough that they need a warning or deletion now.
	/// Reads <see cref="Subscription"/>, which is not tenant-scoped, so this spans every school.
	/// </summary>
	public async Task<IReadOnlyList<Guid>> ListSchoolsDueAsync(DateTimeOffset now, CancellationToken cancellationToken)
	{
		var warnFrom = (now - (RetentionPeriod - WarningNotice)).ToUniversalTime();
		return await db.Subscriptions
			.Where(s => s.CanceledAt != null && s.CanceledAt <= warnFrom)
			.Select(s => s.SchoolId)
			.ToListAsync(cancellationToken);
	}

	/// <summary>Sends the deletion warning or deletes the current school, whichever is due.</summary>
	public async Task<Outcome> ApplyRetentionAsync(DateTimeOffset now, CancellationToken cancellationToken)
	{
		var schoolId = tenant.TenantId;
		var sub = await db.Subscriptions.FirstOrDefaultAsync(s => s.SchoolId == schoolId, cancellationToken);
		// Free access also covers a canceled school: a late Stripe "canceled" event can set CanceledAt
		// after a superadmin granted it.
		if (sub?.CanceledAt is not { } canceledAt
			|| canceledAt > now - (RetentionPeriod - WarningNotice)
			|| SubscriptionService.HasFreeAccess(sub, now)
			|| HasPaidBeforeCheckout(sub))
		{
			return Outcome.NotDue;
		}

		if (sub.DeletionWarningSentAt is not { } warnedAt)
		{
			var deletionDate = Max(canceledAt + RetentionPeriod, now + WarningNotice);

			// Send before saving: if the email fails, nothing is recorded and the next pass retries.
			// A failed save after a sent email only means a duplicate warning, never a silent deletion.
			await SendWarningAsync(deletionDate, cancellationToken);
			sub.DeletionWarningSentAt = now.ToUniversalTime();
			await db.SaveChangesAsync(cancellationToken);
			logger.LogInformation("Sent deletion warning for school {SchoolId}, deletion on {DeletionDate:yyyy-MM-dd}", schoolId, deletionDate);
			return Outcome.WarningSent;
		}

		if (!IsDeletionDue(canceledAt, warnedAt, now))
		{
			return Outcome.NotDue;
		}

		return await DeleteSchoolAsync(
			schoolId,
			now,
			locked => locked is { CanceledAt: { } c, DeletionWarningSentAt: { } w }
				&& IsDeletionDue(c, w, now)
				&& !SubscriptionService.HasFreeAccess(locked, now)
				&& !HasPaidBeforeCheckout(locked),
			cancellationToken);
	}

	/// <summary>
	/// Deletes <see cref="SchoolDeletionRecord"/> rows for schools that can no longer be in any
	/// backup. Not tenant-scoped, so this spans every school.
	/// </summary>
	public Task<int> PruneDeletionRecordsAsync(DateTimeOffset now, CancellationToken cancellationToken)
	{
		var cutoff = (now - SchoolDeletionRecord.BackupRetention).ToUniversalTime();
		return db.SchoolDeletionRecords.Where(r => r.DeletedAt < cutoff).ExecuteDeleteAsync(cancellationToken);
	}

	public enum DeleteNowResult
	{
		Deleted,
		SchoolNotFound,
		NameMismatch,
		CallerBelongsToSchool,
		StripeSubscriptionLive,
		FreeAccessActive,
		StorageFailed,
		AccountsFailed,
	}

	/// <summary>
	/// A superadmin deletes a school now instead of waiting for the retention clock, e.g. a test
	/// school or a GDPR erasure request. Irreversible, so it refuses unless every guard passes:
	/// the typed name matches exactly, the caller has no login in the school (so nobody deletes the
	/// school they work in), Stripe has no live subscription that would keep billing, and no free
	/// access was granted. The subscription guards run again under the row lock.
	/// </summary>
	public async Task<DeleteNowResult> DeleteNowAsync(
		Guid schoolId, string confirmSchoolName, string callerSubject, CancellationToken cancellationToken)
	{
		var now = DateTimeOffset.UtcNow;

		// Schools has no TenantId column to filter on; the explicit Id keeps this to one school.
		var schoolName = await db.Schools.IgnoreQueryFilters()
			.Where(s => s.Id == schoolId)
			.Select(s => s.Name)
			.FirstOrDefaultAsync(cancellationToken);
		if (schoolName is null)
		{
			return DeleteNowResult.SchoolNotFound;
		}

		if (string.IsNullOrWhiteSpace(confirmSchoolName)
			|| !string.Equals(confirmSchoolName.Trim(), schoolName.Trim(), StringComparison.Ordinal))
		{
			return DeleteNowResult.NameMismatch;
		}

		if (await HasLoginInSchoolAsync(schoolId, callerSubject, cancellationToken))
		{
			return DeleteNowResult.CallerBelongsToSchool;
		}

		var sub = await db.Subscriptions.AsNoTracking().FirstOrDefaultAsync(s => s.SchoolId == schoolId, cancellationToken);
		if (SubscriptionRefusal(sub, now) is { } refusal)
		{
			return refusal;
		}

		logger.LogWarning("Superadmin {Subject} is deleting school {SchoolId} ({SchoolName}) now", callerSubject, schoolId, schoolName);

		DeleteNowResult? lockedRefusal = null;
		var outcome = await DeleteSchoolAsync(
			schoolId,
			now,
			locked => (lockedRefusal = SubscriptionRefusal(locked, now)) is null,
			cancellationToken);

		return outcome switch
		{
			Outcome.Deleted => DeleteNowResult.Deleted,
			Outcome.StorageFailed => DeleteNowResult.StorageFailed,
			Outcome.AccountsFailed => DeleteNowResult.AccountsFailed,
			Outcome.NotDue when lockedRefusal is { } r => r,
			_ => throw new InvalidOperationException($"Unexpected deletion outcome {outcome}"),
		};
	}

	/// <summary>
	/// Only a school Stripe will not bill again may be deleted: canceled, or a trial that never paid and has
	/// no Stripe subscription. Free access is a superadmin's promise to the school, so it must be revoked first.
	/// A school without a subscription row never reached Stripe.
	/// </summary>
	private static DeleteNowResult? SubscriptionRefusal(Subscription? sub, DateTimeOffset now) => sub switch
	{
		null => null,
		{ } s when SubscriptionService.HasFreeAccess(s, now) => DeleteNowResult.FreeAccessActive,
		{ Status: SubscriptionStatus.Canceled } => null,
		{ } s when HasPaidBeforeCheckout(s) => DeleteNowResult.StripeSubscriptionLive,
		{ Status: SubscriptionStatus.Trialing, StripeSubscriptionId: null } => null,
		_ => DeleteNowResult.StripeSubscriptionLive,
	};

	private async Task<bool> HasLoginInSchoolAsync(Guid schoolId, string subject, CancellationToken cancellationToken) =>
		// IgnoreQueryFilters: the caller's own tenant is irrelevant here; archived rows count too.
		await db.Staff.IgnoreQueryFilters().AnyAsync(s => s.TenantId == schoolId && s.KeycloakSubject == subject, cancellationToken)
		|| await db.Parents.IgnoreQueryFilters().AnyAsync(p => p.TenantId == schoolId && p.KeycloakSubject == subject, cancellationToken)
		|| await db.BoardMembers.IgnoreQueryFilters().AnyAsync(b => b.TenantId == schoolId && b.KeycloakSubject == subject, cancellationToken);

	/// <summary>
	/// The first payment can arrive before the checkout event that links the subscription and stops the clock.
	/// Until then the school still looks like an ended trial, but it is a customer.
	/// </summary>
	private static bool HasPaidBeforeCheckout(Subscription sub) =>
		sub is { Status: SubscriptionStatus.Trialing, FirstPaidAt: not null };

	private static bool IsDeletionDue(DateTimeOffset canceledAt, DateTimeOffset warnedAt, DateTimeOffset now) =>
		canceledAt <= now - RetentionPeriod && warnedAt <= now - WarningNotice;

	/// <summary>
	/// Every object key this school can own. Keep in sync with the upload endpoints — each one
	/// builds its key from the tenant id, and all of them are listed here.
	/// </summary>
	public static IReadOnlyList<string> StoragePrefixes(Guid schoolId) =>
	[
		$"files/{schoolId}/",
		$"board-files/{schoolId}/",
		$"class-chat/{schoolId}/",
		$"avatars/{schoolId}/",
		$"backups/{schoolId}/",
		$"logos/{schoolId}", // Logos are "logos/{schoolId}.png" — no folder.
	];

	/// <summary>
	/// Deletes files, login accounts and rows of <paramref name="schoolId"/>. Every query names the
	/// school explicitly, so this works from a superadmin request as well as from the job.
	/// <paramref name="stillAllowed"/> runs under the row lock; false returns <see cref="Outcome.NotDue"/>.
	/// </summary>
	private async Task<Outcome> DeleteSchoolAsync(
		Guid schoolId, DateTimeOffset now, Func<Subscription?, bool> stillAllowed, CancellationToken cancellationToken)
	{
		// Lock the subscription row for the whole deletion and check again under the lock. A school
		// that resubscribes while this runs then either wins (no deletion) or waits for the lock
		// (Stripe webhooks touch this row) — files and logins are never deleted for a paying school.
		// The transaction is disposed without commit on every early return, which releases the lock.
		await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
		var locked = await db.Subscriptions
			.FromSqlInterpolated($"SELECT * FROM \"Subscriptions\" WHERE \"SchoolId\" = {schoolId} FOR UPDATE")
			.AsNoTracking()
			.FirstOrDefaultAsync(cancellationToken);
		if (!stillAllowed(locked))
		{
			logger.LogInformation("School {SchoolId} may no longer be deleted; skipped", schoolId);
			return Outcome.NotDue;
		}

		// 1. Files. A failure stops here so the database still knows what to clean up next pass.
		try
		{
			foreach (var prefix in StoragePrefixes(schoolId))
			{
				await storage.DeleteByPrefixAsync(prefix, cancellationToken);
			}
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			logger.LogError(ex, "Could not delete files for school {SchoolId}; data kept until next pass", schoolId);
			return Outcome.StorageFailed;
		}

		// 2. Login accounts. Same rule: the subjects are only known while the rows exist.
		try
		{
			foreach (var subject in await LoginSubjectsAsync(schoolId, cancellationToken))
			{
				await keycloak.DeleteUserIfExistsAsync(subject, cancellationToken);
			}
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			logger.LogError(ex, "Could not delete login accounts for school {SchoolId}; data kept until next pass", schoolId);
			return Outcome.AccountsFailed;
		}

		// 3. Database, all or nothing, in the transaction that holds the lock.
		foreach (var entityType in DeletionOrder(db.Model))
		{
			await (Task)DeleteRowsMethod.MakeGenericMethod(entityType.ClrType).Invoke(this, [schoolId, cancellationToken])!;
		}

		await db.SubscriptionModuleItems
			.Where(m => db.Subscriptions.Any(s => s.Id == m.SubscriptionId && s.SchoolId == schoolId))
			.ExecuteDeleteAsync(cancellationToken);
		await db.Subscriptions.Where(s => s.SchoolId == schoolId).ExecuteDeleteAsync(cancellationToken);
		var schoolName = await db.Schools.IgnoreQueryFilters().Where(s => s.Id == schoolId).Select(s => s.Name).SingleAsync(cancellationToken);
		await db.Schools.IgnoreQueryFilters().Where(s => s.Id == schoolId).ExecuteDeleteAsync(cancellationToken);

		// Same transaction as the delete: the backup console must know about every school a restore
		// would bring back, and never about one that wasn't deleted.
		db.SchoolDeletionRecords.Add(new SchoolDeletionRecord
		{
			Id = Guid.NewGuid(),
			SchoolId = schoolId,
			SchoolName = schoolName,
			DeletedAt = now.ToUniversalTime(),
		});
		await db.SaveChangesAsync(cancellationToken);
		await transaction.CommitAsync(cancellationToken);

		logger.LogInformation("Deleted school {SchoolId} and all its data at {DeletedAt:O}", schoolId, DateTimeOffset.UtcNow);
		return Outcome.Deleted;
	}

	private async Task<List<string>> LoginSubjectsAsync(Guid schoolId, CancellationToken cancellationToken)
	{
		// IgnoreQueryFilters only to include archived rows; the explicit TenantId keeps it to this school.
		var staff = await db.Staff.IgnoreQueryFilters()
			.Where(s => s.TenantId == schoolId && s.KeycloakSubject != null)
			.Select(s => s.KeycloakSubject!).ToListAsync(cancellationToken);
		var parents = await db.Parents.IgnoreQueryFilters()
			.Where(p => p.TenantId == schoolId && p.KeycloakSubject != null)
			.Select(p => p.KeycloakSubject!).ToListAsync(cancellationToken);
		var board = await db.BoardMembers.IgnoreQueryFilters()
			.Where(b => b.TenantId == schoolId && b.KeycloakSubject != null)
			.Select(b => b.KeycloakSubject!).ToListAsync(cancellationToken);
		return [.. staff.Concat(parents).Concat(board).Distinct()];
	}

	private static readonly System.Reflection.MethodInfo DeleteRowsMethod =
		typeof(SchoolDeletionService).GetMethod(nameof(DeleteRowsAsync), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;

	// IgnoreQueryFilters so archived rows go too; the explicit TenantId predicate keeps every
	// statement inside this one school. Isolation is covered by SchoolRetentionTests.
	private Task<int> DeleteRowsAsync<TEntity>(Guid schoolId, CancellationToken cancellationToken)
		where TEntity : class, ITenantScoped =>
		db.Set<TEntity>().IgnoreQueryFilters().Where(e => e.TenantId == schoolId).ExecuteDeleteAsync(cancellationToken);

	/// <summary>
	/// Every tenant-scoped entity except <see cref="School"/>, ordered so rows that reference another
	/// table are deleted before the rows they reference. Entities without a TenantId must be removed
	/// by a cascading foreign key to a tenant-scoped entity, or the school would leave rows behind —
	/// that is checked here so a new entity fails the retention tests instead of leaking data.
	/// </summary>
	public static List<IEntityType> DeletionOrder(IModel model)
	{
		static bool IsTenantScoped(IEntityType t) => typeof(ITenantScoped).IsAssignableFrom(t.ClrType);

		foreach (var entityType in model.GetEntityTypes().Where(t => !IsTenantScoped(t)))
		{
			// SchoolDeletionRecord outlives the school on purpose; PruneDeletionRecordsAsync removes it.
			// Partners belong to no school. Their referrals and commissions are bookkeeping that must
			// outlive it: the school's name and amounts, no personal data.
			var handledExplicitly = entityType.ClrType == typeof(Subscription)
				|| entityType.ClrType == typeof(SubscriptionModuleItem)
				|| entityType.ClrType == typeof(SchoolDeletionRecord)
				|| entityType.ClrType == typeof(Partner)
				|| entityType.ClrType == typeof(PartnerReferral)
				|| entityType.ClrType == typeof(PartnerCommission);
			var cascades = entityType.GetForeignKeys().Any(fk =>
				fk.IsRequired && fk.DeleteBehavior == DeleteBehavior.Cascade && IsTenantScoped(fk.PrincipalEntityType));
			if (!handledExplicitly && !cascades)
			{
				throw new InvalidOperationException(
					$"{entityType.DisplayName()} has no TenantId and no cascading foreign key to a tenant-scoped entity, so school deletion would leave it behind.");
			}
		}

		var order = new List<IEntityType>();
		var done = new HashSet<IEntityType>();
		var visiting = new HashSet<IEntityType>();

		void Visit(IEntityType entityType)
		{
			if (done.Contains(entityType))
			{
				return;
			}

			if (!visiting.Add(entityType))
			{
				throw new InvalidOperationException($"Foreign key cycle through {entityType.DisplayName()}; give school deletion an explicit order.");
			}

			foreach (var dependent in entityType.GetReferencingForeignKeys().Select(fk => fk.DeclaringEntityType))
			{
				if (dependent != entityType && IsTenantScoped(dependent))
				{
					Visit(dependent);
				}
			}

			visiting.Remove(entityType);
			done.Add(entityType);
			order.Add(entityType);
		}

		foreach (var entityType in model.GetEntityTypes().Where(t => IsTenantScoped(t) && t.ClrType != typeof(School)))
		{
			Visit(entityType);
		}

		return order;
	}

	private async Task SendWarningAsync(DateTimeOffset deletionDate, CancellationToken cancellationToken)
	{
		// School's query filter cannot be translated (its TenantId is not mapped), so match on Id.
		var school = await db.Schools.AsNoTracking().IgnoreQueryFilters().FirstAsync(s => s.Id == tenant.TenantId, cancellationToken);
		var adminEmails = await db.Staff.AsNoTracking()
			.Where(s => s.IsAdmin && s.Email != null)
			.Select(s => s.Email!)
			.ToListAsync(cancellationToken);
		var recipients = adminEmails.Prepend(school.ContactEmail)
			.Where(e => !string.IsNullOrWhiteSpace(e))
			.Select(e => e!.Trim())
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList();

		if (recipients.Count == 0)
		{
			// Nobody to warn. Still counts as sent: the alternative is keeping the data forever.
			// Logged as an error so someone can reach the school by other means before deletion.
			logger.LogError("School {SchoolId} has no admin email; deletion warning not delivered", school.Id);
			return;
		}

		var (subject, html, text) = DeletionWarningEmail(school.Name, deletionDate, appOptions.Value.SanitizedBaseUrl);
		foreach (var recipient in recipients)
		{
			await email.SendAsync(new EmailMessage(recipient, subject, html, text), cancellationToken);
		}
	}

	public static (string Subject, string Html, string Text) DeletionWarningEmail(string schoolName, DateTimeOffset deletionDate, string baseUrl)
	{
		var date = SchoolDayCalendar.DanishDate(deletionDate).ToString("d. MMMM yyyy", Danish);
		var name = WebUtility.HtmlEncode(schoolName);
		var exportUrl = $"{baseUrl}/eksporter";
		const string Subject = "Skolens data slettes om 7 dage";

		var html = EmailTemplate.Wrap(Subject, $"""
			<h1>{name}s data slettes {date}</h1>
			<p>Skolens abonnement eller prøveperiode på Skoleoverblikket er slut. Som beskrevet i vores privatlivspolitik
			sletter vi derfor alle skolens data permanent {date}: skemaer, klasser, medarbejdere, elever,
			forældre, beskeder, fravær og uploadede filer. Sletningen kan ikke fortrydes.</p>
			<p>Log ind og hent det, I vil gemme, inden da.</p>
			<div class="btn-wrapper"><a class="btn" href="{exportUrl}">Log ind og eksporter data</a></div>
			<p>Vil I fortsætte med Skoleoverblikket, så køb eller forny abonnementet under Abonnement, så slettes intet.</p>
			<p class="notice">Spørgsmål? Skriv til <a href="mailto:kontakt@skoleoverblikket.dk">kontakt@skoleoverblikket.dk</a>.</p>
			""");

		var text = $"""
			{schoolName}s data slettes {date}

			Skolens abonnement eller prøveperiode på Skoleoverblikket er slut. Som beskrevet i vores privatlivspolitik sletter vi derfor alle skolens data permanent {date}. Sletningen kan ikke fortrydes.

			Log ind og hent det, I vil gemme, inden da: {exportUrl}

			Vil I fortsætte, så køb eller forny abonnementet under Abonnement, så slettes intet.

			Spørgsmål? Skriv til kontakt@skoleoverblikket.dk.
			""";

		return (Subject, html, text);
	}

	private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;
}
