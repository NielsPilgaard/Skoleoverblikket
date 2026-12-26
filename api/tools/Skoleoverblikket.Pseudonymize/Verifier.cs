using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Skoleoverblikket.Api.Llm;
using Skoleoverblikket.Api.Services;

namespace Skoleoverblikket.Pseudonymize;

/// <summary>
/// Looks for anything real left in the output. Finds names in another way than <see cref="Pseudonymizer"/> does (word by
/// word instead of by pattern) and reads a workbook's own XML instead of ClosedXML's view of it, so a mistake in one
/// is caught by the other.
/// </summary>
internal sealed partial class Verifier
{
	/// <summary>What a workbook from `apply` consists of. Any other part, such as comments or drawings, fails.</summary>
	[GeneratedRegex(@"^(\[Content_Types\]\.xml|_rels/\.rels|docProps/(app|core)\.xml|package/services/metadata/core-properties/[0-9a-f]+\.psmdcp|xl/(workbook|styles|sharedStrings)\.xml|xl/_rels/workbook\.xml\.rels|xl/theme/theme\d*\.xml|xl/worksheets/sheet\d+\.xml)$")]
	private static partial Regex ExpectedPart();

	/// <summary>`apply` doesn't copy these, and their own codes can hide a name: a header says "&amp;LHanne".</summary>
	private static readonly string[] UnexpectedElements =
		["f", "oddHeader", "oddFooter", "evenHeader", "evenFooter", "firstHeader", "firstFooter", "dataValidation", "conditionalFormatting", "hyperlink", "definedName"];

	private readonly HashSet<string> _words;
	private readonly HashSet<string> _initials;
	private readonly HashSet<string> _ownInitials;
	private readonly Regex? _phrases;

	public Verifier(Key key)
	{
		var names = key.People.SelectMany(p => p.Aliases.Prepend(p.Name)).ToList();
		_words = names.SelectMany(Words.OfName)
			.Concat(names.Select(name => name.Split(' ')).Where(w => w.Length > 1).Select(w => w[0] + w[^1]))
			.Concat(key.SchoolNames.SelectMany(Words.OfSchool))
			.Concat(key.Domains.SelectMany(Pseudonymizer.DomainWords))
			.SelectMany(Words.Spellings)
			.Concat(key.Initials.Keys.Select(x => x.ToLowerInvariant()))
			.ToHashSet(StringComparer.Ordinal);

		_initials = key.Initials.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
		_ownInitials = key.Initials.Values.ToHashSet(StringComparer.OrdinalIgnoreCase);

		var phrases = key.SchoolNames.Concat(key.Domains).Concat(key.Masked).Concat(key.Emails.Keys)
			.Concat(key.Rooms.SelectMany(r => r.Aliases.Prepend(r.Name)))
			.Select(p => Regex.Escape(Words.Tidy(p).ToLowerInvariant()))
			.ToList();
		_phrases = phrases.Count == 0 ? null : new Regex($@"(?<!\p{{L}})(?:{string.Join('|', phrases)})(?!\p{{L}})", RegexOptions.CultureInvariant);
	}

	/// <summary>One line per problem. Empty when nothing real is left.</summary>
	public List<string> Check(string folder)
	{
		var problems = new List<string>();
		foreach (var path in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
		{
			var name = Path.GetRelativePath(folder, path);
			problems.AddRange(CheckText(name).Select(p => $"{name}: file name: {p}"));
			switch (Path.GetExtension(path).ToLowerInvariant())
			{
				case ".xlsx":
					problems.AddRange(CheckWorkbook(path).Select(p => $"{name}: {p}"));
					break;
				case ".json":
					problems.AddRange(CheckFile(path, CheckJson).Select(p => $"{name}: {p}"));
					break;
				case ".csv" or ".txt":
					problems.AddRange(CheckFile(path, CheckText).Select(p => $"{name}: {p}"));
					break;
				default:
					problems.Add($"{name}: not a file this tool makes");
					break;
			}
		}

		return problems;
	}

	/// <summary>Excel in Danish saves CSV as Windows-1252, and read as UTF-8 "Søren" would be "S?ren".</summary>
	private static IEnumerable<string> CheckFile(string path, Func<string, IEnumerable<string>> check)
	{
		try
		{
			using var content = File.OpenRead(path);
			return check(ScheduleFileReader.ReadCsv(content));
		}
		catch (InvalidDataException)
		{
			return ["not text in a known encoding, so it can't be checked"];
		}
	}

	/// <summary>Reads the strings, because "Søren" can be written as "S\u00f8ren".</summary>
	private List<string> CheckJson(string json)
	{
		try
		{
			using var document = JsonDocument.Parse(json);
			return [.. Texts(document.RootElement).SelectMany(CheckText).Distinct()];
		}
		catch (Exception error) when (error is JsonException or InvalidOperationException)
		{
			// InvalidOperationException is half a character, such as "\ud800".
			return ["not valid JSON, so it can't be checked"];
		}
	}

	private static IEnumerable<string> Texts(JsonElement json) => json.ValueKind switch
	{
		JsonValueKind.Object => json.EnumerateObject().SelectMany(p => Texts(p.Value).Prepend(p.Name)),
		JsonValueKind.Array => json.EnumerateArray().SelectMany(Texts),
		JsonValueKind.String => [json.GetString()!],
		_ => [json.GetRawText()],
	};

	private IEnumerable<string> CheckWorkbook(string path)
	{
		using var zip = ZipFile.OpenRead(path);
		foreach (var part in zip.Entries)
		{
			if (!ExpectedPart().IsMatch(part.FullName))
			{
				yield return $"unexpected content: {part.FullName}";
				continue;
			}

			using var stream = part.Open();
			var xml = XDocument.Load(stream);
			foreach (var element in xml.Descendants().Where(e => UnexpectedElements.Contains(e.Name.LocalName) && (e.HasElements || e.HasAttributes || e.Value.Length > 0)).Select(e => e.Name.LocalName).Distinct())
			{
				yield return $"unexpected content: {part.FullName}: {element}";
			}

			foreach (var problem in Texts(part.FullName, xml).SelectMany(CheckText).Distinct())
			{
				yield return $"{part.FullName}: {problem}";
			}
		}
	}

	private static IEnumerable<string> Texts(string part, XDocument xml)
	{
		if (part.StartsWith("xl/theme/", StringComparison.Ordinal) || part.EndsWith(".rels", StringComparison.Ordinal) || part.StartsWith('['))
		{
			// The default theme and the list of parts. Links to the outside would be in a sheet's .rels, which isn't expected.
			return [];
		}

		if (part == "xl/styles.xml")
		{
			return xml.Descendants().Attributes("formatCode")
				.Concat(xml.Descendants().Where(e => e.Name.LocalName == "name").Attributes("val"))
				.Concat(xml.Descendants().Where(e => e.Name.LocalName == "cellStyle").Attributes("name"))
				.Select(a => a.Value);
		}

		// A string can be in pieces, one per font. A cell of type "s" only holds the number of a shared string, and a
		// number with decimals is no phone number.
		var strings = xml.Descendants().Where(e => e.Name.LocalName is "si" or "is").Select(e => e.Value);
		var leaves = xml.Descendants()
			.Where(e => !e.HasElements && !e.Ancestors().Any(a => a.Name.LocalName is "si" or "is"))
			.Where(e => !(e.Name.LocalName == "v" && (e.Parent?.Attribute("t")?.Value == "s" || e.Value.Contains('.'))))
			.Select(e => e.Value);
		var names = xml.Descendants().Where(e => e.Name.LocalName == "sheet").Attributes("name").Select(a => a.Value);
		return strings.Concat(leaves).Concat(names);
	}

	private IEnumerable<string> CheckText(string raw)
	{
		var text = Pseudonymizer.WithoutIdentifiers(Words.Clean(raw));
		var words = Words.Letters().Matches(text).Select(m => m.Value).Where(w => !_ownInitials.Contains(w)).ToList();
		var compounds = words.Where(w => Words.CompoundSplit(w, _words) is not null);
		foreach (var word in words.Concat(words.SelectMany(Words.SplitInside)).Where(w => _words.Contains(w.ToLowerInvariant())).Concat(compounds).Concat(SeparatedInitials(text)).Distinct())
		{
			yield return $"name or initials: {word}";
		}

		var spaced = string.Join(' ', PiiRedactor.SplitWords(text)).ToLowerInvariant();
		if (_phrases?.Match(spaced) is { Success: true } phrase)
		{
			yield return $"school detail: {phrase.Value}";
		}

		if (PiiRedactor.Email().IsMatch(text))
		{
			yield return "an email address";
		}

		if (PiiRedactor.Cpr().IsMatch(text) || Pseudonymizer.LooseCpr().IsMatch(text))
		{
			yield return "a CPR number";
		}

		if (PiiRedactor.MaskPhones(text) != text || Pseudonymizer.LoosePhone().IsMatch(text))
		{
			yield return "a phone number";
		}

		if (Pseudonymizer.Street().IsMatch(text))
		{
			yield return "a street address";
		}
	}

	/// <summary>Real initials with dots or spaces between the letters, also as a part of a longer row of letters.</summary>
	private IEnumerable<string> SeparatedInitials(string text) =>
		from letters in Words.SeparatedInitials(text)
		where !_ownInitials.Contains(letters)
		from start in Enumerable.Range(0, letters.Length - 1)
		from length in _initials.Select(x => x.Length).Distinct()
		where start + length <= letters.Length
		let initials = letters.Substring(start, length)
		where _initials.Contains(initials)
		select initials;
}
