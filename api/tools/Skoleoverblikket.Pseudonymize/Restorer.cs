using System.Text.RegularExpressions;

namespace Skoleoverblikket.Pseudonymize;

/// <summary>Turns identifiers back into real names.</summary>
internal sealed class Restorer
{
	private readonly Key _key;
	private readonly Func<string, string> _encode;
	private readonly Dictionary<string, string> _realById;
	private readonly Dictionary<string, string> _realByInitials;
	private readonly Regex _pattern;

	public Restorer(Key key, Func<string, string> encode)
	{
		_key = key;
		_encode = encode;
		_realById = key.People.Concat(key.Rooms).ToDictionary(p => p.Id, p => p.Name, StringComparer.OrdinalIgnoreCase);
		foreach (var (word, id) in key.SharedWords)
		{
			_realById[id] = word;
		}

		foreach (var (real, opaque) in key.Emails)
		{
			_realById[opaque] = real;
		}

		_realByInitials = key.Initials.ToDictionary(x => x.Value, x => x.Key, StringComparer.OrdinalIgnoreCase);
		var parts = new List<string> { $"(?<id>{Roles.OpaqueEmail()}|{Roles.Identifier()})" };
		if (key.Domains.Count > 0)
		{
			parts.Add(@"(?<domain>(?<![\p{L}\p{N}])skole-a\.invalid(?![\p{L}\p{N}]))");
		}

		if (key.SchoolNames.Count > 0)
		{
			parts.Add(@"(?<school>(?<![\p{L}\p{N}])skole-a(?![\p{L}\p{N}]|\.invalid))");
		}

		if (_realByInitials.Count > 0)
		{
			parts.Add($"(?<initials>{Initials(_realByInitials.Keys)})");
		}

		_pattern = new Regex(string.Join('|', parts), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
	}

	/// <summary>An agent can make up an identifier. Guessing who it meant would put a wrong name in the school's data.</summary>
	public void RefuseUnknown(string text)
	{
		var unknown = Roles.OpaqueEmail().Matches(text).Select(m => m.Value)
			.Concat(Roles.Identifier().Matches(Roles.OpaqueEmail().Replace(text, " ")).Select(m => m.Value))
			.Where(id => !_realById.ContainsKey(id)).Distinct().ToList();
		if (unknown.Count > 0)
		{
			throw new UserError($"These identifiers aren't in the key: {string.Join(", ", unknown)}. Nothing was written.");
		}

		var retired = _key.RetiredInitials.Count == 0
			? []
			: Regex.Matches(text, Initials(_key.RetiredInitials), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Select(m => m.Value).Distinct().ToList();
		if (retired.Count > 0)
		{
			throw new UserError($"These random initials were drawn again after the files were made: {string.Join(", ", retired)}. Run apply again, and give the model the new files. Nothing was written.");
		}
	}

	/// <summary>All in one pass, so a real name is never taken for an identifier or for random initials.</summary>
	public string Restore(string text) => _pattern.Replace(text, m =>
	{
		if (m.Groups["id"].Success)
		{
			return _encode(_realById[m.Value]);
		}

		if (m.Groups["initials"].Success)
		{
			var opaque = string.Concat(m.Value.Where(char.IsLetter));
			var real = _realByInitials[opaque];
			return Words.ReplaceLetters(m.Value, _key.Initials[real] == opaque ? real : Words.WithCaseOf(opaque, real));
		}

		return _encode(m.Groups["domain"].Success ? _key.Domains[0] : _key.SchoolNames[0]);
	});

	private static string Initials(IEnumerable<string> all) =>
		$@"(?<!\p{{L}})(?:{string.Join('|', all.OrderByDescending(x => x.Length).Select(x => string.Join($"{Words.DotOrSpace}?", x.ToCharArray())))})(?!\p{{L}})";
}
