using Microsoft.EntityFrameworkCore;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Tenancy;
using static Skoleoverblikket.Api.Controllers.ClassesController;

namespace Skoleoverblikket.Api.Services;

/// <summary>
/// The one writer of <see cref="Class"/> (klasse) rows. The request and response records stay nested in
/// <see cref="Controllers.ClassesController"/> so their OpenAPI schema names, and with them the generated web client, are unchanged.
/// </summary>
public sealed class ClassService(AppDbContext db, ITenantContext tenant, OnboardingService onboarding)
{
	public enum YearRollResult
	{
		Done,
		RenamedAndArchived,
		DuplicateNames,
	}

	/// <summary>
	/// One klasse from an import. The caller picks the id of a new one, so later rows can point at it.
	/// Null leaves a field as it is, and an existing klasse keeps its name.
	/// </summary>
	public sealed record ClassImport(Guid Id, bool IsNew, string Name, string? Description, int? GradeLevel);

	/// <summary>Every klasse for admins. Others don't see klasser whose permission rows leave them out.</summary>
	public async Task<List<ClassDto>> GetAllAsync(string? subject, bool isAdmin, CancellationToken cancellationToken)
	{
		var classes = await db.Classes
			.AsNoTracking()
			.Select(c => new ClassDto(c.Id, c.Name, c.Description, c.GradeLevel, true))
			.ToListAsync(cancellationToken);

		if (!isAdmin)
		{
			var staffId = await db.Staff
				.AsNoTracking()
				.Where(s => s.KeycloakSubject == subject)
				.Select(s => (Guid?)s.Id)
				.FirstOrDefaultAsync(cancellationToken);

			// No Staff row means no access to any restricted klasse.
			var restrictedClassIds = await db.ClassPermissions
				.AsNoTracking()
				.Select(p => p.ClassId)
				.Where(id => !db.ClassPermissions.Any(p => p.ClassId == id && p.StaffId == staffId))
				.ToHashSetAsync(cancellationToken);

			classes.RemoveAll(c => restrictedClassIds.Contains(c.Id));
		}

		return [.. classes.OrderBy(c => c.Name, NaturalSortComparer.Instance)];
	}

	public Task<ClassDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
		db.Classes
			.AsNoTracking()
			.Where(c => c.Id == id)
			.Select(c => new ClassDto(c.Id, c.Name, c.Description, c.GradeLevel, true))
			.FirstOrDefaultAsync(cancellationToken);

	public async Task<List<ClassDto>> GetArchivedAsync(CancellationToken cancellationToken)
	{
		var classes = await db.Classes
			.AsNoTracking()
			// Archived klasser are hidden by the same filter as other schools' klasser, so the tenant is checked here.
			.IgnoreQueryFilters()
			.Where(c => c.TenantId == tenant.TenantId && c.ArchivedAt != null)
			.Select(c => new ClassDto(c.Id, c.Name, c.Description, c.GradeLevel, true))
			.ToListAsync(cancellationToken);

		return [.. classes.OrderBy(c => c.Name, NaturalSortComparer.Instance)];
	}

	public async Task<ClassDto> CreateAsync(UpsertClassRequest req, CancellationToken cancellationToken)
	{
		var klasse = Add(Guid.NewGuid(), req.Name, req.Description, req.GradeLevel);
		await db.SaveChangesAsync(cancellationToken);
		await onboarding.RefreshAsync(cancellationToken);
		return ToDto(klasse);
	}

	public async Task<ClassDto?> UpdateAsync(Guid id, UpsertClassRequest req, CancellationToken cancellationToken)
	{
		var klasse = await db.Classes.FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
		if (klasse is null)
		{
			return null;
		}

		klasse.Name = req.Name;
		klasse.Description = req.Description;
		klasse.GradeLevel = req.GradeLevel;
		await db.SaveChangesAsync(cancellationToken);
		return ToDto(klasse);
	}

	/// <summary>Creates and updates many klasser in one save. The caller refreshes the onboarding checklist, once per import.</summary>
	public async Task ImportAsync(IReadOnlyList<ClassImport> rows, CancellationToken cancellationToken)
	{
		var ids = rows.Where(r => !r.IsNew).Select(r => r.Id).ToList();
		var classes = await db.Classes.Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, cancellationToken);

		foreach (var row in rows)
		{
			if (row.IsNew)
			{
				classes[row.Id] = Add(row.Id, row.Name, row.Description, row.GradeLevel);
				continue;
			}

			var klasse = classes[row.Id];
			klasse.Description = row.Description ?? klasse.Description;
			klasse.GradeLevel = row.GradeLevel ?? klasse.GradeLevel;
		}

		await db.SaveChangesAsync(cancellationToken);
	}

	/// <summary>False when the klasse doesn't exist.</summary>
	public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken)
	{
		var klasse = await db.Classes.FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
		if (klasse is null)
		{
			return false;
		}

		db.Classes.Remove(klasse);
		await db.SaveChangesAsync(cancellationToken);
		await onboarding.RefreshAsync(cancellationToken);
		return true;
	}

	/// <summary>Årsrul: renames, archives and creates klasser in one save. Ids that aren't the school's are ignored.</summary>
	public async Task<YearRollResult> YearRollAsync(YearRollRequest req, CancellationToken cancellationToken)
	{
		var archiveIds = req.Archive.ToHashSet();
		if (req.Renames.Any(r => archiveIds.Contains(r.ClassId)))
		{
			return YearRollResult.RenamedAndArchived;
		}

		var newNames = req.Renames.Select(r => r.NewName.Trim().ToLowerInvariant()).ToList();
		if (newNames.Count != newNames.Distinct().Count())
		{
			return YearRollResult.DuplicateNames;
		}

		var affectedIds = req.Renames.Select(r => r.ClassId).Concat(archiveIds).ToList();
		var classes = await db.Classes
			.Where(c => affectedIds.Contains(c.Id))
			.ToDictionaryAsync(c => c.Id, cancellationToken);

		foreach (var rename in req.Renames)
		{
			if (classes.TryGetValue(rename.ClassId, out var klasse))
			{
				klasse.Name = rename.NewName.Trim();
			}
		}

		foreach (var klasse in classes.Values.Where(c => archiveIds.Contains(c.Id)))
		{
			klasse.ArchivedAt = DateTimeOffset.UtcNow;
		}

		foreach (var entry in req.Create)
		{
			Add(Guid.NewGuid(), entry.Name, description: null, gradeLevel: null);
		}

		await db.SaveChangesAsync(cancellationToken);
		await onboarding.RefreshAsync(cancellationToken);
		return YearRollResult.Done;
	}

	private Class Add(Guid id, string name, string? description, int? gradeLevel)
	{
		var klasse = new Class
		{
			Id = id,
			TenantId = tenant.TenantId,
			Name = name,
			Description = description,
			GradeLevel = gradeLevel,
		};
		db.Classes.Add(klasse);
		return klasse;
	}

	private static ClassDto ToDto(Class c) => new(c.Id, c.Name, c.Description, c.GradeLevel);
}

// Sorts "0.a" < "1.a" < "2.a" < "10.a" by splitting leading digits from the rest.
file sealed class NaturalSortComparer : IComparer<string>
{
	public static readonly NaturalSortComparer Instance = new();

	public int Compare(string? x, string? y)
	{
		if (ReferenceEquals(x, y))
		{
			return 0;
		}

		if (x is null)
		{
			return -1;
		}

		if (y is null)
		{
			return 1;
		}

		var i = 0;
		var j = 0;
		while (i < x.Length && j < y.Length)
		{
			if (char.IsDigit(x[i]) && char.IsDigit(y[j]))
			{
				var numStart1 = i;
				var numStart2 = j;
				while (i < x.Length && char.IsDigit(x[i]))
				{
					i++;
				}

				while (j < y.Length && char.IsDigit(y[j]))
				{
					j++;
				}

				var span1 = x.AsSpan(numStart1, i - numStart1).TrimStart('0');
				var span2 = y.AsSpan(numStart2, j - numStart2).TrimStart('0');

				var cmp = span1.Length.CompareTo(span2.Length);
				if (cmp == 0)
				{
					cmp = span1.CompareTo(span2, StringComparison.Ordinal);
				}

				if (cmp != 0)
				{
					return cmp;
				}
			}
			else
			{
				var cmp = char.ToLowerInvariant(x[i]).CompareTo(char.ToLowerInvariant(y[j]));
				if (cmp != 0)
				{
					return cmp;
				}

				i++; j++;
			}
		}

		return x.Length.CompareTo(y.Length);
	}
}
