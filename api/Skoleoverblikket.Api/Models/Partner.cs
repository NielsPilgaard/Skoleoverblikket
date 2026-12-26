using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace Skoleoverblikket.Api.Models;

/// <summary>
/// Someone who sells Skoleoverblikket for us. Not tenant-scoped: a partner belongs to no school, and
/// their login (<see cref="KeycloakSubject"/>) has no tenant_id. Written only by
/// <see cref="Services.PartnerService"/>.
/// </summary>
[Index(nameof(Code), IsUnique = true)]
[Index(nameof(Email), IsUnique = true)]
[Index(nameof(KeycloakSubject), IsUnique = true)]
[Index(nameof(InvitationToken), IsUnique = true)]
public sealed class Partner
{
	public Guid Id { get; set; }

	[StringLength(200)]
	public required string Name { get; set; }

	/// <summary>Lowercase. Also the login's username, so it is locked once the login exists.</summary>
	[StringLength(500)]
	public required string Email { get; set; }

	/// <summary>Null until the partner is invited.</summary>
	[StringLength(100)]
	public string? KeycloakSubject { get; set; }

	/// <summary>The code in the invite link, uppercase. Never changes: links and QR codes are already out.</summary>
	[StringLength(20)]
	public required string Code { get; set; }

	/// <summary>The longest trial this partner may give. They choose the length for each school.</summary>
	public int MaxTrialDays { get; set; }

	/// <summary>Share of what a school pays, excluding VAT, for new referrals. Copied to each referral.</summary>
	[Precision(5, 2)]
	public decimal CommissionPercent { get; set; }

	/// <summary>Months of commission from the school's first paid invoice, for new referrals. Copied to each referral.</summary>
	public int CommissionMonths { get; set; }

	/// <summary>False stops new referrals and the login. Commission on schools already landed continues.</summary>
	public bool IsActive { get; set; }

	/// <summary>Random token in the invitation email. Null once the partner has chosen a password.</summary>
	[StringLength(128)]
	public string? InvitationToken { get; set; }

	public DateTimeOffset? InvitationExpiresAt { get; set; }

	public DateTimeOffset CreatedAt { get; init; }
}
