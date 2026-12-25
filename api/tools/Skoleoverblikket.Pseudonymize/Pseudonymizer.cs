using System.Text;
using System.Text.RegularExpressions;
using Skoleoverblikket.Api.Llm;

namespace Skoleoverblikket.Pseudonymize;

/// <summary>
/// Replaces everything in the key with its identifier and masks CPR numbers, contact details and street addresses.
/// The matching is <see cref="PiiRedactor"/>'s. While working, an identifier is two placeholder signs, so a later
/// step can't match inside it.
/// </summary>
internal sealed partial class Pseudonymizer
{
	// Between a letter and a digit and before a capital letter inside a word, because PiiRedactor doesn't see the
	// name in "7aHanne" or "skemaHanne".
	private const char Joint = '\uE001';
	private const int FirstHigh = 0xE100;
	private const int FirstLow = 0xE200;
	private const int LowCount = 1000;

	private readonly List<string> _identifiers = [];
	private readonly Dictionary<string, string> _emailTokens = new(StringComparer.OrdinalIgnoreCase);
	private readonly Func<string, string> _replaceNames;
	private readonly Func<string, string> _replaceInitials;
	private readonly Func<string, string> _replaceUpperInitials;
	private readonly HashSet<string> _realWords;
	private readonly HashSet<string> _ownInitials;
	private readonly HashSet<string> _ignored;

	public Pseudonymizer(Key key)
	{
		foreach (var (real, opaque) in key.Emails)
		{
			_emailTokens[real] = Token(opaque);
		}

		var tokenByName = TokenByName(key);
		_replaceNames = PiiRedactor.NameReplacer(tokenByName, anyCase: true);
		_realWords = tokenByName.Keys.Concat(key.Initials.Keys).ToHashSet(StringComparer.OrdinalIgnoreCase);
		_replaceInitials = InitialsReplacer(key.Initials, ignoreCase: true);
		_replaceUpperInitials = InitialsReplacer(key.Initials.ToDictionary(x => x.Key.ToUpperInvariant(), x => x.Value), ignoreCase: false);
		_ownInitials = key.Initials.Values.ToHashSet(StringComparer.OrdinalIgnoreCase);
		_ignored = key.Ignored.ToHashSet(StringComparer.OrdinalIgnoreCase);
	}

	public string Replace(string text) => Expand(ReplaceWithTokens(text));

	/// <summary>
	/// For <c>ScheduleFileReader</c>, which moves the pieces of text around before it is done. Call <see cref="Expand"/>
	/// on its result.
	/// </summary>
	public string ReplaceWithTokens(string text)
	{
		text = PiiRedactor.Email().Replace(Words.Clean(text), m => _emailTokens.GetValueOrDefault(m.Value, m.Value));
		text = Street().Replace(PiiRedactor.MaskPatterns(LoosePhone().Replace(LooseCpr().Replace(text, Roles.Removed), Roles.Removed)), Roles.Removed);
		text = Words.Letters().Replace(AddJoints(text), m => Words.CompoundSplit(m.Value, _realWords) is { } at ? m.Value.Insert(at, Joint.ToString()) : m.Value);

		// Initials in capitals first: "BO" in a schedule is a teacher's initials, even when somebody is called Bo.
		text = _replaceInitials(_replaceNames(_replaceUpperInitials(text)));
		return text.Replace(Joint.ToString(), "");
	}

	public string Expand(string text)
	{
		var result = new StringBuilder(text.Length);
		for (var i = 0; i < text.Length; i++)
		{
			if (text[i] is < (char)FirstHigh or >= (char)FirstLow)
			{
				result.Append(text[i]);
				continue;
			}

			// "7aHanne" becomes "7a Lærer-014", or nobody can tell where the identifier starts.
			if (result.Length > 0 && char.IsLetterOrDigit(result[^1]))
			{
				result.Append(' ');
			}

			result.Append(_identifiers[(text[i] - FirstHigh) * LowCount + text[++i] - FirstLow]);
			if (i + 1 < text.Length && char.IsLetterOrDigit(text[i + 1]))
			{
				result.Append(' ');
			}
		}

		return result.ToString();
	}

	/// <summary>
	/// Words with a capital letter that are left in replaced text and could be a name or initials the key doesn't have.
	/// No list of names: it would miss the rare ones, which say the most about who it is.
	/// </summary>
	public IEnumerable<string> Leftovers(string replaced)
	{
		var text = WithoutIdentifiers(replaced);
		return Words.Letters().Matches(text)
			.Select(m => m.Value)
			.Concat(Words.DottedCapitals().Matches(text).Select(m => m.Value.Replace(".", "")))
			.Where(word => !_ownInitials.Contains(word))
			.SelectMany(word => char.IsUpper(word[0]) ? [word] : Words.SplitInside(word))
			.Where(word => char.IsUpper(word[0]) && !_ignored.Contains(word) && !(Words.Known.Contains(word) && !Words.LooksLikeInitials(word)));
	}

	public static string WithoutIdentifiers(string text)
	{
		text = Roles.OpaqueEmail().Replace(text, " ");
		text = Roles.OpaqueSchool().Replace(text, " ");
		return Roles.Identifier().Replace(text, " ").Replace(Roles.Removed, " ");
	}

	private Dictionary<string, string> TokenByName(Key key)
	{
		var idByName = new List<(string Name, string Id)>();
		var everyone = key.People.SelectMany(p => p.Aliases.Prepend(p.Name).Select(name => (Name: name, p.Id))).ToList();
		idByName.AddRange(everyone);
		idByName.AddRange(key.SchoolNames.Select(name => (name, Roles.School)));
		idByName.AddRange(key.Domains.Select(domain => (domain, Roles.SchoolDomain)));
		idByName.AddRange(key.Masked.Select(text => (text, Roles.Removed)));
		idByName.AddRange(key.Rooms.SelectMany(r => r.Aliases.Prepend(r.Name).Select(name => (name, r.Id))));

		// "Hanne J" only when it can be one person.
		idByName.AddRange(everyone
			.SelectMany(x => ShortForms(x.Name).Select(name => (Name: name, x.Id)))
			.GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
			.Where(g => g.Select(x => x.Id).Distinct().Count() == 1)
			.Select(g => g.First()));
		idByName.AddRange(everyone.SelectMany(x => Words.OfName(x.Name).Select(word => (word, key.SharedWords.GetValueOrDefault(word, x.Id)))));
		idByName.AddRange(key.SchoolNames.SelectMany(Words.OfSchool).Concat(key.Domains.SelectMany(DomainWords)).Select(word => (word, Roles.School)));

		// Names as they are written win over other spellings: Jens is himself, not something that belongs to Jen.
		var tokenByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		var tokenById = new Dictionary<string, string>();
		foreach (var (name, id) in idByName.Concat(idByName.SelectMany(x => Words.Spellings(x.Name).Select(name => (name, x.Id)))))
		{
			if (!tokenById.TryGetValue(id, out var token))
			{
				tokenById[id] = token = Token(id);
			}

			tokenByName.TryAdd(AddJoints(Words.Tidy(name)), token);
		}

		return tokenByName;
	}

	public static IEnumerable<string> DomainWords(string domain) => domain.Split('.')[..^1].Where(label => label.Length > 2 && label != "www");

	private static IEnumerable<string> ShortForms(string name)
	{
		var words = Words.Tidy(name).Split(' ');
		if (words.Length < 2)
		{
			yield break;
		}

		var (first, last) = (words[0], words[^1]);
		yield return $"{first} {last}";
		yield return $"{last}, {first}";
		yield return $"{last}, {string.Join(' ', words[..^1])}";
		yield return first + last;
		yield return $"{first} {last[0]}";
		yield return $"{first[0]} {last}";
		yield return $"{first[0]}. {last}";
	}

	private static Func<string, string> InitialsReplacer(Dictionary<string, string> opaqueByReal, bool ignoreCase)
	{
		if (opaqueByReal.Count == 0)
		{
			return text => text;
		}

		var between = $"(?:{Joint}|{(ignoreCase ? Words.Dot : Words.DotOrSpace)})?";
		var pattern = new Regex(
			$@"(?<!\p{{L}})(?:{string.Join('|', opaqueByReal.Keys.OrderByDescending(x => x.Length).Select(x => string.Join(between, x.ToCharArray())))})(?!\p{{L}})",
			RegexOptions.CultureInvariant | (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None));
		return text => pattern.Replace(text, m =>
		{
			var real = string.Concat(m.Value.Where(char.IsLetter));
			if (!opaqueByReal.TryGetValue(real, out var opaque))
			{
				return m.Value;
			}

			// "skemaHMK" becomes "skema QXV", or `restore` can't tell where the initials start.
			var end = m.Index + m.Length;
			var before = m.Index > 1 && text[m.Index - 1] == Joint && char.IsLetter(text[m.Index - 2]) ? " " : "";
			var after = end + 1 < text.Length && text[end] == Joint && char.IsLetter(text[end + 1]) ? " " : "";
			return before + Words.ReplaceLetters(m.Value, Words.WithCaseOf(real, opaque)) + after;
		});
	}

	private string Token(string identifier)
	{
		_identifiers.Add(identifier);
		var n = _identifiers.Count - 1;
		return $"{(char)(FirstHigh + n / LowCount)}{(char)(FirstLow + n % LowCount)}";
	}

	private static string AddJoints(string text) => WordStartsInside().Replace(text, Joint.ToString());

	[GeneratedRegex(@"(?<=\p{L})(?=\d)|(?<=\d)(?=\p{L})|(?<=\p{Ll})(?=\p{Lu})")]
	private static partial Regex WordStartsInside();

	/// <summary>
	/// CPR numbers PiiRedactor doesn't know: with a space, or without the first zero, which Excel drops from a number.
	/// </summary>
	[GeneratedRegex(@"(?<![\d.,])[0-3]?\d[01]\d\d{2}[ -]{0,3}\d{4}(?![\d.,]*\d)")]
	public static partial Regex LooseCpr();

	/// <summary>
	/// Phone numbers PiiRedactor doesn't know: 2030-4050, 20-30-40-50 and 20.30.40.50. Not 2000-2045, which is an evening.
	/// </summary>
	[GeneratedRegex(@"(?<![\w.-])(?:\+45[ -]?)?[2-9]\d(?:(?:[.-]\d{2}){3}|(?!\d{2}-(?:[01]\d|2[0-3])[0-5]\d(?!\d))\d{2}-\d{4})(?![\w-]|\.\d)")]
	public static partial Regex LoosePhone();

	/// <summary>A street with a house number, and the town after it.</summary>
	[GeneratedRegex(
		@"\p{Lu}[\p{L}.'-]*(?:[^\S\r\n]\p{L}[\p{L}.'-]*){0,3}?(?<=vej|gade|allé|alle|stræde|vænge|vænget|parken|toften|bakken|marken|engen|haven|plads|torv|torvet|boulevard|krogen|stien|svinget)"
		+ @"[^\S\r\n]\d{1,3}[^\S\r\n]?[A-Za-z]?(?!\p{L})(?:,?[^\S\r\n]*\d{4}[^\S\r\n]\p{Lu}[\p{L}.]*(?:[^\S\r\n][A-ZÆØÅ](?!\p{L}))?)?")]
	public static partial Regex Street();
}
