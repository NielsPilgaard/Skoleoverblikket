using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Skoleoverblikket.Api.Llm;
using Skoleoverblikket.Api.Services;

namespace Skoleoverblikket.Pseudonymize;

/// <summary>Adds people and school details to a key from our own export, the school's staff list or typed lines.</summary>
internal static partial class NameList
{
	private static readonly Dictionary<string, string[]> Headers = new()
	{
		["name"] = ["navn", "name", "fulde navn", "medarbejder"],
		["first"] = ["fornavn", "fornavne", "firstname", "first name"],
		["last"] = ["efternavn", "lastname", "last name"],
		["initials"] = ["initialer", "initials", "init", "init."],
		["role"] = ["rolle", "role", "stilling", "titel"],
		["email"] = ["email", "e-mail", "mail", "e-mailadresse", "mailadresse", "contactemail"],
		["address"] = ["adresse", "address", "vej"],
		["city"] = ["by", "city"],
	};

	private static readonly string[] TypedColumns = ["role", "name", "initials", "email"];

	private static readonly string[] MailProviders = ["gmail.com", "hotmail.com", "hotmail.dk", "outlook.com", "outlook.dk", "live.dk", "yahoo.com", "yahoo.dk", "icloud.com", "mail.dk", "skolekom.dk"];

	/// <summary>Returns what the developer should know, such as initials that were too short.</summary>
	public static List<string> AddZip(Key key, string path, bool withRooms)
	{
		using var zip = ZipFile.OpenRead(path);
		var notes = new List<string>();
		var found = false;
		(string Table, string Role)[] tables =
		[
			("Schools", "skole"), ("Staff", Roles.Teacher), ("BoardMembers", Roles.BoardMember), ("Parents", Roles.Parent), ("Students", Roles.Student),
			.. withRooms ? [("Rooms", Roles.Room)] : Array.Empty<(string, string)>(),
		];
		foreach (var (table, role) in tables)
		{
			if (zip.GetEntry($"data/{table}.csv") is { } entry)
			{
				found = true;
				using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
				notes.AddRange(AddCsv(key, reader.ReadToEnd(), role));
			}
		}

		return found ? notes : throw new UserError("This zip isn't an export from Skoleoverblikket: it has no data/Staff.csv.");
	}

	public static List<string> AddCsvFile(Key key, string path, string role)
	{
		using var stream = File.OpenRead(path);
		return AddCsv(key, ScheduleFileReader.ReadCsv(stream), role);
	}

	/// <summary>One per line: rolle;navn;initialer;email. The role can also be skole, domæne or adresse.</summary>
	public static List<string> AddTyped(Key key, string text) =>
		AddRows(key, Csv.Rows(text), TypedColumns, defaultRole: null);

	private static List<string> AddCsv(Key key, string text, string role)
	{
		var rows = Csv.Rows(text);
		var header = rows.FindIndex(row => Columns(row).Any(c => c is "name" or "first"));
		return header >= 0
			? AddRows(key, rows.Skip(header + 1), Columns(rows[header]), role)
			: throw new UserError("No column called Navn or Fornavn. Other columns it uses: Efternavn, Initialer, Rolle, E-mail, Adresse, By.");
	}

	private static string[] Columns(List<string> row) =>
		[.. row.Select(cell => Headers.FirstOrDefault(h => h.Value.Contains(cell.ToLowerInvariant())).Key ?? "")];

	private static List<string> AddRows(Key key, IEnumerable<List<string>> rows, string[] columns, string? defaultRole)
	{
		var notes = new List<string>();
		foreach (var row in rows)
		{
			string Cell(string column) => Array.IndexOf(columns, column) is var i and >= 0 && i < row.Count ? row[i] : "";

			var name = Cell("name") is { Length: > 0 } full ? full : $"{Cell("first")} {Cell("last")}".Trim();
			var typed = Cell("role");
			var role = defaultRole == "skole" ? defaultRole : typed.ToLowerInvariant() is "skole" or "domæne" or "adresse" ? typed.ToLowerInvariant() : Roles.Parse(typed) ?? defaultRole;
			if (role is null)
			{
				throw new UserError($"Unknown role '{typed}'. Use lærer, pædagog, vikar, elev, forælder, bestyrelse, lokale, skole, domæne or adresse.");
			}

			// "Skolevej 12, 8000 Aarhus C", with the town in a column of its own in our export.
			AddAddress(key, Cell("address"));
			AddMasked(key, Cell("city"));
			switch (role)
			{
				case "skole":
					AddSchoolName(key, name);
					AddDomain(key, Cell("email").Split('@')[^1]);
					break;
				case "domæne":
					AddDomain(key, name);
					break;
				case "adresse":
					AddAddress(key, name);
					break;
				case Roles.Room:
					// A room called "12" would replace every 12 in the file.
					if (name.Count(char.IsLetter) >= 2)
					{
						key.AddPerson(role, name);
					}

					break;
				default:
					AddPerson(key, role, name, Cell("initials"), Cell("email"), notes);
					break;
			}
		}

		return notes;
	}

	private static void AddPerson(Key key, string role, string name, string initials, string email, List<string> notes)
	{
		if (initials.Length > 0 && !key.AddInitials(initials))
		{
			notes.Add($"'{initials}' is too short for initials and stays as it is.");
		}

		if (!Words.OfName(name).Any())
		{
			if (name.Length > 0)
			{
				notes.Add($"'{name}' is too short for a name and stays as it is.");
			}

			return;
		}

		// "Jensen, Hanne"
		var parts = name.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
		var person = key.AddPerson(role, parts.Length == 2 ? $"{parts[1]} {parts[0]}" : name);
		if (Roles.IsStaff(role) && PiiRedactor.Email().Match(PiiRedactor.Normalize(email)) is { Success: true } address)
		{
			key.AddEmail(person, address.Value);
			AddDomain(key, address.Value.Split('@')[1]);
		}
	}

	public static void AddSchoolName(Key key, string name)
	{
		if (name.Length > 0 && !key.SchoolNames.Contains(Words.Tidy(name), StringComparer.OrdinalIgnoreCase))
		{
			key.SchoolNames.Add(Words.Tidy(name));
		}
	}

	private static void AddDomain(Key key, string domain)
	{
		domain = Words.Tidy(domain).ToLowerInvariant();
		domain = domain.StartsWith("www.", StringComparison.Ordinal) ? domain[4..] : domain;
		if (domain.Contains('.') && !MailProviders.Contains(domain) && !key.Domains.Contains(domain))
		{
			key.Domains.Add(domain);
		}
	}

	/// <summary>Each part also on its own: the street without its number, the town without its postcode.</summary>
	private static void AddAddress(Key key, string address)
	{
		foreach (var part in address.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
		{
			AddMasked(key, part);
			AddMasked(key, Postcode().Replace(HouseNumber().Replace(part, ""), ""));
		}
	}

	public static void AddMasked(Key key, string text)
	{
		text = Words.Tidy(text);
		if (text.Count(char.IsLetter) >= 2 && !key.Masked.Contains(text, StringComparer.OrdinalIgnoreCase))
		{
			key.Masked.Add(text);
		}
	}

	[GeneratedRegex(@"\s+\d+\s?\p{L}?$")]
	private static partial Regex HouseNumber();

	[GeneratedRegex(@"^\d{4}\s+")]
	private static partial Regex Postcode();
}
