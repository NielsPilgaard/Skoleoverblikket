using Microsoft.EntityFrameworkCore;
using Skoleoverblikket.Api.Data;

namespace Skoleoverblikket.Api.Services;

public enum SearchHitKind { Class, Staff, Room, Student }

/// <summary>
/// One record the phone search found. <see cref="SchemaId"/> is the schema a class hit opens (null for
/// other kinds, and for a class without a schema); <see cref="Sublabel"/> is an elev's class.
/// </summary>
public sealed record SearchHitDto(SearchHitKind Kind, Guid Id, string Label, string? Sublabel, Guid? SchemaId);

/// <summary>
/// Finds klasser, medarbejdere, lokaler and elever by name for the search in Mere. Admins find all four;
/// staff find klasser, lokaler and the elever in classes they may work with (the fravær rule).
/// Read-only projections over the owning features' tables.
/// </summary>
public sealed class SearchService(AppDbContext db, ClassPermissionService classPermissions)
{
	public const int MinQueryLength = 2;
	public const int MaxHits = 8;

	public async Task<IReadOnlyList<SearchHitDto>> SearchAsync(
		string? query, string? subject, bool isAdminRole, CancellationToken cancellationToken)
	{
		var q = query?.Trim() ?? "";
		if (q.Length < MinQueryLength)
		{
			return [];
		}

		// Each kind is capped, so names that start with the text are ranked first before the cap.
		var pattern = $"%{EscapeLike(q)}%";
		var prefixPattern = $"{EscapeLike(q)}%";
		var hits = new List<SearchHitDto>();

		// "7a", "7.a" and "7 a" all find 7.A.
		var compactQuery = CompactClassName(q);
		if (compactQuery.Length > 0)
		{
			var compactPattern = $"%{EscapeLike(compactQuery)}%";
			var compactPrefixPattern = $"{EscapeLike(compactQuery)}%";
			var classes = await db.Classes
				.AsNoTracking()
				.Where(c => EF.Functions.ILike(c.Name.Replace(".", "").Replace(" ", ""), compactPattern, "\\"))
				.OrderByDescending(c => EF.Functions.ILike(c.Name.Replace(".", "").Replace(" ", ""), compactPrefixPattern, "\\"))
				.ThenBy(c => c.Name)
				.Select(c => new { c.Id, c.Name })
				.Take(MaxHits)
				.ToListAsync(cancellationToken);
			var schemaIds = await ActiveSchemas.ForClassesAsync(db, classes.ConvertAll(c => c.Id), cancellationToken);
			hits.AddRange(classes.Select(c =>
				new SearchHitDto(SearchHitKind.Class, c.Id, c.Name, null, schemaIds.GetValueOrDefault(c.Id))));
		}

		if (isAdminRole)
		{
			// A school has tens of staff, so initials ("AL" for Anders Lærer) are matched in memory.
			var staff = await db.Staff
				.AsNoTracking()
				.OrderBy(s => s.Name)
				.Select(s => new { s.Id, s.Name })
				.ToListAsync(cancellationToken);
			hits.AddRange(staff
				.Where(s => s.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase)
					|| Initials(s.Name).StartsWith(q, StringComparison.CurrentCultureIgnoreCase))
				.OrderByDescending(s => s.Name.StartsWith(q, StringComparison.CurrentCultureIgnoreCase))
				.Take(MaxHits)
				.Select(s => new SearchHitDto(SearchHitKind.Staff, s.Id, s.Name, null, null)));
		}

		var rooms = await db.Rooms
			.AsNoTracking()
			.Where(r => EF.Functions.ILike(r.Name, pattern, "\\"))
			.OrderByDescending(r => EF.Functions.ILike(r.Name, prefixPattern, "\\"))
			.ThenBy(r => r.Name)
			.Select(r => new { r.Id, r.Name })
			.Take(MaxHits)
			.ToListAsync(cancellationToken);
		hits.AddRange(rooms.Select(r => new SearchHitDto(SearchHitKind.Room, r.Id, r.Name, null, null)));

		var studentQuery = db.Students.AsNoTracking().Where(s => EF.Functions.ILike(s.Name, pattern, "\\"));
		var allowedClassIds = await classPermissions.GetEditableClassIdsAsync(subject, isAdminRole, cancellationToken);
		if (allowedClassIds is not null)
		{
			studentQuery = studentQuery.Where(s => allowedClassIds.Contains(s.ClassId));
		}

		var students = await studentQuery
			.OrderByDescending(s => EF.Functions.ILike(s.Name, prefixPattern, "\\"))
			.ThenBy(s => s.Name)
			.Select(s => new { s.Id, s.Name, ClassName = s.Class.Name })
			.Take(MaxHits)
			.ToListAsync(cancellationToken);
		hits.AddRange(students.Select(s => new SearchHitDto(SearchHitKind.Student, s.Id, s.Name, s.ClassName, null)));

		// Names that start with the text first, then by kind (the order added), then alphabetically.
		return hits
			.Select((hit, index) => (hit, index))
			.OrderByDescending(h => h.hit.Label.StartsWith(q, StringComparison.CurrentCultureIgnoreCase)
				|| (h.hit.Kind == SearchHitKind.Class && CompactClassName(h.hit.Label).StartsWith(compactQuery, StringComparison.CurrentCultureIgnoreCase)))
			.ThenBy(h => h.index)
			.Select(h => h.hit)
			.Take(MaxHits)
			.ToList();
	}

	private static string EscapeLike(string text) =>
		text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

	private static string CompactClassName(string text) => text.Replace(".", "").Replace(" ", "");

	private static string Initials(string name) =>
		string.Concat(name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(part => part[0]));
}
