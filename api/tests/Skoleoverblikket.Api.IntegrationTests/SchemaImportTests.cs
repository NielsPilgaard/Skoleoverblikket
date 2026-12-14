using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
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
	private TimeSlot[] _lessons = null!;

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

		var saved = await _admin.GetFromJsonAsync<List<SchemasController.SlotDto>>($"{SchemaUrl}/slots", Json);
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

		var response = await PostAsync(_admin, SchemaUrl, "skema.pdf", pdf.Build());

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var prompt = factory.Llm.Prompts(_className).Single();
		await Assert.That(prompt).Contains("0800 | Dansk");
		await Assert.That(prompt).Contains("0845 | Musik");
		await Assert.That(prompt).DoesNotContain("20 30 40 50");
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
