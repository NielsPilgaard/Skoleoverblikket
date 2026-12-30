using System.Linq.Expressions;
using Skoleoverblikket.Api.Models;

namespace Skoleoverblikket.Api.Services;

/// <summary>The one place that says who is on a lektion: its lærer, its extra lærere and its pædagog.</summary>
public static class LessonStaff
{
	public static Expression<Func<SchemaSlot, bool>> Includes(Guid staffId) =>
		s => s.TeacherId == staffId || s.AideId == staffId || s.ExtraTeachers.Any(t => t.StaffId == staffId);
}
