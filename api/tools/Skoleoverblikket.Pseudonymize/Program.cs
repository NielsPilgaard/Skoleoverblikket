using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Skoleoverblikket.Pseudonymize;

const string Usage = """
	Swaps the names in a school's files for random identifiers. Runs only on this machine. See the README.

	  init <school>                                  Create the school's key
	  names <school> --from <export.zip|list.csv|->  Add names [--role lærer] [--rooms]
	  scan <school> <files...>                       Find names that aren't in the key, and say what each is
	  apply <school> <files...> --out <folder>       Write the replaced files [--accept-remaining]
	  verify <school> <folder>                       Check that nothing real is left
	  restore <school> <file>                        Put the real names back in a text file
	  forget <school>                                Delete the key and the original files

	<school> is a short name of your own choice: a-z, 0-9 and "-".
	""";

// Names are typed and shown in Danish, whatever the terminal's code page.
Console.OutputEncoding = Console.InputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

try
{
	return await RunAsync(args);
}
catch (UserError error)
{
	Console.Error.WriteLine(error.Message);
	return 1;
}

static async Task<int> RunAsync(string[] args)
{
	if (args.Length < 2)
	{
		Console.WriteLine(Usage);
		return 2;
	}

	// The commands print real names, and an agent reads what its commands print (ai-data-boundary, decision 8).
	if (Environment.GetEnvironmentVariable("CLAUDECODE") is { Length: > 0 })
	{
		throw new UserError("Run this in your own terminal. Claude must not see real names.");
	}

	var (command, school) = (args[0], args[1]);
	if (!Regex.IsMatch(school, "^[a-z0-9][a-z0-9-]*$"))
	{
		throw new UserError("The school's short name can only have a-z, 0-9 and \"-\".");
	}

	var options = new Arguments(args[2..]);
	switch (command)
	{
		case "init":
			options.Expect(values: 0);
			return Init(school);
		case "names":
			options.Expect(values: 0, "--from", "--role", "--rooms");
			return await NamesAsync(school, options.Required("--from"), options.Value("--role"), options.Has("--rooms"));
		case "scan":
			options.Expect(values: null);
			return await ScanAsync(school, options.Values);
		case "apply":
			options.Expect(values: null, "--out", "--accept-remaining");
			return await ApplyAsync(school, options.Values, options.Required("--out"), options.Has("--accept-remaining"));
		case "verify":
			options.Expect(values: 1);
			return Verify(school, options.Values[0]);
		case "restore":
			options.Expect(values: 1);
			return await RestoreAsync(school, options.Values[0]);
		case "forget":
			options.Expect(values: 0);
			return await ForgetAsync(school);
		default:
			Console.WriteLine(Usage);
			return 2;
	}
}

static int Init(string school)
{
	if (Key.Exists(school))
	{
		throw new UserError($"'{school}' already has a key in {Key.Folder(school)}");
	}

	new Key().Save(school);
	Console.WriteLine($"Created {Key.Folder(school)}");
	return 0;
}

static async Task<int> NamesAsync(string school, string from, string? roleName, bool withRooms)
{
	var key = Key.Load(school);
	var role = roleName is null ? Roles.Teacher : Roles.Parse(roleName) ?? throw new UserError($"Unknown role '{roleName}'.");
	List<string> notes;
	if (from == "-")
	{
		if (!Console.IsInputRedirected)
		{
			Console.WriteLine("One per line: rolle;navn;initialer;email. The role can also be skole, domæne or adresse. End with Ctrl+Z (Ctrl+D on Linux).");
		}

		notes = NameList.AddTyped(key, await Console.In.ReadToEndAsync());
	}
	else
	{
		RequireFiles([from]);
		notes = Path.GetExtension(from).Equals(".zip", StringComparison.OrdinalIgnoreCase)
			? NameList.AddZip(key, from, withRooms)
			: NameList.AddCsvFile(key, from, role);
		await AddOriginalsAsync(key, [from]);
	}

	notes.ForEach(Console.WriteLine);
	Complete(key);
	key.Save(school);
	Console.WriteLine($"The key has {key.People.Count} people, {key.Initials.Count} initials and {key.Rooms.Count} rooms.");
	if (key.SchoolNames.Count == 0)
	{
		Console.WriteLine("It doesn't have the school's own name yet. Add it with --from - and the line: skole;<name>");
	}

	return 0;
}

static async Task<int> ScanAsync(string school, IReadOnlyList<string> files)
{
	var key = Key.Load(school);
	RequireFiles(files);
	var found = await LeftoversAsync(key, files);
	var unresolved = 0;
	if (found.Count > 0)
	{
		Console.WriteLine($"""
			{found.Count} words could be names. For each, answer:
			  l, p, v, e, f   lærer, pædagog, vikar, elev, forælder. Add the full name if you know it: l Hanne Jensen
			  s               the school's own name
			  x               remove it, for example a street or town
			  i               ignore, not a name
			  Enter           decide later
			""");
	}

	var pseudonymizer = new Pseudonymizer(key);
	foreach (var (word, context) in found)
	{
		// An earlier answer can cover this one: "l Hanne Jensen" for Hanne also settles Jensen.
		if (!pseudonymizer.Leftovers(pseudonymizer.Replace(word)).Any())
		{
			continue;
		}

		Console.Write($"{word}   ({context})  > ");
		while (true)
		{
			var answer = (await Console.In.ReadLineAsync())?.Trim() ?? "";
			if (answer.Length == 0)
			{
				unresolved++;
				Console.WriteLine();
				break;
			}

			if (Resolve(key, word, answer))
			{
				// Saved for every answer, so a long list can be stopped halfway.
				Complete(key);
				key.Save(school);
				pseudonymizer = new Pseudonymizer(key);
				break;
			}

			Console.Write("  Answer l, p, v, e, f, s, x or i > ");
		}
	}

	Console.WriteLine(unresolved == 0 ? "Nothing left to decide." : $"{unresolved} words left to decide.");
	return unresolved == 0 ? 0 : 1;
}

static bool Resolve(Key key, string word, string answer)
{
	var (kind, name) = answer.Split(' ', 2) is [var first, var rest] ? (first, rest.Trim()) : (answer, "");
	var role = kind.ToLowerInvariant() switch
	{
		"l" => Roles.Teacher,
		"p" => Roles.Aide,
		"v" => Roles.Substitute,
		"e" => Roles.Student,
		"f" => Roles.Parent,
		_ => null,
	};
	switch (kind.ToLowerInvariant())
	{
		case "i" when name.Length == 0:
			key.Ignored.Add(word);
			return true;
		case "s" when name.Length == 0:
			NameList.AddSchoolName(key, word);
			return true;
		case "x" when name.Length == 0:
			NameList.AddMasked(key, word);
			return true;
	}

	if (role is null || (name.Length > 0 && !Words.OfName(name).Any()))
	{
		return false;
	}

	var isInName = Words.OfName(name).Contains(word, StringComparer.OrdinalIgnoreCase);
	if (Words.LooksLikeInitials(word) && !isInName)
	{
		key.AddInitials(word);
		if (name.Length > 0)
		{
			key.AddPerson(role, name);
		}
	}
	else
	{
		key.AddPerson(role, name.Length > 0 ? name : word, alias: name.Length > 0 && !isInName ? word : null);
	}

	return true;
}

static async Task<int> ApplyAsync(string school, IReadOnlyList<string> files, string output, bool acceptRemaining)
{
	var key = Key.Load(school);
	RequireFiles(files);
	output = Path.GetFullPath(output);
	Paths.RefuseGit(output, "The output");
	if (Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any())
	{
		throw new UserError($"The output folder isn't empty: {output}");
	}

	// Recorded before anything is written, so `forget` knows the originals whatever happens next.
	await AddOriginalsAsync(key, files);
	key.Save(school);

	var pseudonymizer = new Pseudonymizer(key);
	var replaced = new List<(string Original, ReplacedFile File)>();
	foreach (var file in files)
	{
		replaced.Add((file, await SchoolFile.ReplaceAsync(file, pseudonymizer)));
	}

	var remaining = replaced.SelectMany(r => r.File.Texts).SelectMany(pseudonymizer.Leftovers).Distinct(StringComparer.OrdinalIgnoreCase).Count();
	if (remaining > 0 && !acceptRemaining)
	{
		throw new UserError($"{remaining} words could still be names. Run scan first, or use --accept-remaining. Nothing was written.");
	}

	// Written next to the key first, so a file that fails the check never reaches the output folder.
	var staging = Path.Combine(Key.Folder(school), "staging");
	DeleteFolder(staging);
	Directory.CreateDirectory(staging);
	try
	{
		var manifest = new List<object>();
		foreach (var (i, (original, file)) in replaced.Index())
		{
			// The original's file name can hold a name too.
			var name = $"fil-{i + 1:D2}{file.Extension}";
			await File.WriteAllBytesAsync(Path.Combine(staging, name), file.Content);
			manifest.Add(Counts(name, file, key));
			Console.WriteLine($"{name} = {original}");
		}

		await File.WriteAllTextAsync(
			Path.Combine(staging, "manifest.json"),
			JsonSerializer.Serialize(new { files = manifest, undecided = remaining }, new JsonSerializerOptions { WriteIndented = true }));

		if (Report(new Verifier(key).Check(staging)) != 0)
		{
			Console.Error.WriteLine("Nothing was written.");
			return 1;
		}

		Directory.CreateDirectory(output);
		foreach (var path in Directory.EnumerateFiles(staging))
		{
			File.Copy(path, Path.Combine(output, Path.GetFileName(path)));
		}
	}
	finally
	{
		DeleteFolder(staging);
	}

	if (!key.Outputs.Contains(output))
	{
		key.Outputs.Add(output);
		key.Save(school);
	}

	Console.WriteLine($"Written to {output}. Look the files through before a Scaleway model gets them, and never give them to any other AI.");
	return 0;
}

static object Counts(string name, ReplacedFile file, Key key)
{
	var initials = key.Initials.Values.ToHashSet(StringComparer.OrdinalIgnoreCase);
	var text = string.Join('\n', file.Texts);
	return new
	{
		file = name,
		people = Roles.Identifier().Count(text),
		initials = Words.Letters().Matches(text).Count(m => initials.Contains(m.Value)),
		removed = text.Split(Roles.Removed).Length - 1,
	};
}

static int Verify(string school, string folder)
{
	var key = Key.Load(school);
	if (!Directory.Exists(folder) || !Directory.EnumerateFileSystemEntries(folder).Any())
	{
		throw new UserError($"No files to check in {folder}");
	}

	var result = Report(new Verifier(key).Check(folder));
	if (result == 0)
	{
		Console.WriteLine("Nothing from the key, and no contact details or CPR numbers, are left.");
	}

	return result;
}

static int Report(List<string> problems)
{
	problems.ForEach(Console.Error.WriteLine);
	return problems.Count == 0 ? 0 : 1;
}

static async Task<int> RestoreAsync(string school, string file)
{
	var key = Key.Load(school);
	RequireFiles([file]);
	file = Path.GetFullPath(file);
	var target = Path.Combine(Path.GetDirectoryName(file)!, $"{Path.GetFileNameWithoutExtension(file)}.restored{Path.GetExtension(file)}");
	Paths.RefuseGit(target, "A file with real names");
	if (File.Exists(target))
	{
		throw new UserError($"{target} already exists.");
	}

	string text;
	try
	{
		text = await File.ReadAllTextAsync(file, new UTF8Encoding(false, throwOnInvalidBytes: true));
	}
	catch (DecoderFallbackException)
	{
		text = "\0";
	}

	if (text.Contains('\0'))
	{
		throw new UserError("Only text files can be restored, such as .json, .csv and .txt.");
	}

	// Many programs write Lærer-014 as L\u00E6rer-014 in JSON.
	var isJson = Path.GetExtension(file).Equals(".json", StringComparison.OrdinalIgnoreCase);
	if (isJson)
	{
		text = Regex.Replace(text, @"(?<!\\)((?:\\\\)*)\\u(00[89a-f][0-9a-f])", m => m.Groups[1].Value + (char)Convert.ToInt32(m.Groups[2].Value, 16), RegexOptions.IgnoreCase);
	}

	var realById = key.People.Concat(key.Rooms).ToDictionary(p => p.Id, p => p.Name, StringComparer.OrdinalIgnoreCase);
	foreach (var (word, id) in key.SharedWords)
	{
		realById[id] = word;
	}

	foreach (var (real, opaque) in key.Emails)
	{
		realById[opaque] = real;
	}

	// An agent can make up an identifier. Guessing who it meant would put a wrong name in the school's data.
	var unknown = Roles.OpaqueEmail().Matches(text).Select(m => m.Value)
		.Concat(Roles.Identifier().Matches(Roles.OpaqueEmail().Replace(text, " ")).Select(m => m.Value))
		.Where(id => !realById.ContainsKey(id)).Distinct().ToList();
	if (unknown.Count > 0)
	{
		throw new UserError($"These identifiers aren't in the key: {string.Join(", ", unknown)}. Nothing was written.");
	}

	string Real(string name) => isJson ? JsonEncodedText.Encode(name, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString() : name;

	// All in one pass, so a real name is never taken for an identifier or for random initials.
	var realByInitials = key.Initials.ToDictionary(x => x.Value, x => x.Key, StringComparer.OrdinalIgnoreCase);
	var schoolParts = new List<string>();
	if (key.Domains.Count > 0)
	{
		schoolParts.Add(@"(?<domain>(?<![\p{L}\p{N}])skole-a\.invalid(?![\p{L}\p{N}]))");
	}

	if (key.SchoolNames.Count > 0)
	{
		schoolParts.Add(@"(?<school>(?<![\p{L}\p{N}])skole-a(?![\p{L}\p{N}]|\.invalid))");
	}

	var pattern = string.Join('|', [
		$"(?<id>{Roles.OpaqueEmail()}|{Roles.Identifier()})",
		.. schoolParts,
		.. realByInitials.Count > 0 ? [$@"(?<initials>(?<!\p{{L}})(?:{string.Join('|', realByInitials.Keys)})(?!\p{{L}}))"] : Array.Empty<string>(),
	]);
	var restored = Regex.Replace(text, pattern, m =>
	{
		if (m.Groups["id"].Success)
		{
			return Real(realById[m.Value]);
		}

		if (m.Groups["initials"].Success)
		{
			var real = realByInitials[m.Value];
			return key.Initials[real] == m.Value ? real : Words.WithCaseOf(m.Value, real);
		}

		return Real(m.Groups["domain"].Success ? key.Domains[0] : key.SchoolNames[0]);
	}, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

	await File.WriteAllTextAsync(target, restored);
	Console.WriteLine($"Written to {target}. It has real names: don't give it to any AI.");
	return 0;
}

static async Task<int> ForgetAsync(string school)
{
	var key = Key.Load(school);
	var toDelete = new List<string>();
	foreach (var original in key.Originals)
	{
		if (!File.Exists(original.Path))
		{
			Console.WriteLine($"Already gone: {original.Path}");
		}
		else if (await Paths.Sha256Async(original.Path) != original.Sha256)
		{
			Console.WriteLine($"Changed since, so NOT deleted. Check it yourself: {original.Path}");
		}
		else
		{
			toDelete.Add(original.Path);
		}
	}

	Console.WriteLine("This deletes for good, not to the recycle bin:");
	toDelete.Append(Key.Folder(school)).ToList().ForEach(path => Console.WriteLine($"  {path}"));
	Console.Write($"After this, no identifier can be turned back into a name. Type {school} to go on > ");
	if ((await Console.In.ReadLineAsync())?.Trim() != school)
	{
		Console.WriteLine("Nothing was deleted.");
		return 1;
	}

	// The key last: it is the only list of what is left if a file is open in Excel.
	toDelete.ForEach(File.Delete);
	DeleteFolder(Key.Folder(school));
	Console.WriteLine("Deleted.");
	foreach (var output in key.Outputs.Where(Directory.Exists))
	{
		Console.WriteLine($"Delete the replaced files too when you're done with them: {output}");
	}

	return 0;
}

static async Task<List<(string Word, string Context)>> LeftoversAsync(Key key, IReadOnlyList<string> files)
{
	var pseudonymizer = new Pseudonymizer(key);
	var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
	foreach (var file in files)
	{
		foreach (var text in (await SchoolFile.ReplaceAsync(file, pseudonymizer)).Texts)
		{
			foreach (var word in pseudonymizer.Leftovers(text))
			{
				if (!found.ContainsKey(word))
				{
					var at = text.IndexOf(word, StringComparison.Ordinal);
					var context = text[Math.Max(0, at - 30)..Math.Min(text.Length, at + word.Length + 30)];
					found[word] = $"{Path.GetFileName(file)}: {context.ReplaceLineEndings(" ").Trim()}";
				}
			}
		}
	}

	return [.. found.Select(x => (x.Key, x.Value)).OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase)];
}

static void Complete(Key key)
{
	foreach (var initials in key.Complete())
	{
		Console.WriteLine($"The random initials for {initials} turned out to be real ones, and were drawn again. Run apply again for files made before now.");
	}
}

static async Task AddOriginalsAsync(Key key, IReadOnlyList<string> files)
{
	foreach (var path in files.Select(Path.GetFullPath))
	{
		key.Originals.RemoveAll(o => o.Path == path);
		key.Originals.Add(new Original(path, await Paths.Sha256Async(path)));
	}
}

static void RequireFiles(IReadOnlyList<string> files)
{
	if (files.Count == 0)
	{
		throw new UserError("Name at least one file.");
	}

	if (files.FirstOrDefault(f => !File.Exists(f)) is { } missing)
	{
		throw new UserError($"File not found: {missing}");
	}
}

static void DeleteFolder(string path)
{
	if (Directory.Exists(path))
	{
		Directory.Delete(path, recursive: true);
	}
}

/// <summary>Values, "--name value" and "--flag".</summary>
internal sealed class Arguments
{
	private static readonly string[] Flags = ["--rooms", "--accept-remaining"];

	private readonly Dictionary<string, string> _options = [];

	public Arguments(string[] args)
	{
		for (var i = 0; i < args.Length; i++)
		{
			if (!args[i].StartsWith("--", StringComparison.Ordinal))
			{
				Values.Add(args[i]);
			}
			else if (Flags.Contains(args[i]))
			{
				_options[args[i]] = "";
			}
			else
			{
				_options[args[i]] = i + 1 < args.Length ? args[++i] : throw new UserError($"{args[i]} needs a value.");
			}
		}
	}

	public List<string> Values { get; } = [];

	public bool Has(string option) => _options.ContainsKey(option);

	public string? Value(string option) => _options.GetValueOrDefault(option);

	public string Required(string option) => Value(option) ?? throw new UserError($"{option} is missing.");

	/// <summary>A misspelled option must not be passed over in silence: --acept-remaining would.</summary>
	public void Expect(int? values, params string[] options)
	{
		if (_options.Keys.Except(options).FirstOrDefault() is { } unknown)
		{
			throw new UserError($"Unknown option: {unknown}");
		}

		if (values is { } count && Values.Count != count)
		{
			throw new UserError(count == 0 ? $"Didn't expect: {string.Join(' ', Values)}" : "Give one path.");
		}
	}
}
