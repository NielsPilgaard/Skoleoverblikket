using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Skoleoverblikket.Api.Data;

namespace Skoleoverblikket.Api.Models;

/// <summary>
/// Lektion — a concrete time period in a class's weekly schema.
/// Inherited from the school's TimeSlotTemplate but can be overridden per class.
/// </summary>
public sealed class TimeSlot : ITenantScoped, IEntityTypeConfiguration<TimeSlot>
{
	public Guid Id { get; set; }
	public Guid TenantId { get; set; }

	/// <summary>The class this time slot belongs to. Null = school-level default template slot.</summary>
	public Guid? ClassId { get; set; }
	public Class? Class { get; set; }

	/// <summary>The schema this time slot belongs to. Null = class-level or school-level slot.</summary>
	public Guid? SchemaId { get; set; }
	public Schema? Schema { get; set; }

	/// <summary>Order index within the day (1-based).</summary>
	public int SortOrder { get; set; }

	/// <summary>Start time of this lesson (e.g. 08:00).</summary>
	public TimeOnly StartTime { get; set; }

	/// <summary>End time of this lesson (e.g. 08:45).</summary>
	public TimeOnly EndTime { get; set; }

	/// <summary>Label shown on the grid (e.g. "1.", "2." or custom name).</summary>
	[StringLength(500)]
	public string? Label { get; set; }

	/// <summary>True when this row represents a break (non-assignable).</summary>
	public bool IsBreak { get; set; }

	// The keys are optional, so without this a class or schema with its own time slots can't be deleted.
	public void Configure(EntityTypeBuilder<TimeSlot> builder)
	{
		builder.HasOne(s => s.Class).WithMany().HasForeignKey(s => s.ClassId).OnDelete(DeleteBehavior.Cascade);
		builder.HasOne(s => s.Schema).WithMany(s => s.TimeSlots).HasForeignKey(s => s.SchemaId).OnDelete(DeleteBehavior.Cascade);
	}
}
