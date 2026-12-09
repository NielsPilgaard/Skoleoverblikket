using Microsoft.EntityFrameworkCore;
using Skoleoverblikket.Api.Data;

namespace Skoleoverblikket.Api.Services;

/// <summary>The schema a link to "the class's skema" opens.</summary>
public static class ActiveSchemas
{
	/// <summary>
	/// Per class: the schema running today (Danish date), else the one that starts latest, else the newest.
	/// Classes without a schema are missing from the result.
	/// </summary>
	public static async Task<Dictionary<Guid, Guid?>> ForClassesAsync(
		AppDbContext db, IReadOnlyCollection<Guid> classIds, CancellationToken cancellationToken)
	{
		if (classIds.Count == 0)
		{
			return [];
		}

		var today = SchoolDayCalendar.Today();
		var schemas = await db.Schemas
			.AsNoTracking()
			.Where(s => classIds.Contains(s.ClassId))
			.Select(s => new { s.Id, s.ClassId, s.StartDate, s.EndDate, s.CreatedAt })
			.ToListAsync(cancellationToken);

		return schemas
			.GroupBy(s => s.ClassId)
			.ToDictionary(
				g => g.Key,
				g => (Guid?)g
					.OrderByDescending(s => s.StartDate <= today && s.EndDate >= today)
					.ThenByDescending(s => s.StartDate ?? DateOnly.MinValue)
					.ThenByDescending(s => s.CreatedAt)
					.First().Id);
	}
}
