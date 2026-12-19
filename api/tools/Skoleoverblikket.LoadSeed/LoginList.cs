using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Skoleoverblikket.LoadSeed;

/// <summary>
/// One JSON file per school with its logins, for k6 (loadtest/) and for a person picking someone to log in
/// as. The folder is LoadSeed:LoginsDir, set by the AppHost to loadtest/.logins (gitignored).
/// </summary>
internal static class LoginList
{
	public sealed record School(string Name, string Password, IReadOnlyList<string> Admins, IReadOnlyList<string> Staff, IReadOnlyList<string> Parents);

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

	public static void Delete(IServiceProvider services, string schoolName)
	{
		if (Folder(services) is { } folder && File.Exists(PathFor(folder, schoolName)))
		{
			File.Delete(PathFor(folder, schoolName));
		}
	}

	private static string? Folder(IServiceProvider services) =>
		services.GetRequiredService<IConfiguration>()["LoadSeed:LoginsDir"] is { Length: > 0 } dir ? dir : null;

	private static string PathFor(string folder, string schoolName) => Path.Combine(folder, $"{Names.Slug(schoolName)}.json");
}
