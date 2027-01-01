using Skoleoverblikket.Api.Models;

namespace Skoleoverblikket.Api.Services;

/// <summary>The one place that says which UVM subjects a lektion's hours count towards.</summary>
public static class SubjectHours
{
	/// <summary>
	/// Empty when the fag has no category. Hours in <see cref="SubjectCategory.Fri"/> count for nothing and are left out.
	/// The slot's time slot, and its course with category shares, must be loaded.
	/// </summary>
	public static IEnumerable<(SubjectCategory Category, double Hours)> Of(SchemaSlot slot)
	{
		var hours = (slot.TimeSlot.EndTime - slot.TimeSlot.StartTime).TotalHours;
		var parts = slot.Course.Category is { } category
			? [(category, hours)]
			: slot.Course.CategoryShares.Select(s => (s.Category, hours * s.Percent / 100));
		return parts.Where(p => p.Category != SubjectCategory.Fri);
	}
}
