using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Skoleoverblikket.Pseudonymize;

internal sealed class Person
{
	public required string Id { get; init; }
	public required string Name { get; init; }

	/// <summary>Other ways the files write the name, for example a scanner's misreading.</summary>
	public List<string> Aliases { get; init; } = [];
}

/// <summary>A file with real names. The hash keeps `forget` from deleting another file saved under the same path.</summary>
internal sealed record Original(string Path, string Sha256);

/// <summary>
/// One school's real names and the random identifiers that stand for them. Identifiers are drawn, never derived
/// from the name: a hash can be reversed by trying every Danish name, and numbers in list order give away the alphabet.
/// </summary>
internal sealed partial class Key
{
	private const string FileMarker = "SKOLEOVERBLIKKET-PSEUDONYM-KEY";
	private const string FileName = "key.json";

	private static readonly JsonSerializerOptions Json = new()
	{
		WriteIndented = true,
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
	};

	/// <summary>The gitleaks rule "pseudonym-key" looks for this line.</summary>
	public string Marker { get; init; } = FileMarker;

	public List<Person> People { get; init; } = [];
	public List<Person> Rooms { get; init; } = [];

	/// <summary>Real initials, letters only, to random ones of the same length.</summary>
	public Dictionary<string, string> Initials { get; init; } = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>
	/// Random initials that turned out to be real ones. A model may still answer with them, and nobody can tell whose
	/// they were meant to be, so `restore` refuses them.
	/// </summary>
	public List<string> RetiredInitials { get; init; } = [];

	/// <summary>Staff only. Other addresses are masked.</summary>
	public Dictionary<string, string> Emails { get; init; } = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>A first name or surname that several people have, so it can't stand for one of them.</summary>
	public Dictionary<string, string> SharedWords { get; init; } = new(StringComparer.OrdinalIgnoreCase);

	public List<string> SchoolNames { get; init; } = [];
	public List<string> Domains { get; init; } = [];

	/// <summary>Removed without an identifier, such as addresses.</summary>
	public List<string> Masked { get; init; } = [];

	/// <summary>Words `scan` found that the developer said are not names.</summary>
	public List<string> Ignored { get; init; } = [];

	public List<Original> Originals { get; init; } = [];
	public List<string> Outputs { get; init; } = [];

	public static string Folder(string school) => Path.Combine(Root, school);

	/// <summary>
	/// Held while a command runs. Two at once would overwrite each other's key and files, and `forget` could delete a
	/// key made while it waited for an answer. Outside the school's folder, which `forget` deletes.
	/// </summary>
	public static IDisposable Lock(string school)
	{
		Paths.RefuseGit(Root, "The key");
		Directory.CreateDirectory(Root);
		try
		{
			return new FileStream(Path.Combine(Root, $"{school}.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
		}
		catch (IOException)
		{
			throw new UserError($"Another command is running for '{school}'. Finish it first.");
		}
	}

	private static string Root =>
		Environment.GetEnvironmentVariable("PSEUDONYMIZE_HOME") is { Length: > 0 } home
			? Path.GetFullPath(home)
			: Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Skoleoverblikket", "pseudonym");

	public static bool Exists(string school) => File.Exists(Path.Combine(Folder(school), FileName));

	public static Key Load(string school)
	{
		if (!Exists(school))
		{
			throw new UserError($"No key for '{school}'. Run: init {school}");
		}

		var key = JsonSerializer.Deserialize<Key>(File.ReadAllText(Path.Combine(Folder(school), FileName)), Json)!;

		// The serializer doesn't keep the dictionaries' comparer.
		return new Key
		{
			People = key.People,
			Rooms = key.Rooms,
			Initials = new(key.Initials, StringComparer.OrdinalIgnoreCase),
			RetiredInitials = key.RetiredInitials,
			Emails = new(key.Emails, StringComparer.OrdinalIgnoreCase),
			SharedWords = new(key.SharedWords, StringComparer.OrdinalIgnoreCase),
			SchoolNames = key.SchoolNames,
			Domains = key.Domains,
			Masked = key.Masked,
			Ignored = key.Ignored,
			Originals = key.Originals,
			Outputs = key.Outputs,
		};
	}

	public void Save(string school)
	{
		Paths.RefuseGit(Folder(school), "The key");
		Directory.CreateDirectory(Folder(school));
		var path = Path.Combine(Folder(school), FileName);
		File.WriteAllText(path + ".new", JsonSerializer.Serialize(this, Json));
		File.Move(path + ".new", path, overwrite: true);
	}

	/// <summary>The same name is the same person, because a schedule can't tell two people with one name apart.</summary>
	public Person AddPerson(string role, string name, string? alias = null)
	{
		name = Words.Tidy(name);
		var list = role == Roles.Room ? Rooms : People;
		var person = list.Find(p => p.Aliases.Prepend(p.Name).Contains(name, StringComparer.OrdinalIgnoreCase));
		if (person is null)
		{
			person = new Person { Id = NewId(role, list.Select(p => p.Id)), Name = name };
			list.Add(person);
		}

		if (alias is not null && !person.Aliases.Contains(alias, StringComparer.OrdinalIgnoreCase))
		{
			person.Aliases.Add(alias);
		}

		return person;
	}

	public void AddEmail(Person person, string email)
	{
		if (!Emails.ContainsKey(email))
		{
			var count = Emails.Values.Count(v => v.StartsWith(Roles.EmailName(person.Id), StringComparison.Ordinal));
			Emails[email] = $"{Roles.EmailName(person.Id)}{(count == 0 ? "" : $"-{count + 1}")}@{Roles.SchoolDomain}";
		}
	}

	/// <summary>False when there are too few letters to replace without replacing every such letter in the file.</summary>
	public bool AddInitials(string initials)
	{
		initials = string.Concat(Words.Tidy(initials).Where(char.IsLetter));
		if (initials.Length < 2)
		{
			return false;
		}

		Initials.TryAdd(initials, "");
		return true;
	}

	/// <summary>
	/// Draws what is still missing after people or initials were added. Returns the initials that had to be drawn
	/// again, because their random ones turned out to be something real: initials, a name, or a room called WC.
	/// </summary>
	public List<string> Complete()
	{
		foreach (var word in People
			.SelectMany(p => p.Aliases.Prepend(p.Name).SelectMany(Words.OfName).Distinct(StringComparer.OrdinalIgnoreCase))
			.GroupBy(word => word, StringComparer.OrdinalIgnoreCase)
			.Where(g => g.Count() > 1)
			.Select(g => g.Key))
		{
			if (!SharedWords.ContainsKey(word))
			{
				SharedWords[word] = NewId(Roles.SharedWord, SharedWords.Values);
			}
		}

		var taken = Initials.Keys
			.Concat(People.SelectMany(p => p.Aliases.Prepend(p.Name)).SelectMany(Words.OfName)
				.Concat(Rooms.SelectMany(r => r.Aliases.Prepend(r.Name)))
				.Concat(SchoolNames).Concat(SchoolNames.SelectMany(Words.OfSchool))
				.Concat(Domains.SelectMany(Pseudonymizer.DomainWords))
				.Concat(Masked)
				.SelectMany(Words.Spellings))
			.Concat(RetiredInitials).Concat(Ignored).Concat(Words.Known)
			.ToHashSet(StringComparer.OrdinalIgnoreCase);
		var redrawn = Initials.Where(x => x.Value.Length > 0 && taken.Contains(x.Value)).Select(x => x.Key).ToList();
		RetiredInitials.AddRange(redrawn.Select(real => Initials[real]));
		foreach (var real in Initials.Where(x => x.Value.Length == 0).Select(x => x.Key).Concat(redrawn).ToList())
		{
			taken.UnionWith(Initials.Values);
			Initials[real] = NewInitials(real, taken);
		}

		return redrawn;
	}

	private static string NewId(string role, IEnumerable<string> used)
	{
		var digits = role is Roles.Student or Roles.Parent ? 4 : 3;
		var free = Enumerable.Range(1, (int)Math.Pow(10, digits) - 1)
			.Select(n => $"{role}-{n.ToString($"D{digits}")}")
			.Except(used)
			.ToList();
		return free.Count > 0 ? free[RandomNumberGenerator.GetInt32(free.Count)] : throw new UserError($"There are no more {role} numbers.");
	}

	/// <summary>With at least one letter that Danish initials rarely have, so they seldom turn out to be real ones.</summary>
	private static string NewInitials(string real, HashSet<string> taken)
	{
		for (var attempt = 0; attempt < 10_000; attempt++)
		{
			var letters = RandomNumberGenerator.GetItems<char>("ABCDEFGHIJKLMNOPQRSTUVWXYZ", real.Length);
			letters[RandomNumberGenerator.GetInt32(letters.Length)] = RandomNumberGenerator.GetItems<char>("QWXZ", 1)[0];
			var candidate = new string(letters);
			if (!taken.Contains(candidate))
			{
				return Words.WithCaseOf(real, candidate);
			}
		}

		throw new UserError($"There are no more free initials with {real.Length} letters.");
	}
}

internal static partial class Roles
{
	public const string Teacher = "Lærer";
	public const string Aide = "Pædagog";
	public const string Substitute = "Vikar";
	public const string Student = "Elev";
	public const string Parent = "Forælder";
	public const string BoardMember = "Bestyrelse";
	public const string Room = "Rum";
	public const string SharedWord = "Navn";
	public const string School = "Skole-A";
	public const string SchoolDomain = "skole-a.invalid";
	public const string Removed = "[fjernet]";

	public static bool IsStaff(string role) => role is Teacher or Aide or Substitute;

	/// <summary>Lærer-014 to laerer-014.</summary>
	public static string EmailName(string id) => id.ToLowerInvariant().Replace("æ", "ae");

	/// <summary>From a role column: our own export's values, or the job titles in a school's list.</summary>
	public static string? Parse(string text) => text.Trim().ToLowerInvariant() switch
	{
		"" => null,
		"teacher" => Teacher,
		"aide" => Aide,
		"substitute" => Substitute,
		"student" => Student,
		"parent" => Parent,
		var t when t.Contains("pædagog") => Aide,
		var t when t.Contains("vikar") => Substitute,
		var t when t.Contains("lærer") => Teacher,
		var t when t.StartsWith("elev") => Student,
		var t when t.StartsWith("foræld") => Parent,
		var t when t.StartsWith("bestyrelse") => BoardMember,
		var t when t is "lokale" or "rum" => Room,
		_ => null,
	};

	[GeneratedRegex(@"(?<![\p{L}\p{N}])(?:Lærer|Pædagog|Vikar|Elev|Forælder|Bestyrelse|Rum|Navn)-\d+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
	public static partial Regex Identifier();

	[GeneratedRegex(@"(?<![\p{L}\p{N}])[a-z]+-\d+(?:-\d+)?@skole-a\.invalid", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
	public static partial Regex OpaqueEmail();

	[GeneratedRegex(@"(?<![\p{L}\p{N}])skole-a(?:\.invalid)?(?![\p{L}\p{N}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
	public static partial Regex OpaqueSchool();
}
