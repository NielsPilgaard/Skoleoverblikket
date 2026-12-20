using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Services;
using Skoleoverblikket.Api.Tenancy;

namespace Skoleoverblikket.LoadSeed;

/// <summary>
/// Deletes generated schools the way a superadmin would (SchoolDeletionService: rows, files and logins),
/// so everyday dev data such as Debugskolen is never touched. No volumes are removed.
/// </summary>
internal static class Reset
{
	private const string CallerSubject = "loadseed";

	public static string Domain(string schoolName) => $"{Names.Slug(schoolName)}.test";

	public static async Task DeleteGeneratedSchoolsAsync(IServiceProvider services, IReadOnlyCollection<string>? onlyNames)
	{
		// A generated school is one in a login file (by id, which survives a rename), or one whose contact email
		// still has the generated domain (seeded before login files had ids).
		var listed = LoginList.ReadAll(services).Where(l => l.Id != Guid.Empty).DistinctBy(l => l.Id).ToDictionary(l => l.Id, l => l.Name);
		List<(Guid Id, string Name)> schools;
		await using (var scope = services.CreateAsyncScope())
		{
			// IgnoreQueryFilters: this looks across every school on the local stack, by design.
			var all = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Schools.IgnoreQueryFilters()
				.Select(s => new { s.Id, s.Name, s.ContactEmail })
				.ToListAsync();
			schools = [.. all
				.Select(s => (s.Id, s.Name, Seeded: listed.GetValueOrDefault(s.Id)
					?? (s.ContactEmail?.EndsWith("@" + Domain(s.Name), StringComparison.Ordinal) == true ? s.Name : null)))
				.Where(s => s.Seeded is not null && (onlyNames is null || onlyNames.Contains(s.Seeded)))
				.Select(s => (s.Id, s.Name))];
		}

		foreach (var school in schools)
		{
			await using var scope = services.CreateAsyncScope();
			scope.ServiceProvider.GetRequiredService<HttpTenantContext>().UseBackgroundTenant(school.Id);
			await scope.ServiceProvider.GetRequiredService<SubscriptionService>().RevokeFreeAccessAsync(school.Id);
			var result = await scope.ServiceProvider.GetRequiredService<SchoolDeletionService>()
				.DeleteNowAsync(school.Id, school.Name, CallerSubject, CancellationToken.None);
			// SchoolNotFound: another run's reset deleted it after the list above was read.
			if (result is not (SchoolDeletionService.DeleteNowResult.Deleted or SchoolDeletionService.DeleteNowResult.SchoolNotFound))
			{
				throw new InvalidOperationException($"Could not delete {school.Name}: {result}");
			}

			LoginList.Delete(services, school.Id, school.Name);
			Console.WriteLine($"Deleted {school.Name}");
		}
	}
}
