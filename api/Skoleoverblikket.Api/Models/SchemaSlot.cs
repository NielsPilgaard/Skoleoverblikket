using System.ComponentModel.DataAnnotations;
using Skoleoverblikket.Api.Data;

namespace Skoleoverblikket.Api.Models;

/// <summary>
/// One assigned lesson in a schema grid cell.
/// Weekday + TimeSlot → Course + one or more staff + optional Room.
/// </summary>
public sealed class SchemaSlot : ITenantScoped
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

	/// <summary>Everyone on it, at least one.</summary>
	public ICollection<SchemaSlotStaff> Staff { get; set; } = [];

	public Guid? RoomId { get; set; }
	public Room? Room { get; set; }

	/// <summary>
	/// Which lektion this is in the school's skemaprogram, e.g. "untis:131". The next import of the whole school's
	/// skema finds it again by this. Null for lektioner made here.
	/// </summary>
	[StringLength(100)]
	public string? ExternalKey { get; set; }
}
