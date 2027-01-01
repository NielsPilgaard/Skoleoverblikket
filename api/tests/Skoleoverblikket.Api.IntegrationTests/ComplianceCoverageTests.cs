using ClosedXML.Excel;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Skoleoverblikket.Api.Controllers;
using Skoleoverblikket.Api.Services;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.IntegrationTests.Infrastructure;
using Skoleoverblikket.Api.Models;

namespace Skoleoverblikket.Api.IntegrationTests;

/// <summary>
/// Integration tests for ComplianceCoverageController.
/// Covers:
///   - Coverage calc: class with matching slots shows green/yellow/red/missing status.
///   - Classes with no slots appear with all subjects missing.
///   - Classes without a GradeLevel are excluded.
///   - Slots with SubjectCategory.Fri are excluded from coverage.
///   - A fag split over several categories counts each share towards its own.
///   - Only admin/board roles can access the endpoint.
/// </summary>
[ClassDataSource<ApiFactory>(Shared = SharedType.PerTestSession)]
public sealed class ComplianceCoverageTests(ApiFactory factory)
{
	private static readonly JsonSerializerOptions JsonOpts = new()
	{
		Converters = { new JsonStringEnumConverter() },
		PropertyNameCaseInsensitive = true,
	};

	private readonly ApiFactory _factory = factory;
	private readonly Guid _tenantId = Guid.NewGuid();
	private HttpClient _adminClient = null!;

	[Before(Test)]
	public async Task SetUp()
	{
		await TestDataBuilder.CreateSchoolAsync(_factory.Services, _tenantId, adminSubject: "staamaal-admin-subject");
		_adminClient = _factory.CreateClient();
		_adminClient.DefaultRequestHeaders.Add("X-Test-TenantId", _tenantId.ToString());
		_adminClient.DefaultRequestHeaders.Add("X-Test-Subject", "staamaal-admin-subject");
	}

	// ── Private helpers ──────────────────────────────────────────────────────────

	private async Task<(ClassesController.ClassDto klass, SchemaDto schema)> CreateGradedClassWithActiveSchemaAsync(int gradeLevel, string name)
	{
		var klass = await TestDataBuilder.CreateClassAsync(_factory.Services, _tenantId, name, gradeLevel);

		var today = DateOnly.FromDateTime(DateTime.UtcNow);
		var schema = await TestDataBuilder.CreateSchemaAsync(
			_factory.Services, _tenantId, klass.Id, $"Skema {name}", today.AddMonths(-1), today.AddMonths(11));

		return (klass, schema);
	}

	/// <summary>A schema that runs now and has exactly this many school weeks, whatever today's date is.</summary>
	private async Task<SchemaDto> CreateGradedClassWithSchoolWeeksAsync(int gradeLevel, string name, int weeks)
	{
		var klass = await TestDataBuilder.CreateClassAsync(_factory.Services, _tenantId, name, gradeLevel);
		var today = SchoolDayCalendar.Today();
		var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
		return await TestDataBuilder.CreateSchemaAsync(
			_factory.Services, _tenantId, klass.Id, $"Skema {name}", monday, monday.AddDays(weeks * 7 - 1));
	}

	private Task<CoursesController.CourseDto> CreateCourseWithCategoryAsync(SubjectCategory category, string name) =>
		TestDataBuilder.CreateCourseAsync(_factory.Services, _tenantId, name, category);

	// ── GET /api/v1/compliance-coverage/coverage ───────────────────────────────────────

	[Test]
	public async Task GetCoverage_NonAdmin_Returns403()
	{
		using var client = _factory.CreateClient();
		client.DefaultRequestHeaders.Add("X-Test-TenantId", _tenantId.ToString());
		client.DefaultRequestHeaders.Add("X-Test-Subject", "nonadmin-staamaal");

		var response = await client.GetAsync("/api/v1/compliance-coverage/coverage");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
	}

	[Test]
	public async Task GetCoverage_BoardRole_Returns200()
	{
		await TestDataBuilder.CreateBoardMemberAsync(_factory.Services, _tenantId, "board-staamaal");
		using var client = _factory.CreateClient();
		client.DefaultRequestHeaders.Add("X-Test-TenantId", _tenantId.ToString());
		client.DefaultRequestHeaders.Add("X-Test-Subject", "board-staamaal");

		var response = await client.GetAsync("/api/v1/compliance-coverage/coverage");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
	}

	[Test]
	public async Task GetCoverage_ClassWithNoSlots_AllSubjectsMissing()
	{
		// Class with GradeLevel but no schema slots → all subjects "missing"
		var klass = await TestDataBuilder.CreateClassAsync(_factory.Services, _tenantId, "0.a-noschema", gradeLevel: 0);

		var response = await _adminClient.GetAsync("/api/v1/compliance-coverage/coverage");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var dto = await response.Content.ReadFromJsonAsync<CoverageResponseDto>(JsonOpts);
		await Assert.That(dto).IsNotNull();

		var classDto = dto!.Classes.FirstOrDefault(c => c.ClassId == klass.Id);
		await Assert.That(classDto).IsNotNull();
		await Assert.That(classDto!.Subjects.All(s => s.Status == "missing")).IsTrue();
	}

	[Test]
	public async Task GetCoverage_ClassWithoutGradeLevel_Excluded()
	{
		// Class with no GradeLevel should not appear in coverage at all
		var klass = await TestDataBuilder.CreateClassAsync(_factory.Services, _tenantId, "no-grade-class", gradeLevel: null);

		var response = await _adminClient.GetAsync("/api/v1/compliance-coverage/coverage");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var dto = await response.Content.ReadFromJsonAsync<CoverageResponseDto>(JsonOpts);
		await Assert.That(dto).IsNotNull();
		await Assert.That(dto!.Classes.Any(c => c.ClassId == klass.Id)).IsFalse();
	}

	[Test]
	public async Task GetCoverage_SlotWithFriCategory_ExcludedFromCoverage()
	{
		// Slots with SubjectCategory.Fri must not count toward any UVM subject
		var (klass, schema) = await CreateGradedClassWithActiveSchemaAsync(3, "3.fri-test");
		var friCourse = await CreateCourseWithCategoryAsync(SubjectCategory.Fri, "Fri leg");
		var staff = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId);
		var timeSlot = await TestDataBuilder.CreateTimeSlotAsync(
			_factory.Services, _tenantId,
			new TimeOnly(8, 0), new TimeOnly(9, 0));
		await TestDataBuilder.CreateSchemaSlotAsync(
			_factory.Services, _tenantId,
			schema.Id, timeSlot.Id, friCourse.Id, staff.Id);

		var response = await _adminClient.GetAsync("/api/v1/compliance-coverage/coverage");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var dto = await response.Content.ReadFromJsonAsync<CoverageResponseDto>(JsonOpts);
		await Assert.That(dto).IsNotNull();

		var classDto = dto!.Classes.FirstOrDefault(c => c.ClassId == klass.Id);
		await Assert.That(classDto).IsNotNull();
		// All subjects should be missing — the Fri slot contributed nothing
		await Assert.That(classDto!.Subjects.All(s => s.Status == "missing")).IsTrue();
	}

	/// <summary>Also the Excel report and the dashboard, which must agree with the page.</summary>
	[Test]
	public async Task GetCoverage_FagSplitOverCategories_CountsEachShareTowardsItsOwn()
	{
		var (klass, schema) = await CreateGradedClassWithActiveSchemaAsync(3, "3.projekt");
		var projekt = await TestDataBuilder.CreateCourseAsync(_factory.Services, _tenantId, "Projekt", categoryShares:
			[new(SubjectCategory.Dansk, 50), new(SubjectCategory.Historie, 30), new(SubjectCategory.Fri, 20)]);
		var dansk = await CreateCourseWithCategoryAsync(SubjectCategory.Dansk, "Dansk");
		var staff = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId);
		var timeSlot = await TestDataBuilder.CreateTimeSlotAsync(
			_factory.Services, _tenantId, new TimeOnly(8, 0), new TimeOnly(10, 0));
		foreach (var (course, weekday) in new[] { (projekt, DayOfWeek.Monday), (projekt, DayOfWeek.Tuesday), (dansk, DayOfWeek.Wednesday) })
		{
			await TestDataBuilder.CreateSchemaSlotAsync(
				_factory.Services, _tenantId, schema.Id, timeSlot.Id, course.Id, staff.Id, weekday);
		}

		var coverage = await _adminClient.GetFromJsonAsync<CoverageResponseDto>("/api/v1/compliance-coverage/coverage", JsonOpts);

		// 4 hours of projekt and 2 of dansk.
		var classDto = coverage!.Classes.Single(c => c.ClassId == klass.Id);
		var hours = classDto.Subjects.Where(s => s.WeeklyHours > 0).ToDictionary(s => s.Category, s => s.WeeklyHours);
		await Assert.That(hours.Count).IsEqualTo(2);
		await Assert.That(hours["Dansk"]).IsEqualTo(4);
		await Assert.That(hours["Historie"]).IsEqualTo(1.2);

		await using var file = await _adminClient.GetStreamAsync("/api/v1/reports/uvm-minimumstimetal.xlsx");
		using var workbook = new XLWorkbook(file);
		var rows = workbook.Worksheets.First().RowsUsed().Skip(1)
			.ToDictionary(r => r.Cell(3).GetString(), r => (Weekly: r.Cell(4).GetDouble(), Status: r.Cell(7).GetString()));
		await Assert.That(rows.Count).IsEqualTo(2);
		await Assert.That(rows["Dansk"].Weekly).IsEqualTo(4);
		await Assert.That(rows["Dansk"].Status).StartsWith("Mangler");
		await Assert.That(rows["Historie"]).IsEqualTo((1.2, "Opfyldt"));

		// A split fag isn't one that lacks a category.
		var stats = await _adminClient.GetFromJsonAsync<StatsController.DashboardStats>("/api/v1/stats/dashboard", JsonOpts);
		await Assert.That(stats!.ClassGaps.Single().Kind).IsEqualTo(ClassGapKind.BelowTimetal);
	}

	[Test]
	public async Task UvmReport_SmallShares_AreListedAndNotRoundedUpToFulfilled()
	{
		var schema = await CreateGradedClassWithSchoolWeeksAsync(3, "3.små", weeks: 40);
		var staff = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId);
		// 45 minutes is exactly the timetal for historie in 3. klasse, so 99 % is just below.
		var historie = await TestDataBuilder.CreateCourseAsync(_factory.Services, _tenantId, "Historieprojekt", categoryShares:
			[new(SubjectCategory.Historie, 99), new(SubjectCategory.Fri, 1)]);
		var musik = await TestDataBuilder.CreateCourseAsync(_factory.Services, _tenantId, "Morgensang", categoryShares:
			[new(SubjectCategory.Musik, 1), new(SubjectCategory.Fri, 99)]);
		var lesson = await TestDataBuilder.CreateTimeSlotAsync(
			_factory.Services, _tenantId, new TimeOnly(8, 0), new TimeOnly(8, 45), sortOrder: 1);
		var morning = await TestDataBuilder.CreateTimeSlotAsync(
			_factory.Services, _tenantId, new TimeOnly(9, 0), new TimeOnly(9, 15), sortOrder: 2);
		await TestDataBuilder.CreateSchemaSlotAsync(_factory.Services, _tenantId, schema.Id, lesson.Id, historie.Id, staff.Id);
		await TestDataBuilder.CreateSchemaSlotAsync(_factory.Services, _tenantId, schema.Id, morning.Id, musik.Id, staff.Id);

		await using var file = await _adminClient.GetStreamAsync("/api/v1/reports/uvm-minimumstimetal.xlsx");
		using var workbook = new XLWorkbook(file);
		var status = workbook.Worksheets.First().RowsUsed().Skip(1)
			.ToDictionary(r => r.Cell(3).GetString(), r => r.Cell(7).GetString());

		await Assert.That(status.Count).IsEqualTo(2);
		await Assert.That(status["Historie"]).IsEqualTo("Mangler under 1 time");
		await Assert.That(status["Musik"]).StartsWith("Mangler");
	}

	[Test]
	public async Task GetCoverage_AnnualHours_AreRoundedOnlyOnce()
	{
		var schema = await CreateGradedClassWithSchoolWeeksAsync(3, "3.kort", weeks: 6);
		var musik = await CreateCourseWithCategoryAsync(SubjectCategory.Musik, "Musik");
		var staff = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId);
		var timeSlot = await TestDataBuilder.CreateTimeSlotAsync(
			_factory.Services, _tenantId, new TimeOnly(8, 0), new TimeOnly(8, 35));
		await TestDataBuilder.CreateSchemaSlotAsync(_factory.Services, _tenantId, schema.Id, timeSlot.Id, musik.Id, staff.Id);

		var coverage = await _adminClient.GetFromJsonAsync<CoverageResponseDto>("/api/v1/compliance-coverage/coverage", JsonOpts);

		// 35 minutes in 6 weeks is 3.5 hours.
		var subject = coverage!.Classes.Single().Subjects.Single(s => s.Category == "Musik");
		await Assert.That(subject.AnnualHours).IsEqualTo(4);
	}

	[Test]
	public async Task GetCoverage_FullHoursForSubject_ReturnsGreenStatus()
	{
		// Grade 1 Dansk vejledende = 8.25 h/week. Give >8.25h/week → green.
		var (klass, schema) = await CreateGradedClassWithActiveSchemaAsync(1, "1.green-test");
		var danskCourse = await CreateCourseWithCategoryAsync(SubjectCategory.Dansk, "Dansk grøn");
		var staff = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId);

		// 9 × 1-hour slots on different weekdays (Mon–Fri, then wrap) → 9 h/week
		var weekdays = new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday };
		for (var i = 0; i < 9; i++)
		{
			var start = new TimeOnly(8, 0).AddHours(i);
			var end = start.AddHours(1);
			var timeSlot = await TestDataBuilder.CreateTimeSlotAsync(
				_factory.Services, _tenantId, start, end, sortOrder: 100 + i);
			await TestDataBuilder.CreateSchemaSlotAsync(
				_factory.Services, _tenantId,
				schema.Id, timeSlot.Id, danskCourse.Id, staff.Id,
				weekdays[i % weekdays.Length]);
		}

		var response = await _adminClient.GetAsync("/api/v1/compliance-coverage/coverage");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var dto = await response.Content.ReadFromJsonAsync<CoverageResponseDto>(JsonOpts);
		await Assert.That(dto).IsNotNull();

		var classDto = dto!.Classes.FirstOrDefault(c => c.ClassId == klass.Id);
		await Assert.That(classDto).IsNotNull();
		var danskSubject = classDto!.Subjects.FirstOrDefault(s => s.Category == SubjectCategory.Dansk.ToString());
		await Assert.That(danskSubject).IsNotNull();
		await Assert.That(danskSubject!.Status).IsEqualTo("green");
	}

	[Test]
	public async Task GetCoverage_LowHoursForSubject_ReturnsRedStatus()
	{
		// Grade 1 Dansk vejledende = 7 h/week. Give <75% (< 5.25h) → red.
		var (klass, schema) = await CreateGradedClassWithActiveSchemaAsync(1, "1.red-test");
		var danskCourse = await CreateCourseWithCategoryAsync(SubjectCategory.Dansk, "Dansk rød");
		var staff = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId);

		// 2 × 1-hour slots → 2 h/week (< 75% of 7)
		for (var i = 0; i < 2; i++)
		{
			var start = new TimeOnly(10, 0).AddHours(i);
			var end = start.AddHours(1);
			var timeSlot = await TestDataBuilder.CreateTimeSlotAsync(
				_factory.Services, _tenantId, start, end, sortOrder: 200 + i);
			await TestDataBuilder.CreateSchemaSlotAsync(
				_factory.Services, _tenantId,
				schema.Id, timeSlot.Id, danskCourse.Id, staff.Id,
				i == 0 ? DayOfWeek.Monday : DayOfWeek.Tuesday);
		}

		var response = await _adminClient.GetAsync("/api/v1/compliance-coverage/coverage");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var dto = await response.Content.ReadFromJsonAsync<CoverageResponseDto>(JsonOpts);
		await Assert.That(dto).IsNotNull();

		var classDto = dto!.Classes.FirstOrDefault(c => c.ClassId == klass.Id);
		await Assert.That(classDto).IsNotNull();
		var danskSubject = classDto!.Subjects.FirstOrDefault(s => s.Category == SubjectCategory.Dansk.ToString());
		await Assert.That(danskSubject).IsNotNull();
		await Assert.That(danskSubject!.Status).IsEqualTo("red");
	}

	[Test]
	public async Task GetCoverage_ResultsSortedByGradeLevelThenName()
	{
		// Create grade 5 before grade 2 — result must be ordered grade asc
		await CreateGradedClassWithActiveSchemaAsync(5, "5.sort-test");
		await CreateGradedClassWithActiveSchemaAsync(2, "2.sort-test");

		var response = await _adminClient.GetAsync("/api/v1/compliance-coverage/coverage");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var dto = await response.Content.ReadFromJsonAsync<CoverageResponseDto>(JsonOpts);
		await Assert.That(dto).IsNotNull();

		var sortTestClasses = dto!.Classes
			.Where(c => c.ClassName.EndsWith(".sort-test"))
			.ToList();
		await Assert.That(sortTestClasses.Count).IsGreaterThanOrEqualTo(2);
		await Assert.That(sortTestClasses[0].GradeLevel).IsLessThanOrEqualTo(sortTestClasses[1].GradeLevel);
	}

	[Test]
	public async Task GetCoverage_CategoryTaughtOutsideUvmGradeRange_FlaggedAsUnexpected()
	{
		// Tysk only starts 6. klasse per UVM timetal — scheduling it in 3. klasse
		// should be flagged as an unexpected-grade category, not silently ignored.
		var (klass, schema) = await CreateGradedClassWithActiveSchemaAsync(3, "3.tysk-test");
		var tyskCourse = await CreateCourseWithCategoryAsync(SubjectCategory.Tysk, "Tysk for tidligt");
		var staff = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId);
		var timeSlot = await TestDataBuilder.CreateTimeSlotAsync(
			_factory.Services, _tenantId,
			new TimeOnly(8, 0), new TimeOnly(9, 0));
		await TestDataBuilder.CreateSchemaSlotAsync(
			_factory.Services, _tenantId,
			schema.Id, timeSlot.Id, tyskCourse.Id, staff.Id);

		var response = await _adminClient.GetAsync("/api/v1/compliance-coverage/coverage");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var dto = await response.Content.ReadFromJsonAsync<CoverageResponseDto>(JsonOpts);
		await Assert.That(dto).IsNotNull();

		var classDto = dto!.Classes.FirstOrDefault(c => c.ClassId == klass.Id);
		await Assert.That(classDto).IsNotNull();
		await Assert.That(classDto!.UnexpectedGradeCategories).Contains(SubjectCategory.Tysk.ToString());

		// The scheduled hours still show up in the Tysk column instead of an empty "—"
		var tyskSubject = classDto.Subjects.FirstOrDefault(s => s.Category == SubjectCategory.Tysk.ToString());
		await Assert.That(tyskSubject).IsNotNull();
		await Assert.That(tyskSubject!.Status).IsEqualTo("extra");
		await Assert.That(tyskSubject.WeeklyHours).IsEqualTo(1.0);
		await Assert.That(tyskSubject.VejledendeWeeklyHours).IsEqualTo(0.0);
	}

	[Test]
	public async Task GetCoverage_SubjectTaughtInBoernehaveklasse_NotFlaggedButShownAsExtra()
	{
		// Børnehaveklassen has no fagrække, so Dansk there must not raise a warning
		var (klass, schema) = await CreateGradedClassWithActiveSchemaAsync(0, "0.dansk-test");
		var danskCourse = await CreateCourseWithCategoryAsync(SubjectCategory.Dansk, "Dansk i 0. klasse");
		var staff = await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId);
		var timeSlot = await TestDataBuilder.CreateTimeSlotAsync(
			_factory.Services, _tenantId,
			new TimeOnly(8, 0), new TimeOnly(9, 0));
		await TestDataBuilder.CreateSchemaSlotAsync(
			_factory.Services, _tenantId,
			schema.Id, timeSlot.Id, danskCourse.Id, staff.Id);

		var response = await _adminClient.GetAsync("/api/v1/compliance-coverage/coverage");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var dto = await response.Content.ReadFromJsonAsync<CoverageResponseDto>(JsonOpts);
		var classDto = dto!.Classes.FirstOrDefault(c => c.ClassId == klass.Id);
		await Assert.That(classDto).IsNotNull();
		await Assert.That(classDto!.UnexpectedGradeCategories).IsEmpty();
		var danskSubject = classDto.Subjects.FirstOrDefault(s => s.Category == SubjectCategory.Dansk.ToString());
		await Assert.That(danskSubject).IsNotNull();
		await Assert.That(danskSubject!.Status).IsEqualTo("extra");
	}

	// ── POST /api/v1/compliance-coverage/snapshots ─────────────────────────────────────

	[Test]
	public async Task CreateSnapshot_Admin_SavesVersionThatIsListed()
	{
		var response = await _adminClient.PostAsJsonAsync(
			"/api/v1/compliance-coverage/snapshots",
			new CreateCoverageSnapshotRequest { Reason = "Før tilsynsbesøg" });
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Created);

		var snapshots = await _adminClient.GetFromJsonAsync<List<CoverageSnapshotSummaryDto>>(
			"/api/v1/compliance-coverage/snapshots", JsonOpts);
		await Assert.That(snapshots!.Select(s => s.Reason)).Contains("Før tilsynsbesøg");
	}

	[Test]
	public async Task CreateSnapshot_ReasonOver500Chars_Returns400()
	{
		var response = await _adminClient.PostAsJsonAsync(
			"/api/v1/compliance-coverage/snapshots",
			new CreateCoverageSnapshotRequest { Reason = new string('A', 501) });

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
	}
}
