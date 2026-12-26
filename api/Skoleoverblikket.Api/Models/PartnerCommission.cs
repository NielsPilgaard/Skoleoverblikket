using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Skoleoverblikket.Api.Models;

/// <summary>
/// What a partner earned on one paid Stripe invoice, or lost when it was refunded (negative amounts).
/// Amounts are in øre. Kept when the school is deleted. Not tenant-scoped.
/// </summary>
public sealed class PartnerCommission : IEntityTypeConfiguration<PartnerCommission>
{
	public Guid Id { get; set; }

	public Guid ReferralId { get; set; }
	public PartnerReferral Referral { get; set; } = null!;

	[StringLength(100)]
	public required string StripeInvoiceId { get; set; }

	/// <summary>
	/// 0 for the payment. For a refund, the total refunded on the invoice so far, including VAT, as Stripe
	/// reports it. Unique with the invoice, because Stripe resends webhooks.
	/// </summary>
	public long RefundedTotal { get; set; }

	/// <summary>When the invoice was paid or refunded.</summary>
	public DateTimeOffset OccurredAt { get; set; }

	public long AmountExVat { get; set; }

	public long Commission { get; set; }

	public void Configure(EntityTypeBuilder<PartnerCommission> builder)
	{
		builder.HasIndex(c => new { c.StripeInvoiceId, c.RefundedTotal }).IsUnique();
		builder.HasOne(c => c.Referral).WithMany(r => r.Commissions).HasForeignKey(c => c.ReferralId).OnDelete(DeleteBehavior.Restrict);
	}
}
