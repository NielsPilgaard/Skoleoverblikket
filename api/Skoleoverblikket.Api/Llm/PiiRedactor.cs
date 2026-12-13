using System.Text.RegularExpressions;

namespace Skoleoverblikket.Api.Llm;

/// <summary>
/// Removes personal data from text before it goes to the language model. Names are matched as whole words
/// against the school's own lists, so a name the school hasn't registered stays in the text.
/// </summary>
public static partial class PiiRedactor
{
	private const string Removed = "[fjernet]";

	/// <summary>Masks CPR numbers, email addresses and phone numbers.</summary>
	public static string MaskPatterns(string text)
	{
		text = Email().Replace(text, Removed);
		text = Cpr().Replace(text, Removed);
		return Phone().Replace(text, Removed);
	}

	/// <summary>
	/// Returns a function that replaces each name with its replacement, ignoring case. A match must start with
	/// a capital letter, so a pupil called Maj doesn't remove the month "maj". Longer names win over names
	/// inside them. A name broken over two lines is replaced too, and the line break is kept.
	/// </summary>
	public static Func<string, string> NameReplacer(IReadOnlyDictionary<string, string> replacementByName)
	{
		if (replacementByName.Count == 0)
		{
			return text => text;
		}

		var lookup = replacementByName.ToDictionary(x => string.Join(' ', SplitWords(x.Key)), x => x.Value, StringComparer.OrdinalIgnoreCase);
		var alternatives = lookup.Keys
			.OrderByDescending(name => name.Length)
			.Select(name => string.Join(@"\s+", SplitWords(name).Select(Regex.Escape)));
		var names = new Regex(
			$@"(?<![\p{{L}}\p{{N}}])(?:{string.Join('|', alternatives)})(?![\p{{L}}\p{{N}}])",
			RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

		return text => names.Replace(text, m =>
			char.IsUpper(m.Value[0]) && lookup.TryGetValue(string.Join(' ', SplitWords(m.Value)), out var replacement)
				? replacement + new string('\n', m.Value.Count(c => c == '\n'))
				: m.Value);
	}

	public static string[] SplitWords(string name) =>
		name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

	[GeneratedRegex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}")]
	public static partial Regex Email();

	[GeneratedRegex(@"\b[0-3]\d[01]\d\d{2}-?\d{4}\b")]
	public static partial Regex Cpr();

	// Danish numbers: 8 digits, optionally +45/0045 and spaced in pairs or 4+4. Not part of a GUID or longer number,
	// and never over a line break: that is two times or lesson numbers below each other.
	[GeneratedRegex(@"(?<![\w-])(?:\+45|0045)?[^\S\r\n]?(?:\d{2}[^\S\r\n]?){3}\d{2}(?![\w-])")]
	public static partial Regex Phone();
}
