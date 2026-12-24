using System.Text;

namespace Skoleoverblikket.Pseudonymize;

/// <summary>Splits CSV into cells and puts it back together unchanged, apart from the cells the caller rewrites.</summary>
internal static class Csv
{
	private static readonly char[] Delimiters = [';', '\t', ','];

	public static string Rewrite(string text, Func<string, string> cell)
	{
		var delimiter = Delimiter(text);
		var result = new StringBuilder(text.Length);
		foreach (var (content, quoted, end) in Cells(text, delimiter))
		{
			var value = cell(content);
			result.Append(quoted || value.IndexOfAny([delimiter, '"', '\n', '\r']) >= 0 ? $"\"{value.Replace("\"", "\"\"")}\"" : value).Append(end);
		}

		return result.ToString();
	}

	public static List<List<string>> Rows(string text)
	{
		var rows = new List<List<string>> { new() };
		foreach (var (content, _, end) in Cells(text, Delimiter(text)))
		{
			rows[^1].Add(content.Trim());
			if (end is "\n" or "\r\n" or "\r")
			{
				rows.Add([]);
			}
		}

		return [.. rows.Where(row => row.Any(c => c.Length > 0))];
	}

	/// <summary>The one that is on most lines: a title above the table has none, and "Jensen, Hanne" is on few.</summary>
	private static char Delimiter(string text)
	{
		var lines = text.Split('\n');
		return Delimiters.MaxBy(d => lines.Count(line => line.Contains(d)));
	}

	private static IEnumerable<(string Content, bool Quoted, string End)> Cells(string text, char delimiter)
	{
		var i = 0;
		while (true)
		{
			var content = new StringBuilder();
			var quoted = i < text.Length && text[i] == '"';
			if (quoted)
			{
				for (i++; i < text.Length; i++)
				{
					if (text[i] != '"')
					{
						content.Append(text[i]);
					}
					else if (i + 1 < text.Length && text[i + 1] == '"')
					{
						content.Append('"');
						i++;
					}
					else
					{
						i++;
						break;
					}
				}
			}

			while (i < text.Length && text[i] != delimiter && text[i] is not ('\r' or '\n'))
			{
				content.Append(text[i++]);
			}

			var end = i >= text.Length ? "" : text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n' ? "\r\n" : text[i].ToString();
			i += end.Length;
			yield return (content.ToString(), quoted, end);
			if (end.Length == 0)
			{
				yield break;
			}
		}
	}
}
