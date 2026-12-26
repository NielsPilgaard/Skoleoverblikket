using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Skoleoverblikket.Api.Models;

/// <summary>
/// A school a partner landed, with a copy of the terms at that time. Bookkeeping: it outlives the school
/// (<see cref="Services.SchoolDeletionService"/>), so <see cref="SchoolId"/> has no foreign key. Holds the
/// school's name, no personal data. Not tenant-scoped.
/// </summary>
public sealed class PartnerReferral : IEntityTypeConfiguration<PartnerReferral>
{
	public Guid Id { get; set; }

	public Guid PartnerId { get; set; }
	public Partner Partner { get; set; } = null!;

	public Guid SchoolId { get; set; }

	/// <summary>The school's name when it was referred, for when the school is gone.</summary>
	[StringLength(200)]
	public required string SchoolName { get; set; }

	/// <summary>When the school signed up, also when the partner was set later.</summary>
	public DateTimeOffset SignedUpAt { get; set; }

	/// <summary>When the school was tied to the partner. Only invoices paid from then on count.</summary>
	public DateTimeOffset StartedAt { get; set; }

	/// <summary>When a superadmin removed or changed the partner. Commission already earned stays.</summary>
	public DateTimeOffset? EndedAt { get; set; }

	[Precision(5, 2)]
	public decimal CommissionPercent { get; set; }

	public int CommissionMonths { get; set; }

	public ICollection<PartnerCommission> Commissions { get; set; } = [];

	public void Configure(EntityTypeBuilder<PartnerReferral> builder)
	{
		// One current partner per school.
		builder.HasIndex(r => r.SchoolId).IsUnique().HasFilter("\"EndedAt\" IS NULL");
		builder.HasOne(r => r.Partner).WithMany().HasForeignKey(r => r.PartnerId).OnDelete(DeleteBehavior.Restrict);
	}
}
