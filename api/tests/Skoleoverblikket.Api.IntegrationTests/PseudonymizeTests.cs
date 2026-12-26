using System.Diagnostics;
using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace Skoleoverblikket.Api.IntegrationTests;

/// <summary>
/// The local tool that swaps names for identifiers before a model sees a school's files (task 102). Its interface is
/// the command line, so it runs as a process here. Every name and file is made up.
/// </summary>
public sealed class PseudonymizeTests : IDisposable
{
	private const string School = "testskolen";

	private const string People = """
		skole;Lærkely Friskole
		adresse;Skolevej 12, 8450 Hammel
		lærer;Hanne Marie Kirkegård;HMK;hanne@laerkely.dk
		lærer;Bo Krag;BO
		pædagog;Søren Holm-Lund;SHL
		elev;Emma Jensen
		elev;Oskar Jensen
		forælder;Lone Jensen;;lone@example.com
		""";

	private readonly string _folder = Directory.CreateTempSubdirectory("pseudonymize-").FullName;

	public void Dispose() => Directory.Delete(_folder, recursive: true);

	[Test]
	public async Task Apply_Csv_ReplacesPeopleAndKeepsTheSchedule()
	{
		await InitAsync(People);
		var file = Write("skema.csv", """"
			Skema for 7A på Lærkely Friskole;;
			Tid;Mandag;Tirsdag
			08:00-08:45;Dansk HMK;"Matematik ""Bo Krag"""
			08:45-09:30;HANNE KIRKEGAARD;Idræt / shl
			Note;Hannes telefon (7bHanne) er 20 30 40 50;Mail hanne@laerkely.dk eller lone@example.com
			Note;2030-4050, 20.30.40.50;Møde 2000-2045
			Note;Emma: 010112-1234;Skolevej 12, 8450 Hammel
			Note;Jensen, Emma og Oskar;Se laerkely.dk
			"""");

		var output = await ApplyAsync(file);

		var text = await File.ReadAllTextAsync(Path.Combine(output, "fil-01.csv"));
		foreach (var real in new[] { "Hanne", "Kirkeg", "Krag", "HMK", "shl", "Emma", "Oskar", "Jensen", "Lærkely", "laerkely", "Skolevej", "Hammel", "20 30", "010112", "example.com" })
		{
			await Assert.That(text).DoesNotContain(real, StringComparison.OrdinalIgnoreCase);
		}

		var lines = text.ReplaceLineEndings("\n").Split('\n');
		await Assert.That(lines[0]).IsEqualTo("Skema for 7A på Skole-A;;");
		await Assert.That(lines[1]).IsEqualTo("Tid;Mandag;Tirsdag");
		await Assert.That(lines[2]).Matches(@"^08:00-08:45;Dansk [A-Z]{3};""Matematik """"Lærer-\d{3}""""""$");
		await Assert.That(lines[3]).Matches(@"^08:45-09:30;Lærer-\d{3};Idræt / [a-z]{3}$");
		await Assert.That(lines[4]).Matches(@"^Note;Lærer-\d{3} telefon \(7b Lærer-\d{3}\) er \[fjernet\];Mail laerer-\d{3}@skole-a\.invalid eller \[fjernet\]$");
		await Assert.That(lines[5]).IsEqualTo("Note;[fjernet], [fjernet];Møde 2000-2045");
		await Assert.That(lines[6]).Matches(@"^Note;Elev-\d{4}: \[fjernet\];\[fjernet\]");
		await Assert.That(lines[7]).Matches(@"^Note;Elev-\d{4} og Elev-\d{4};Se skole-a\.invalid$");
	}

	[Test]
	public async Task Apply_GivesTheSamePersonTheSameIdentifierInEveryFileAndRun()
	{
		await InitAsync(People);
		var first = await ApplyAsync(Write("a.csv", "Mandag;Hanne Kirkegård HMK"));
		var second = await ApplyAsync(Pdf("b.pdf", ("Mandag Tirsdag Onsdag", 50, 700), ("Hanne Marie Kirkegaard HMK", 50, 600)));

		var identifiers = Regex.Match(await File.ReadAllTextAsync(Path.Combine(first, "fil-01.csv")), @"Lærer-\d+ [A-Z]{3}").Value;

		await Assert.That(identifiers).IsNotEmpty();
		await Assert.That(await File.ReadAllTextAsync(Path.Combine(second, "fil-01.txt"))).Contains(identifiers);
	}

	[Test]
	[Arguments("\"dag;tid\",fag\n\"mandag;Hanne Berg\",dansk", @"^""dag;tid"",fag\n""mandag;Lærer-\d{3}"",dansk$")]
	[Arguments("dag,\"fag;lokale\"\nHanne Berg,\"dansk;3\"", @"^dag,""fag;lokale""\nLærer-\d{3},""dansk;3""$")]
	[Arguments("dag;\"a \"\"b\"\", c\"\nHanne Berg;\"d, e\"", @"^dag;""a """"b"""", c""\nLærer-\d{3};""d, e""$")]
	public async Task Apply_Csv_KeepsTheColumns_WhenACellHasAnotherDelimiterInQuotes(string csv, string expected)
	{
		await InitAsync("lærer;Hanne Berg");

		var output = await ApplyAsync(Write("a.csv", csv));

		await Assert.That(await File.ReadAllTextAsync(Path.Combine(output, "fil-01.csv"))).Matches(expected);
	}

	[Test]
	public async Task Initials_WithDotsOrSpaces_AreReplacedAndRestored()
	{
		await InitAsync("lærer;Hanne Jensen;H.J.\nlærer;Bo Krag;B K");
		var file = Write("a.csv", "H.J.;H. J.;HJ;h.j.;B K;Dansk B.K. og HJ");

		var output = await ApplyAsync(file);

		var text = await File.ReadAllTextAsync(Path.Combine(output, "fil-01.csv"));
		await Assert.That(text).Matches(@"^[A-Z]\.[A-Z]\.;[A-Z]\. [A-Z]\.;[A-Z]{2};[a-z]\.[a-z]\.;[A-Z] [A-Z];Dansk [A-Z]\.[A-Z]\. og [A-Z]{2}$");
		foreach (var real in new[] { "H.J", "H. J", "HJ", "h.j", "B K", "B.K" })
		{
			await Assert.That(text).DoesNotContain(real);
		}

		await Assert.That((await RunAsync(["restore", School, Write("svar.csv", text)])).ExitCode).IsEqualTo(0);
		await Assert.That(await File.ReadAllTextAsync(Path.Combine(_folder, "svar.restored.csv"))).IsEqualTo(await File.ReadAllTextAsync(file));
	}

	[Test]
	public async Task Scan_AsksAboutInitialsWithDots()
	{
		await InitAsync("");
		var file = Write("a.csv", "Mandag;K.L.;7.A.B");

		await Assert.That((await RunAsync(["scan", School, file])).Output).Contains("KL   (a.csv: Mandag;K.L.");
		await Assert.That((await RunAsync(["scan", School, file], "l\n")).ExitCode).IsEqualTo(0);
		await Assert.That(await File.ReadAllTextAsync(Path.Combine(await ApplyAsync(file), "fil-01.csv"))).DoesNotContain("K.L.");
	}

	/// <summary>Only together with a schedule word: Bo is also in "bord".</summary>
	[Test]
	public async Task Apply_FindsNamesAndInitialsRunTogetherWithAScheduleWord()
	{
		await InitAsync("lærer;Hanne Berg;AB\nlærer;Bo Krag;ER");

		var output = await ApplyAsync(Write("a.csv", "skemahanne;daghanne;skemaab;hanneskema;skemaAB;bord;lektioner"));

		await Assert.That(await File.ReadAllTextAsync(Path.Combine(output, "fil-01.csv")))
			.Matches(@"^skema Lærer-\d{3};dag Lærer-\d{3};skema [a-z]{2};Lærer-\d{3} skema;skema [A-Z]{2};bord;lektioner$");
	}

	[Test]
	public async Task Apply_Pdf_AcceptsAFileWithNothingButAName()
	{
		await InitAsync("lærer;Hanne Berg");

		var output = await ApplyAsync(Pdf("a.pdf", ("Hanne Berg", 50, 700)));

		await Assert.That(await File.ReadAllTextAsync(Path.Combine(output, "fil-01.txt"))).Matches(@"Lærer-\d{3}");
	}

	/// <summary>Drawn, not made from the name or the place in the list, which would both give the name away.</summary>
	[Test]
	public async Task Identifiers_AreRandom()
	{
		var list = string.Join('\n', Enumerable.Range(0, 6).Select(i => $"lærer;Lærer{(char)('a' + i)} Prøve{(char)('a' + i)};L{(char)('A' + i)}P"));
		await InitAsync(list, "skole-et");
		await InitAsync(list, "skole-to");

		await Assert.That(KeyJson("skole-et").GetProperty("people").ToString()).IsNotEqualTo(KeyJson("skole-to").GetProperty("people").ToString());
		var initials = KeyJson("skole-et").GetProperty("initials").EnumerateObject().ToDictionary(x => x.Name, x => x.Value.GetString()!);
		await Assert.That(initials.Values.Intersect(initials.Keys)).IsEmpty();
		await Assert.That(initials.Values.Distinct().Count()).IsEqualTo(6);
	}

	[Test]
	[Arguments("lokale")]
	[Arguments("skole")]
	[Arguments("adresse")]
	public async Task RandomInitials_AreDrawnAgain_WhenSomethingElseInTheKeyIsCalledThat(string kind)
	{
		await InitAsync("lærer;Hanne Berg;HBK");
		var drawn = KeyJson(School).GetProperty("initials").GetProperty("HBK").GetString()!;

		await RunAsync(["names", School, "--from", "-"], $"{kind};{drawn}");

		await Assert.That(KeyJson(School).GetProperty("initials").GetProperty("HBK").GetString()).IsNotEqualTo(drawn);
	}

	[Test]
	public async Task RandomInitials_AreDrawnAgain_WhenTheyTurnOutToBeSomebodysRealOnes()
	{
		await InitAsync("lærer;Hanne Berg;HB");
		var drawn = KeyJson(School).GetProperty("initials").GetProperty("HB").GetString()!;

		var names = await RunAsync(["names", School, "--from", "-"], $"lærer;Bo Krag;{drawn}");

		await Assert.That(names.Output).Contains("drawn again");
		await Assert.That(KeyJson(School).GetProperty("initials").GetProperty("HB").GetString()).IsNotEqualTo(drawn);

		// A model's answer from before now can't be restored: nobody knows whose initials it means.
		var restore = await RunAsync(["restore", School, Write("svar.csv", $"Dansk;{drawn}")]);
		await Assert.That(restore.ExitCode).IsEqualTo(1);
		await Assert.That(restore.Error).Contains(drawn);
		await Assert.That(File.Exists(Path.Combine(_folder, "svar.restored.csv"))).IsFalse();
	}

	[Test]
	public async Task Apply_Excel_LeavesNothingRealAnywhereInTheWorkbook()
	{
		await InitAsync(People);
		var path = Path.Combine(_folder, "Hanne Kirkegård.xlsx");
		using (var workbook = new XLWorkbook())
		{
			workbook.Properties.Author = "Hanne Kirkegård";
			workbook.Properties.Company = "Lærkely Friskole";
			var sheet = workbook.Worksheets.Add("Hannes skema");
			sheet.Cell("A1").Value = "Tid";
			sheet.Cell("B1").Value = "Mandag";
			sheet.Cell("B1").Style.Font.Bold = true;
			sheet.Cell("B1").Style.Font.FontName = "Hanne Kirkegård";
			sheet.Cell("A2").Value = new TimeSpan(8, 0, 0);
			sheet.Cell("A2").Style.NumberFormat.Format = "hh:mm";
			sheet.Cell("B2").Value = "Dansk\nHMK";
			sheet.Range("B2:B3").Merge();
			sheet.Cell("B2").CreateComment().AddText("Emma Jensen er syg");
			sheet.Cell("C2").FormulaA1 = "\"Bo \"&\"Krag\"";
			sheet.Cell("C3").Value = 5;
			sheet.Cell("C3").Style.NumberFormat.Format = "\"Oskar \"0";
			sheet.Cell("C4").Value = 20304050;
			sheet.Cell("C5").Value = 101121234;
			sheet.Cell("C6").Value = "Skriv til Hanne";
			sheet.Cell("C6").SetHyperlink(new XLHyperlink("mailto:hanne@laerkely.dk"));
			sheet.Cell("D2").CreateDataValidation().List("\"Hanne,Emma\"");
			sheet.Cell("A8").Value = "Emma Jensen";
			sheet.Row(8).Hide();
			sheet.Cell("F2").Value = "Oskar Jensen";
			sheet.Column("F").Hide();
			sheet.PageSetup.Header.Left.AddText("Lærkely Friskole");
			sheet.Column("B").Width = 33;
			workbook.DefinedNames.Add("Hanne", sheet.Range("A1:B2"));
			var hidden = workbook.Worksheets.Add("Skema 2");
			hidden.Cell("A1").Value = "Søren Holm-Lund";
			hidden.Visibility = XLWorksheetVisibility.VeryHidden;
			workbook.SaveAs(path);
		}

		var output = await ApplyAsync(path);

		var xml = new StringBuilder();
		using (var zip = ZipFile.OpenRead(Path.Combine(output, "fil-01.xlsx")))
		{
			foreach (var entry in zip.Entries)
			{
				using var reader = new StreamReader(entry.Open());
				xml.AppendLine(entry.FullName).AppendLine(await reader.ReadToEndAsync());
			}
		}

		foreach (var real in new[] { "Hanne", "Kirkeg", "HMK", "Krag", "Emma", "Oskar", "Jensen", "Søren", "Holm", "Lærkely", "laerkely", "20304050", "101121234", "mailto", "xl/comments", Environment.UserName })
		{
			await Assert.That(xml.ToString()).DoesNotContain(real, StringComparison.OrdinalIgnoreCase);
		}

		using var result = new XLWorkbook(Path.Combine(output, "fil-01.xlsx"));
		var copy = result.Worksheet(1);
		await Assert.That(copy.Name).Matches(@"^Lærer-\d{3} skema$");
		await Assert.That(copy.Cell("B1").Style.Font.Bold).IsTrue();
		await Assert.That(copy.Cell("A2").GetFormattedString()).IsEqualTo("08:00");
		await Assert.That(copy.Cell("B2").GetString()).Matches(@"^Dansk\n[A-Z]{3}$");
		await Assert.That(copy.Cell("B3").IsMerged()).IsTrue();
		await Assert.That(copy.Column("B").Width).IsEqualTo(33);
		await Assert.That(copy.Cell("C2").GetString()).Matches(@"^Lærer-\d{3}$");
		await Assert.That(copy.Row(8).IsHidden).IsTrue();
		await Assert.That(copy.Column("F").IsHidden).IsTrue();
		await Assert.That(result.Worksheet(2).Visibility).IsEqualTo(XLWorksheetVisibility.VeryHidden);
	}

	[Test]
	public async Task Apply_Pdf_FindsANameBrokenOverTwoLinesOfACell()
	{
		await InitAsync(People);
		var file = Pdf(
			"skema.pdf",
			("Mandag", 120, 700), ("Tirsdag", 240, 700), ("Onsdag", 360, 700),
			("08:00", 40, 660), ("Dansk", 120, 660), ("Musik", 240, 660), ("Engelsk", 360, 660),
			("Hanne", 120, 646), ("Bo Krag", 240, 646), ("HMK", 360, 646),
			("Kirkegaard", 120, 632),
			("09:00", 40, 600), ("Idræt", 120, 600), ("Natur", 240, 600), ("Tysk", 360, 600));

		var output = await ApplyAsync(file);

		var text = await File.ReadAllTextAsync(Path.Combine(output, "fil-01.txt"));
		await Assert.That(text).Matches(@"08:00 \| Dansk / Lærer-\d{3} \| Musik / Lærer-\d{3} \| Engelsk / [A-Z]{3}");
	}

	/// <summary>The made-up scan from the schedule import's tests. Runs the real pdftoppm and Tesseract.</summary>
	[Test]
	public async Task Apply_ScannedPdf_IsReadAndReplaced()
	{
		var folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator);
		var hasPrograms = new[] { "tesseract", "pdftoppm" }.All(program =>
			folders.Any(folder => File.Exists(Path.Combine(folder, program)) || File.Exists(Path.Combine(folder, program + ".exe"))));
		Skip.Unless(hasPrograms || Environment.GetEnvironmentVariable("REQUIRE_OCR") == "true", "Tesseract and pdftoppm aren't installed. CI has them.");
		await InitAsync("lærer;Sofie Lund\nlærer;Bo Krag");

		var output = await ApplyAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "scannet-skema.pdf"), "--accept-remaining");

		var text = await File.ReadAllTextAsync(Path.Combine(output, "fil-01.txt"));
		await Assert.That(text).Matches(@"08:00 - 08:45 \| Dansk / Lærer-\d{3} / Lokale 1");
		await Assert.That(text).DoesNotContain("Sofie");
		await Assert.That(text).DoesNotContain("Krag");
	}

	[Test]
	public async Task Apply_StopsAtNamesTheKeyDoesNotHave_UntilScanHasSettledThem()
	{
		await InitAsync(People);
		var file = Write("skema.csv", "Mandag;Dansk;Fatima Nguyen;QT\nTirsdag;Bikuben;Hanne;Odense");
		var output = Path.Combine(_folder, "ud");

		var blocked = await RunAsync(["apply", School, file, "--out", output]);
		await Assert.That(blocked.ExitCode).IsEqualTo(1);
		await Assert.That(blocked.Error).Contains("5 words");
		await Assert.That(Directory.Exists(output)).IsFalse();

		// Asked in the order Bikuben, Fatima, Nguyen, Odense, QT. Fatima's answer settles Nguyen too.
		var scan = await RunAsync(["scan", School, file], "i\nl Fatima Nguyen\nx\nl\n");
		await Assert.That(scan.Output).Contains("Nothing left to decide.");

		await Assert.That((await RunAsync(["apply", School, file, "--out", output])).ExitCode).IsEqualTo(0);
		await Assert.That(await File.ReadAllTextAsync(Path.Combine(output, "fil-01.csv")))
			.Matches(@"^Mandag;Dansk;Lærer-\d{3};[A-Z]{2}\nTirsdag;Bikuben;Lærer-\d{3};\[fjernet\]$");
	}

	[Test]
	[Arguments("April")]
	[Arguments("Dag")]
	[Arguments("Juni")]
	public async Task Apply_StopsAtANameThatIsAlsoAScheduleWord(string name)
	{
		await InitAsync(People);

		var blocked = await RunAsync(["apply", School, Write("skema.csv", $"Mandag;Dansk;{name}"), "--out", Path.Combine(_folder, "ud")]);

		await Assert.That(blocked.ExitCode).IsEqualTo(1);
		await Assert.That(blocked.Error).Contains("1 words");
	}

	[Test]
	public async Task Scan_CanGiveAMisreadNameToSomebodyWhoIsAlreadyThere()
	{
		await InitAsync("lærer;Hanne Berg");
		var file = Write("skema.csv", "Hanne Berg;Hannc");

		await Assert.That((await RunAsync(["scan", School, file], "l Hanne Berg\n")).ExitCode).IsEqualTo(0);

		var cells = (await File.ReadAllTextAsync(Path.Combine(await ApplyAsync(file), "fil-01.csv"))).Split(';');
		await Assert.That(cells[1]).IsEqualTo(cells[0]);
	}

	[Test]
	public async Task Scan_LeavesUnansweredWordsUndecided_AndAcceptRemainingCountsThem()
	{
		await InitAsync(People);
		var file = Write("skema.csv", "Mandag;Fatima");

		var scan = await RunAsync(["scan", School, file]);
		await Assert.That(scan.ExitCode).IsEqualTo(1);
		await Assert.That(scan.Output).Contains("1 words left to decide.");

		var output = await ApplyAsync(file, "--accept-remaining");
		var manifest = await File.ReadAllTextAsync(Path.Combine(output, "manifest.json"));
		await Assert.That(JsonDocument.Parse(manifest).RootElement.GetProperty("undecided").GetInt32()).IsEqualTo(1);
		await Assert.That(manifest).DoesNotContain("Fatima");
		await Assert.That(manifest).DoesNotContain("skema.csv");
	}

	[Test]
	[Arguments("Hanne", "name or initials")]
	[Arguments("xx kirkegaards xx", "name or initials")]
	[Arguments("7bEmma2", "name or initials")]
	[Arguments("skemaHanne", "name or initials")]
	[Arguments("skemahanne", "name or initials")]
	[Arguments("daghanne", "name or initials")]
	[Arguments("hannejuni", "name or initials")]
	[Arguments("H.M.K.", "name or initials")]
	[Arguments("H M K", "name or initials")]
	[Arguments("A B H M K C", "name or initials: HMK")]
	[Arguments("HMK", "name or initials")]
	[Arguments("Lærkely", "name or initials")]
	[Arguments("skolevej 12", "school detail")]
	[Arguments("ny@example.com", "email")]
	[Arguments("010112 1234", "CPR")]
	[Arguments("+45 20304050", "phone")]
	[Arguments("2030-4050", "phone")]
	[Arguments("20.30.40.50", "phone")]
	[Arguments("Birkevej 7", "street address")]
	public async Task Verify_FailsWhenSomethingRealIsPutBack(string real, string problem)
	{
		await InitAsync(People);
		var output = await ApplyAsync(Write("skema.csv", "Mandag;Dansk"));
		await Assert.That((await RunAsync(["verify", School, output])).ExitCode).IsEqualTo(0);

		await File.WriteAllTextAsync(Path.Combine(output, "ekstra.txt"), $"Mandag {real}");

		var result = await RunAsync(["verify", School, output]);
		await Assert.That(result.ExitCode).IsEqualTo(1);
		await Assert.That(result.Error).Contains(problem);
	}

	[Test]
	[Arguments("""{"name":"S\u00f8ren"}""", "name or initials: Søren")]
	[Arguments("""{"a":[{"S\u00f8ren":1}]}""", "name or initials: Søren")]
	[Arguments("""{"tlf":20304050}""", "phone")]
	[Arguments("""{"name":""", "not valid JSON")]
	[Arguments("""{"name":"\ud800"}""", "not valid JSON")]
	public async Task Verify_ReadsJsonAsAProgramWould(string json, string problem)
	{
		await InitAsync(People);
		var output = await ApplyAsync(Write("skema.csv", "Mandag;Dansk"));
		await File.WriteAllTextAsync(Path.Combine(output, "ekstra.json"), json);

		var result = await RunAsync(["verify", School, output]);

		await Assert.That(result.ExitCode).IsEqualTo(1);
		await Assert.That(result.Error).Contains(problem);
	}

	/// <summary>The places the schedule import never looks, so its own reading can't tell.</summary>
	[Test]
	[Arguments(1252, "name or initials: Søren")]
	[Arguments(1201, "known encoding")]
	public async Task Verify_ReadsAFileSavedInAnotherEncoding(int codePage, string problem)
	{
		await InitAsync("lærer;Søren Berg");
		var output = await ApplyAsync(Write("skema.csv", "Mandag;Dansk"));
		var encoding = CodePagesEncodingProvider.Instance.GetEncoding(codePage) ?? Encoding.GetEncoding(codePage);
		await File.WriteAllBytesAsync(Path.Combine(output, "fil-01.csv"), encoding.GetBytes("Mandag;Søren"));

		var result = await RunAsync(["verify", School, output]);

		await Assert.That(result.ExitCode).IsEqualTo(1);
		await Assert.That(result.Error).Contains(problem);
	}

	[Test]
	public async Task Verify_ReadsAllOfAWorkbook()
	{
		await InitAsync(People);
		var output = await ApplyAsync(Write("skema.csv", "Mandag;Dansk"));
		(string Problem, Action<XLWorkbook, IXLWorksheet> Change)[] places =
		[
			("", (_, _) => { }),
			("comments", (_, sheet) => sheet.Cell("A1").CreateComment().AddText("Ring til mor")),
			("sheet1.xml: oddHeader", (_, sheet) => sheet.PageSetup.Header.Left.AddText("Hanne")),
			("psmdcp: name or initials: Hanne", (workbook, _) => workbook.Properties.Title = "Hanne"),
			("workbook.xml: name or initials: Hanne", (_, sheet) => sheet.Name = "Hanne"),
			("styles.xml: name or initials: Hanne", (_, sheet) => sheet.Cell("A2").SetValue(5).Style.NumberFormat.Format = "\"Hanne \"0"),
			("styles.xml: name or initials: Hanne", (_, sheet) => sheet.Cell("A1").Style.Font.FontName = "Hanne"),
			("sharedStrings.xml: name or initials: Hanne", (workbook, _) => workbook.Worksheets.Add("Skjult").Hide().Cell("A1").Value = "Hanne"),
			("sheet1.xml: dataValidation", (_, sheet) => sheet.Cell("A3").CreateDataValidation().List("\"Hanne,Bo\"")),
		];
		foreach (var (problem, change) in places)
		{
			var path = Path.Combine(output, "ekstra.xlsx");
			using (var workbook = new XLWorkbook())
			{
				var sheet = workbook.Worksheets.Add("Ark-1");
				sheet.Cell("A1").Value = "Mandag";
				change(workbook, sheet);
				workbook.SaveAs(path);
			}

			var result = await RunAsync(["verify", School, output]);
			await Assert.That(result.ExitCode).IsEqualTo(problem.Length > 0 ? 1 : 0).Because(result.Error);
			await Assert.That(result.Error).Contains(problem);
		}
	}

	[Test]
	public async Task Restore_PutsTheRealNamesBack()
	{
		await InitAsync(People + "\nlærer;Hans \"Basse\" Berg;HaBe");
		var output = await ApplyAsync(Write("navne.csv", "Hanne Marie Kirkegård;HMK;hanne@laerkely.dk\nHans \"Basse\" Berg;HaBe\nLærkely Friskole;Jensen;Bo_Krag_BO\n"));
		var rows = (await File.ReadAllTextAsync(Path.Combine(output, "fil-01.csv"))).Split('\n').Select(line => line.Split(';')).ToList();
		var answer = Write("svar.json", JsonSerializer.Serialize(new { a = rows[0], b = rows[1], c = rows[2] }));

		var result = await RunAsync(["restore", School, answer]);

		await Assert.That(result.ExitCode).IsEqualTo(0).Because(result.Error);
		var restored = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(_folder, "svar.restored.json"))).RootElement;
		await Assert.That(Strings(restored, "a")).IsEquivalentTo(["Hanne Marie Kirkegård", "HMK", "hanne@laerkely.dk"]);
		await Assert.That(Strings(restored, "b")).IsEquivalentTo(["Hans \"Basse\" Berg", "HaBe"]);
		await Assert.That(Strings(restored, "c")).IsEquivalentTo(["Lærkely Friskole", "Jensen", "Bo Krag_Bo Krag_BO"]);

		static List<string> Strings(JsonElement json, string property) => [.. json.GetProperty(property).EnumerateArray().Select(x => x.GetString()!)];
	}

	[Test]
	public async Task Restore_QuotesACsvCellWhenTheNameNeedsIt()
	{
		await InitAsync("lærer;Hans \"Basse\" Berg");
		var id = KeyJson(School).GetProperty("people")[0].GetProperty("id").GetString()!;

		await Assert.That((await RunAsync(["restore", School, Write("svar.csv", $"\"{id}\";Mandag\n{id};\"Tirsdag\"")])).ExitCode).IsEqualTo(0);

		await Assert.That(await File.ReadAllTextAsync(Path.Combine(_folder, "svar.restored.csv")))
			.IsEqualTo("\"Hans \"\"Basse\"\" Berg\";Mandag\n\"Hans \"\"Basse\"\" Berg\";\"Tirsdag\"");
	}

	[Test]
	public async Task Restore_RefusesAnIdentifierTheAgentMadeUp()
	{
		await InitAsync("lærer;Hanne Berg");
		var known = KeyJson(School).GetProperty("people")[0].GetProperty("id").GetString()!;
		var madeUp = known == "Lærer-099" ? "Lærer-098" : "Lærer-099";

		var result = await RunAsync(["restore", School, Write("svar.csv", $"{known};{madeUp}")]);

		await Assert.That(result.ExitCode).IsEqualTo(1);
		await Assert.That(result.Error).Contains(madeUp);
		await Assert.That(result.Error).DoesNotContain(known);
		await Assert.That(File.Exists(Path.Combine(_folder, "svar.restored.csv"))).IsFalse();
	}

	[Test]
	public async Task Names_FromOurExport_AddsEveryoneAndTheSchool()
	{
		var export = Path.Combine(_folder, "export.zip");
		using (var zip = ZipFile.Open(export, ZipArchiveMode.Create))
		{
			Add(zip, "Schools", "Id;Name;ContactEmail\n1;Lærkely Friskole;kontor@laerkely.dk");
			Add(zip, "Staff", "Id;Name;Email;Role\n1;Hanne Berg;hb@laerkely.dk;Teacher\n2;Bo Krag;;Aide\n3;Ida Vind;;Substitute");
			Add(zip, "Parents", "Id;Name;Email;Address;City\n1;Lone Dahl;lone@example.com;Birkevej 7;Hammel");
			Add(zip, "Students", "Id;Name\n1;Emma Dahl");
			Add(zip, "BoardMembers", "Id;Name;Email\n1;Per Friis;per@example.com");
			Add(zip, "Rooms", "Id;Name\n1;Sløjdhuset\n2;12");
		}

		await InitAsync("");
		var names = await RunAsync(["names", School, "--from", export, "--rooms"]);
		await Assert.That(names.Output).Contains("6 people").And.Contains("1 rooms");

		var output = await ApplyAsync(Write("a.csv", "Hanne Berg;Bo Krag;Ida Vind;Lone Dahl;Emma Dahl;Per Friis;Sløjdhuset;12;Lærkely Friskole;Birkevej;Hammel"));

		await Assert.That(await File.ReadAllTextAsync(Path.Combine(output, "fil-01.csv"))).Matches(
			@"^Lærer-\d{3};Pædagog-\d{3};Vikar-\d{3};Forælder-\d{4};Elev-\d{4};Bestyrelse-\d{3};Rum-\d{3};12;Skole-A;\[fjernet\];\[fjernet\]$");

		static void Add(ZipArchive zip, string table, string csv)
		{
			using var writer = new StreamWriter(zip.CreateEntry($"data/{table}.csv").Open(), new UTF8Encoding(true));
			writer.Write(csv);
		}
	}

	[Test]
	public async Task Names_FromTheSchoolsOwnList_FindsTheColumns()
	{
		await InitAsync("");
		var list = Path.Combine(_folder, "personale.csv");
		// Excel in Danish saves CSV as Windows-1252.
		await File.WriteAllBytesAsync(list, CodePagesEncodingProvider.Instance.GetEncoding(1252)!.GetBytes(
			"Personale 2026\nInit.;Efternavn;Fornavn;Stilling\nSØR;Østergård;Søren;Pædagog\nLB;Berg;Lis;Skoleleder"));
		await Assert.That((await RunAsync(["names", School, "--from", list])).ExitCode).IsEqualTo(0);

		var output = await ApplyAsync(Write("a.csv", "Søren Østergård;SØR;Lis Berg;LB"));

		await Assert.That(await File.ReadAllTextAsync(Path.Combine(output, "fil-01.csv"))).Matches(@"^Pædagog-\d{3};[A-Z]{3};Lærer-\d{3};[A-Z]{2}$");
	}

	[Test]
	public async Task KeyAndFilesWithNames_AreRefusedInsideAGitRepo()
	{
		await InitAsync(People);
		var repo = Directory.CreateDirectory(Path.Combine(_folder, "repo", "under")).FullName;
		// A worktree has a file called .git, not a folder.
		await File.WriteAllTextAsync(Path.Combine(_folder, "repo", ".git"), "gitdir: x");
		var file = Write("skema.csv", "Mandag;Dansk");

		var apply = await RunAsync(["apply", School, file, "--out", Path.Combine(repo, "ud")]);
		await Assert.That(apply.ExitCode).IsEqualTo(1);
		await Assert.That(Directory.Exists(Path.Combine(repo, "ud"))).IsFalse();

		var answer = Path.Combine(repo, "svar.txt");
		await File.WriteAllTextAsync(answer, "Skole-A");
		await Assert.That((await RunAsync(["restore", School, answer])).ExitCode).IsEqualTo(1);

		var init = await RunAsync(["init", "ny"], home: repo);
		await Assert.That(init.ExitCode).IsEqualTo(1);
		await Assert.That(init.Error).Contains("git repo");
		await Assert.That(Directory.Exists(Path.Combine(repo, "ny"))).IsFalse();
	}

	[Test]
	public async Task Forget_DeletesTheKeyAndTheOriginals_OnlyWhenConfirmed()
	{
		await InitAsync(People);
		var original = Write("skema.csv", "Mandag;Dansk");
		var reused = Write("andet.csv", "Mandag;Dansk");
		await ApplyAsync([original, reused]);
		await File.WriteAllTextAsync(reused, "En anden skoles fil under samme navn");

		var refused = await RunAsync(["forget", School], "ja\n");
		await Assert.That(refused.ExitCode).IsEqualTo(1);
		await Assert.That(refused.Output).Contains(original);
		await Assert.That(File.Exists(original)).IsTrue();
		await Assert.That(Directory.Exists(Path.Combine(_folder, "home", School))).IsTrue();

		await Assert.That((await RunAsync(["forget", School], School + "\n")).ExitCode).IsEqualTo(0);
		await Assert.That(File.Exists(original)).IsFalse();
		await Assert.That(File.Exists(reused)).IsTrue();
		await Assert.That(Directory.Exists(Path.Combine(_folder, "home", School))).IsFalse();
	}

	[Test]
	public async Task Forget_KeepsAFileThatChangesWhileItWaits_AndNothingElseCanRunMeanwhile()
	{
		await InitAsync(People);
		var original = Write("skema.csv", "Mandag;Dansk");
		await ApplyAsync(original);

		using var forget = Start(["forget", School]);
		var shown = new StringBuilder();
		while (!shown.ToString().Contains("to go on"))
		{
			var read = forget.StandardOutput.Read();
			await Assert.That(read).IsNotEqualTo(-1).Because(shown.ToString());
			shown.Append((char)read);
		}

		var other = await RunAsync(["verify", School, _folder]);
		await Assert.That(other.ExitCode).IsEqualTo(1);
		await Assert.That(other.Error).Contains("Another command is running");

		await File.WriteAllTextAsync(original, "Gemt imens");
		await forget.StandardInput.WriteLineAsync(School);
		forget.StandardInput.Close();
		var output = await forget.StandardOutput.ReadToEndAsync();
		await forget.WaitForExitAsync();

		await Assert.That(output).Contains("Changed since");
		await Assert.That(await File.ReadAllTextAsync(original)).IsEqualTo("Gemt imens");
	}

	[Test]
	public async Task RefusesToRunForClaude()
	{
		await InitAsync(People);

		var result = await RunAsync(["scan", School, Write("a.csv", "Hanne")], claude: true);

		await Assert.That(result.ExitCode).IsEqualTo(1);
		await Assert.That(result.Output).IsEmpty();
		await Assert.That(result.Error).Contains("Claude");
	}

	/// <summary>
	/// The tool references the API project, which can do everything. So it may only use what is listed here, and
	/// nothing from System.Net.
	/// </summary>
	[Test]
	public async Task HasNoNetworkCode()
	{
		using var assembly = new PEReader(File.OpenRead(ToolPath));
		var metadata = assembly.GetMetadataReader();
		var used = metadata.TypeReferences.Select(metadata.GetTypeReference)
			.Select(t => (Namespace: metadata.GetString(t.Namespace), Name: metadata.GetString(t.Name)))
			.ToList();

		await Assert.That(used.Where(t => t.Namespace.StartsWith("System.Net", StringComparison.Ordinal))).IsEmpty();
		await Assert.That(used.Where(t => t.Namespace.StartsWith("Skoleoverblikket.Api", StringComparison.Ordinal)).Select(t => t.Name).Order())
			.IsEquivalentTo(["PageContent", "PiiRedactor", "RedactedText", "ScheduleFileReader", "ScheduleOcr"]);
		await Assert.That(used.Where(t => t.Namespace.StartsWith("Microsoft.Extensions.", StringComparison.Ordinal)).Select(t => t.Namespace).Distinct())
			.IsEquivalentTo(["Microsoft.Extensions.Logging", "Microsoft.Extensions.Logging.Abstractions"]);
	}

	private static string ToolPath => Path.Combine(AppContext.BaseDirectory, "Skoleoverblikket.Pseudonymize.dll");

	private async Task InitAsync(string people, string school = School)
	{
		await Assert.That((await RunAsync(["init", school])).ExitCode).IsEqualTo(0);
		if (people.Length > 0)
		{
			var names = await RunAsync(["names", school, "--from", "-"], people);
			await Assert.That(names.ExitCode).IsEqualTo(0).Because(names.Error);
		}
	}

	private Task<string> ApplyAsync(string file, params string[] options) => ApplyAsync([file], options);

	private async Task<string> ApplyAsync(string[] files, params string[] options)
	{
		var output = Path.Combine(_folder, $"ud-{Guid.NewGuid():N}");
		var result = await RunAsync(["apply", School, .. files, "--out", output, .. options]);
		await Assert.That(result.ExitCode).IsEqualTo(0).Because(result.Error);
		return output;
	}

	private JsonElement KeyJson(string school) =>
		JsonDocument.Parse(File.ReadAllText(Path.Combine(_folder, "home", school, "key.json"))).RootElement;

	private string Write(string name, string content)
	{
		var path = Path.Combine(_folder, name);
		File.WriteAllText(path, content.ReplaceLineEndings("\n"));
		return path;
	}

	private string Pdf(string name, params (string Text, double X, double Y)[] texts)
	{
		var pdf = new PdfDocumentBuilder();
		var font = pdf.AddStandard14Font(Standard14Font.Helvetica);
		var page = pdf.AddPage(PageSize.A4);
		foreach (var (text, x, y) in texts)
		{
			page.AddText(text, 10, new PdfPoint(x, y), font);
		}

		var path = Path.Combine(_folder, name);
		File.WriteAllBytes(path, pdf.Build());
		return path;
	}

	private async Task<(int ExitCode, string Output, string Error)> RunAsync(string[] arguments, string input = "", string? home = null, bool claude = false)
	{
		using var process = Start(arguments, home, claude);
		await process.StandardInput.WriteAsync(input);
		process.StandardInput.Close();
		var output = process.StandardOutput.ReadToEndAsync();
		var error = process.StandardError.ReadToEndAsync();
		await process.WaitForExitAsync();
		return (process.ExitCode, await output, await error);
	}

	private Process Start(string[] arguments, string? home = null, bool claude = false)
	{
		var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
		var start = new ProcessStartInfo("dotnet", [ToolPath, .. arguments])
		{
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			StandardInputEncoding = utf8,
			StandardOutputEncoding = utf8,
			StandardErrorEncoding = utf8,
			WorkingDirectory = _folder,
		};
		start.Environment["PSEUDONYMIZE_HOME"] = home ?? Path.Combine(_folder, "home");
		start.Environment["CLAUDECODE"] = claude ? "1" : null;
		return Process.Start(start)!;
	}
}
