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
		List<(Guid Id, string Name, string? Email)> schools;
		await using (var scope = services.CreateAsyncScope())
		{
			// IgnoreQueryFilters: this looks across every school on the local stack, by design.
			var all = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Schools.IgnoreQueryFilters()
				.Select(s => new { s.Id, s.Name, s.ContactEmail })
				.ToListAsync();
			schools = [.. all
				.Where(s => s.ContactEmail?.EndsWith("@" + Domain(s.Name), StringComparison.Ordinal) == true)
				.Where(s => onlyNames is null || onlyNames.Contains(s.Name))
				.Select(s => (s.Id, s.Name, s.ContactEmail))];
		}

		foreach (var school in schools)
		{
			await using var scope = services.CreateAsyncScope();
			scope.ServiceProvider.GetRequiredService<HttpTenantContext>().UseBackgroundTenant(school.Id);
			await scope.ServiceProvider.GetRequiredService<SubscriptionService>().RevokeFreeAccessAsync(school.Id);
			var result = await scope.ServiceProvider.GetRequiredService<SchoolDeletionService>()
				.DeleteNowAsync(school.Id, school.Name, CallerSubject, CancellationToken.None);
			if (result != SchoolDeletionService.DeleteNowResult.Deleted)
			{
				throw new InvalidOperationException($"Could not delete {school.Name}: {result}");
			}

			LoginList.Delete(services, school.Name);
			Console.WriteLine($"Deleted {school.Name}");
		}
	}
}
