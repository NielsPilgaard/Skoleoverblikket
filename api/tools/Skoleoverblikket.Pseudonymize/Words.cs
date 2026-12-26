using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Skoleoverblikket.Api.Llm;

namespace Skoleoverblikket.Pseudonymize;

/// <summary>Which words a name consists of, and the ways each can be spelled. Shared by the replacing and the checking.</summary>
internal static partial class Words
{
	/// <summary>Too common in ordinary text to replace on their own. Only when the list has them in lower case: Le is a surname.</summary>
	private static readonly HashSet<string> Particles =
		["af", "al", "da", "de", "den", "der", "dos", "du", "el", "la", "le", "van", "von", "y", "zu"];

	/// <summary>Say nothing about which school it is.</summary>
	private static readonly HashSet<string> SchoolWords = new(StringComparer.OrdinalIgnoreCase)
	{
		"skole", "skolen", "friskole", "friskolen", "privatskole", "privatskolen", "realskole", "realskolen", "lilleskole",
		"lilleskolen", "naturskole", "efterskole", "den", "det", "de", "fri", "frie", "lille", "ny", "nye", "og", "ved",
		"kristne", "børnehave", "sfo",
	};

	public static readonly HashSet<string> Known = ReadKnownWords();

	/// <summary>
	/// Also first names or surnames, so not in <see cref="Known"/>: `scan` has to ask about them. Still schedule words
	/// when somebody's name is written together with them: "daghanne".
	/// </summary>
	private static readonly HashSet<string> ScheduleWords = [.. Known, "april", "maj", "juni", "august", "dag"];

	/// <summary>One way of writing each letter, and none that can't be seen.</summary>
	public static string Tidy(string text) =>
		string.Join(' ', PiiRedactor.SplitWords(Clean(text)));

	/// <summary>
	/// Also takes out the signs we use as placeholders while replacing. Some PDF fonts use them for bullets.
	/// </summary>
	public static string Clean(string text) => PrivateUse().Replace(Format().Replace(PiiRedactor.Normalize(text), ""), " ");

	/// <summary>Every word in the name that has to go when it stands alone, also each half of Anne-Marie.</summary>
	public static IEnumerable<string> OfName(string name) =>
		Letters().Matches(Tidy(name)).Select(m => m.Value).Where(w => !Particles.Contains(w)).Distinct(StringComparer.OrdinalIgnoreCase);

	public static IEnumerable<string> OfSchool(string name) => OfName(name).Where(w => w.Length > 2 && !SchoolWords.Contains(w));

	/// <summary>In lower case: as written, Kirkegaard and Kirkegård, Soeren and Soren, each also with a genitive s.</summary>
	public static IEnumerable<string> Spellings(string name)
	{
		var lower = Tidy(name).ToLowerInvariant();
		return new[]
		{
			lower,
			lower.Replace("å", "aa"),
			lower.Replace("aa", "å"),
			lower.Replace("å", "aa").Replace("æ", "ae").Replace("ø", "oe"),
			WithoutAccents(lower).Replace("æ", "ae").Replace("ø", "o"),
		}.Distinct().SelectMany(s => new[] { s, s + "s" });
	}

	/// <summary>Gives <paramref name="text"/> the capital letters of <paramref name="pattern"/>, which is as long.</summary>
	public static string WithCaseOf(string pattern, string text) =>
		string.Concat(text.Select((c, i) => char.IsLower(pattern[i]) ? char.ToLowerInvariant(c) : char.ToUpperInvariant(c)));

	/// <summary>
	/// Between the letters of initials: H.J., H. J. and, in capitals only, H J. Lower case "i a" is ordinary text.
	/// </summary>
	public const string Dot = @"\.[^\S\r\n]?";
	public const string DotOrSpace = $@"(?:{Dot}|[^\S\r\n])";

	/// <summary>Puts other letters in initials and keeps what is between them: H.J. becomes Q.X.</summary>
	public static string ReplaceLetters(string written, string letters)
	{
		var i = 0;
		return string.Concat(written.Select(c => char.IsLetter(c) ? letters[i++] : c));
	}

	/// <summary>All letters of initials written with something between them: "HJ" for H.J.</summary>
	public static IEnumerable<string> SeparatedInitials(string text) =>
		SeparatedCapitals().Matches(text).Concat(DottedLetters().Matches(text)).Select(m => string.Concat(m.Value.Where(char.IsLetter)));

	/// <summary>
	/// Where "skemahanne" becomes "skema" and "hanne": a schedule word and something real, in either order. Null when it
	/// isn't one. Only in lower case, because `scan` asks about a word with a capital letter. A real name inside any
	/// other word is not found: Bo is in "bord", and Ida in "idag".
	/// </summary>
	public static int? CompoundSplit(string word, HashSet<string> real)
	{
		if (!word.All(char.IsLower) || Known.Contains(word) || real.Contains(word))
		{
			return null;
		}

		for (var i = 2; i <= word.Length - 2; i++)
		{
			var (start, end) = (word[..i], word[i..]);
			if ((ScheduleWords.Contains(start) && real.Contains(end)) || (real.Contains(start) && ScheduleWords.Contains(end)))
			{
				return i;
			}
		}

		return null;
	}

	/// <summary>"skemaHanne" is "skema" and "Hanne".</summary>
	public static IEnumerable<string> SplitInside(string word) => CapitalInside().Split(word).Where(part => part.Length > 1);

	/// <summary>TID is a word in capitals, or Tina Ida Dahl. Only SFO is sure.</summary>
	public static bool LooksLikeInitials(string word) => word.Length <= 4 && word.All(char.IsUpper) && word != "SFO";

	private static string WithoutAccents(string text) =>
		string.Concat(text.Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark));

	private static HashSet<string> ReadKnownWords()
	{
		using var reader = new StreamReader(typeof(Words).Assembly.GetManifestResourceStream("known-words.txt")!);
		return reader.ReadToEnd().Split('\n')
			.Where(line => !line.StartsWith('#'))
			.SelectMany(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
			.ToHashSet(StringComparer.OrdinalIgnoreCase);
	}

	/// <summary>Two or more letters. One letter alone is a klasse (7.A) or a middle initial.</summary>
	[GeneratedRegex(@"\p{L}{2,}")]
	public static partial Regex Letters();

	[GeneratedRegex($@"(?<!\p{{L}})\p{{Lu}}(?:{DotOrSpace}\p{{Lu}})+(?!\p{{L}})")]
	private static partial Regex SeparatedCapitals();

	[GeneratedRegex($@"(?<!\p{{L}})\p{{L}}(?:{Dot}\p{{L}})+(?!\p{{L}})")]
	private static partial Regex DottedLetters();

	/// <summary>Could be initials the key doesn't have. Not 7.A.B, which is two klasser.</summary>
	[GeneratedRegex(@"(?<![\p{L}\d.])\p{Lu}(?:\.\p{Lu}){1,3}(?!\p{L})")]
	public static partial Regex DottedCapitals();

	[GeneratedRegex(@"(?<=\p{Ll})(?=\p{Lu})")]
	private static partial Regex CapitalInside();

	[GeneratedRegex(@"\p{Co}")]
	private static partial Regex PrivateUse();

	[GeneratedRegex(@"\p{Cf}")]
	private static partial Regex Format();
}
