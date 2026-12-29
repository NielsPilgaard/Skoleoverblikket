using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Skoleoverblikket.Api.Controllers;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.IntegrationTests.Infrastructure;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Services;

namespace Skoleoverblikket.Api.IntegrationTests;

/// <summary>
/// Integration tests for StatsController's dashboard endpoints.
/// Covers:
///   - GET /stats/dashboard: pending absence count, open vacation window selection,
///     and the parent-module gating of the unread beskeder/kontaktbog counts.
///   - GET /stats/my-dashboard: staff-only access at the API boundary, today's
///     schedule scoped to the calling staff member, and unread counts.
/// Each test uses its own tenant so counts stay isolated from sibling tests.
/// </summary>
[ClassDataSource<ApiFactory>(Shared = SharedType.PerTestSession)]
public sealed class StatsControllerTests(ApiFactory factory)
{
	private static readonly JsonSerializerOptions JsonOpts = new()
	{
		Converters = { new JsonStringEnumConverter() },
		PropertyNameCaseInsensitive = true,
	};

	private readonly ApiFactory _factory = factory;

	// ── Private helpers ──────────────────────────────────────────────────────────

	private HttpClient CreateClient(Guid tenantId, string roles, string subject)
	{
		var client = _factory.CreateClient();
		client.DefaultRequestHeaders.Add("X-Test-TenantId", tenantId.ToString());
		client.DefaultRequestHeaders.Add("X-Test-Roles", roles);
		client.DefaultRequestHeaders.Add("X-Test-Subject", subject);
		return client;
	}

	/// <summary>Creates a fresh tenant so per-test counts don't collide.</summary>
	private async Task<Guid> CreateTenantAsync()
	{
		var tenantId = Guid.NewGuid();
		await TestDataBuilder.CreateSchoolAsync(_factory.Services, tenantId);
		return tenantId;
	}

	/// <summary>
	/// Grants the parent module via an admin override, mirroring how BillingTests
	/// activates a module without going through Stripe.
	/// </summary>
	private async Task ActivateParentModuleAsync(Guid tenantId)
	{
		using var scope = _factory.Services.CreateScope();
		var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

		var subscriptionId = Guid.NewGuid();
		db.Subscriptions.Add(new Subscription
		{
			Id = subscriptionId,
			SchoolId = tenantId,
			Status = SubscriptionStatus.Active,
			Interval = BillingInterval.Monthly,
			TrialEnd = DateTimeOffset.UtcNow.AddDays(-1),
		});
		db.SubscriptionModuleItems.Add(new SubscriptionModuleItem
		{
			Id = Guid.NewGuid(),
			SubscriptionId = subscriptionId,
			Module = SubscriptionModule.ParentModule,
			IsAdminOverride = true,
		});
		await db.SaveChangesAsync();
	}

	/// <summary>Creates an Active subscription with no modules — parent module inactive.</summary>
	private async Task CreateSubscriptionWithoutModulesAsync(Guid tenantId)
	{
		using var scope = _factory.Services.CreateScope();
		var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

		db.Subscriptions.Add(new Subscription
		{
			Id = Guid.NewGuid(),
			SchoolId = tenantId,
			Status = SubscriptionStatus.Active,
			Interval = BillingInterval.Monthly,
			TrialEnd = DateTimeOffset.UtcNow.AddDays(-1),
		});
		await db.SaveChangesAsync();
	}

	private async Task<Student> CreateStudentAsync(Guid tenantId, Guid classId, string name = "Elev Testsen")
	{
		using var scope = _factory.Services.CreateScope();
		var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
		var student = new Student
		{
			Id = Guid.NewGuid(),
			TenantId = tenantId,
			Name = name,
			ClassId = classId,
		};
		db.Students.Add(student);
		await db.SaveChangesAsync();
		return student;
	}

	private async Task<Parent> CreateParentAsync(Guid tenantId, string keycloakSubject, Guid? studentId = null)
	{
		using var scope = _factory.Services.CreateScope();
		var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
		var parent = new Parent
		{
			Id = Guid.NewGuid(),
			TenantId = tenantId,
			Name = "Forælder Testsen",
			Email = $"{keycloakSubject}@test.dk",
			KeycloakSubject = keycloakSubject,
		};
		if (studentId is not null)
		{
			parent.Students.Add(await db.Students.IgnoreQueryFilters().FirstAsync(s => s.Id == studentId));
		}

		db.Parents.Add(parent);
		await db.SaveChangesAsync();
		return parent;
	}

	private static async Task ReportAbsenceAsync(
		HttpClient parentClient, Guid studentId, AbsenceCategory category, DateOnly date)
	{
		var response = await parentClient.PostAsJsonAsync("/api/v1/absence",
			new ReportAbsenceRequest(studentId, date, null, category, null), JsonOpts);
		response.EnsureSuccessStatusCode();
	}

	private Task<VacationRegistrationController.WindowDto> CreateWindowAsync(
		Guid tenantId, bool isOpen, int deadlineInDays, string title = "Sommerferie tilmelding") =>
		TestDataBuilder.CreateVacationWindowAsync(_factory.Services, tenantId, isOpen, deadlineInDays, title);

	private async Task CreateMessageAsync(Guid tenantId, Guid recipientId, bool read)
	{
		using var scope = _factory.Services.CreateScope();
		var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
		db.Messages.Add(new Message
		{
			Id = Guid.NewGuid(),
			TenantId = tenantId,
			SenderId = Guid.NewGuid(),
			SenderType = Skoleoverblikket.Api.Services.RecipientType.Parent,
			RecipientId = recipientId,
			RecipientType = Skoleoverblikket.Api.Services.RecipientType.Staff,
			Subject = "Test",
			Body = "Test besked",
			SentAt = DateTimeOffset.UtcNow,
			ReadAt = read ? DateTimeOffset.UtcNow : null,
		});
		await db.SaveChangesAsync();
	}

	private async Task CreateContactMessageAsync(Guid tenantId, Guid studentId, SenderType senderType, bool read)
	{
		using var scope = _factory.Services.CreateScope();
		var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

		var thread = await db.ContactThreads
			.IgnoreQueryFilters()
			.FirstOrDefaultAsync(t => t.TenantId == tenantId && t.StudentId == studentId);
		if (thread is null)
		{
			thread = new ContactThread
			{
				Id = Guid.NewGuid(),
				TenantId = tenantId,
				StudentId = studentId,
			};
			db.ContactThreads.Add(thread);
			await db.SaveChangesAsync();
		}

		db.ContactMessages.Add(new ContactMessage
		{
			Id = Guid.NewGuid(),
			TenantId = tenantId,
			ThreadId = thread.Id,
			SenderType = senderType,
			SenderId = Guid.NewGuid(),
			Body = "Test kontaktbesked",
			SentAt = DateTimeOffset.UtcNow,
			ReadAt = read ? DateTimeOffset.UtcNow : null,
		});
		await db.SaveChangesAsync();
	}

	// ── GET /stats/dashboard — attention alerts ──────────────────────────────────

	[Test]
	public async Task GetDashboard_CountsOnlyPendingLeaveRequests()
	{
		var tenantId = await CreateTenantAsync();
		var (klass, _) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, tenantId);
		var student = await CreateStudentAsync(tenantId, klass.Id);
		await CreateParentAsync(tenantId, "stats-absence-parent", student.Id);
		using var parentClient = CreateClient(tenantId, "parent", "stats-absence-parent");
		// Reports covering only weekend days are rejected, so pin every date to a weekday.
		var nextWeek = AbsenceTestKit.SchoolDayFrom(AbsenceTestKit.DanishToday().AddDays(7));
		var dayAfter = AbsenceTestKit.SchoolDayFrom(nextWeek.AddDays(1));

		// Two pending leave requests count; a sick report is final on submit and does not.
		await ReportAbsenceAsync(parentClient, student.Id, AbsenceCategory.ExtraordinaryLeave, nextWeek);
		await ReportAbsenceAsync(parentClient, student.Id, AbsenceCategory.ExtraordinaryLeave, dayAfter);
		await ReportAbsenceAsync(parentClient, student.Id, AbsenceCategory.Illness, AbsenceTestKit.SickDay());

		using var client = CreateClient(tenantId, "admin", TestDataBuilder.DefaultSubject);
		var stats = await client.GetFromJsonAsync<StatsController.DashboardStats>(
			"/api/v1/stats/dashboard", JsonOpts);

		await Assert.That(stats).IsNotNull();
		await Assert.That(stats!.PendingAbsenceCount).IsEqualTo(2);
	}

	[Test]
	public async Task GetDashboard_SummarizesActiveSchemas()
	{
		var tenantId = await CreateTenantAsync();
		var teacher = await TestDataBuilder.CreateStaffAsync(
			_factory.Services, tenantId, "Anders Lærer", StaffRole.Teacher);
		var aide = await TestDataBuilder.CreateStaffAsync(
			_factory.Services, tenantId, "Pia Pædagog", StaffRole.Aide);
		var (klass, schema) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, tenantId, "2.b");
		await CreateClassWithoutSchemaAsync(tenantId, "3.a");
		var course = await TestDataBuilder.CreateCourseAsync(_factory.Services, tenantId);
		var timeSlot = await TestDataBuilder.CreateTimeSlotAsync(
			_factory.Services, tenantId, new TimeOnly(8, 0), new TimeOnly(8, 45));

		await TestDataBuilder.CreateSchemaSlotAsync(
			_factory.Services, tenantId, schema.Id, timeSlot.Id, course.Id, teacher.Id, DayOfWeek.Monday);
		var withAide = await TestDataBuilder.CreateSchemaSlotAsync(
			_factory.Services, tenantId, schema.Id, timeSlot.Id, course.Id, teacher.Id, DayOfWeek.Tuesday);
		// An archived class's schema and lektioner stay out of every figure except the schema counts.
		var (archived, archivedSchema) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, tenantId, "9.x");
		await TestDataBuilder.CreateSchemaSlotAsync(
			_factory.Services, tenantId, archivedSchema.Id, timeSlot.Id, course.Id, teacher.Id, DayOfWeek.Monday);
		using (var scope = _factory.Services.CreateScope())
		{
			var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
			var tracked = await db.SchemaSlots.IgnoreQueryFilters().FirstAsync(s => s.Id == withAide.Id);
			tracked.AideId = aide.Id;
			var archivedClass = await db.Classes.IgnoreQueryFilters().FirstAsync(c => c.Id == archived.Id);
			archivedClass.ArchivedAt = DateTimeOffset.UtcNow;
			await db.SaveChangesAsync();
		}

		using var client = CreateClient(tenantId, "admin", TestDataBuilder.DefaultSubject);
		var stats = await client.GetFromJsonAsync<StatsController.DashboardStats>(
			"/api/v1/stats/dashboard", JsonOpts);

		await Assert.That(stats!.SchemasTotal).IsEqualTo(2);
		await Assert.That(stats.SchemasComplete).IsEqualTo(2);

		await Assert.That(stats.HoursPerCourse.Count).IsEqualTo(1);
		await Assert.That(stats.HoursPerCourse[0].ClassId).IsEqualTo(klass.Id);
		await Assert.That(stats.HoursPerCourse[0].ClassName).IsEqualTo("2.b");
		await Assert.That(stats.HoursPerCourse[0].CourseName).IsEqualTo("Dansk");
		await Assert.That(stats.HoursPerCourse[0].Hours).IsEqualTo(1.5);

		await Assert.That(stats.HoursPerStaff.Count).IsEqualTo(2);
		await Assert.That(stats.HoursPerStaff[0].StaffId).IsEqualTo(teacher.Id);
		await Assert.That(stats.HoursPerStaff[0].Hours).IsEqualTo(1.5);
		await Assert.That(stats.HoursPerStaff[1].StaffId).IsEqualTo(aide.Id);
		await Assert.That(stats.HoursPerStaff[1].Role).IsEqualTo(StaffRole.Aide);
		await Assert.That(stats.HoursPerStaff[1].Hours).IsEqualTo(0.75);

		// 3.a has no schema; 2.b has one but no klassetrin, so UVM's timetal can't be checked yet.
		await Assert.That(stats.ClassGaps.Count).IsEqualTo(2);
		await Assert.That(stats.ClassGaps[0].ClassName).IsEqualTo("3.a");
		await Assert.That(stats.ClassGaps[0].Kind).IsEqualTo(ClassGapKind.NoSchema);
		await Assert.That(stats.ClassGaps[1].ClassId).IsEqualTo(klass.Id);
		await Assert.That(stats.ClassGaps[1].SchemaId).IsEqualTo(schema.Id);
		await Assert.That(stats.ClassGaps[1].Kind).IsEqualTo(ClassGapKind.NoGradeLevel);
	}

	[Test]
	public async Task GetDashboard_ClassGaps_NameTheFirstThingToFix()
	{
		var tenantId = await CreateTenantAsync();
		var teacher = await TestDataBuilder.CreateStaffAsync(
			_factory.Services, tenantId, "Anders Lærer", StaffRole.Teacher);
		var timeSlot = await TestDataBuilder.CreateTimeSlotAsync(
			_factory.Services, tenantId, new TimeOnly(8, 0), new TimeOnly(8, 45));
		var dansk = await TestDataBuilder.CreateCourseAsync(_factory.Services, tenantId, "Dansk", SubjectCategory.Dansk);
		var klassensTid = await TestDataBuilder.CreateCourseAsync(_factory.Services, tenantId, "Klassens tid");

		var (uncategorised, uncategorisedSchema) = await CreateGradedClassWithSchemaAsync(tenantId, "1.a", 1);
		await TestDataBuilder.CreateSchemaSlotAsync(
			_factory.Services, tenantId, uncategorisedSchema.Id, timeSlot.Id, klassensTid.Id, teacher.Id, DayOfWeek.Monday);
		var (below, belowSchema) = await CreateGradedClassWithSchemaAsync(tenantId, "2.a", 2);
		await TestDataBuilder.CreateSchemaSlotAsync(
			_factory.Services, tenantId, belowSchema.Id, timeSlot.Id, dansk.Id, teacher.Id, DayOfWeek.Monday);

		using var client = CreateClient(tenantId, "admin", TestDataBuilder.DefaultSubject);
		var stats = await client.GetFromJsonAsync<StatsController.DashboardStats>(
			"/api/v1/stats/dashboard", JsonOpts);

		await Assert.That(stats!.ClassGaps.Count).IsEqualTo(2);

		var first = stats.ClassGaps[0];
		await Assert.That(first.ClassId).IsEqualTo(uncategorised.Id);
		await Assert.That(first.Kind).IsEqualTo(ClassGapKind.CoursesWithoutCategory);
		await Assert.That(first.CourseNames).IsEquivalentTo(new[] { "Klassens tid" });

		// One 45-minute dansk lektion is far below timetal; matematik isn't taught at all.
		var second = stats.ClassGaps[1];
		await Assert.That(second.ClassId).IsEqualTo(below.Id);
		await Assert.That(second.SchemaId).IsEqualTo(belowSchema.Id);
		await Assert.That(second.Kind).IsEqualTo(ClassGapKind.BelowTimetal);
		var danskGap = second.Shortfalls.Single(s => s.Category == nameof(SubjectCategory.Dansk));
		await Assert.That(danskGap.MissingWeeklyHours).IsGreaterThan(0);
		await Assert.That(second.Shortfalls.Any(s => s.Category == nameof(SubjectCategory.Matematik))).IsTrue();
	}

	/// <summary>A draft without dates also runs, but hours in it must not hide what the real skema lacks.</summary>
	[Test]
	public async Task GetDashboard_ClassGaps_MeasureTheDatedSchemaWhenThereIsADraftToo()
	{
		var tenantId = await CreateTenantAsync();
		var teacher = await TestDataBuilder.CreateStaffAsync(_factory.Services, tenantId, "Anders Lærer");
		var dansk = await TestDataBuilder.CreateCourseAsync(_factory.Services, tenantId, "Dansk", SubjectCategory.Dansk);
		var lesson = await TestDataBuilder.CreateTimeSlotAsync(
			_factory.Services, tenantId, new TimeOnly(8, 0), new TimeOnly(8, 45), sortOrder: 1);
		var wholeDay = await TestDataBuilder.CreateTimeSlotAsync(
			_factory.Services, tenantId, new TimeOnly(9, 0), new TimeOnly(21, 0), sortOrder: 2);
		var (klass, schema) = await CreateGradedClassWithSchemaAsync(tenantId, "2.a", 2);
		await TestDataBuilder.CreateSchemaSlotAsync(
			_factory.Services, tenantId, schema.Id, lesson.Id, dansk.Id, teacher.Id);
		var draft = await TestDataBuilder.CreateSchemaAsync(_factory.Services, tenantId, klass.Id, "Kladde", null, null);
		await TestDataBuilder.CreateSchemaSlotAsync(
			_factory.Services, tenantId, draft.Id, wholeDay.Id, dansk.Id, teacher.Id);

		using var client = CreateClient(tenantId, "admin", TestDataBuilder.DefaultSubject);
		var stats = await client.GetFromJsonAsync<StatsController.DashboardStats>("/api/v1/stats/dashboard", JsonOpts);

		var gap = stats!.ClassGaps.Single();
		await Assert.That(gap.SchemaId).IsEqualTo(schema.Id);
		await Assert.That(gap.Shortfalls.Any(s => s.Category == nameof(SubjectCategory.Dansk))).IsTrue();
	}

	private async Task<(Class klass, SchemaDto schema)> CreateGradedClassWithSchemaAsync(Guid tenantId, string name, int gradeLevel)
	{
		var (klass, schema) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, tenantId, name);
		using var admin = CreateClient(tenantId, "admin", TestDataBuilder.DefaultSubject);
		var response = await admin.PutAsJsonAsync(
			$"/api/v1/classes/{klass.Id}", new ClassesController.UpsertClassRequest(name, null, gradeLevel));
		response.EnsureSuccessStatusCode();
		return (klass, schema);
	}

	private async Task CreateClassWithoutSchemaAsync(Guid tenantId, string name)
	{
		using var admin = CreateClient(tenantId, "admin", TestDataBuilder.DefaultSubject);
		var response = await admin.PostAsJsonAsync("/api/v1/classes", new ClassesController.UpsertClassRequest(name, null, null));
		response.EnsureSuccessStatusCode();
	}

	[Test]
	public async Task GetDashboard_NoPendingAbsences_ReturnsZero()
	{
		var tenantId = await CreateTenantAsync();

		using var client = CreateClient(tenantId, "admin", TestDataBuilder.DefaultSubject);
		var stats = await client.GetFromJsonAsync<StatsController.DashboardStats>(
			"/api/v1/stats/dashboard", JsonOpts);

		await Assert.That(stats!.PendingAbsenceCount).IsEqualTo(0);
		await Assert.That(stats.OpenVacationWindow).IsNull();
	}

	[Test]
	public async Task GetDashboard_PicksEarliestDeadlineOpenWindow()
	{
		var tenantId = await CreateTenantAsync();
		await CreateWindowAsync(tenantId, isOpen: true, deadlineInDays: 30, title: "Senere frist");
		var earliest = await CreateWindowAsync(tenantId, isOpen: true, deadlineInDays: 7, title: "Tidligste frist");

		using var client = CreateClient(tenantId, "admin", TestDataBuilder.DefaultSubject);
		var stats = await client.GetFromJsonAsync<StatsController.DashboardStats>(
			"/api/v1/stats/dashboard", JsonOpts);

		await Assert.That(stats!.OpenVacationWindow).IsNotNull();
		await Assert.That(stats.OpenVacationWindow!.WindowId).IsEqualTo(earliest.Id);
		await Assert.That(stats.OpenVacationWindow.Title).IsEqualTo("Tidligste frist");
	}

	[Test]
	public async Task GetDashboard_IgnoresClosedAndExpiredWindows()
	{
		var tenantId = await CreateTenantAsync();
		await CreateWindowAsync(tenantId, isOpen: false, deadlineInDays: 7);
		await CreateWindowAsync(tenantId, isOpen: true, deadlineInDays: -1);

		using var client = CreateClient(tenantId, "admin", TestDataBuilder.DefaultSubject);
		var stats = await client.GetFromJsonAsync<StatsController.DashboardStats>(
			"/api/v1/stats/dashboard", JsonOpts);

		await Assert.That(stats!.OpenVacationWindow).IsNull();
	}

	// ── GET /stats/dashboard — module gating ─────────────────────────────────────

	[Test]
	public async Task GetDashboard_ParentModuleInactive_UnreadCountsAreNull()
	{
		var tenantId = await CreateTenantAsync();
		await CreateSubscriptionWithoutModulesAsync(tenantId);

		using var client = CreateClient(tenantId, "admin", TestDataBuilder.DefaultSubject);
		var stats = await client.GetFromJsonAsync<StatsController.DashboardStats>(
			"/api/v1/stats/dashboard", JsonOpts);

		await Assert.That(stats!.UnreadMessageCount).IsNull();
		await Assert.That(stats.UnreadKontaktbogCount).IsNull();
	}

	[Test]
	public async Task GetDashboard_ParentModuleActive_ReturnsUnreadCounts()
	{
		var tenantId = await CreateTenantAsync();
		await ActivateParentModuleAsync(tenantId);

		var admin = await TestDataBuilder.CreateStaffAsync(
			_factory.Services, tenantId, "Admin Hansen", StaffRole.Teacher,
			isAdmin: true, keycloakSubject: "stats-admin-module");

		await CreateMessageAsync(tenantId, admin.Id, read: false);
		await CreateMessageAsync(tenantId, admin.Id, read: false);
		await CreateMessageAsync(tenantId, admin.Id, read: true);

		var (klass, _) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, tenantId);
		var student = await CreateStudentAsync(tenantId, klass.Id);
		await CreateContactMessageAsync(tenantId, student.Id, SenderType.Parent, read: false);
		await CreateContactMessageAsync(tenantId, student.Id, SenderType.Parent, read: true);
		// Staff-sent messages are never "unread" for staff.
		await CreateContactMessageAsync(tenantId, student.Id, SenderType.Staff, read: false);

		using var client = CreateClient(tenantId, "admin", "stats-admin-module");
		var stats = await client.GetFromJsonAsync<StatsController.DashboardStats>(
			"/api/v1/stats/dashboard", JsonOpts);

		await Assert.That(stats!.UnreadMessageCount).IsEqualTo(2);
		await Assert.That(stats.UnreadKontaktbogCount).IsEqualTo(1);
	}

	// ── GET /stats/my-dashboard — access control ─────────────────────────────────

	[Test]
	public async Task GetMyDashboard_Admin_IsRejected()
	{
		var tenantId = await CreateTenantAsync();
		await TestDataBuilder.CreateStaffAsync(
			_factory.Services, tenantId, "Admin Hansen", StaffRole.Teacher,
			isAdmin: true, keycloakSubject: "my-dash-admin");

		using var client = CreateClient(tenantId, "admin", "my-dash-admin");
		var response = await client.GetAsync("/api/v1/stats/my-dashboard");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
	}

	[Test]
	public async Task GetMyDashboard_Parent_IsRejected()
	{
		var tenantId = await CreateTenantAsync();

		using var client = CreateClient(tenantId, "parent", "my-dash-parent");
		var response = await client.GetAsync("/api/v1/stats/my-dashboard");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
	}

	[Test]
	public async Task GetMyDashboard_Board_IsRejected()
	{
		var tenantId = await CreateTenantAsync();

		using var client = CreateClient(tenantId, "board", "my-dash-board");
		var response = await client.GetAsync("/api/v1/stats/my-dashboard");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
	}

	[Test]
	public async Task GetMyDashboard_SuperAdmin_IsRejected()
	{
		var tenantId = await CreateTenantAsync();

		using var client = CreateClient(tenantId, "superadmin", "my-dash-superadmin");
		var response = await client.GetAsync("/api/v1/stats/my-dashboard");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
	}

	[Test]
	public async Task GetMyDashboard_StaffFlaggedAdminInDb_IsRejected()
	{
		// IsAdmin can be set on the Staff row without the Keycloak admin claim being
		// present on the token — the claim reject alone would let this caller through.
		var tenantId = await CreateTenantAsync();
		await TestDataBuilder.CreateStaffAsync(
			_factory.Services, tenantId, "Db Admin", StaffRole.Teacher,
			isAdmin: true, keycloakSubject: "my-dash-db-admin");

		using var client = CreateClient(tenantId, "user", "my-dash-db-admin");
		var response = await client.GetAsync("/api/v1/stats/my-dashboard");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
	}

	[Test]
	public async Task GetMyDashboard_UnknownStaffSubject_IsRejected()
	{
		var tenantId = await CreateTenantAsync();

		using var client = CreateClient(tenantId, "user", "my-dash-nobody");
		var response = await client.GetAsync("/api/v1/stats/my-dashboard");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
	}

	// ── GET /stats/my-dashboard — today's schedule ───────────────────────────────

	[Test]
	public async Task GetMyDashboard_ReturnsOnlyCallersLektionerForToday()
	{
		var tenantId = await CreateTenantAsync();
		var teacher = await TestDataBuilder.CreateStaffAsync(
			_factory.Services, tenantId, "Anders Lærer", StaffRole.Teacher,
			keycloakSubject: "my-dash-teacher");
		var other = await TestDataBuilder.CreateStaffAsync(
			_factory.Services, tenantId, "Bente Lærer", StaffRole.Teacher,
			keycloakSubject: "my-dash-other");

		var (_, schema) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, tenantId);
		var (_, otherSchema) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, tenantId, "3.b");
		var course = await TestDataBuilder.CreateCourseAsync(_factory.Services, tenantId);
		var timeSlot = await TestDataBuilder.CreateTimeSlotAsync(
			_factory.Services, tenantId, new TimeOnly(8, 0), new TimeOnly(8, 45));

		var today = AbsenceTestKit.DanishToday().DayOfWeek;
		var notToday = today == DayOfWeek.Monday ? DayOfWeek.Tuesday : DayOfWeek.Monday;

		// Caller's lesson today — should appear.
		await TestDataBuilder.CreateSchemaSlotAsync(
			_factory.Services, tenantId, schema.Id, timeSlot.Id, course.Id, teacher.Id, today);
		// Caller's lesson on another weekday — should not appear.
		await TestDataBuilder.CreateSchemaSlotAsync(
			_factory.Services, tenantId, schema.Id, timeSlot.Id, course.Id, teacher.Id, notToday);
		// Another teacher's lesson today — should not appear.
		await TestDataBuilder.CreateSchemaSlotAsync(
			_factory.Services, tenantId, otherSchema.Id, timeSlot.Id, course.Id, other.Id, today);

		using var client = CreateClient(tenantId, "user", "my-dash-teacher");
		var stats = await client.GetFromJsonAsync<StatsController.MyDashboardStats>(
			"/api/v1/stats/my-dashboard", JsonOpts);

		await Assert.That(stats).IsNotNull();
		await Assert.That(stats!.TodaySchedule.Count).IsEqualTo(1);
		await Assert.That(stats.TodaySchedule[0].CourseName).IsEqualTo("Dansk");
		await Assert.That(stats.TodaySchedule[0].StartTime).IsEqualTo(new TimeOnly(8, 0));
	}

	[Test]
	public async Task GetMyDashboard_IncludesLektionerWhereCallerIsAide()
	{
		var tenantId = await CreateTenantAsync();
		var teacher = await TestDataBuilder.CreateStaffAsync(
			_factory.Services, tenantId, "Anders Lærer", StaffRole.Teacher,
			keycloakSubject: "my-dash-aide-teacher");
		var aide = await TestDataBuilder.CreateStaffAsync(
			_factory.Services, tenantId, "Pia Pædagog", StaffRole.Aide,
			keycloakSubject: "my-dash-aide");

		var (_, schema) = await TestDataBuilder.CreateClassWithSchemaAsync(_factory.Services, tenantId);
		var course = await TestDataBuilder.CreateCourseAsync(_factory.Services, tenantId);
		var timeSlot = await TestDataBuilder.CreateTimeSlotAsync(
			_factory.Services, tenantId, new TimeOnly(9, 0), new TimeOnly(9, 45));

		var today = AbsenceTestKit.DanishToday().DayOfWeek;
		var slot = await TestDataBuilder.CreateSchemaSlotAsync(
			_factory.Services, tenantId, schema.Id, timeSlot.Id, course.Id, teacher.Id, today);

		using (var scope = _factory.Services.CreateScope())
		{
			var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
			var tracked = await db.SchemaSlots.IgnoreQueryFilters().FirstAsync(s => s.Id == slot.Id);
			tracked.AideId = aide.Id;
			await db.SaveChangesAsync();
		}

		using var client = CreateClient(tenantId, "user", "my-dash-aide");
		var stats = await client.GetFromJsonAsync<StatsController.MyDashboardStats>(
			"/api/v1/stats/my-dashboard", JsonOpts);

		await Assert.That(stats!.TodaySchedule.Count).IsEqualTo(1);
		await Assert.That(stats.TodaySchedule[0].SlotId).IsEqualTo(slot.Id);
	}

	[Test]
	public async Task GetMyDashboard_NoLektioner_ReturnsEmptySchedule()
	{
		var tenantId = await CreateTenantAsync();
		await TestDataBuilder.CreateStaffAsync(
			_factory.Services, tenantId, "Ledig Lærer", StaffRole.Teacher,
			keycloakSubject: "my-dash-free");

		using var client = CreateClient(tenantId, "user", "my-dash-free");
		var stats = await client.GetFromJsonAsync<StatsController.MyDashboardStats>(
			"/api/v1/stats/my-dashboard", JsonOpts);

		await Assert.That(stats!.TodaySchedule).IsEmpty();
	}

	// ── GET /stats/my-dashboard — unread counts ──────────────────────────────────

	[Test]
	public async Task GetMyDashboard_ParentModuleInactive_UnreadCountsAreNull()
	{
		var tenantId = await CreateTenantAsync();
		await CreateSubscriptionWithoutModulesAsync(tenantId);
		await TestDataBuilder.CreateStaffAsync(
			_factory.Services, tenantId, "Anders Lærer", StaffRole.Teacher,
			keycloakSubject: "my-dash-nomodule");

		using var client = CreateClient(tenantId, "user", "my-dash-nomodule");
		var stats = await client.GetFromJsonAsync<StatsController.MyDashboardStats>(
			"/api/v1/stats/my-dashboard", JsonOpts);

		await Assert.That(stats!.UnreadMessageCount).IsNull();
		await Assert.That(stats.UnreadKontaktbogCount).IsNull();
	}

	[Test]
	public async Task GetMyDashboard_UnreadMessagesScopedToCaller()
	{
		var tenantId = await CreateTenantAsync();
		await ActivateParentModuleAsync(tenantId);

		var caller = await TestDataBuilder.CreateStaffAsync(
			_factory.Services, tenantId, "Anders Lærer", StaffRole.Teacher,
			keycloakSubject: "my-dash-unread-caller");
		var other = await TestDataBuilder.CreateStaffAsync(
			_factory.Services, tenantId, "Bente Lærer", StaffRole.Teacher,
			keycloakSubject: "my-dash-unread-other");

		await CreateMessageAsync(tenantId, caller.Id, read: false);
		await CreateMessageAsync(tenantId, caller.Id, read: true);
		// Addressed to a colleague — must not count toward the caller.
		await CreateMessageAsync(tenantId, other.Id, read: false);

		using var client = CreateClient(tenantId, "user", "my-dash-unread-caller");
		var stats = await client.GetFromJsonAsync<StatsController.MyDashboardStats>(
			"/api/v1/stats/my-dashboard", JsonOpts);

		await Assert.That(stats!.UnreadMessageCount).IsEqualTo(1);
	}
}
