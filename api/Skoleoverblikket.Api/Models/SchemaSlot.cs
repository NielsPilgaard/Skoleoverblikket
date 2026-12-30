using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Skoleoverblikket.Api.Data;

namespace Skoleoverblikket.Api.Models;

/// <summary>
/// One assigned lesson in a schema grid cell.
/// Weekday + TimeSlot → Course + Teacher + optional extra teachers + optional Room + optional Aide.
/// </summary>
public sealed class SchemaSlot : ITenantScoped, IEntityTypeConfiguration<SchemaSlot>
{
	public Guid Id { get; set; }
	public Guid TenantId { get; set; }

	public Guid SchemaId { get; set; }
	public Schema Schema { get; set; } = null!;

	public Guid TimeSlotId { get; set; }
	public TimeSlot TimeSlot { get; set; } = null!;

	/// <summary>Day of week: 0=Sunday, 1=Monday … 5=Friday.</summary>
	public DayOfWeek Weekday { get; set; }

	public Guid CourseId { get; set; }
	public Course Course { get; set; } = null!;

	public Guid TeacherId { get; set; }
	public Staff Teacher { get; set; } = null!;

	/// <summary>The other lærere, for example in projektundervisning. Never the main one or the pædagog.</summary>
	public ICollection<SchemaSlotTeacher> ExtraTeachers { get; set; } = [];

	public Guid? RoomId { get; set; }
	public Room? Room { get; set; }

	public Guid? AideId { get; set; }
	public Staff? Aide { get; set; }

	/// <summary>
	/// Which lektion this is in the school's skemaprogram, e.g. "untis:131". The next import of the whole school's
	/// skema finds it again by this. Null for lektioner made here.
	/// </summary>
	[StringLength(100)]
	public string? ExternalKey { get; set; }

	// SchemaSlot has two FKs to Staff (Teacher and Aide) — configure explicitly
	public void Configure(EntityTypeBuilder<SchemaSlot> builder)
	{
		builder.HasOne(s => s.Teacher)
			   .WithMany()
			   .HasForeignKey(s => s.TeacherId)
			   .OnDelete(DeleteBehavior.Restrict);

		builder.HasOne(s => s.Aide)
			   .WithMany()
			   .HasForeignKey(s => s.AideId)
			   .OnDelete(DeleteBehavior.Restrict);
	}
}
