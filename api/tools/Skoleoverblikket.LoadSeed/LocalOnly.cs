using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Skoleoverblikket.LoadSeed;

/// <summary>
/// The generator writes hundreds of thousands of rows and creates logins with a public password, so it
/// must never reach a shared database or Keycloak. Every address it uses must be this machine.
/// </summary>
internal static class LocalOnly
{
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

	private static bool IsLocal(string host) => LocalHosts.Contains(host, StringComparer.OrdinalIgnoreCase);

	private static void Fail(string reason) =>
		throw new InvalidOperationException($"Refusing to seed: {reason}. The generator only runs against the local Aspire stack.");
}
