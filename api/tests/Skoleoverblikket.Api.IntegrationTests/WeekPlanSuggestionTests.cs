using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Skoleoverblikket.Api.Controllers;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.IntegrationTests.Infrastructure;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Services;

namespace Skoleoverblikket.Api.IntegrationTests;

/// <summary>
/// "Foreslå indhold" in the ugeplan: which earlier lessons and notes the language model sees (never a name),
/// which fields it fills, who may ask, and the limits. The model is a stub.
/// </summary>
[ClassDataSource<ApiFactory>(Shared = SharedType.PerTestSession)]
public sealed class WeekPlanSuggestionTests(ApiFactory factory)
{
	private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
	{
		Converters = { new JsonStringEnumConverter() },
	};

	private const int Year = 2026;
	private const int TargetWeek = 20;

	private readonly Guid _tenantId = Guid.NewGuid();

	// The fag's name is in every prompt, so the stub can tell the tests apart.
	private readonly string _courseName = $"Dansk-{Guid.NewGuid():N}";

	private HttpClient _admin = null!;
	private Guid _courseId;
	private Guid _teacherId;
	private TimeSlotDto _first = null!;
	private TimeSlotDto _second = null!;
	private Guid _classId;
	private Guid _schemaId;

	[Before(Test)]
	public async Task SetUp()
	{
		await TestDataBuilder.CreateSchoolAsync(factory.Services, _tenantId, adminSubject: "admin-subject");
		_admin = Client(factory, _tenantId, "admin-subject");
		_courseId = (await TestDataBuilder.CreateCourseAsync(factory.Services, _tenantId, _courseName)).Id;
		_teacherId = (await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Mette Holm Jensen")).Id;
		_first = await TestDataBuilder.CreateTimeSlotAsync(factory.Services, _tenantId, new(8, 0), new(8, 45), 1);
		_second = await TestDataBuilder.CreateTimeSlotAsync(factory.Services, _tenantId, new(8, 45), new(9, 30), 2);
		var (klass, schema) = await TestDataBuilder.CreateClassWithSchemaAsync(factory.Services, _tenantId, "4.a");
		(_classId, _schemaId) = (klass.Id, schema.Id);
		factory.Llm.Answer(_courseName, Answer("Vi læser kapitel 3.", "Læs s. 20-24."));
	}

	[Test]
	public async Task Suggest_UsesThisKlassesLessonsInTheFag_BeforeTheLesson()
	{
		var monday = await SlotAsync(DayOfWeek.Monday);
		var wednesday = await SlotAsync(DayOfWeek.Wednesday);
		var otherCourse = (await TestDataBuilder.CreateCourseAsync(factory.Services, _tenantId, "Matematik")).Id;
		var otherCourseMonday = await SlotAsync(DayOfWeek.Monday, otherCourse, _second);
		var otherCourseTuesday = await SlotAsync(DayOfWeek.Tuesday, otherCourse);
		var (otherClass, otherSchema) = await TestDataBuilder.CreateClassWithSchemaAsync(factory.Services, _tenantId, "4.b");
		var otherClassMonday = await TestDataBuilder.CreateSchemaSlotAsync(
			factory.Services, _tenantId, otherSchema.Id, _first.Id, _courseId, _teacherId, DayOfWeek.Monday);

		await WriteAsync(monday, 19, "Egen lektion");
		await WriteAsync(otherCourseMonday, 19, "Andet fag");
		await WriteAsync(otherCourseTuesday, 19, "Byttet til faget", overrideCourseId: _courseId);
		await WriteAsync(monday, 18, "Byttet væk", overrideCourseId: otherCourse);
		await WriteAsync(otherClassMonday.Id, 19, "Anden klasse", classId: otherClass.Id);
		await WriteAsync(monday, TargetWeek, "Samme uge før");
		await WriteAsync(wednesday, TargetWeek, "Lektionen selv");
		await WriteAsync(wednesday, TargetWeek + 1, "Senere uge");

		var suggestion = await SuggestOkAsync(wednesday);

		var prompt = factory.Llm.Prompts(_courseName).Single();
		await Assert.That(prompt).Contains("Egen lektion").And.Contains("Byttet til faget").And.Contains("Samme uge før");
		foreach (var excluded in new[] { "Andet fag", "Byttet væk", "Anden klasse", "Lektionen selv", "Senere uge" })
		{
			await Assert.That(prompt).DoesNotContain(excluded);
		}

		await Assert.That(suggestion.LimitedHistory).IsFalse();
		await Assert.That(suggestion.Description).IsEqualTo("Vi læser kapitel 3.");
		await Assert.That(suggestion.Lektier).IsEqualTo("Læs s. 20-24.");
	}

	[Test]
	public async Task Suggest_SendsAtMostThe12LatestLessons()
	{
		var days = new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday };
		var slots = new List<Guid>();
		foreach (var day in days)
		{
			slots.Add(await SlotAsync(day));
		}

		for (var week = 16; week <= 19; week++)
		{
			for (var day = 0; day < days.Length; day++)
			{
				await WriteAsync(slots[day], week, $"Lektion {week}-{day + 1}.");
			}
		}

		await SuggestOkAsync(slots[0]);

		// 20 lessons; the newest 12 are weeks 18 and 19 and the last two of week 17.
		var prompt = factory.Llm.Prompts(_courseName).Single();
		await Assert.That(prompt).Contains("Lektion 17-4.").And.Contains("Lektion 19-5.");
		await Assert.That(prompt).DoesNotContain("Lektion 17-3.").And.DoesNotContain("Lektion 16-");
	}

	[Test]
	public async Task Suggest_LooksSixWeeksBackPastAHoliday_WithTheWeeksNotes()
	{
		var monday = await SlotAsync(DayOfWeek.Monday);
		await WriteAsync(monday, 13, "For gammel");
		await WriteAsync(monday, 14, "Seks uger før");
		await NotesAsync(14, "Note fra uge 14");
		await NotesAsync(17, "Note fra uge 17");
		await NotesAsync(TargetWeek, "Note fra denne uge");

		var suggestion = await SuggestOkAsync(monday);

		var prompt = factory.Llm.Prompts(_courseName).Single();
		await Assert.That(prompt).Contains("Seks uger før").And.Contains("Note fra uge 14").And.Contains("Note fra denne uge");
		await Assert.That(prompt).DoesNotContain("For gammel").And.DoesNotContain("Note fra uge 17");
		// One earlier lesson isn't much to build on.
		await Assert.That(suggestion.LimitedHistory).IsTrue();
	}

	[Test]
	public async Task Suggest_SkipsLessonsWithOnlySpaces()
	{
		var monday = await SlotAsync(DayOfWeek.Monday);
		var tuesday = await SlotAsync(DayOfWeek.Tuesday);
		await WriteAsync(monday, 18, "Vi læste kapitel 2.");
		await WriteAsync(monday, 19, "   ");
		await WriteAsync(tuesday, 19, "   ");

		var suggestion = await SuggestOkAsync(monday);

		await Assert.That(factory.Llm.Prompts(_courseName).Single()).DoesNotContain("Beskrivelse: (tom)");
		await Assert.That(suggestion.LimitedHistory).IsTrue();
	}

	[Test]
	public async Task Suggest_WithoutEarlierLessons_StillSuggests()
	{
		var monday = await SlotAsync(DayOfWeek.Monday);

		var suggestion = await SuggestOkAsync(monday);

		await Assert.That(suggestion.LimitedHistory).IsTrue();
		await Assert.That(suggestion.Description).IsEqualTo("Vi læser kapitel 3.");
	}

	[Test]
	public async Task Suggest_NeverSendsANameTheSchoolHasRegistered()
	{
		// A support course named after a pupil.
		var supportCourse = (await TestDataBuilder.CreateCourseAsync(factory.Services, _tenantId, $"{_courseName} Lukas Holm Berg")).Id;
		var monday = await SlotAsync(DayOfWeek.Monday, supportCourse);
		var tuesday = await SlotAsync(DayOfWeek.Tuesday, supportCourse);
		await StudentAsync("Lukas Holm Berg", _classId);
		await StudentAsync("Bo Jensen", _classId);
		var (otherClass, _) = await TestDataBuilder.CreateClassWithSchemaAsync(factory.Services, _tenantId, "7.c");
		await StudentAsync("Viktor Sand", otherClass.Id);
		await WriteAsync(monday, 19, "Lukas læste højt, og lukas og Lukas H. hjalp Mette. Viktor Sand kom på besøg i maj. Bo og Bo J. sang.");
		// The 1,500-character cut falls inside the name.
		await WriteAsync(tuesday, 18, string.Concat(Enumerable.Repeat("x ", 745)) + "Lukas Holm Berg");
		await NotesAsync(19, "Mette Holm Jensen er på kursus. Ring på 22 33 44 55.");

		await SuggestOkAsync(monday, currentLektier: "Spørg Lukas B. om bogen");

		var prompt = factory.Llm.Prompts(_courseName).Single();
		foreach (var name in new[] { "Lukas", "lukas", "Mette", "Viktor", "Holm", "Bo ", "22 33 44 55" })
		{
			await Assert.That(prompt).DoesNotContain(name);
		}

		// No pupil is called Maj, so the month stays.
		await Assert.That(prompt).Contains("[elev] læste højt").And.Contains("i maj").And.Contains("hjalp [lærer]");
	}

	[Test]
	public async Task Suggest_FillsOnlyTheFieldsTheTeacherLeftEmpty()
	{
		var monday = await SlotAsync(DayOfWeek.Monday);

		var lektierOnly = await SuggestOkAsync(monday, currentDescription: "Vi skriver digte om vinteren.");
		var descriptionOnly = await SuggestOkAsync(monday, currentLektier: "Find et digt derhjemme.");
		var both = await SuggestOkAsync(monday, currentDescription: "Gammel tekst", currentLektier: "Gamle lektier");

		await Assert.That(lektierOnly.Description).IsNull();
		await Assert.That(lektierOnly.Lektier).IsEqualTo("Læs s. 20-24.");
		await Assert.That(descriptionOnly.Lektier).IsNull();
		await Assert.That(descriptionOnly.Description).IsEqualTo("Vi læser kapitel 3.");
		await Assert.That(both.Description).IsNotNull();
		await Assert.That(both.Lektier).IsNotNull();
		var prompts = factory.Llm.Prompts(_courseName);
		await Assert.That(prompts[0]).Contains("Vi skriver digte om vinteren.").And.Contains("Foreslå kun lektier");
		await Assert.That(prompts[1]).Contains("Find et digt derhjemme.").And.Contains("Foreslå kun beskrivelsen");
		// Both filled means the teacher confirmed replacing them, so their text isn't sent.
		await Assert.That(prompts[2]).DoesNotContain("Gammel tekst");
	}

	[Test]
	public async Task Suggest_Again_SendsThePreviousSuggestion()
	{
		var monday = await SlotAsync(DayOfWeek.Monday);

		await SuggestOkAsync(monday, previous: new("Vi læser kapitel 3.", "Læs s. 20-24."));

		await Assert.That(factory.Llm.Prompts(_courseName).Single())
			.Contains("Giv et andet bud").And.Contains("Dit forrige forslag").And.Contains("Vi læser kapitel 3.");
	}

	[Test]
	public async Task Suggest_RemovesPlaceholdersFromTheAnswer_AndSavesNothing()
	{
		var monday = await SlotAsync(DayOfWeek.Monday);
		factory.Llm.Answer(_courseName, Answer("Læs højt for [elev] og [lærer].", ""));

		var suggestion = await SuggestOkAsync(monday);

		await Assert.That(suggestion.Description).IsEqualTo("Læs højt for og.");
		await Assert.That(suggestion.Lektier).IsEqualTo("");
		var week = await _admin.GetFromJsonAsync<WeekPlanController.WeekPlanDto>(
			$"{WeekPlanUrl(_classId)}?isoYear={Year}&isoWeek={TargetWeek}", Json);
		var slot = week!.Slots.Single(s => s.SchemaSlotId == monday);
		await Assert.That(slot.Description).IsNull();
		await Assert.That(slot.Lektier).IsNull();
	}

	[Test]
	public async Task Suggest_WithAiTurnedOff_IsHiddenAndRefused()
	{
		var monday = await SlotAsync(DayOfWeek.Monday);
		await Assert.That((await GetWeekAsync(_admin))!.CanSuggest).IsTrue();

		await _admin.PutAsJsonAsync("/api/v1/schools/settings/ai", new { allowed = false });

		await Assert.That((await GetWeekAsync(_admin))!.CanSuggest).IsFalse();
		var response = await SuggestAsync(_admin, monday);
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
		await Assert.That((await response.Content.ReadFromJsonAsync<ProblemDetails>())!.Detail).Contains("Skoleindstillinger");
		await Assert.That(factory.Llm.Prompts(_courseName)).IsEmpty();
	}

	[Test]
	public async Task Suggest_WithoutApiKey_IsHidden()
	{
		await using var app = WithSetting("Llm:ApiKey", "");
		using var admin = Client(app, _tenantId, "admin-subject");
		var monday = await SlotAsync(DayOfWeek.Monday);

		await Assert.That((await GetWeekAsync(admin))!.CanSuggest).IsFalse();
		await Assert.That((await SuggestAsync(admin, monday)).StatusCode).IsEqualTo(HttpStatusCode.ServiceUnavailable);
	}

	[Test]
	public async Task Suggest_NeedsTheRightToEditTheLesson()
	{
		var monday = await SlotAsync(DayOfWeek.Monday);
		await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Kim Lærer", keycloakSubject: "not-allowed");
		var permitted = await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Anne Lærer");
		await _admin.PostAsJsonAsync($"/api/v1/classes/{_classId}/permissions", new { staffId = permitted.Id });
		using var teacher = Client(factory, _tenantId, "not-allowed", "user");

		var response = await SuggestAsync(teacher, monday);

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
		await Assert.That(factory.Llm.Prompts(_courseName)).IsEmpty();
	}

	[Test]
	public async Task Suggest_ForAnotherSchoolsKlasse_IsNotFound()
	{
		var monday = await SlotAsync(DayOfWeek.Monday);
		var otherTenant = Guid.NewGuid();
		await TestDataBuilder.CreateSchoolAsync(factory.Services, otherTenant, adminSubject: "other-admin");
		using var otherAdmin = Client(factory, otherTenant, "other-admin");

		var response = await SuggestAsync(otherAdmin, monday);

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
		await Assert.That(factory.Llm.Prompts(_courseName)).IsEmpty();
	}

	[Test]
	// Pruning deletes every school's usage, so tests that count it share SchoolRetentionTests' key.
	[NotInParallel(nameof(SchoolRetentionTests))]
	public async Task Suggest_StopsAfter30CallsADayPerPerson()
	{
		var monday = await SlotAsync(DayOfWeek.Monday);
		await TestDataBuilder.CreateStaffAsync(factory.Services, _tenantId, "Ida Lærer", keycloakSubject: "second-teacher");
		using var other = Client(factory, _tenantId, "second-teacher", "user");

		for (var call = 0; call < WeekPlanSuggestionService.DailyLimitPerUser; call++)
		{
			await SuggestOkAsync(monday);
		}

		var response = await SuggestAsync(_admin, monday);
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.TooManyRequests);
		await Assert.That((await response.Content.ReadFromJsonAsync<ProblemDetails>())!.Detail).Contains("i morgen");
		await Assert.That((await SuggestAsync(other, monday)).StatusCode).IsEqualTo(HttpStatusCode.OK);
	}

	[Test]
	[Arguments(false, HttpStatusCode.PaymentRequired, "Kontakt kontoret")]
	[Arguments(true, HttpStatusCode.TooManyRequests, "fra den 1.")]
	// Pruning deletes every school's usage, so tests that count it share SchoolRetentionTests' key.
	[NotInParallel(nameof(SchoolRetentionTests))]
	public async Task Suggest_StopsAtTheSchoolsMonthlyBudget(bool paying, HttpStatusCode expectedStatus, string expectedText)
	{
		// The stub's call costs €0.0024. Only the budget that should apply is below that.
		await using var app = WithSetting($"Llm:{(paying ? "Paid" : "Free")}MonthlyBudgetEur", "0.001");
		if (paying)
		{
			await TestDataBuilder.CreateActiveSubscriptionAsync(factory.Services, _tenantId);
		}
		else
		{
			await TestDataBuilder.CreateTrialSubscriptionAsync(factory.Services, _tenantId);
		}

		using var admin = Client(app, _tenantId, "admin-subject");
		var monday = await SlotAsync(DayOfWeek.Monday);
		await Assert.That((await SuggestAsync(admin, monday)).StatusCode).IsEqualTo(HttpStatusCode.OK);

		var response = await SuggestAsync(admin, monday);

		await Assert.That(response.StatusCode).IsEqualTo(expectedStatus);
		await Assert.That((await response.Content.ReadFromJsonAsync<ProblemDetails>())!.Detail).Contains(expectedText);
	}

	[Test]
	// Pruning deletes every school's usage, so tests that count it share SchoolRetentionTests' key.
	[NotInParallel(nameof(SchoolRetentionTests))]
	public async Task Suggest_AnswerThatIsNotJsonTwice_FailsAndCountsBothCalls()
	{
		var monday = await SlotAsync(DayOfWeek.Monday);
		factory.Llm.Answer(_courseName, "Her er et forslag");

		var response = await SuggestAsync(_admin, monday);

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.ServiceUnavailable);
		await Assert.That((await response.Content.ReadFromJsonAsync<ProblemDetails>())!.Detail).Contains("prøv igen");
		using var scope = factory.Services.CreateScope();
		var usage = await scope.ServiceProvider.GetRequiredService<AppDbContext>().LlmUsages.IgnoreQueryFilters()
			.Where(u => u.TenantId == _tenantId).ToListAsync();
		await Assert.That(usage.Count).IsEqualTo(2);
		await Assert.That(usage.All(u => u.UserId == "admin-subject" && u.Feature == WeekPlanSuggestionService.Feature)).IsTrue();
	}

	private async Task<Guid> SlotAsync(DayOfWeek day, Guid? courseId = null, TimeSlotDto? timeSlot = null) =>
		(await TestDataBuilder.CreateSchemaSlotAsync(
			factory.Services, _tenantId, _schemaId, (timeSlot ?? _first).Id, courseId ?? _courseId, _teacherId, day)).Id;

	private async Task WriteAsync(Guid schemaSlotId, int week, string description, Guid? overrideCourseId = null, Guid? classId = null)
	{
		var response = await _admin.PutAsJsonAsync(
			$"{WeekPlanUrl(classId ?? _classId)}/slots?isoYear={Year}&isoWeek={week}",
			new WeekPlanController.UpsertWeekPlanSlotRequest(schemaSlotId, description, null, overrideCourseId), Json);
		response.EnsureSuccessStatusCode();
	}

	private async Task NotesAsync(int week, string notes)
	{
		var response = await _admin.PutAsJsonAsync(
			$"{WeekPlanUrl(_classId)}/notes?isoYear={Year}&isoWeek={week}", new WeekPlanController.UpdateNotesRequest(notes), Json);
		response.EnsureSuccessStatusCode();
	}

	private async Task StudentAsync(string name, Guid classId)
	{
		var response = await _admin.PostAsJsonAsync("/api/v1/students", new StudentsController.UpsertStudentRequest(name, classId, false), Json);
		response.EnsureSuccessStatusCode();
	}

	private async Task<WeekPlanSuggestionService.SuggestionResponse> SuggestOkAsync(
		Guid schemaSlotId, string? currentDescription = null, string? currentLektier = null,
		WeekPlanSuggestionService.PreviousSuggestion? previous = null)
	{
		var response = await SuggestAsync(_admin, schemaSlotId, currentDescription, currentLektier, previous);
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		return (await response.Content.ReadFromJsonAsync<WeekPlanSuggestionService.SuggestionResponse>(Json))!;
	}

	private Task<HttpResponseMessage> SuggestAsync(
		HttpClient client, Guid schemaSlotId, string? currentDescription = null, string? currentLektier = null,
		WeekPlanSuggestionService.PreviousSuggestion? previous = null) =>
		client.PostAsJsonAsync($"{WeekPlanUrl(_classId)}/suggestions",
			new WeekPlanSuggestionService.SuggestRequest(Year, TargetWeek, schemaSlotId, currentDescription, currentLektier, previous), Json);

	private Task<WeekPlanController.WeekPlanDto?> GetWeekAsync(HttpClient client) =>
		client.GetFromJsonAsync<WeekPlanController.WeekPlanDto>($"{WeekPlanUrl(_classId)}?isoYear={Year}&isoWeek={TargetWeek}", Json);

	private static string WeekPlanUrl(Guid classId) => $"/api/v1/classes/{classId}/week-plan";

	private static string Answer(string beskrivelse, string lektier) => JsonSerializer.Serialize(new { beskrivelse, lektier });

	private static HttpClient Client(WebApplicationFactory<Program> app, Guid tenantId, string subject, string? roles = null)
	{
		var client = app is ApiFactory api ? api.CreateClient() : app.CreateClient();
		client.DefaultRequestHeaders.Add("X-Test-TenantId", tenantId.ToString());
		client.DefaultRequestHeaders.Add("X-Test-Subject", subject);
		if (roles is not null)
		{
			client.DefaultRequestHeaders.Add("X-Test-Roles", roles);
		}

		return client;
	}

	private WebApplicationFactory<Program> WithSetting(string key, string value) =>
		factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration(config =>
			config.AddInMemoryCollection(new Dictionary<string, string?> { [key] = value })));
}
