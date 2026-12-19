using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Skoleoverblikket.Api.Data;

namespace Skoleoverblikket.LoadSeed;

/// <summary>
/// Where the generator may write. By default only the local Aspire stack: every address must be this machine,
/// because local logins share a public password. With --prod, only production as scripts/loadtest-prod.ps1
/// runs it: on the VPS, in the API image, with the API's own settings and a random password per run.
/// </summary>
internal static class Target
{
	public const string ProdAuthority = "https://auth.skoleoverblikket.dk/realms/Skoleoverblikket";

	private static readonly string[] LocalHosts = ["localhost", "127.0.0.1", "::1", "[::1]"];

	public static void EnsureLocal(IHostEnvironment environment, IConfiguration configuration)
	{
		if (!environment.IsDevelopment())
		{
			Fail($"the environment is '{environment.EnvironmentName}', not Development");
		}

		var connectionString = configuration.GetConnectionString("skoleoverblikket-db");
		if (string.IsNullOrWhiteSpace(connectionString))
		{
			Fail("there is no skoleoverblikket-db connection string. Start it from the Aspire dashboard");
		}

		var hosts = (new NpgsqlConnectionStringBuilder(connectionString).Host ?? "").Split(',', StringSplitOptions.TrimEntries);
		if (hosts.Any(h => !IsLocal(h.Split(':')[0])))
		{
			Fail($"the database host '{string.Join(",", hosts)}' is not this machine");
		}

		foreach (var key in new[] { "Keycloak:Authority", "ObjectStorage:ServiceUrl", "Smtp:Host" })
		{
			var value = configuration[key];
			var host = Uri.TryCreate(value, UriKind.Absolute, out var uri) ? uri.Host : value;
			if (string.IsNullOrWhiteSpace(host) || !IsLocal(host))
			{
				Fail($"{key} '{value}' is not this machine");
			}
		}
	}

	public static void EnsureProd(IHostEnvironment environment, IConfiguration configuration)
	{
		if (!environment.IsProduction())
		{
			Fail($"--prod needs the Production environment, not '{environment.EnvironmentName}'");
		}

		if (configuration["Keycloak:Authority"] != ProdAuthority)
		{
			Fail($"--prod needs Keycloak:Authority {ProdAuthority}, not '{configuration["Keycloak:Authority"]}'");
		}

		if (string.IsNullOrWhiteSpace(configuration["LoadSeed:LoginsDir"]))
		{
			Fail("--prod needs LoadSeed:LoginsDir, or the random password would be lost");
		}
	}

	/// <summary>The tool writes with this commit's model, so the database must be on exactly its migrations.</summary>
	public static async Task EnsureSameSchemaAsync(IServiceProvider services)
	{
		await using var scope = services.CreateAsyncScope();
		var db = scope.ServiceProvider.GetRequiredService<AppDbContext>().Database;
		var pending = (await db.GetPendingMigrationsAsync()).ToList();
		var unknown = (await db.GetAppliedMigrationsAsync()).Except(db.GetMigrations()).ToList();
		if (pending.Count > 0 || unknown.Count > 0)
		{
			Fail($"the database schema differs from this commit's (not applied: {pending.Count}, unknown here: {unknown.Count}). " +
				"Run the commit prod runs, or deploy first");
		}
	}

	private static bool IsLocal(string host) => LocalHosts.Contains(host, StringComparer.OrdinalIgnoreCase);

	private static void Fail(string reason) =>
		throw new InvalidOperationException($"Refusing to seed: {reason}.");
}
