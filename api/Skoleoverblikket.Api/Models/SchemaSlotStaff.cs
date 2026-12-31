using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Skoleoverblikket.Api.Data;

namespace Skoleoverblikket.Api.Models;

/// <summary>Someone on a lektion: a lærer, a pædagog or a vikar who has it every week. They all count the same.</summary>
public sealed class SchemaSlotStaff : ITenantScoped, IEntityTypeConfiguration<SchemaSlotStaff>
{
	public Guid TenantId { get; set; }

	public Guid SchemaSlotId { get; set; }
	public SchemaSlot SchemaSlot { get; set; } = null!;

	public Guid StaffId { get; set; }
	public Staff Staff { get; set; } = null!;

	/// <summary>The order they are shown in, lowest first.</summary>
	public int Position { get; set; }

	public void Configure(EntityTypeBuilder<SchemaSlotStaff> builder)
	{
		builder.HasKey(t => new { t.SchemaSlotId, t.StaffId });
		builder.HasOne(t => t.SchemaSlot).WithMany(s => s.Staff).HasForeignKey(t => t.SchemaSlotId).OnDelete(DeleteBehavior.Cascade);
		builder.HasOne(t => t.Staff).WithMany().HasForeignKey(t => t.StaffId).OnDelete(DeleteBehavior.Restrict);
	}
}
