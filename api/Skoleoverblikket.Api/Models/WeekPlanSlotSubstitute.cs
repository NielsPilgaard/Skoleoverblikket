using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Skoleoverblikket.Api.Data;

namespace Skoleoverblikket.Api.Models;

/// <summary>
/// The vikar for one of a lektion's extra lærere (<see cref="SchemaSlotTeacher"/>) in one week. Names the absent
/// lærer, not the row that puts them on the lektion, so past weeks still say who taught after they leave it.
/// </summary>
public sealed class WeekPlanSlotSubstitute : ITenantScoped, IEntityTypeConfiguration<WeekPlanSlotSubstitute>
{
	public Guid TenantId { get; set; }

	public Guid WeekPlanSlotId { get; set; }
	public WeekPlanSlot WeekPlanSlot { get; set; } = null!;

	public Guid AbsentStaffId { get; set; }
	public Staff AbsentStaff { get; set; } = null!;

	public Guid SubstituteId { get; set; }
	public Staff Substitute { get; set; } = null!;

	public void Configure(EntityTypeBuilder<WeekPlanSlotSubstitute> builder)
	{
		builder.HasKey(s => new { s.WeekPlanSlotId, s.AbsentStaffId });
		builder.HasOne(s => s.WeekPlanSlot).WithMany(w => w.ExtraSubstitutes).HasForeignKey(s => s.WeekPlanSlotId).OnDelete(DeleteBehavior.Cascade);
		builder.HasOne(s => s.AbsentStaff).WithMany().HasForeignKey(s => s.AbsentStaffId).OnDelete(DeleteBehavior.Cascade);
		builder.HasOne(s => s.Substitute).WithMany().HasForeignKey(s => s.SubstituteId).OnDelete(DeleteBehavior.Restrict);
	}
}
