using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Skoleoverblikket.Api.Data;

namespace Skoleoverblikket.Api.Models;

/// <summary>A lærer on a lektion besides its main one, <see cref="SchemaSlot.TeacherId"/>.</summary>
public sealed class SchemaSlotTeacher : ITenantScoped, IEntityTypeConfiguration<SchemaSlotTeacher>
{
	public Guid TenantId { get; set; }

	public Guid SchemaSlotId { get; set; }
	public SchemaSlot SchemaSlot { get; set; } = null!;

	public Guid StaffId { get; set; }
	public Staff Staff { get; set; } = null!;

	public void Configure(EntityTypeBuilder<SchemaSlotTeacher> builder)
	{
		builder.HasKey(t => new { t.SchemaSlotId, t.StaffId });
		builder.HasOne(t => t.SchemaSlot).WithMany(s => s.ExtraTeachers).HasForeignKey(t => t.SchemaSlotId).OnDelete(DeleteBehavior.Cascade);
		builder.HasOne(t => t.Staff).WithMany().HasForeignKey(t => t.StaffId).OnDelete(DeleteBehavior.Restrict);
	}
}
