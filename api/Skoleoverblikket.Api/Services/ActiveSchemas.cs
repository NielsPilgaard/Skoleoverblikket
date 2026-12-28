using Microsoft.EntityFrameworkCore;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Models;

namespace Skoleoverblikket.Api.Services;

/// <summary>
/// The one rule for when a skema runs: from its start date to its end date, both included. A missing date is
/// open-ended, so a skema without dates always runs. Nothing else compares a skema's dates with another date.
/// </summary>
public static class ActiveSchemas
{
	public static bool Runs(DateOnly? schemaStart, DateOnly? schemaEnd, DateOnly date) =>
		(schemaStart is null || schemaStart <= date) && (schemaEnd is null || schemaEnd >= date);

	public static IQueryable<Schema> RunningOn(this IQueryable<Schema> schemas, DateOnly date) =>
		schemas.Where(s => (s.StartDate == null || s.StartDate <= date) && (s.EndDate == null || s.EndDate >= date));

	/// <summary>Lektioner whose skema runs on the date. The weekday is not checked.</summary>
	public static IQueryable<SchemaSlot> RunningOn(this IQueryable<SchemaSlot> lessons, DateOnly date) =>
		lessons.RunningBetween(date, date);

	/// <summary>Lektioner whose skema runs on at least one day of the period. A null bound is open-ended.</summary>
	public static IQueryable<SchemaSlot> RunningBetween(this IQueryable<SchemaSlot> lessons, DateOnly? from, DateOnly? to) =>
		lessons.Where(l => (l.Schema.StartDate == null || to == null || l.Schema.StartDate <= to)
						&& (l.Schema.EndDate == null || from == null || l.Schema.EndDate >= from));

	/// <summary>
	/// Puts the skema to use first when a class has several: the one that starts latest, then the newest.
	/// One without a start date comes last, so a draft without dates doesn't replace the real one.
	/// </summary>
	public static IOrderedQueryable<Schema> PreferredFirst(this IQueryable<Schema> schemas) =>
		schemas.OrderByDescending(s => s.StartDate ?? DateOnly.MinValue).ThenByDescending(s => s.CreatedAt);

	/// <summary>
	/// Class id → the skema the class follows on the date. One per class, so when hours are measured against the
	/// timetal, a draft without dates can't make up for hours missing in the real skema. Classes without a running
	/// skema are missing from the result.
	/// </summary>
	public static async Task<Dictionary<Guid, Guid>> RunningByClassAsync(
		AppDbContext db, DateOnly date, CancellationToken cancellationToken) =>
		(await db.Schemas
			.AsNoTracking()
			.RunningOn(date)
			.PreferredFirst()
			.Select(s => new { s.Id, s.ClassId })
			.ToListAsync(cancellationToken))
			.GroupBy(s => s.ClassId)
			.ToDictionary(g => g.Key, g => g.First().Id);

	/// <summary>
	/// The schema a link to "the class's skema" opens. Per class: the preferred one running today (Danish date),
	/// else the preferred of the rest. Classes without a schema are missing from the result.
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
			.PreferredFirst()
			.Select(s => new { s.Id, s.ClassId, s.StartDate, s.EndDate })
			.ToListAsync(cancellationToken);

		return schemas
			.GroupBy(s => s.ClassId)
			.ToDictionary(
				g => g.Key,
				g => (Guid?)(g.FirstOrDefault(s => Runs(s.StartDate, s.EndDate, today)) ?? g.First()).Id);
	}
}
