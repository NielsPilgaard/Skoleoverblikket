using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Skoleoverblikket.Api.Controllers;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.IntegrationTests.Infrastructure;
using Skoleoverblikket.Api.Llm;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Services;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace Skoleoverblikket.Api.IntegrationTests;

/// <summary>
/// Importing an old schedule: what is sent to the language model (never a registered name), how its answer is
/// matched to the school's own fag, lærere, lokaler and lesson times, and who may use it. The model is a stub.
/// </summary>
[ClassDataSource<ApiFactory>(Shared = SharedType.PerTestSession)]
public sealed class SchemaImportTests(ApiFactory factory)
{
	private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
	{
		Converters = { new JsonStringEnumConverter() },
	};

	private readonly Guid _tenantId = Guid.NewGuid();

	// In every prompt, so the stub can tell the tests apart.
	private readonly string _className = $"5.{Guid.NewGuid():N}";

	private HttpClient _admin = null!;
	private Guid _classId;
	private Guid _schemaId;
	private TimeSlotDto[] _lessons = null!;

	[Before(Test)]
	public async Task SetUp()
	{
		await TestDataBuilder.CreateSchoolAsync(factory.Services, _tenantId, adminSubject: "admin-subject");
		_admin = Client(factory, _tenantId);
		var (klass, schema) = await TestDataBuilder.CreateClassWithSchemaAsync(factory.Services, _tenantId, _className);
		(_classId, _schemaId) = (klass.Id, schema.Id);
		_lessons =
		[
			await TestDataBuilder.CreateTimeSlotAsync(factory.Services, _tenantId, new(8, 0), new(8, 45), 1),
			await TestDataBuilder.CreateTimeSlotAsync(factory.Services, _tenantId, new(8, 45), new(9, 30), 2),
			await TestDataBuilder.CreateTimeSlotAsync(factory.Services, _tenantId, new(9, 50), new(10, 35), 3),
		];
	}

	[Test]
	public async Task Import_MatchesNamesAndTimes_AndSavesNothing()
	{
		var danish = await TestDataBuilder.CreateCourseAsync(factory.Services, _tenantId, "Dansk");
		var mette = await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Mette Holm Jensen");
		await TestDataBuilder.CreateRoomAsync(factory.Services, _tenantId, "Lokale 1");
		var room12 = await TestDataBuilder.CreateRoomAsync(factory.Services, _tenantId, "Lokale 12");
		Answer(
			Lesson("Mandag", "Dansk", "MHJ", "12", start: "08:00", end: "09:30"),
			Lesson("Tirsdag", "dansk", "Mette", "Lokale 12", start: "09.50"),
			Lesson("Onsdag", "Dansk", "MJ", "Lokale 12", lesson: "2. lektion"));

		var slots = await ImportAsync("skema.csv", "Dansk");

		// The double lesson fills two time slots.
		await Assert.That(slots.Select(s => (s.Weekday, s.TimeSlotId))).IsEquivalentTo(new (DayOfWeek, Guid?)[]
		{
			(DayOfWeek.Monday, _lessons[0].Id),
			(DayOfWeek.Monday, _lessons[1].Id),
			(DayOfWeek.Tuesday, _lessons[2].Id),
			(DayOfWeek.Wednesday, _lessons[1].Id),
		});
		await Assert.That(slots.All(s => s.CourseId == danish.Id && s.TeacherId == mette.Id && s.RoomId == room12.Id)).IsTrue();

		var saved = await _admin.GetFromJsonAsync<List<SchemaSlotDto>>($"{SchemaUrl}/slots", Json);
		await Assert.That(saved!).IsEmpty();
	}

	[Test]
	public async Task Import_LeavesUnknownAndAmbiguousNamesForTheAdmin()
	{
		await TestDataBuilder.CreateCourseAsync(factory.Services, _tenantId, "Dansk");
		await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Mette Hansen");
		await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Mette Holm");
		await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Line Madsen");
		await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Pia Pædagog", StaffRole.Aide);
		await TestDataBuilder.CreateRoomAsync(factory.Services, _tenantId, "Lokale 11");
		Answer(
			Lesson("Mandag", "Tysk", "MH", "Lokale 1", lesson: "1"),
			Lesson("Tirsdag", "Dansk", "Mette", "Lokale 12", lesson: "1"),
			Lesson("Onsdag", "Dansk", "Lise Madsen", null, lesson: "1"),
			Lesson("Torsdag", "Dansk", "Pia Pædagog", null, lesson: "1"),
			Lesson("Fredag", "Dansk", null, null, lesson: "1"));

		var slots = await ImportAsync("skema.csv", "x");

		await Assert.That(slots[0].CourseId).IsNull();
		await Assert.That(slots[0].CourseName).IsEqualTo("Tysk");
		await Assert.That(slots.Skip(1).All(s => s.CourseId is not null)).IsTrue();
		await Assert.That(slots.All(s => s.TeacherId is null && s.RoomId is null)).IsTrue();
		await Assert.That(slots.Select(s => s.TeacherName)).IsEquivalentTo(new[] { "MH", "Mette", "Lise Madsen", "Pia Pædagog", null });
		await Assert.That(slots[1].RoomName).IsEqualTo("Lokale 12");
	}

	[Test]
	public async Task Import_LessonsThatFitNoFreeTimeSlot_AreReturnedWithoutOne()
	{
		Answer(
			Lesson("Mandag", "Dansk", null, null, start: "08:00", end: "08:45"),
			Lesson("Mandag", "Engelsk", null, null, start: "08:00", end: "08:45"),
			Lesson("Mandag", "Idræt", null, null, start: "14:00", end: "14:45"),
			Lesson("Mandag", "Musik", null, null, lesson: "9"));

		var slots = await ImportAsync("skema.csv", "x");

		await Assert.That(slots.Select(s => (s.CourseName, s.TimeSlotId, s.FileTime))).IsEquivalentTo(new (string, Guid?, string)[]
		{
			("Dansk", _lessons[0].Id, "08:00–08:45"),
			("Engelsk", null, "08:00–08:45"),
			("Idræt", null, "14:00–14:45"),
			("Musik", null, "9"),
		});
	}

	[Test]
	public async Task Import_DoubleLessonWithOneHalfTaken_AlsoListsItWithoutATimeSlot()
	{
		Answer(
			Lesson("Mandag", "Engelsk", null, null, start: "08:00", end: "08:45"),
			Lesson("Mandag", "Dansk", null, null, start: "08:00", end: "09:30"));

		var slots = await ImportAsync("skema.csv", "x");

		await Assert.That(slots.Select(s => (s.CourseName, s.TimeSlotId))).IsEquivalentTo(new (string, Guid?)[]
		{
			("Engelsk", _lessons[0].Id),
			("Dansk", _lessons[1].Id),
			("Dansk", null),
		});
	}

	[Test]
	[Arguments("1. og 3. lektion", new[] { 0, 2 })]
	[Arguments("1+2", new[] { 0, 1 })]
	[Arguments("1.-3.", new[] { 0, 1, 2 })]
	public async Task Import_LessonNumbers_AreAListOrARange(string label, int[] expected)
	{
		Answer(Lesson("Mandag", "Dansk", null, null, lesson: label));

		var slots = await ImportAsync("skema.csv", "x");

		await Assert.That(slots.Select(s => s.TimeSlotId)).IsEquivalentTo(expected.Select(i => (Guid?)_lessons[i].Id));
	}

	[Test]
	public async Task Import_NeverSendsNamesOrContactDetailsToTheModel()
	{
		var mette = await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Mette Holm Jensen");
		await _admin.PostAsJsonAsync("/api/v1/students", new { name = "Lukas Friis", classId = _classId, isEnrolledInSfo = false });
		Answer(Lesson("Mandag", "Dansk", "kode", null, lesson: "1"));
		const string File = "Dansk;METTE HOLM JENSEN;22345678\nMatematik;Mette;mette@skole.dk\nStøtte til Lukas Friis;Lukas;010215-1234\nTur i maj;Vikar";

		await ImportAsync("skema.csv", File);

		var prompt = factory.Llm.Prompts(_className).Single();
		foreach (var personal in new[] { "Mette", "METTE", "Holm", "Lukas", "Friis", "22345678", "mette@skole.dk", "010215" })
		{
			await Assert.That(prompt).DoesNotContain(personal);
		}

		await Assert.That(prompt).Contains("Tur i maj");

		// The code the model saw instead of the name becomes the lærer again.
		var code = prompt.Split('\n').First(l => l.StartsWith("Dansk;", StringComparison.Ordinal)).Split(';')[1];
		Answer(Lesson("Mandag", "Dansk", code, null, lesson: "1"));
		var slot = (await ImportAsync("skema.csv", File)).Single();
		await Assert.That(slot.TeacherId).IsEqualTo(mette.Id);
		await Assert.That(slot.TeacherName).IsEqualTo("Mette Holm Jensen");
	}

	[Test]
	public async Task Import_TimesOnOneLine_AreNotTakenForAPhoneNumber()
	{
		Answer(Lesson("Mandag", "Dansk", null, null, lesson: "1"));

		await ImportAsync("skema.csv", "0800 0845;Dansk\n08 45 09 30;Musik\nRing 20304050;+45 12 34 56 78;0045 12345678");

		var prompt = factory.Llm.Prompts(_className).Single();
		await Assert.That(prompt).Contains("0800 0845;Dansk");
		await Assert.That(prompt).Contains("08 45 09 30;Musik");
		foreach (var phone in new[] { "20304050", "12 34 56 78", "12345678" })
		{
			await Assert.That(prompt).DoesNotContain(phone);
		}
	}

	[Test]
	[Arguments("2000\n2045\n2130;Dansk")]
	[Arguments("20 00\r\n20 45;Dansk")]
	[Arguments("2000\n\n2045;Dansk")]
	[Arguments("Dansk;24\n08 45 09 30;Musik")]
	[Arguments("Dansk;3104\n0800 - 0845;Musik")]
	public async Task Import_TimesBelowEachOther_AreNotTakenForAPhoneNumber(string file)
	{
		Answer(Lesson("Mandag", "Dansk", null, null, lesson: "1"));

		await ImportAsync("skema.csv", file);

		await Assert.That(factory.Llm.Prompts(_className).Single()).Contains(file);
	}

	[Test]
	[Arguments("2030\n4050", "\n")]
	[Arguments("20\r\n30 40 50", "\r\n")]
	[Arguments("20 30 \n 40 50", "\n")]
	[Arguments("20 30 40\n\n50", "\n\n")]
	[Arguments("+45 2000\n2045", "\n")]
	public async Task Import_RedactsPhoneNumbersSplitOverLines_AndKeepsTheLineBreaks(string phone, string lineBreaks)
	{
		Answer(Lesson("Mandag", "Dansk", null, null, lesson: "1"));

		await ImportAsync("skema.csv", $"Dansk;Ring {phone};Musik");

		await Assert.That(factory.Llm.Prompts(_className).Single()).Contains($"Dansk;Ring [fjernet]{lineBreaks};Musik");
	}

	[Test]
	public async Task Import_RedactsLowercaseFullNames_AndNamesSeveralStaffShare()
	{
		await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Sofie Lund");
		await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Anna Jensen");
		await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Anna Jensen");
		await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Mette Hansen");
		await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Mette Holm");
		const string File = "Dansk;sofie lund\nMusik;Anna Jensen\nTysk;Mette";
		Answer(Lesson("Mandag", "Dansk", null, null, lesson: "1"));

		await ImportAsync("skema.csv", File);

		var prompt = factory.Llm.Prompts(_className).Single();
		foreach (var name in new[] { "sofie", "lund", "Anna", "Jensen", "Mette" })
		{
			await Assert.That(prompt).DoesNotContain(name);
		}

		// Which of them it is stays the admin's choice, and the admin sees the name, not the code.
		string CodeFor(string course) => prompt.Split('\n').First(l => l.StartsWith($"{course};", StringComparison.Ordinal)).Split(';')[1].Trim();
		Answer(
			Lesson("Mandag", "Musik", CodeFor("Musik"), null, lesson: "1"),
			Lesson("Tirsdag", "Tysk", CodeFor("Tysk"), null, lesson: "1"));
		var slots = await ImportAsync("skema.csv", File);
		await Assert.That(slots.Select(s => (s.TeacherName, s.TeacherId))).IsEquivalentTo(new (string?, Guid?)[]
		{
			("Anna Jensen", null),
			("Mette", null),
		});
	}

	[Test]
	public async Task Import_Csv_SavedByDanishExcel_KeepsItsCharacters()
	{
		Answer(Lesson("Mandag", "Dansk", null, null, lesson: "1"));

		// "08:00–08:45;Idræt" in Windows-1252.
		var response = await PostAsync(_admin, SchemaUrl, "skema.csv", [.. "08:00"u8, 0x96, .. "08:45;Idr"u8, 0xE6, .. "t"u8]);

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(factory.Llm.Prompts(_className).Single()).Contains("08:00–08:45;Idræt");
	}

	[Test]
	public async Task Import_Csv_SavedAsUtf16_IsReadAndRedacted()
	{
		await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Mette Kjær");
		Answer(Lesson("Mandag", "Dansk", null, null, lesson: "1"));
		const string File = "08:00;Idræt;Mette Kjær";

		var response = await PostAsync(_admin, SchemaUrl, "skema.csv", [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(File)]);

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var prompt = factory.Llm.Prompts(_className).Single();
		await Assert.That(prompt).Contains("08:00;Idræt;Medarbejder-");

		// Without its first bytes it can't be told apart from Windows-1252, and the name would be sent as "M e t t e".
		response = await PostAsync(_admin, SchemaUrl, "skema.csv", Encoding.Unicode.GetBytes(File));
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.UnprocessableEntity);
		await Assert.That(factory.Llm.Prompts(_className).Count).IsEqualTo(1);
	}

	[Test]
	public async Task Import_RedactsNames_HoweverTheFileWritesTheirLetters()
	{
		await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Sofie Lund");
		await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Åse Holm");
		await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Magdalene Friis");
		Answer(Lesson("Mandag", "Dansk", null, null, lesson: "1"));

		// "fi" as one sign, "Å" as an "A" and a ring, and an invisible hyphen.
		await ImportAsync("skema.csv", "Dansk;So\uFB01e\nMusik;A\u030Ase\nTysk;Magda\u00ADlene");

		var prompt = factory.Llm.Prompts(_className).Single();
		foreach (var course in new[] { "Dansk", "Musik", "Tysk" })
		{
			await Assert.That(prompt).Contains($"{course};Medarbejder-");
		}
	}

	[Test]
	public async Task Import_Excel_ReadsOnlyTheClassSheet_AndFillsMergedCells()
	{
		Answer(Lesson("Mandag", "Dansk", null, null, lesson: "1"));
		using var workbook = new XLWorkbook();
		workbook.AddWorksheet("4.a").Cell(1, 1).Value = "Andet skema";
		// Excel allows 31 characters in a sheet name, so this klasse gets a short one.
		var klass = await TestDataBuilder.CreateClassWithSchemaAsync(factory.Services, _tenantId, $"6.{_className[2..14]}");
		factory.Llm.Answer(klass.klass.Name, AnswerJson(Lesson("Mandag", "Dansk", null, null, lesson: "1")));
		var sheet = workbook.AddWorksheet($"{klass.klass.Name} klasse");
		sheet.Cell(1, 2).Value = "Mandag";
		sheet.Cell(2, 1).Value = "1.";
		sheet.Cell(3, 1).Value = "2.";
		sheet.Cell(2, 2).Value = "Dansk\nMHJ";
		sheet.Range(2, 2, 3, 2).Merge();
		using var file = new MemoryStream();
		workbook.SaveAs(file);

		var response = await PostAsync(_admin, $"/api/v1/classes/{klass.klass.Id}/schemas/{klass.schema.Id}", "skema.xlsx", file.ToArray());

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var prompt = factory.Llm.Prompts(klass.klass.Name).Single();
		await Assert.That(prompt).Contains("1. | Dansk / MHJ");
		await Assert.That(prompt).Contains("2. | Dansk / MHJ");
		await Assert.That(prompt).DoesNotContain("Andet skema");
	}

	[Test]
	public async Task Import_Excel_LeavesOutWhatIsHidden()
	{
		Answer(Lesson("Mandag", "Dansk", null, null, lesson: "1"));
		using var workbook = new XLWorkbook();
		var sheet = workbook.AddWorksheet("Skema");
		sheet.Cell(1, 1).Value = "Dansk";
		sheet.Cell(1, 2).Value = "Skjult kolonne";
		sheet.Cell(1, 3).Value = "Musik";
		sheet.Cell(2, 1).Value = "Skjult række";
		sheet.Column(2).Hide();
		sheet.Row(2).Hide();
		var old = workbook.AddWorksheet("Sidste år");
		old.Cell(1, 1).Value = "Skjult ark";
		old.Hide();
		using var file = new MemoryStream();
		workbook.SaveAs(file);

		var response = await PostAsync(_admin, SchemaUrl, "skema.xlsx", file.ToArray());

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var prompt = factory.Llm.Prompts(_className).Single();
		await Assert.That(prompt).Contains("Dansk | Musik");
		await Assert.That(prompt).DoesNotContain("Skjult");
	}

	[Test]
	public async Task Import_Excel_RedactsNamesInSheetNames()
	{
		await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Sofie Lund");
		Answer(Lesson("Mandag", "Dansk", null, null, lesson: "1"));
		using var workbook = new XLWorkbook();
		workbook.AddWorksheet("Sofie Lund").Cell(1, 1).Value = "Mandag";
		using var file = new MemoryStream();
		workbook.SaveAs(file);

		var response = await PostAsync(_admin, SchemaUrl, "skema.xlsx", file.ToArray());

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var prompt = factory.Llm.Prompts(_className).Single();
		await Assert.That(prompt).Contains("Ark: Medarbejder-");
		await Assert.That(prompt).DoesNotContain("Sofie");
	}

	[Test]
	public async Task Import_Pdf_KeepsLessonsUnderTheirDay_AndFindsNamesSplitOverLines()
	{
		await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Sofie Lund");
		Answer(Lesson("Mandag", "Dansk", null, null, lesson: "1"));
		var pdf = new PdfDocumentBuilder();
		var font = pdf.AddStandard14Font(Standard14Font.Helvetica);
		var page = pdf.AddPage(PageSize.A4);
		void Write(string text, double x, double y) => page.AddText(text, 10, new PdfPoint(x, y), font);

		// Headers are centered over columns of different width, cells start at the left edge of theirs.
		foreach (var (day, center) in new[] { ("Mandag", 125), ("Tirsdag", 185), ("Onsdag", 305), ("Torsdag", 425) })
		{
			Write(day, center, 800);
		}

		Write("08:00", 40, 780);
		Write("Dansk", 110, 780);
		Write("Engelsk", 170, 780);
		Write("Historie", 230, 780);
		Write("Musik", 410, 780);
		Write("Sofie", 110, 768);
		Write("Lund", 110, 756);
		Write("Klassens lokale er ved siden af kontoret. MH er Sofie Lund, som har klassen om onsdagen.", 40, 700);

		var response = await PostAsync(_admin, SchemaUrl, "skema.pdf", pdf.Build());

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var prompt = factory.Llm.Prompts(_className).Single();
		await Assert.That(prompt).Contains("08:00 | Dansk | Engelsk | Historie | Musik");
		await Assert.That(prompt).Contains("Klassens lokale er ved siden af kontoret. MH er Medarbejder-");
		await Assert.That(prompt).DoesNotContain("Sofie");
		await Assert.That(prompt).DoesNotContain("Lund");
	}

	[Test]
	public async Task Import_Pdf_TimesBelowEachOther_AreNotTakenForAPhoneNumber()
	{
		Answer(Lesson("Mandag", "Dansk", null, null, lesson: "1"));
		var pdf = new PdfDocumentBuilder();
		var font = pdf.AddStandard14Font(Standard14Font.Helvetica);
		var page = pdf.AddPage(PageSize.A4);
		void Write(string text, double x, double y) => page.AddText(text, 10, new PdfPoint(x, y), font);
		Write("Mandag", 110, 800);
		Write("Tirsdag", 210, 800);
		Write("Onsdag", 310, 800);
		Write("0800", 40, 780);
		Write("Dansk", 110, 780);
		Write("0845", 40, 760);
		Write("Musik", 110, 760);
		Write("Ring 20 30 40 50", 210, 760);
		Write("2000", 40, 740);
		Write("Ring 2030", 210, 740);
		Write("4050", 210, 728);
		Write("2045", 40, 710);
		Write("Idræt", 110, 710);

		var response = await PostAsync(_admin, SchemaUrl, "skema.pdf", pdf.Build());

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		// The random klasse name can contain 2030 or 4050 itself.
		var prompt = factory.Llm.Prompts(_className).Single().Replace(_className, "");
		await Assert.That(prompt).Contains("0800 | Dansk");
		await Assert.That(prompt).Contains("0845 | Musik");
		await Assert.That(prompt).DoesNotContain("20 30 40 50");
		await Assert.That(prompt).Contains("2000 | ");
		await Assert.That(prompt).Contains("2045 | Idræt");
		await Assert.That(prompt).DoesNotContain("2030");
		await Assert.That(prompt).DoesNotContain("4050");
	}

	[Test]
	[Arguments("M", "T", "O", "T", "F")]
	[Arguments("Man.", "Tir.", "Ons.", "Tors.", "Fre.")]
	// Read by a scanner that took the O for a zero.
	[Arguments("Mandag", "Tirsdag", "0nsdag", "Torsdag", "Fredag")]
	public async Task Import_Pdf_FindsTheWeekdays_HoweverTheyAreWritten(string mon, string tue, string wed, string thu, string fri)
	{
		Answer(Lesson("Mandag", "Dansk", null, null, lesson: "1"));

		var response = await PostAsync(_admin, SchemaUrl, "skema.pdf", Pdf(
			[(mon, 110, 800), (tue, 210, 800), (wed, 310, 800), (thu, 410, 800), (fri, 510, 800),
			("08:00", 40, 780), ("Dansk", 110, 780), ("Musik", 410, 780)]));

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(factory.Llm.Prompts(_className).Single()).Contains("08:00 | Dansk |  |  | Musik | ");
	}

	[Test]
	public async Task Import_Pdf_ContinuedOnTheNextPage_KeepsItsColumns()
	{
		Answer(Lesson("Mandag", "Dansk", null, null, lesson: "1"));

		var response = await PostAsync(_admin, SchemaUrl, "skema.pdf", Pdf(
			[("Mandag", 110, 800), ("Tirsdag", 210, 800), ("Onsdag", 310, 800), ("08:00", 40, 780), ("Dansk", 110, 780)],
			[("08:45", 40, 800), ("Musik", 310, 800)],
			[("MH underviser kun i Musik", 40, 800)]));

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var prompt = factory.Llm.Prompts(_className).Single();
		await Assert.That(prompt).Contains("08:45 |  |  | Musik");
		await Assert.That(prompt).Contains("MH underviser kun i Musik");
	}

	[Test]
	public async Task Import_Pdf_WithTheLastWeekdaysOnAnotherPage_KeepsThemApart()
	{
		Answer(Lesson("Mandag", "Dansk", null, null, lesson: "1"));

		var response = await PostAsync(_admin, SchemaUrl, "skema.pdf", Pdf(
			[("Mandag", 110, 800), ("Tirsdag", 210, 800), ("Onsdag", 310, 800), ("08:00", 40, 780), ("Dansk", 110, 780)],
			[("Torsdag", 40, 800), ("Fredag", 140, 800), ("17. dec.", 40, 790), ("Musik", 140, 780)]));

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var prompt = factory.Llm.Prompts(_className).Single();
		await Assert.That(prompt).Contains(" | Torsdag | Fredag\n");
		await Assert.That(prompt).Contains(" |  | Musik");
	}

	[Test]
	public async Task Import_Pdf_TextOnItsSide_IsNotSent()
	{
		await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Sofie Lund");
		var pdf = new PdfDocumentBuilder();
		var page = pdf.AddPage(PageSize.A4);
		page.SetRotation(new PageRotationDegrees(90));
		page.AddText("Dansk Sofie Lund", 10, new PdfPoint(40, 700), pdf.AddStandard14Font(Standard14Font.Helvetica));

		var response = await PostAsync(_admin, SchemaUrl, "skema.pdf", pdf.Build());

		// Its letters are read apart or backwards, so the name would not be found and removed.
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.UnprocessableEntity);
		await Assert.That(factory.Llm.Prompts(_className)).IsEmpty();
	}

	[Test]
	public async Task Import_Pdf_TextAboveTheTime_StaysInItsRow()
	{
		Answer(Lesson("Mandag", "Dansk", null, null, lesson: "1"));

		// The times are in the middle of their rows, and the rows are too close to tell apart without the table line.
		var response = await PostAsync(_admin, SchemaUrl, "skema.pdf", Pdf(
			page => page.DrawLine(new PdfPoint(30, 756), new PdfPoint(400, 756)),
			[("Mandag", 110, 800), ("Tirsdag", 210, 800), ("Onsdag", 310, 800),
			("Dansk", 110, 784), ("08:00", 40, 772), ("SL", 110, 772), ("Engelsk", 210, 772), ("Lokale 1", 110, 760),
			("Musik", 110, 748), ("08:45", 40, 736), ("BK", 110, 736), ("Lokale 2", 110, 724)]));

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var prompt = factory.Llm.Prompts(_className).Single();
		await Assert.That(prompt).Contains("08:00 | Dansk / SL / Lokale 1 | Engelsk | ");
		await Assert.That(prompt).Contains("08:45 | Musik / BK / Lokale 2 |  | ");
	}

	[Test]
	public async Task Import_Pdf_WithAnUnreadableWeekday_KeepsItsLessonsApart()
	{
		Answer(Lesson("Mandag", "Dansk", null, null, lesson: "1"));

		var response = await PostAsync(_admin, SchemaUrl, "skema.pdf", Pdf(
			[("Mandag", 110, 800), ("Tirsdag", 210, 800), ("Gnxdxg", 310, 800), ("Torsdag", 410, 800), ("Fredag", 510, 800),
			("08:00", 40, 780), ("Musik", 210, 780), ("Dansk", 310, 780), ("Engelsk", 410, 780)]));

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var prompt = factory.Llm.Prompts(_className).Single();
		await Assert.That(prompt).Contains("Tirsdag | onsdag | Torsdag");
		await Assert.That(prompt).Contains("08:00 |  | Musik | Dansk | Engelsk | ");
	}

	[Test]
	public async Task Import_SameLessonInSeveralWeeks_IsSuggestedOnce()
	{
		var lesson = Lesson("Mandag", "Dansk", null, null, start: "08:00", end: "08:45");
		Answer(lesson, lesson);

		await Assert.That((await ImportAsync("skema.csv", "x")).Count).IsEqualTo(1);
	}

	[Test]
	public async Task Import_SameLessonWithoutATime_IsSuggestedEachTime()
	{
		var lesson = Lesson("Mandag", "Dansk", null, null);
		Answer(lesson, lesson);

		await Assert.That((await ImportAsync("skema.csv", "x")).Count).IsEqualTo(2);
	}

	[Test]
	public async Task Import_StaffNameOfOnlyInvisibleSigns_DoesNotStopTheImport()
	{
		await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "\u00AD\u200B");
		await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Sofie Lund");
		Answer(Lesson("Mandag", "Dansk", null, null, lesson: "1"));

		// The empty cell is where an empty name would match.
		await ImportAsync("skema.csv", "Mandag;;Dansk;Sofie Lund");

		await Assert.That(factory.Llm.Prompts(_className).Single()).DoesNotContain("Sofie");
	}

	[Test]
	public async Task Import_Pdf_WithTheEndTimeOnTheNextLine_KeepsEveryRow()
	{
		Answer(Lesson("Mandag", "Dansk", null, null, lesson: "1"));

		var response = await PostAsync(_admin, SchemaUrl, "skema.pdf", Pdf(
			[("Mandag", 110, 800), ("Tirsdag", 210, 800), ("Onsdag", 310, 800),
			("08:00 -", 40, 780), ("Dansk", 110, 780), ("08:45", 40, 770), ("SL", 110, 770),
			("09:00 -", 40, 740), ("Musik", 110, 740), ("09:45", 40, 730), ("BK", 110, 730)]));

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var prompt = factory.Llm.Prompts(_className).Single();
		await Assert.That(prompt).Contains("08:00 - / 08:45 | Dansk / SL |  | ");
		await Assert.That(prompt).Contains("09:00 - / 09:45 | Musik / BK |  | ");
	}

	[Test]
	public async Task Import_Pdf_NameAcrossAColumnLine_IsRemoved()
	{
		var (otherClass, _) = await TestDataBuilder.CreateClassWithSchemaAsync(factory.Services, _tenantId, $"6.{Guid.NewGuid():N}");
		await _admin.PostAsJsonAsync("/api/v1/students", new { name = "Sofie Lundgaard", classId = otherClass.Id, isEnrolledInSfo = false });
		Answer(Lesson("Mandag", "Dansk", null, null, lesson: "1"));

		// The only gap between Mandag and Tirsdag that no word crosses is the space inside the name.
		var response = await PostAsync(_admin, SchemaUrl, "skema.pdf", Pdf(
			[("Mandag", 110, 800), ("Tirsdag", 210, 800), ("Onsdag", 310, 800),
			("08:00", 40, 780), ("Dansk", 110, 780), ("Musik", 198, 780),
			("Sofie Lundgaard", 130, 760), ("Fællessamling", 310, 760)]));

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var prompt = factory.Llm.Prompts(_className).Single();
		await Assert.That(prompt).DoesNotContain("Sofie");
		await Assert.That(prompt).DoesNotContain("Lund");
	}

	[Test]
	public async Task Import_PdfWithMorePagesThanAreScanned_SendsItsText()
	{
		Answer(Lesson("Mandag", "Dansk", null, null, lesson: "1"));
		var page = new[] { ("Mandag: Dansk", 40.0, 800.0) };

		var response = await PostAsync(_admin, SchemaUrl, "skema.pdf", Pdf(page, page, page, page));

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(factory.Llm.Prompts(_className).Single()).Contains("Mandag: Dansk");
	}

	/// <summary>Made up, black table lines, slightly skewed and scanned sideways. Runs the real pdftoppm and Tesseract.</summary>
	[Test]
	public async Task Import_ScannedPdf_IsReadAndRedacted()
	{
		var folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator);
		var hasPrograms = new[] { "tesseract", "pdftoppm" }.All(program =>
			folders.Any(folder => File.Exists(Path.Combine(folder, program)) || File.Exists(Path.Combine(folder, program + ".exe"))));
		Skip.Unless(hasPrograms || Environment.GetEnvironmentVariable("REQUIRE_OCR") == "true", "Tesseract and pdftoppm aren't installed. CI has them.");
		await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Sofie Lund");
		Answer(Lesson("Mandag", "Dansk", null, null, lesson: "1"));

		var response = await PostAsync(
			_admin, SchemaUrl, "skema.pdf", await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "scannet-skema.pdf")));

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var prompt = Regex.Replace(factory.Llm.Prompts(_className).Single(), @"Medarbejder-\d+", "KODE");
		await Assert.That(prompt).Contains("08:00 - 08:45 | Dansk / KODE / Lokale 1 | Matematik / Bo Krag / Lokale 1 |  | Engelsk / Bo Krag / Lokale 2 | Dansk / KODE / Lokale 1");
		await Assert.That(prompt).Contains("08:45 - 09:30 | Musik / Bo Krag / Musiklokale |  | Historie / KODE / Lokale 1 | Dansk / KODE / Lokale 1 | ");
		await Assert.That(prompt).DoesNotContain("Sofie");
	}

	[Test]
	public async Task Import_Pdf_WithAPictureThatIsNoSchedule_SaysWhatToDo()
	{
		var pdf = new PdfDocumentBuilder();
		pdf.AddPage(PageSize.A4).AddPng(
			Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="),
			new PdfRectangle(40, 40, 500, 800));

		var response = await PostAsync(_admin, SchemaUrl, "skema.pdf", pdf.Build());

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.UnprocessableEntity);
		await Assert.That((await response.Content.ReadFromJsonAsync<ProblemDetails>())!.Detail).Contains("tydeligere scanning");
		await Assert.That(factory.Llm.Prompts(_className)).IsEmpty();
	}

	[Test]
	[Arguments("skema.xls", "x", ".xlsx")]
	[Arguments("skema.docx", "x", "CSV")]
	[Arguments("skema.xlsx", "not a workbook", "kunne ikke læses")]
	[Arguments("skema.pdf", "not a pdf", "kunne ikke læses")]
	[Arguments("skema.csv", "  ", "ingen tekst")]
	public async Task Import_UnusableFile_SaysWhatToDo(string fileName, string content, string expected)
	{
		var response = await PostAsync(_admin, SchemaUrl, fileName, Encoding.UTF8.GetBytes(content));

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.UnprocessableEntity);
		await Assert.That((await response.Content.ReadFromJsonAsync<ProblemDetails>())!.Detail).Contains(expected);
		await Assert.That(factory.Llm.Prompts(_className)).IsEmpty();
	}

	[Test]
	public async Task Import_TooLongFile_IsRefusedBeforeTheModelIsCalled()
	{
		var response = await PostAsync(_admin, SchemaUrl, "skema.csv", Encoding.UTF8.GetBytes(new string('x', 60_001)));

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.UnprocessableEntity);
		await Assert.That(factory.Llm.Prompts(_className)).IsEmpty();
	}

	[Test]
	public async Task Import_IsForAdminsOnly()
	{
		const string Teacher = "teacher-who-can-edit";
		await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, keycloakSubject: Teacher);
		using var teacher = Client(factory, _tenantId, Teacher);

		var response = await PostAsync(teacher, SchemaUrl, "skema.csv", "Dansk"u8.ToArray());

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
		var asTeacher = await teacher.GetFromJsonAsync<SchemasController.SchemaDetailDto>(SchemaUrl, Json);
		await Assert.That(asTeacher!.CanEdit).IsTrue();
		await Assert.That(asTeacher.CanImport).IsFalse();
		var asAdmin = await _admin.GetFromJsonAsync<SchemasController.SchemaDetailDto>(SchemaUrl, Json);
		await Assert.That(asAdmin!.CanImport).IsTrue();
	}

	[Test]
	public async Task Import_IntoAnotherSchoolsSchema_IsNotFound()
	{
		var otherTenant = Guid.NewGuid();
		await TestDataBuilder.CreateSchoolAsync(factory.Services, otherTenant, adminSubject: "admin-subject");
		using var other = Client(factory, otherTenant);

		var response = await PostAsync(other, SchemaUrl, "skema.csv", "Dansk"u8.ToArray());

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task Import_InvalidAnswer_IsRetriedOnce()
	{
		factory.Llm.Answer(_className, "not json", AnswerJson(Lesson("Mandag", "Dansk", null, null, lesson: "1")));
		await Assert.That((await ImportAsync("skema.csv", "x")).Count).IsEqualTo(1);

		factory.Llm.Answer(_className, "not json");
		var response = await PostAsync(_admin, SchemaUrl, "skema.csv", "x"u8.ToArray());
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.ServiceUnavailable);
		await Assert.That(factory.Llm.Prompts(_className).Count).IsEqualTo(4);
	}

	[Test]
	[Arguments("""{"lessons":null}""")]
	[Arguments("""{"lessons":[null]}""")]
	public async Task Import_AnswerWithoutLessons_SaysNoneWereFound(string answer)
	{
		factory.Llm.Answer(_className, answer);

		var response = await PostAsync(_admin, SchemaUrl, "skema.csv", "x"u8.ToArray());

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.UnprocessableEntity);
	}

	[Test]
	[Arguments("-1")]
	[Arguments("")]
	public async Task Api_WithoutAUsablePriceForItsModel_DoesNotStart(string price)
	{
		await using var app = WithLlmSetting("Llm:Prices:deepseek-v4.1-flash-1017:OutputPerM", price);

		await Assert.That(() => app.CreateClient()).Throws<OptionsValidationException>();
	}

	[Test]
	public async Task Import_WithAiTurnedOff_IsHiddenAndSendsNothing()
	{
		Answer(Lesson("Mandag", "Dansk", null, null, lesson: "1"));
		var settings = await _admin.GetFromJsonAsync<SchoolsController.SchoolSettingsDto>("/api/v1/schools/settings", Json);
		var off = await _admin.PutAsJsonAsync("/api/v1/schools/settings/ai", new { allowed = false });
		await Assert.That((await off.Content.ReadFromJsonAsync<SchoolsController.SchoolSettingsDto>(Json))!.Name).IsEqualTo(settings!.Name);

		var schema = await _admin.GetFromJsonAsync<SchemasController.SchemaDetailDto>(SchemaUrl, Json);
		await Assert.That(schema!.CanImport).IsFalse();
		var response = await PostAsync(_admin, SchemaUrl, "skema.csv", "Mandag;Dansk"u8.ToArray());
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
		await Assert.That((await response.Content.ReadFromJsonAsync<ProblemDetails>())!.Detail).Contains("Skoleindstillinger");
		await Assert.That(factory.Llm.Prompts(_className)).IsEmpty();

		// Saving the other settings doesn't turn it back on; turning it on does.
		await _admin.PutAsJsonAsync("/api/v1/schools/settings", new { name = settings.Name });
		await Assert.That((await PostAsync(_admin, SchemaUrl, "skema.csv", "Mandag;Dansk"u8.ToArray())).StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
		await _admin.PutAsJsonAsync("/api/v1/schools/settings/ai", new { allowed = true });
		await Assert.That((await PostAsync(_admin, SchemaUrl, "skema.csv", "Mandag;Dansk"u8.ToArray())).StatusCode).IsEqualTo(HttpStatusCode.OK);
	}

	[Test]
	public async Task Import_WithoutApiKey_IsHiddenAndRefused()
	{
		await using var app = WithLlmSetting("Llm:ApiKey", "");
		using var admin = Client(app, _tenantId);

		var schema = await admin.GetFromJsonAsync<SchemasController.SchemaDetailDto>(SchemaUrl, Json);
		await Assert.That(schema!.CanImport).IsFalse();
		var response = await PostAsync(admin, SchemaUrl, "skema.csv", "x"u8.ToArray());
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.ServiceUnavailable);
		await Assert.That(factory.Llm.Prompts(_className)).IsEmpty();
	}

	[Test]
	[Arguments(false, HttpStatusCode.PaymentRequired, "Med et abonnement kan I bruge mere")]
	[Arguments(true, HttpStatusCode.TooManyRequests, "fra den 1.")]
	[NotInParallel(nameof(SchoolRetentionTests))]
	public async Task Import_StopsAtTheSchoolsOwnMonthlyBudget(bool paying, HttpStatusCode expectedStatus, string expectedText)
	{
		// The stub's call costs €0.0024. Only the budget that should apply is below that.
		await using var app = WithLlmSetting($"Llm:{(paying ? "Paid" : "Free")}MonthlyBudgetEur", "0.001");
		await SubscribeAsync(_tenantId, paying);
		using var admin = Client(app, _tenantId);
		Answer(Lesson("Mandag", "Dansk", null, null, lesson: "1"));
		await Assert.That((await PostAsync(admin, SchemaUrl, "skema.csv", "x"u8.ToArray())).StatusCode).IsEqualTo(HttpStatusCode.OK);

		var response = await PostAsync(admin, SchemaUrl, "skema.csv", "x"u8.ToArray());

		await Assert.That(response.StatusCode).IsEqualTo(expectedStatus);
		await Assert.That((await response.Content.ReadFromJsonAsync<ProblemDetails>())!.Detail).Contains(expectedText);
		await Assert.That(factory.Llm.Prompts(_className).Count).IsEqualTo(1);

		// Another school on the same plan has its own budget.
		var otherTenant = Guid.NewGuid();
		await TestDataBuilder.CreateSchoolAsync(app.Services, otherTenant, adminSubject: "admin-subject");
		await SubscribeAsync(otherTenant, paying);
		var (klass, schema) = await TestDataBuilder.CreateClassWithSchemaAsync(app.Services, otherTenant, $"other-{Guid.NewGuid():N}");
		await TestDataBuilder.CreateTimeSlotAsync(app.Services, otherTenant, new(8, 0), new(8, 45));
		factory.Llm.Answer(klass.Name, AnswerJson(Lesson("Mandag", "Dansk", null, null, lesson: "1")));
		using var other = Client(app, otherTenant);
		var otherResponse = await PostAsync(other, $"/api/v1/classes/{klass.Id}/schemas/{schema.Id}", "skema.csv", "x"u8.ToArray());
		await Assert.That(otherResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
	}

	[Test]
	[NotInParallel(nameof(SchoolRetentionTests))]
	public async Task Import_SubscribingLiftsTheFreeBudget()
	{
		await using var app = WithLlmSetting("Llm:FreeMonthlyBudgetEur", "0.001");
		await SubscribeAsync(_tenantId, paying: false);
		using var admin = Client(app, _tenantId);
		Answer(Lesson("Mandag", "Dansk", null, null, lesson: "1"));
		await PostAsync(admin, SchemaUrl, "skema.csv", "x"u8.ToArray());
		await Assert.That((await PostAsync(admin, SchemaUrl, "skema.csv", "x"u8.ToArray())).StatusCode).IsEqualTo(HttpStatusCode.PaymentRequired);

		await SubscribeAsync(_tenantId, paying: true);

		await Assert.That((await PostAsync(admin, SchemaUrl, "skema.csv", "x"u8.ToArray())).StatusCode).IsEqualTo(HttpStatusCode.OK);
	}

	[Test]
	// Pruning deletes every school's usage, also in SchoolRetentionTests, so tests that count usage share its key.
	[NotInParallel(nameof(SchoolRetentionTests))]
	public async Task Usage_IsDeletedAfter90Days()
	{
		Answer(Lesson("Mandag", "Dansk", null, null, lesson: "1"));
		await ImportAsync("skema.csv", "x");

		await PruneAsync(DateTimeOffset.UtcNow.AddDays(89));
		await Assert.That(await UsageRowsAsync(_tenantId)).IsEqualTo(1);

		await PruneAsync(DateTimeOffset.UtcNow.AddDays(91));
		await Assert.That(await UsageRowsAsync(_tenantId)).IsEqualTo(0);
	}

	private Task SubscribeAsync(Guid tenantId, bool paying) => paying
		? TestDataBuilder.CreateActiveSubscriptionAsync(factory.Services, tenantId)
		: TestDataBuilder.CreateTrialSubscriptionAsync(factory.Services, tenantId);

	private string SchemaUrl => $"/api/v1/classes/{_classId}/schemas/{_schemaId}";

	private void Answer(params object[] lessons) => factory.Llm.Answer(_className, AnswerJson(lessons));

	private static string AnswerJson(params object[] lessons) => JsonSerializer.Serialize(new { lessons });

	private static object Lesson(
		string weekday, string course, string? teacher, string? room, string? start = null, string? end = null, string? lesson = null) =>
		new { weekday, start, end, lesson, course, teacher, room };

	private async Task<IReadOnlyList<ImportedSlotSuggestion>> ImportAsync(string fileName, string content)
	{
		var response = await PostAsync(_admin, SchemaUrl, fileName, Encoding.UTF8.GetBytes(content));
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		return (await response.Content.ReadFromJsonAsync<SchemaImportSuggestionResponse>(Json))!.Slots;
	}

	private static byte[] Pdf(params (string Text, double X, double Y)[][] pages) => Pdf(_ => { }, pages);

	private static byte[] Pdf(Action<PdfPageBuilder> draw, params (string Text, double X, double Y)[][] pages)
	{
		var pdf = new PdfDocumentBuilder();
		var font = pdf.AddStandard14Font(Standard14Font.Helvetica);
		foreach (var texts in pages)
		{
			var page = pdf.AddPage(PageSize.A4);
			draw(page);
			foreach (var (text, x, y) in texts)
			{
				page.AddText(text, 10, new PdfPoint(x, y), font);
			}
		}

		return pdf.Build();
	}

	private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string schemaUrl, string fileName, byte[] content)
	{
		using var file = new ByteArrayContent(content);
		file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
		using var form = new MultipartFormDataContent { { file, "file", fileName } };
		return await client.PostAsync($"{schemaUrl}/import", form);
	}

	private static HttpClient Client(WebApplicationFactory<Program> app, Guid tenantId, string subject = "admin-subject")
	{
		var client = app is ApiFactory api ? api.CreateClient() : app.CreateClient();
		client.DefaultRequestHeaders.Add("X-Test-TenantId", tenantId.ToString());
		client.DefaultRequestHeaders.Add("X-Test-Subject", subject);
		return client;
	}

	private WebApplicationFactory<Program> WithLlmSetting(string key, string value) =>
		factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration(config =>
			config.AddInMemoryCollection(new Dictionary<string, string?> { [key] = value })));

	private async Task<int> UsageRowsAsync(Guid tenantId)
	{
		using var scope = factory.Services.CreateScope();
		return await scope.ServiceProvider.GetRequiredService<AppDbContext>()
			.LlmUsages.IgnoreQueryFilters().CountAsync(u => u.TenantId == tenantId);
	}

	private async Task PruneAsync(DateTimeOffset now)
	{
		using var scope = factory.Services.CreateScope();
		await scope.ServiceProvider.GetRequiredService<LlmClient>().PruneUsageAsync(now, CancellationToken.None);
	}
}
