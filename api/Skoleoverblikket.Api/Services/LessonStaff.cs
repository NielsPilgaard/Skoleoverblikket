using System.Linq.Expressions;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Models;

namespace Skoleoverblikket.Api.Services;

/// <summary>Someone on a lektion, or their vikar.</summary>
public sealed record LessonPersonDto(Guid Id, string Name);

/// <summary>The one place that says who is on a lektion, and that changes it.</summary>
public static class LessonStaff
{
	public static Expression<Func<SchemaSlot, bool>> Includes(Guid staffId) => s => s.Staff.Any(t => t.StaffId == staffId);

	/// <summary>
	/// Makes these the people on the lektion, in this order, saved by the caller. The slot's own must be loaded.
	/// Someone listed twice counts once.
	/// </summary>
	public static void Set(AppDbContext db, Guid tenantId, SchemaSlot slot, IEnumerable<Guid> staffIds)
	{
		var wanted = staffIds.Distinct().ToList();
		var existing = slot.Staff.ToDictionary(s => s.StaffId);
		db.SchemaSlotStaff.RemoveRange(existing.Values.Where(s => !wanted.Contains(s.StaffId)));
		foreach (var (position, staffId) in wanted.Index())
		{
			if (existing.TryGetValue(staffId, out var row))
			{
				row.Position = position;
			}
			else
			{
				db.SchemaSlotStaff.Add(new SchemaSlotStaff { TenantId = tenantId, SchemaSlotId = slot.Id, StaffId = staffId, Position = position });
			}
		}
	}
}
