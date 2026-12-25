using System.Text;

namespace Skoleoverblikket.Pseudonymize;

/// <summary>Splits CSV into cells and puts it back together unchanged, apart from the cells the caller changes.</summary>
internal static class Csv
{
	private static readonly char[] Delimiters = [';', '\t', ','];

	public static string Rewrite(string text, Func<string, string> cell)
	{
		var delimiter = Delimiter(text);
		var result = new StringBuilder(text.Length);
		foreach (var (content, raw, end) in Cells(text, delimiter))
		{
			var value = cell(content);
			var needsQuotes = raw.StartsWith('"') || value.IndexOfAny([delimiter, '"', '\n', '\r']) >= 0;
			result.Append(value == content ? raw : needsQuotes ? $"\"{value.Replace("\"", "\"\"")}\"" : value).Append(end);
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

	/// <summary>
	/// The one that is on most lines: a title above the table has none, and "Jensen, Hanne" is on few. Inside quotes it
	/// is only text.
	/// </summary>
	private static char Delimiter(string text)
	{
		var lines = Delimiters.ToDictionary(d => d, _ => 0);
		var onLine = new HashSet<char>();
		var isQuoted = false;
		var isCellStart = true;
		foreach (var c in text)
		{
			if (c == '"' && (isQuoted || isCellStart))
			{
				// A doubled quote closes and opens again.
				isQuoted = !isQuoted;
				isCellStart = !isQuoted;
				continue;
			}

			if (isQuoted)
			{
				continue;
			}

			isCellStart = c is '\n' or '\r' || lines.ContainsKey(c);
			if (c is '\n' or '\r')
			{
				onLine.Clear();
			}
			else if (lines.ContainsKey(c) && onLine.Add(c))
			{
				lines[c]++;
			}
		}

		return Delimiters.MaxBy(d => lines[d]);
	}

	private static IEnumerable<(string Content, string Raw, string End)> Cells(string text, char delimiter)
	{
		var i = 0;
		while (true)
		{
			var content = new StringBuilder();
			var start = i;
			if (i < text.Length && text[i] == '"')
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

			var raw = text[start..i];
			var end = i >= text.Length ? "" : text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n' ? "\r\n" : text[i].ToString();
			i += end.Length;
			yield return (content.ToString(), raw, end);
			if (end.Length == 0)
			{
				yield break;
			}
		}
	}
}
