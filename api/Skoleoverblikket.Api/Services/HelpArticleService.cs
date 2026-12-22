using System.Reflection;

namespace Skoleoverblikket.Api.Services;

/// <summary>A how-to article: title, the words people search for it by, the page its button opens, and its steps.</summary>
public sealed record HelpArticleDto(string Slug, string Title, IReadOnlyList<string> Keywords, string? Page, string Body);

/// <summary>
/// The help articles (task 90, phase 2): Markdown files in HelpArticles/, embedded in the assembly. Each starts
/// with a front matter block (title, keywords, page, roles) and then its steps. Shown word for word, never
/// generated. Admins get the admin articles, staff the staff articles.
/// </summary>
public sealed class HelpArticleService
{
	private const string ResourcePrefix = "HelpArticles/";

	private static readonly Lazy<IReadOnlyList<Article>> Articles = new(Load);

	public IReadOnlyList<HelpArticleDto> ForRole(bool isAdmin)
	{
		var role = isAdmin ? Auth.Roles.Admin : Auth.Roles.Staff;
		return [.. Articles.Value.Where(a => a.Roles.Contains(role)).Select(a => a.Dto)];
	}

	private sealed record Article(HelpArticleDto Dto, IReadOnlySet<string> Roles);

	private static IReadOnlyList<Article> Load()
	{
		var assembly = typeof(HelpArticleService).Assembly;
		return [.. assembly.GetManifestResourceNames()
			.Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal) && n.EndsWith(".md", StringComparison.Ordinal))
			.Order(StringComparer.Ordinal)
			.Select(n => Parse(n[ResourcePrefix.Length..^".md".Length], Read(assembly, n)))];
	}

	private static string Read(Assembly assembly, string name)
	{
		using var stream = assembly.GetManifestResourceStream(name)
			?? throw new InvalidOperationException($"Help article {name} is missing.");
		using var reader = new StreamReader(stream);
		return reader.ReadToEnd().ReplaceLineEndings("\n");
	}

	/// <summary>Front matter is "key: value" lines between two "---" lines; lists are comma-separated.</summary>
	private static Article Parse(string slug, string text)
	{
		var lines = text.Split('\n');
		var end = Array.IndexOf(lines, "---", 1);
		if (lines.Length == 0 || lines[0] != "---" || end < 0)
		{
			throw new InvalidOperationException($"Help article {slug} has no front matter.");
		}

		var fields = lines[1..end]
			.Where(l => l.Contains(':'))
			.ToDictionary(l => l[..l.IndexOf(':')].Trim(), l => l[(l.IndexOf(':') + 1)..].Trim());
		string Required(string key) => fields.TryGetValue(key, out var value) && value != ""
			? value
			: throw new InvalidOperationException($"Help article {slug} has no {key}.");
		static string[] List(string value) =>
			value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

		var page = fields.GetValueOrDefault("page");
		var dto = new HelpArticleDto(
			slug,
			Required("title"),
			List(Required("keywords")),
			string.IsNullOrEmpty(page) ? null : page,
			string.Join('\n', lines[(end + 1)..]).Trim());
		return new Article(dto, List(Required("roles")).ToHashSet());
	}
}
