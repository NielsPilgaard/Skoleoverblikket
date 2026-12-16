using System.Text;
using System.Text.RegularExpressions;

namespace Skoleoverblikket.Api.Llm;

/// <summary>
/// Removes personal data from text before it goes to the language model. Names are matched as whole words
/// against the school's own lists, so a name the school hasn't registered stays in the text.
/// </summary>
public static partial class PiiRedactor
{
	private const string Removed = "[fjernet]";

	/// <summary>
	/// Writes each letter one way, so a name is found however the file spells it: "ﬁ" as one sign, "å" as an "a"
	/// and a ring, or an invisible hyphen inside the name. Broken characters are replaced first, as Normalize throws on them.
	/// </summary>
	public static string Normalize(string text) =>
		Invisible().Replace(Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(text)), "").Normalize(NormalizationForm.FormKC);

	/// <summary>Masks CPR numbers, email addresses and phone numbers.</summary>
	public static string MaskPatterns(string text)
	{
		text = Email().Replace(text, Removed);
		text = Cpr().Replace(text, Removed);
		return MaskPhones(text);
	}

	/// <summary>
	/// Returns a function that replaces each name with its replacement, ignoring case. A single word must start
	/// with a capital letter, so a pupil called Maj doesn't remove the month "maj", unless <paramref name="anyCase"/>
	/// is set for text people type by hand, where "lukas" is as likely as "Lukas". Longer names win over names
	/// inside them. A name broken over two lines is replaced too, and the line break is kept.
	/// </summary>
	public static Func<string, string> NameReplacer(IReadOnlyDictionary<string, string> replacementByName, bool anyCase = false)
	{
		// A name of only invisible signs is empty once normalized, and would match between any two words.
		var lookup = replacementByName
			.Select(x => (Name: string.Join(' ', SplitWords(x.Key)), x.Value))
			.Where(x => x.Name.Length > 0)
			.ToDictionary(x => x.Name, x => x.Value, StringComparer.OrdinalIgnoreCase);
		if (lookup.Count == 0)
		{
			return text => text;
		}

		var alternatives = lookup.Keys
			.OrderByDescending(name => name.Length)
			.Select(name => string.Join(@"\s+", SplitWords(name).Select(Regex.Escape)));
		var names = new Regex(
			$@"(?<![\p{{L}}\p{{N}}])(?:{string.Join('|', alternatives)})(?![\p{{L}}\p{{N}}])",
			RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

		return text => names.Replace(text, m =>
		{
			var words = SplitWords(m.Value);
			return (anyCase || words.Length > 1 || char.IsUpper(m.Value[0])) && lookup.TryGetValue(string.Join(' ', words), out var replacement)
				? replacement + new string('\n', m.Value.Count(c => c == '\n'))
				: m.Value;
		});
	}

	public static string[] SplitWords(string name) =>
		Normalize(name).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

	// Soft hyphen, zero-width spaces and joiners, byte order mark.
	[GeneratedRegex(@"[\u00AD\u200B-\u200D\u2060\uFEFF]")]
	private static partial Regex Invisible();

	[GeneratedRegex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}")]
	public static partial Regex Email();

	[GeneratedRegex(@"\b[0-3]\d[01]\d\d{2}-?\d{4}\b")]
	public static partial Regex Cpr();

	/// <summary>Masks phone numbers. The line breaks inside a number are kept, so the rows of a schedule stay apart.</summary>
	public static string MaskPhones(string text) =>
		Phone().Replace(text, m => Removed + string.Concat(m.Value.Where(c => c is '\r' or '\n')));

	private const string Space = @"[^\S\r\n]";
	private const string Time = $@"(?:[01]\d|2[0-3]){Space}?[0-5]\d";

	// To the next line, or past one empty line: a PDF gets one when the cell beside it has text in between.
	private const string LineBreak = $@"{Space}*(?:(?:\r\n?|\n){Space}*){{1,2}}";

	private const string NextLine = $@"{LineBreak}(?!{Time}{Space}*-?{Space}*{Time}(?!\d))";

	// Danish numbers: 8 digits, optionally +45/0045 and spaced in pairs or 4+4. Not part of a GUID or longer number.
	// Two times are not a number: "0800 0845" starts with 0 or 1, which no Danish number does (one written with +45
	// is masked anyway). A number can go on once on the next line, but not when it reads as two times below each other
	// ("2000", "2045"), or when the next line starts with a lesson's two times.
	[GeneratedRegex(
		$@"(?<![\w-])(?:(?:\+45|0045){Space}?|(?=[2-9])(?!{Time}{LineBreak}{Time}(?!\d)))\d{{2}}(?:"
		+ $@"(?:{Space}?\d{{2}}){{3}}"
		+ $@"|{NextLine}\d{{2}}(?:{Space}?\d{{2}}){{2}}"
		+ $@"|{Space}?\d{{2}}{NextLine}\d{{2}}{Space}?\d{{2}}"
		+ $@"|(?:{Space}?\d{{2}}){{2}}{NextLine}\d{{2}}"
		+ @")(?![\w-])")]
	private static partial Regex Phone();
}
