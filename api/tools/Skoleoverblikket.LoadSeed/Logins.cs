using System.Collections.Concurrent;
using Skoleoverblikket.Api.Auth;

namespace Skoleoverblikket.LoadSeed;

/// <summary>
/// Keycloak logins for generated people, with one shared password that is public on purpose: the local
/// realm only. k6 and demo recordings log in with it through the web client's direct grant.
/// </summary>
internal sealed class Logins(KeycloakAdminService keycloak)
{
	public const string Password = "Skole-demo-2026";

	public sealed record Person(string Email, string FirstName, string LastName);

	/// <summary>Creates a login per person, replacing a leftover one with the same email. Returns email → subject.</summary>
	public async Task<IReadOnlyDictionary<string, string>> CreateAsync(IReadOnlyList<Person> people, Guid tenantId)
	{
		var subjects = new ConcurrentDictionary<string, string>();
		// Keycloak hashes every password; more parallel requests only queue up behind its CPU.
		await Parallel.ForEachAsync(people, new ParallelOptions { MaxDegreeOfParallelism = 6 }, async (person, ct) =>
			subjects[person.Email] = await CreateOneAsync(person, tenantId, ct));
		return subjects;
	}

	private async Task<string> CreateOneAsync(Person person, Guid tenantId, CancellationToken ct)
	{
		for (var attempt = 1; ; attempt++)
		{
			try
			{
				return await keycloak.CreateAdminUserAsync(person.Email, person.FirstName, person.LastName, Password, tenantId, ct);
			}
			catch (KeycloakUserExistsException) when (attempt < 3)
			{
				// Left over from a run that stopped halfway. The .test domain is only ever used by this tool.
				if (await keycloak.FindUserIdByEmailAsync(person.Email, ct) is { } leftover)
				{
					await keycloak.DeleteUserIfExistsAsync(leftover, ct);
				}
			}
			catch (KeycloakException) when (attempt < 3)
			{
				await Task.Delay(TimeSpan.FromSeconds(attempt * 2), ct);
			}
		}
	}
}
