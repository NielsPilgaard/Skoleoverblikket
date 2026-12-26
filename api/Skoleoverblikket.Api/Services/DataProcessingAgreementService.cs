using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Email;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Tenancy;

namespace Skoleoverblikket.Api.Services;

public sealed record DataProcessingAgreementStatusDto(
	string CurrentVersion,
	bool AcceptedCurrentVersion,
	string? AcceptedVersion,
	DateTimeOffset? AcceptedAt,
	string? AcceptedByName,
	string? LegalName,
	string? Cvr);

public sealed record AcceptDataProcessingAgreementRequest(
	[Required] string Version,
	[Required(ErrorMessage = LegalPartyRules.NameMessage)]
	[StringLength(200, ErrorMessage = LegalPartyRules.NameMessage)]
	string LegalName,
	[Required(ErrorMessage = LegalPartyRules.CvrMessage)]
	[RegularExpression(LegalPartyRules.CvrPattern, ErrorMessage = LegalPartyRules.CvrMessage)]
	string Cvr);

/// <summary>Rules for the party that accepts the agreement, shared by signup and the banner.</summary>
public static class LegalPartyRules
{
	/// <summary>Eight digits, with spaces anywhere: "12 34 56 78". The same as <c>isCvr</c> in the web app.</summary>
	public const string CvrPattern = @"^\s*(?:[0-9]\s*){8}$";
	public const string CvrMessage = "Skriv et CVR-nummer på 8 cifre.";
	public const string NameMessage = "Skriv skolens juridiske navn.";

	public static string NormalizeCvr(string cvr) => string.Concat(cvr.Where(char.IsAsciiDigit));
}

public sealed record SubProcessorNoticeRequest(
	[Required][StringLength(2000, MinimumLength = 1)] string Change,
	DateOnly EffectiveFrom);

public sealed record SubProcessorNoticeResultDto(int SchoolCount, int RecipientCount);

/// <summary>
/// The databehandleraftale (GDPR Art. 28 processor agreement) every school accepts together with the
/// handelsbetingelser (one version number covers both), and the notice
/// admins get before the sub-processor list changes. The agreement text itself lives on the public
/// page /databehandleraftale; bump <see cref="CurrentVersion"/> together with that page whenever
/// the text changes, and every school is asked to accept again.
/// </summary>
public sealed class DataProcessingAgreementService(
	AppDbContext db,
	ITenantContext tenant,
	IEmailSender email,
	IOptions<SmtpOptions> smtpOptions,
	ILogger<DataProcessingAgreementService> logger)
{
	/// <summary>Must match DPA_VERSION in web/src/content/dataProcessing.ts (shown on the site's /databehandleraftale).</summary>
	public const string CurrentVersion = "1.3";

	/// <summary>The agreement promises schools this much notice before a new sub-processor is used.</summary>
	public static readonly TimeSpan SubProcessorNotice = TimeSpan.FromDays(30);

	public enum AcceptOutcome
	{
		Accepted,
		WrongVersion,
		NotStaff,
	}

	public enum NoticeOutcome
	{
		Sent,
		TooSoon,
	}

	public async Task<DataProcessingAgreementStatusDto> GetStatusAsync(CancellationToken cancellationToken)
	{
		var latest = await db.DataProcessingAgreementAcceptances.AsNoTracking()
			.OrderByDescending(a => a.AcceptedAt)
			.Select(a => new { a.Version, a.AcceptedAt, a.AcceptedByName, a.LegalName, a.Cvr })
			.FirstOrDefaultAsync(cancellationToken);

		return new DataProcessingAgreementStatusDto(
			CurrentVersion,
			await db.DataProcessingAgreementAcceptances.AnyAsync(a => a.Version == CurrentVersion, cancellationToken),
			latest?.Version,
			latest?.AcceptedAt,
			latest?.AcceptedByName,
			latest?.LegalName,
			latest?.Cvr);
	}

	/// <summary>
	/// Records that the calling admin accepted the requested version on behalf of the school.
	/// The client sends the version it showed, so nobody accepts text they did not see.
	/// </summary>
	public async Task<AcceptOutcome> AcceptAsync(string keycloakSubject, AcceptDataProcessingAgreementRequest request, CancellationToken cancellationToken)
	{
		var version = request.Version;
		if (version != CurrentVersion)
		{
			return AcceptOutcome.WrongVersion;
		}

		var staff = await db.Staff.AsNoTracking()
			.Where(s => s.KeycloakSubject == keycloakSubject)
			.Select(s => new { s.Name, s.Email })
			.FirstOrDefaultAsync(cancellationToken);
		if (staff is null)
		{
			return AcceptOutcome.NotStaff;
		}

		if (await db.DataProcessingAgreementAcceptances.AnyAsync(a => a.Version == version, cancellationToken))
		{
			return AcceptOutcome.Accepted;
		}

		db.DataProcessingAgreementAcceptances.Add(NewAcceptance(
			tenant.TenantId, keycloakSubject, staff.Name, staff.Email, request.LegalName, request.Cvr));
		try
		{
			await db.SaveChangesAsync(cancellationToken);
		}
		catch (DbUpdateException)
		{
			// Two admins (or a double click) accepted at the same time; one row is enough.
			db.ChangeTracker.Clear();
			if (!await db.DataProcessingAgreementAcceptances.AnyAsync(a => a.Version == version, cancellationToken))
			{
				throw;
			}
		}

		return AcceptOutcome.Accepted;
	}

	/// <summary>
	/// Adds the acceptance given on the signup form to the school being created. Takes the school id
	/// because the school does not exist yet, so there is no tenant context; the caller saves.
	/// </summary>
	public void AddSignupAcceptance(Guid schoolId, string keycloakSubject, string name, string email, string legalName, string cvr) =>
		db.DataProcessingAgreementAcceptances.Add(NewAcceptance(schoolId, keycloakSubject, name, email, legalName, cvr));

	/// <summary>
	/// Emails the admins of every school about a change to the sub-processor list. Superadmin only.
	/// </summary>
	public async Task<(NoticeOutcome Outcome, SubProcessorNoticeResultDto? Result)> SendSubProcessorNoticeAsync(
		SubProcessorNoticeRequest request, DateTimeOffset now, CancellationToken cancellationToken)
	{
		if (request.EffectiveFrom < SchoolDayCalendar.DanishDate(now + SubProcessorNotice))
		{
			return (NoticeOutcome.TooSoon, null);
		}

		// Cross-tenant on purpose: the notice goes to every school. Only addresses are read.
		var schoolEmails = await db.Schools.IgnoreQueryFilters().AsNoTracking()
			.Select(s => new { SchoolId = s.Id, Email = s.ContactEmail })
			.ToListAsync(cancellationToken);
		var adminEmails = await db.Staff.IgnoreQueryFilters().AsNoTracking()
			.Where(s => s.IsAdmin && s.Email != null)
			.Select(s => new { SchoolId = s.TenantId, s.Email })
			.ToListAsync(cancellationToken);

		var recipients = schoolEmails.Concat(adminEmails)
			.Where(r => !string.IsNullOrWhiteSpace(r.Email))
			.Select(r => r.Email!.Trim())
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList();

		var (subject, html) = SubProcessorNoticeEmail(request);

		// Bcc in batches so schools never see each other's addresses.
		// A failed batch aborts the run; resending then repeats the earlier batches. Acceptable for a
		// rare manual notice, so the log says how far it got instead of tracking delivery per batch.
		var sent = 0;
		foreach (var batch in recipients.Chunk(smtpOptions.Value.BccBatchSize))
		{
			try
			{
				await email.SendAsync(new EmailMessage(smtpOptions.Value.FromAddress, subject, html, Bcc: batch), cancellationToken);
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				logger.LogError(ex, "Sub-processor notice stopped after {Sent} of {Total} recipient(s)", sent, recipients.Count);
				throw;
			}

			sent += batch.Length;
		}

		logger.LogInformation("Sent sub-processor notice to {RecipientCount} admin(s) at {SchoolCount} school(s)", recipients.Count, schoolEmails.Count);
		return (NoticeOutcome.Sent, new SubProcessorNoticeResultDto(schoolEmails.Count, recipients.Count));
	}

	public static (string Subject, string Html) SubProcessorNoticeEmail(SubProcessorNoticeRequest request)
	{
		var date = request.EffectiveFrom.ToString("d. MMMM yyyy", System.Globalization.CultureInfo.GetCultureInfo("da-DK"));
		var change = WebUtility.HtmlEncode(request.Change).Replace("\n", "<br>", StringComparison.Ordinal);
		const string Subject = "Ændring af underdatabehandlere";

		var html = EmailTemplate.Wrap(Subject, $"""
			<h1>Vi ændrer vores underdatabehandlere {date}</h1>
			<p>Som aftalt i databehandleraftalen giver vi skolen besked mindst 30 dage før, vi tager en ny
			underdatabehandler i brug eller udskifter en eksisterende.</p>
			<p><strong>Ændringen:</strong><br>{change}</p>
			<p>Listen over underdatabehandlere på <a href="{ApplicationOptions.SiteUrl}/underdatabehandlere">{ApplicationOptions.SiteUrl}/underdatabehandlere</a>
			bliver opdateret {date}, når ændringen træder i kraft.</p>
			<p>Har skolen indsigelser mod ændringen, så skriv til os senest 14 dage efter denne e-mail.</p>
			<p class="notice">Skriv til <a href="mailto:kontakt@skoleoverblikket.dk">kontakt@skoleoverblikket.dk</a>.</p>
			""");

		return (Subject, html);
	}

	private static DataProcessingAgreementAcceptance NewAcceptance(
		Guid schoolId, string keycloakSubject, string name, string? email, string legalName, string cvr) => new()
		{
			Id = Guid.NewGuid(),
			TenantId = schoolId,
			Version = CurrentVersion,
			AcceptedBySubject = keycloakSubject,
			AcceptedByName = name,
			AcceptedByEmail = email,
			LegalName = legalName.Trim(),
			Cvr = LegalPartyRules.NormalizeCvr(cvr),
			AcceptedAt = DateTimeOffset.UtcNow,
		};
}
