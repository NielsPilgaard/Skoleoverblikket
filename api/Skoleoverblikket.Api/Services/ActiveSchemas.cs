using Microsoft.EntityFrameworkCore;
using Skoleoverblikket.Api.Data;

namespace Skoleoverblikket.Api.Services;

/// <summary>
/// The one rule for which skema a class follows. A skema runs from its start date to its end date, both included,
/// and a missing date is open-ended. A class follows one skema a day: of those running, the one that starts latest,
/// so a skema without a start date comes last. When two start on the same day, or both have none, the older one
/// wins, so a new copy or draft never takes over. Nothing else compares a skema's dates with another date.
/// </summary>
public static class ActiveSchemas
{
	/// <summary>Every skema of the school, or only those of <paramref name="classIds"/>. A school has tens.</summary>
	public static async Task<SchemaTimeline> LoadAsync(
		AppDbContext db, CancellationToken cancellationToken, IReadOnlyCollection<Guid>? classIds = null)
	{
		var query = db.Schemas.AsNoTracking();
		if (classIds is not null)
		{
			query = query.Where(s => classIds.Contains(s.ClassId));
		}

		return new SchemaTimeline(await query
			.Select(s => new SchemaTimeline.Entry(s.Id, s.ClassId, s.StartDate, s.EndDate, s.CreatedAt))
			.ToListAsync(cancellationToken));
	}

	/// <summary>Ids of the skemaer the classes follow on the date, one per class at most.</summary>
	public static async Task<List<Guid>> InUseOnAsync(AppDbContext db, DateOnly date, CancellationToken cancellationToken) =>
		[.. (await LoadAsync(db, cancellationToken)).ByClassOn(date).Values];

	/// <summary>Class id → the skema the class follows on the date. Classes without one are missing.</summary>
	public static async Task<Dictionary<Guid, Guid>> RunningByClassAsync(
		AppDbContext db, DateOnly date, CancellationToken cancellationToken) =>
		(await LoadAsync(db, cancellationToken)).ByClassOn(date);

	/// <summary>The skema the class follows on the date, or null.</summary>
	public static async Task<Guid?> ForClassOnAsync(
		AppDbContext db, Guid classId, DateOnly date, CancellationToken cancellationToken) =>
		(await LoadAsync(db, cancellationToken, [classId])).ForClassOn(classId, date);

	/// <summary>
	/// The skema the ugeplan shows for a week: today's, and for a week to come the one the class follows that Monday,
	/// or by Friday when it starts during the week. A week without any shows today's.
	/// </summary>
	public static async Task<Guid?> ForClassInWeekAsync(
		AppDbContext db, Guid classId, DateOnly monday, CancellationToken cancellationToken)
	{
		var timeline = await LoadAsync(db, cancellationToken, [classId]);
		var today = SchoolDayCalendar.Today();
		return (monday > today ? timeline.ForClassOn(classId, monday) ?? timeline.ForClassOn(classId, monday.AddDays(4)) : null)
			?? timeline.ForClassOn(classId, today);
	}

	/// <summary>
	/// The skema a link to "the class's skema" opens: the one the class follows today (Danish date), else the one
	/// it would follow first of the rest. Classes without a skema are missing from the result.
	/// </summary>
	public static async Task<Dictionary<Guid, Guid?>> ForClassesAsync(
		AppDbContext db, IReadOnlyCollection<Guid> classIds, CancellationToken cancellationToken)
	{
		if (classIds.Count == 0)
		{
			return [];
		}

		var timeline = await LoadAsync(db, cancellationToken, classIds);
		var today = SchoolDayCalendar.Today();
		return classIds
			.Select(id => (Id: id, SchemaId: timeline.ForClassOn(id, today) ?? timeline.FirstOf(id)))
			.Where(c => c.SchemaId is not null)
			.ToDictionary(c => c.Id, c => c.SchemaId);
	}
}

/// <summary>Which skema each class follows on which day, see <see cref="ActiveSchemas"/>.</summary>
public sealed class SchemaTimeline
{
	public sealed record Entry(Guid Id, Guid ClassId, DateOnly? StartDate, DateOnly? EndDate, DateTimeOffset CreatedAt);

	private readonly List<Entry> all;

	/// <summary>Per class, in the order the rule prefers them.</summary>
	private readonly Dictionary<Guid, List<Entry>> byClass;

	private readonly Dictionary<Guid, Guid> classOf;

	public SchemaTimeline(List<Entry> schemas)
	{
		all = schemas;
		byClass = schemas
			.GroupBy(s => s.ClassId)
			.ToDictionary(
				g => g.Key,
				g => g.OrderByDescending(s => s.StartDate) // null sorts last
					.ThenBy(s => s.CreatedAt)
					.ThenBy(s => s.Id)
					.ToList());
		classOf = schemas.ToDictionary(s => s.Id, s => s.ClassId);
	}

	public Guid? ForClassOn(Guid classId, DateOnly date) =>
		byClass.TryGetValue(classId, out var schemas)
			? schemas.FirstOrDefault(s => Runs(s, date))?.Id
			: null;

	/// <summary>The class's skema the rule prefers, running or not. Null when it has none.</summary>
	public Guid? FirstOf(Guid classId) => byClass.TryGetValue(classId, out var schemas) ? schemas[0].Id : null;

	public bool InUse(Guid schemaId, DateOnly date) =>
		classOf.TryGetValue(schemaId, out var classId) && ForClassOn(classId, date) == schemaId;

	public Dictionary<Guid, Guid> ByClassOn(DateOnly date) =>
		byClass.Keys
			.Select(classId => (ClassId: classId, SchemaId: ForClassOn(classId, date)))
			.Where(c => c.SchemaId is not null)
			.ToDictionary(c => c.ClassId, c => c.SchemaId!.Value);

	/// <summary>Ids of the skemaer some class follows on at least one day of the period. A null bound is open-ended.</summary>
	public List<Guid> Between(DateOnly? from, DateOnly? to)
	{
		// Which skema a class follows only changes on a start date or the day after an end date.
		var days = new HashSet<DateOnly> { from ?? DateOnly.MinValue };
		foreach (var s in all)
		{
			if (s.StartDate is { } start)
			{
				days.Add(start);
			}

			if (s.EndDate is { } end && end < DateOnly.MaxValue)
			{
				days.Add(end.AddDays(1));
			}
		}

		return [.. days
			.Where(d => (from is null || d >= from) && (to is null || d <= to))
			.SelectMany(d => ByClassOn(d).Values)
			.Distinct()];
	}

	private static bool Runs(Entry s, DateOnly date) =>
		(s.StartDate is null || s.StartDate <= date) && (s.EndDate is null || s.EndDate >= date);
}
