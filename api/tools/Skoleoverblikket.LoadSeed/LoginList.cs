using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Skoleoverblikket.LoadSeed;

/// <summary>
/// One JSON file per school with its logins, for k6 (loadtest/) and for a person picking someone to log in
/// as. The folder is LoadSeed:LoginsDir, set by the AppHost to loadtest/.logins (gitignored). The school's id
/// in it is how seed-reset recognises a generated school.
/// </summary>
internal static class LoginList
{
	public sealed record School(Guid Id, string Name, string Password, IReadOnlyList<string> Admins, IReadOnlyList<string> Staff, IReadOnlyList<string> Parents);

	private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

	public static void Write(IServiceProvider services, School school)
	{
		if (Folder(services) is not { } folder)
		{
			return;
		}

		Directory.CreateDirectory(folder);
		File.WriteAllText(PathFor(folder, school.Name), JsonSerializer.Serialize(school, Json));
	}

	public static List<School> ReadAll(IServiceProvider services)
	{
		if (Folder(services) is not { } folder || !Directory.Exists(folder))
		{
			return [];
		}

		return [.. Directory.EnumerateFiles(folder, "*.json")
			.Select(path => JsonSerializer.Deserialize<School>(File.ReadAllText(path), Json))
			.OfType<School>()];
	}

	/// <summary>Deletes every file for the school, also one left under an old name.</summary>
	public static void Delete(IServiceProvider services, Guid id, string schoolName)
	{
		if (Folder(services) is not { } folder || !Directory.Exists(folder))
		{
			return;
		}

		foreach (var path in Directory.EnumerateFiles(folder, "*.json"))
		{
			if (path == PathFor(folder, schoolName) || JsonSerializer.Deserialize<School>(File.ReadAllText(path), Json)?.Id == id)
			{
				File.Delete(path);
			}
		}
	}

	private static string? Folder(IServiceProvider services) =>
		services.GetRequiredService<IConfiguration>()["LoadSeed:LoginsDir"] is { Length: > 0 } dir ? dir : null;

	private static string PathFor(string folder, string schoolName) => Path.Combine(folder, $"{Names.Slug(schoolName)}.json");
}
