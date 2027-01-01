using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Skoleoverblikket.Api.Controllers;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Tenancy;
using static Skoleoverblikket.Api.Controllers.CoursesController;

namespace Skoleoverblikket.Api.Services;

/// <summary>
/// The one writer of <see cref="Course"/> (fag) rows, apart from <see cref="CourseSeeder"/> seeding standard subjects at signup.
/// The request and response records stay nested in <see cref="CoursesController"/> so their OpenAPI schema names,
/// and with them the generated web client, are unchanged.
/// </summary>
public sealed class CourseService(AppDbContext db, ITenantContext tenant)
{
	public enum UpdateStatus { Updated, NotFound, InvalidShares }

	private static readonly Expression<Func<Course, CourseDto>> ToDto = c => new CourseDto(
		c.Id, c.Name, c.Description, c.Color, c.Category,
		c.CategoryShares
			.OrderByDescending(s => s.Percent).ThenBy(s => s.Category)
			.Select(s => new CategoryShareDto(s.Category, s.Percent))
			.ToList());

	public Task<List<CourseDto>> GetAllAsync(CancellationToken cancellationToken) =>
		db.Courses
			.AsNoTracking()
			.OrderBy(c => c.Name)
			.Select(ToDto)
			.ToListAsync(cancellationToken);

	public Task<CourseDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
		db.Courses
			.AsNoTracking()
			.Where(c => c.Id == id)
			.Select(ToDto)
			.FirstOrDefaultAsync(cancellationToken);

	/// <summary>Returns null, and creates nothing, when the category shares are invalid.</summary>
	public async Task<CourseDto?> CreateCourseAsync(UpsertCourseRequest req, CancellationToken cancellationToken)
	{
		if (!SharesAreValid(req))
		{
			return null;
		}

		var course = Add(Guid.NewGuid(), req);
		await db.SaveChangesAsync(cancellationToken);
		return await GetByIdAsync(course.Id, cancellationToken);
	}

	public async Task<(UpdateStatus Status, CourseDto? Course)> UpdateCourseAsync(Guid id, UpsertCourseRequest req, CancellationToken cancellationToken)
	{
		// Two saves that both read the old shares could together leave more than 100 percent.
		await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
		await db.Database.ExecuteSqlAsync(
			$"SELECT 1 FROM \"Courses\" WHERE \"Id\" = {id} AND \"TenantId\" = {tenant.TenantId} FOR UPDATE", cancellationToken);

		var course = await db.Courses.Include(c => c.CategoryShares).FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
		if (course is null)
		{
			return (UpdateStatus.NotFound, null);
		}

		if (!SharesAreValid(req))
		{
			return (UpdateStatus.InvalidShares, null);
		}

		course.Name = req.Name;
		course.Description = req.Description;
		course.Color = req.Color;
		SetCategories(course, req);
		await db.SaveChangesAsync(cancellationToken);
		await transaction.CommitAsync(cancellationToken);
		return (UpdateStatus.Updated, await GetByIdAsync(id, cancellationToken));
	}

	/// <summary>Creates many fag in one save, with ids the caller picked, so lektioner can point at them.</summary>
	public async Task ImportAsync(IReadOnlyList<(Guid Id, string Name)> rows, CancellationToken cancellationToken)
	{
		foreach (var (id, name) in rows)
		{
			Add(id, new UpsertCourseRequest(name, null, null, null));
		}

		await db.SaveChangesAsync(cancellationToken);
	}

	/// <summary>Deletes a fag. Returns false when it doesn't exist.</summary>
	public async Task<bool> DeleteCourseAsync(Guid id, CancellationToken cancellationToken)
	{
		var course = await db.Courses.FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
		if (course is null)
		{
			return false;
		}

		db.Courses.Remove(course);
		await db.SaveChangesAsync(cancellationToken);
		return true;
	}

	private Course Add(Guid id, UpsertCourseRequest req)
	{
		var course = new Course
		{
			Id = id,
			TenantId = tenant.TenantId,
			Name = req.Name,
			Description = req.Description,
			Color = req.Color,
		};
		db.Courses.Add(course);
		SetCategories(course, req);
		return course;
	}

	private static bool SharesAreValid(UpsertCourseRequest req) =>
		req.CategoryShares is not { Count: > 0 } shares
		|| (shares.Count >= 2
			&& shares.All(s => s is { Percent: > 0 and < 100 } && Enum.IsDefined(s.Category))
			&& shares.DistinctBy(s => s.Category).Count() == shares.Count
			&& shares.Sum(s => s.Percent) == 100);

	/// <summary>Either one category or several shares, never both. The course's own shares must be loaded.</summary>
	private void SetCategories(Course course, UpsertCourseRequest req)
	{
		var wanted = (req.CategoryShares ?? []).ToDictionary(s => s.Category, s => s.Percent);
		course.Category = wanted.Count > 0 ? null : req.Category;

		var existing = course.CategoryShares.ToDictionary(s => s.Category);
		db.CourseCategoryShares.RemoveRange(existing.Values.Where(s => !wanted.ContainsKey(s.Category)));
		foreach (var (category, percent) in wanted)
		{
			if (existing.TryGetValue(category, out var share))
			{
				share.Percent = percent;
			}
			else
			{
				db.CourseCategoryShares.Add(new CourseCategoryShare
				{
					TenantId = tenant.TenantId,
					CourseId = course.Id,
					Category = category,
					Percent = percent,
				});
			}
		}
	}
}
