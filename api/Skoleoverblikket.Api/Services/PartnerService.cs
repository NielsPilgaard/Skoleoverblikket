using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Skoleoverblikket.Api.Auth;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Email;
using Skoleoverblikket.Api.Models;

namespace Skoleoverblikket.Api.Services;

/// <param name="Email">Can't change once the partner has a login, because it is the username.</param>
public record UpdatePartnerRequest(
	[Required, StringLength(200)] string Name,
	[Required, EmailAddress, StringLength(500)] string Email,
	[Range(SubscriptionService.TrialDays, 365)] int MaxTrialDays,
	[Range(0, 100)] decimal CommissionPercent,
	[Range(0, 120)] int CommissionMonths,
	bool IsActive);

public sealed record CreatePartnerRequest(
	[Required, StringLength(200)] string Name,
	[Required, EmailAddress, StringLength(500)] string Email,
	[Required, RegularExpression("^[A-Za-z0-9-]{3,20}$", ErrorMessage = "Referral-linket skal være 3-20 tegn: bogstaver (A-Z), tal og bindestreg.")]
	string Code,
	[Range(SubscriptionService.TrialDays, 365)] int MaxTrialDays,
	[Range(0, 100)] decimal CommissionPercent,
	[Range(0, 120)] int CommissionMonths);

public enum PartnerLoginState
{
	NotInvited,
	Invited,
	HasLogin,
}

/// <param name="CommissionTotal">In øre, less refunds.</param>
public sealed record PartnerDto(
	Guid Id,
	string Name,
	string Email,
	string Code,
	int MaxTrialDays,
	decimal CommissionPercent,
	int CommissionMonths,
	bool IsActive,
	PartnerLoginState Login,
	int SchoolCount,
	long CommissionTotal);

public enum PartnerSchoolStatus
{
	/// <summary>In a trial or on free access: it doesn't pay.</summary>
	Trial,
	Paying,
	Stopped,
}

/// <summary>What a partner may see of a school. Never add contact details or anything from inside it.</summary>
/// <param name="TrialEnd">Last moment of the trial or free access. Null when the school isn't in one, or it has no end.</param>
public sealed record PartnerSchoolDto(string Name, DateTimeOffset SignedUpAt, PartnerSchoolStatus Status, DateTimeOffset? TrialEnd);

/// <param name="Month">Danish calendar month, yyyy-MM.</param>
/// <param name="Amount">In øre, less refunds.</param>
public sealed record PartnerCommissionMonthDto(string Month, long Amount);

/// <param name="CommissionTotal">In øre, less refunds. Includes schools the partner no longer has.</param>
public sealed record PartnerOverviewDto(
	string Code,
	int MaxTrialDays,
	IReadOnlyList<PartnerSchoolDto> Schools,
	IReadOnlyList<PartnerCommissionMonthDto> CommissionMonths,
	long CommissionTotal);

public sealed record SchoolPartnerDto(Guid PartnerId, string PartnerName);

public sealed record PartnerInvitationPreview(string Name, string Email, DateTimeOffset ExpiresAt);

/// <summary>
/// Sales partners: their invite link, the schools they landed, their login and their commission. The only
/// writer of <see cref="Partner"/>, <see cref="PartnerReferral"/> and <see cref="PartnerCommission"/>.
/// None of them is tenant data.
/// </summary>
public sealed class PartnerService(
	AppDbContext db,
	KeycloakAdminService keycloak,
	IEmailSender email,
	IOptions<ApplicationOptions> appOptions,
	ILogger<PartnerService> logger)
{
	private static readonly TimeSpan InvitationValidity = TimeSpan.FromDays(14);

	public enum SaveResult
	{
		Saved,
		NotFound,
		CodeTaken,
		EmailTaken,
		EmailLocked,
	}

	public enum InviteResult
	{
		Sent,
		NotFound,
		Inactive,

		/// <summary>The email belongs to another login, for example a school's.</summary>
		EmailTaken,
		AlreadyHasLogin,
		EmailFailed,
	}

	public enum SetSchoolPartnerResult
	{
		Saved,
		SchoolNotFound,
		PartnerNotFound,
		PartnerInactive,
	}

	// ── Signup ───────────────────────────────────────────────────────────────────

	/// <summary>How long the trial is through this link. The normal length for an unknown or inactive code.</summary>
	/// <param name="days">What the partner chose for the school. It comes from the link, so anyone can change it.</param>
	public async Task<int> GetTrialDaysAsync(string? code, int? days, CancellationToken cancellationToken) =>
		TrialDaysFor(await FindActiveByCodeAsync(code, cancellationToken), days);

	/// <summary>The partner's choice, but never below the normal trial or above what the partner may give.</summary>
	public static int TrialDaysFor(Partner? partner, int? days) =>
		partner is null
			? SubscriptionService.TrialDays
			: Math.Clamp(days ?? SubscriptionService.TrialDays, SubscriptionService.TrialDays, partner.MaxTrialDays);

	public async Task<Partner?> FindActiveByCodeAsync(string? code, CancellationToken cancellationToken)
	{
		var normalized = code?.Trim().ToUpperInvariant();
		return string.IsNullOrEmpty(normalized)
			? null
			: await db.Partners.AsNoTracking().FirstOrDefaultAsync(p => p.Code == normalized && p.IsActive, cancellationToken);
	}

	/// <summary>Ties a school to the partner on the partner's current terms. The caller saves.</summary>
	public void AddReferral(Partner partner, Guid schoolId, string schoolName, DateTimeOffset signedUpAt) =>
		db.PartnerReferrals.Add(new PartnerReferral
		{
			Id = Guid.NewGuid(),
			PartnerId = partner.Id,
			SchoolId = schoolId,
			SchoolName = schoolName,
			SignedUpAt = signedUpAt,
			StartedAt = DateTimeOffset.UtcNow,
			CommissionPercent = partner.CommissionPercent,
			CommissionMonths = partner.CommissionMonths,
		});

	// ── Backoffice ───────────────────────────────────────────────────────────────

	public async Task<IReadOnlyList<PartnerDto>> ListAsync(CancellationToken cancellationToken) =>
		await db.Partners.AsNoTracking()
			.OrderBy(p => p.Name)
			.Select(p => new PartnerDto(
				p.Id,
				p.Name,
				p.Email,
				p.Code,
				p.MaxTrialDays,
				p.CommissionPercent,
				p.CommissionMonths,
				p.IsActive,
				p.KeycloakSubject == null ? PartnerLoginState.NotInvited
					: p.InvitationToken != null ? PartnerLoginState.Invited
					: PartnerLoginState.HasLogin,
				db.PartnerReferrals.Count(r => r.PartnerId == p.Id && r.EndedAt == null),
				db.PartnerCommissions.Where(c => c.Referral.PartnerId == p.Id).Sum(c => c.Commission)))
			.ToListAsync(cancellationToken);

	public async Task<SaveResult> CreateAsync(CreatePartnerRequest req, CancellationToken cancellationToken)
	{
		var code = req.Code.Trim().ToUpperInvariant();
		var address = NormalizeEmail(req.Email);
		if (await db.Partners.AnyAsync(p => p.Code == code, cancellationToken))
		{
			return SaveResult.CodeTaken;
		}

		if (await db.Partners.AnyAsync(p => p.Email == address, cancellationToken))
		{
			return SaveResult.EmailTaken;
		}

		db.Partners.Add(new Partner
		{
			Id = Guid.NewGuid(),
			Name = req.Name.Trim(),
			Email = address,
			Code = code,
			MaxTrialDays = req.MaxTrialDays,
			CommissionPercent = req.CommissionPercent,
			CommissionMonths = req.CommissionMonths,
			IsActive = true,
			CreatedAt = DateTimeOffset.UtcNow,
		});
		await db.SaveChangesAsync(cancellationToken);
		return SaveResult.Saved;
	}

	/// <summary>New terms apply to schools landed from now on. Each referral keeps the terms it started with.</summary>
	public async Task<SaveResult> UpdateAsync(Guid id, UpdatePartnerRequest req, CancellationToken cancellationToken)
	{
		var partner = await db.Partners.FirstOrDefaultAsync(p => p.Id == id, cancellationToken);
		if (partner is null)
		{
			return SaveResult.NotFound;
		}

		var address = NormalizeEmail(req.Email);
		if (address != partner.Email)
		{
			if (partner.KeycloakSubject is not null)
			{
				return SaveResult.EmailLocked;
			}

			if (await db.Partners.AnyAsync(p => p.Email == address, cancellationToken))
			{
				return SaveResult.EmailTaken;
			}
		}

		partner.Name = req.Name.Trim();
		partner.Email = address;
		partner.MaxTrialDays = req.MaxTrialDays;
		partner.CommissionPercent = req.CommissionPercent;
		partner.CommissionMonths = req.CommissionMonths;
		partner.IsActive = req.IsActive;
		await db.SaveChangesAsync(cancellationToken);
		return SaveResult.Saved;
	}

	public async Task<SchoolPartnerDto?> GetSchoolPartnerAsync(Guid schoolId, CancellationToken cancellationToken) =>
		await db.PartnerReferrals.AsNoTracking()
			.Where(r => r.SchoolId == schoolId && r.EndedAt == null)
			.Select(r => new SchoolPartnerDto(r.PartnerId, r.Partner.Name))
			.FirstOrDefaultAsync(cancellationToken);

	/// <summary>
	/// Sets, changes or (null) removes the partner on a school, for example one that signed up without the
	/// link. The trial stays as it is. Commission already earned stays with the partner who earned it.
	/// </summary>
	public async Task<SetSchoolPartnerResult> SetSchoolPartnerAsync(Guid schoolId, Guid? partnerId, CancellationToken cancellationToken)
	{
		// Superadmin acts across tenants, so the school is looked up outside the tenant filter.
		var school = await db.Schools.IgnoreQueryFilters()
			.Where(s => s.Id == schoolId)
			.Select(s => new { s.Name, s.CreatedAt })
			.FirstOrDefaultAsync(cancellationToken);
		if (school is null)
		{
			return SetSchoolPartnerResult.SchoolNotFound;
		}

		var current = await GetSchoolPartnerAsync(schoolId, cancellationToken);
		if (current?.PartnerId == partnerId)
		{
			return SetSchoolPartnerResult.Saved;
		}

		Partner? partner = null;
		if (partnerId is not null)
		{
			partner = await db.Partners.AsNoTracking().FirstOrDefaultAsync(p => p.Id == partnerId, cancellationToken);
			if (partner is null)
			{
				return SetSchoolPartnerResult.PartnerNotFound;
			}

			if (!partner.IsActive)
			{
				return SetSchoolPartnerResult.PartnerInactive;
			}
		}

		// The old referral must end before the new one is saved: a school has one current partner.
		await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
		await db.PartnerReferrals
			.Where(r => r.SchoolId == schoolId && r.EndedAt == null)
			.ExecuteUpdateAsync(set => set.SetProperty(r => r.EndedAt, DateTimeOffset.UtcNow), cancellationToken);
		if (partner is not null)
		{
			AddReferral(partner, schoolId, school.Name, school.CreatedAt);
			await db.SaveChangesAsync(cancellationToken);
		}

		await transaction.CommitAsync(cancellationToken);
		return SetSchoolPartnerResult.Saved;
	}

	// ── The partner's login ──────────────────────────────────────────────────────

	/// <summary>
	/// Creates the partner's login and emails a link where they choose a password. Sending again replaces
	/// the link.
	/// </summary>
	public async Task<InviteResult> InviteAsync(Guid id, CancellationToken cancellationToken)
	{
		var partner = await db.Partners.FirstOrDefaultAsync(p => p.Id == id, cancellationToken);
		if (partner is null)
		{
			return InviteResult.NotFound;
		}

		if (!partner.IsActive)
		{
			return InviteResult.Inactive;
		}

		string? createdSubject = null;
		if (partner.KeycloakSubject is null)
		{
			var nameParts = partner.Name.Split(' ', 2);
			try
			{
				createdSubject = await keycloak.CreatePartnerUserAsync(
					partner.Email, nameParts[0], nameParts.Length > 1 ? nameParts[1] : string.Empty, cancellationToken);
			}
			catch (KeycloakUserExistsException)
			{
				return InviteResult.EmailTaken;
			}

			partner.KeycloakSubject = createdSubject;
		}
		else if (await keycloak.HasOwnPasswordAsync(partner.KeycloakSubject, cancellationToken))
		{
			return InviteResult.AlreadyHasLogin;
		}

		partner.InvitationToken = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
		partner.InvitationExpiresAt = DateTimeOffset.UtcNow.Add(InvitationValidity);
		try
		{
			await db.SaveChangesAsync(cancellationToken);
		}
		catch when (createdSubject is not null)
		{
			// Without the saved subject the login would block every later invitation as "email taken".
			await keycloak.DeleteUserIfExistsAsync(createdSubject, CancellationToken.None);
			throw;
		}

		try
		{
			var link = $"{appOptions.Value.SanitizedBaseUrl}/partner-invitation/{partner.InvitationToken}";
			await email.SendAsync(PartnerInvitationEmail.Build(partner.Email, partner.Name, link), cancellationToken);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			logger.LogError(ex, "Could not send the invitation to partner {PartnerId}", partner.Id);
			return InviteResult.EmailFailed;
		}

		return InviteResult.Sent;
	}

	/// <summary>What the invitation page shows. Null when the token is invalid, used or expired.</summary>
	public async Task<PartnerInvitationPreview?> PreviewInvitationAsync(string token, CancellationToken cancellationToken) =>
		await FindInvitationAsync(token, cancellationToken) is { } partner
			? new PartnerInvitationPreview(partner.Name, partner.Email, partner.InvitationExpiresAt!.Value)
			: null;

	/// <summary>Sets the password the partner chose and logs them in. The link works once.</summary>
	public async Task<(SetInvitationPasswordResult Result, InvitationLoginDto? Login)> SetPasswordAsync(
		string token, string password, CancellationToken cancellationToken)
	{
		var partner = await FindInvitationAsync(token, cancellationToken);
		if (partner?.KeycloakSubject is null)
		{
			return (SetInvitationPasswordResult.Invalid, null);
		}

		if (PasswordRules.IsEmail(password, partner.Email))
		{
			return (SetInvitationPasswordResult.PasswordIsEmail, null);
		}

		var alreadySet = await keycloak.HasOwnPasswordAsync(partner.KeycloakSubject, cancellationToken);
		if (!alreadySet)
		{
			await keycloak.SetPasswordAsync(partner.KeycloakSubject, password, cancellationToken);
		}

		partner.InvitationToken = null;
		partner.InvitationExpiresAt = null;
		await db.SaveChangesAsync(cancellationToken);
		if (alreadySet)
		{
			return (SetInvitationPasswordResult.PasswordAlreadySet, null);
		}

		var login = await keycloak.GetTokenForUserAsync(partner.Email, password, cancellationToken);
		return (SetInvitationPasswordResult.Set, new InvitationLoginDto(login.AccessToken, login.RefreshToken));
	}

	private async Task<Partner?> FindInvitationAsync(string token, CancellationToken cancellationToken) =>
		await db.Partners.FirstOrDefaultAsync(
			p => p.InvitationToken == token && p.InvitationExpiresAt > DateTimeOffset.UtcNow && p.IsActive, cancellationToken);

	/// <summary>Mine skoler for the login. Null when it is no active partner's.</summary>
	public async Task<PartnerOverviewDto?> GetOwnOverviewAsync(string subject, CancellationToken cancellationToken) =>
		await BuildOverviewAsync(
			await db.Partners.AsNoTracking().FirstOrDefaultAsync(p => p.KeycloakSubject == subject && p.IsActive, cancellationToken),
			cancellationToken);

	/// <summary>The same overview for the backoffice, also for an inactive partner. Null when unknown.</summary>
	public async Task<PartnerOverviewDto?> GetOverviewAsync(Guid partnerId, CancellationToken cancellationToken) =>
		await BuildOverviewAsync(
			await db.Partners.AsNoTracking().FirstOrDefaultAsync(p => p.Id == partnerId, cancellationToken),
			cancellationToken);

	private async Task<PartnerOverviewDto?> BuildOverviewAsync(Partner? partner, CancellationToken cancellationToken)
	{
		if (partner is null)
		{
			return null;
		}

		// A partner's login has no school. Only the schools tied to this partner are read, and only the
		// name and subscription. IgnoreQueryFilters is safe because the referral limits it to them.
		var referrals = await db.PartnerReferrals.AsNoTracking()
			.IgnoreQueryFilters()
			.Where(r => r.PartnerId == partner.Id && r.EndedAt == null)
			.OrderByDescending(r => r.SignedUpAt)
			.Select(r => new
			{
				Name = db.Schools.Where(s => s.Id == r.SchoolId).Select(s => s.Name).FirstOrDefault() ?? r.SchoolName,
				r.SignedUpAt,
				Subscription = db.Subscriptions.FirstOrDefault(s => s.SchoolId == r.SchoolId),
			})
			.ToListAsync(cancellationToken);

		var commissions = await db.PartnerCommissions.AsNoTracking()
			.Where(c => c.Referral.PartnerId == partner.Id)
			.Select(c => new { c.OccurredAt, c.Commission })
			.ToListAsync(cancellationToken);

		var now = DateTimeOffset.UtcNow;
		return new PartnerOverviewDto(
			partner.Code,
			partner.MaxTrialDays,
			[.. referrals.Select(r =>
			{
				var (status, trialEnd) = StatusOf(r.Subscription, now);
				return new PartnerSchoolDto(r.Name, r.SignedUpAt, status, trialEnd);
			})],
			[.. commissions
				.GroupBy(c => SchoolDayCalendar.DanishDate(c.OccurredAt).ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture))
				.OrderByDescending(g => g.Key, StringComparer.Ordinal)
				.Select(g => new PartnerCommissionMonthDto(g.Key, g.Sum(c => c.Commission)))],
			commissions.Sum(c => c.Commission));
	}

	// Past due still counts as paying: Stripe is retrying the card. No subscription means the school was deleted.
	private static (PartnerSchoolStatus Status, DateTimeOffset? TrialEnd) StatusOf(Subscription? sub, DateTimeOffset now) => sub switch
	{
		null => (PartnerSchoolStatus.Stopped, null),
		{ Status: SubscriptionStatus.Active or SubscriptionStatus.PastDue } => (PartnerSchoolStatus.Paying, null),
		_ when SubscriptionService.HasFreeAccess(sub, now) => (
			PartnerSchoolStatus.Trial,
			sub.FreeAccessLastDay is { } lastDay ? new DateTimeOffset(lastDay.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero) : null),
		_ when SubscriptionService.IsTrialing(sub, now) => (PartnerSchoolStatus.Trial, sub.TrialEnd),
		_ => (PartnerSchoolStatus.Stopped, null),
	};

	// ── Commission ───────────────────────────────────────────────────────────────

	/// <summary>
	/// Adds the commission on a paid invoice, if the school had a partner when it was paid and it is less
	/// than the agreed months after <paramref name="firstPaidAt"/>. Does nothing for an invoice already
	/// counted. The caller saves.
	/// </summary>
	public async Task AddCommissionAsync(
		Guid schoolId, string invoiceId, long amountExVat, DateTimeOffset paidAt, DateTimeOffset firstPaidAt, CancellationToken cancellationToken)
	{
		var referral = await db.PartnerReferrals.AsNoTracking()
			.Where(r => r.SchoolId == schoolId && r.StartedAt <= paidAt && (r.EndedAt == null || r.EndedAt > paidAt))
			.OrderByDescending(r => r.StartedAt)
			.FirstOrDefaultAsync(cancellationToken);
		if (referral is null
			|| paidAt >= firstPaidAt.AddMonths(referral.CommissionMonths)
			|| await db.PartnerCommissions.AnyAsync(c => c.StripeInvoiceId == invoiceId && c.RefundedTotal == 0, cancellationToken))
		{
			return;
		}

		db.PartnerCommissions.Add(new PartnerCommission
		{
			Id = Guid.NewGuid(),
			ReferralId = referral.Id,
			StripeInvoiceId = invoiceId,
			OccurredAt = paidAt,
			AmountExVat = amountExVat,
			Commission = RoundOere(amountExVat * referral.CommissionPercent / 100),
		});
	}

	/// <summary>
	/// Takes commission back for a refund, as a negative row. <paramref name="refundedTotal"/> is the total
	/// refunded on the charge so far, so only what earlier refunds didn't cover is added. Does nothing when
	/// the invoice gave no commission.
	/// </summary>
	public async Task RecordRefundAsync(
		string invoiceId, long charged, long refundedTotal, DateTimeOffset refundedAt, CancellationToken cancellationToken)
	{
		// Two refunds at once must not both subtract from the same earlier rows, so the second waits for the
		// invoice's payment row.
		await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
		await db.Database.ExecuteSqlAsync(
			$"SELECT 1 FROM \"PartnerCommissions\" WHERE \"StripeInvoiceId\" = {invoiceId} AND \"RefundedTotal\" = 0 FOR UPDATE", cancellationToken);
		var rows = await db.PartnerCommissions.AsNoTracking()
			.Where(c => c.StripeInvoiceId == invoiceId)
			.ToListAsync(cancellationToken);
		if (rows.FirstOrDefault(c => c.RefundedTotal == 0) is not { } payment
			|| charged <= 0
			|| rows.Max(c => c.RefundedTotal) >= refundedTotal)
		{
			return;
		}

		var refunds = rows.Where(c => c.RefundedTotal > 0).ToList();
		var share = (decimal)refundedTotal / charged;
		db.PartnerCommissions.Add(new PartnerCommission
		{
			Id = Guid.NewGuid(),
			ReferralId = payment.ReferralId,
			StripeInvoiceId = invoiceId,
			RefundedTotal = refundedTotal,
			OccurredAt = refundedAt,
			AmountExVat = -RoundOere(payment.AmountExVat * share) - refunds.Sum(c => c.AmountExVat),
			Commission = -RoundOere(payment.Commission * share) - refunds.Sum(c => c.Commission),
		});
		await db.SaveChangesAsync(cancellationToken);
		await transaction.CommitAsync(cancellationToken);
	}

	private static long RoundOere(decimal amount) => (long)Math.Round(amount, MidpointRounding.AwayFromZero);

	private static string NormalizeEmail(string address) => address.Trim().ToLowerInvariant();
}
