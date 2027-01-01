using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Skoleoverblikket.Api.Controllers;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Services;
using Skoleoverblikket.Api.Tenancy;

namespace Skoleoverblikket.Api.IntegrationTests.Infrastructure;

/// <summary>
/// Arranges test data directly via DbContext (not via the API) to keep
/// test setup fast and independent of the endpoints under test.
/// Only used for prerequisite entities (tenant root, time slots, etc.) —
/// test assertions always go through the HTTP API.
/// </summary>
public static class TestDataBuilder
{
	/// <summary>The login a test client uses when it sends no X-Test-Subject.</summary>
	public const string DefaultSubject = "test-user-id";

	/// <summary>
	/// A school whose admin is <paramref name="adminSubject"/>: roles come from Staff rows, so the default
	/// test client is admin through this row. Pass null for a school with no admin login.
	/// </summary>
	public static async Task<School> CreateSchoolAsync(
		IServiceProvider services, Guid tenantId, string name = "Teststole", string? adminSubject = DefaultSubject)
	{
		using var scope = services.CreateScope();
		var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
		var school = new School
		{
			Id = tenantId,
			Name = name,
			ContactEmail = "test@skole.dk",
		};
		db.Schools.Add(school);
		await db.SaveChangesAsync();
		if (adminSubject is not null)
		{
			await CreateStaffAsync(services, tenantId, "Test Admin", isAdmin: true, keycloakSubject: adminSubject);
		}

		return school;
	}

	public static async Task<Staff> CreateStaffAsync(
		IServiceProvider services,
		Guid tenantId,
		string name = "Anders Lærer",
		StaffRole role = StaffRole.Teacher,
		bool isAdmin = false,
		string? keycloakSubject = null)
	{
		using var scope = services.CreateScope();
		var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
		var staff = new Staff
		{
			Id = Guid.NewGuid(),
			TenantId = tenantId,
			Name = name,
			Role = role,
			IsAdmin = isAdmin,
			KeycloakSubject = keycloakSubject,
		};
		db.Staff.Add(staff);
		await db.SaveChangesAsync();
		return staff;
	}

	/// <summary>
	/// A board member with a login. BoardMemberInvitationService creates the login through Keycloak,
	/// which the default <see cref="ApiFactory"/> doesn't have, so the row is added directly.
	/// </summary>
	public static async Task<BoardMember> CreateBoardMemberAsync(
		IServiceProvider services, Guid tenantId, string keycloakSubject, string name = "Bente Bestyrelse")
	{
		using var scope = services.CreateScope();
		var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
		var member = new BoardMember
		{
			Id = Guid.NewGuid(),
			TenantId = tenantId,
			Name = name,
			Email = $"{keycloakSubject}@bestyrelse.test",
			KeycloakSubject = keycloakSubject,
		};
		db.BoardMembers.Add(member);
		await db.SaveChangesAsync();
		return member;
	}

	/// <summary>
	/// A parent of <paramref name="studentIds"/>, with a login unless <paramref name="keycloakSubject"/> is null.
	/// Skips ParentInvitationService, which creates the login through Keycloak: the default
	/// <see cref="ApiFactory"/> doesn't have it.
	/// </summary>
	public static async Task<Parent> CreateParentAsync(
		IServiceProvider services,
		Guid tenantId,
		string? keycloakSubject,
		string name = "Karen Forælder",
		string? email = null,
		bool shareContactInfo = false,
		params Guid[] studentIds)
	{
		await using var scope = services.CreateAsyncScope();
		scope.ServiceProvider.GetRequiredService<HttpTenantContext>().UseBackgroundTenant(tenantId);
		var parent = await scope.ServiceProvider.GetRequiredService<ParentService>().CreateAsync(
			name, email ?? $"{keycloakSubject}@forælder.test", keycloakSubject, studentIds, CancellationToken.None)
			?? throw new InvalidOperationException("One of the elever isn't at this school.");

		if (shareContactInfo)
		{
			// Only the parent can turn this on, so no admin-side service does it.
			parent.ShareContactInfo = true;
			await scope.ServiceProvider.GetRequiredService<AppDbContext>().SaveChangesAsync();
		}

		return parent;
	}

	public static async Task<ClassesController.ClassDto> CreateClassAsync(
		IServiceProvider services, Guid tenantId, string name = "2.b", int? gradeLevel = null)
	{
		await using var scope = services.CreateAsyncScope();
		scope.ServiceProvider.GetRequiredService<HttpTenantContext>().UseBackgroundTenant(tenantId);
		return await scope.ServiceProvider.GetRequiredService<ClassService>()
			.CreateAsync(new ClassesController.UpsertClassRequest(name, null, gradeLevel), CancellationToken.None);
	}

	/// <summary>Archives a class the way årsrul does.</summary>
	public static async Task ArchiveClassAsync(IServiceProvider services, Guid tenantId, Guid classId)
	{
		await using var scope = services.CreateAsyncScope();
		scope.ServiceProvider.GetRequiredService<HttpTenantContext>().UseBackgroundTenant(tenantId);
		await scope.ServiceProvider.GetRequiredService<ClassService>()
			.YearRollAsync(new ClassesController.YearRollRequest([], [classId], []), CancellationToken.None);
	}

	public static async Task<StudentsController.StudentDto> CreateStudentAsync(
		IServiceProvider services, Guid tenantId, Guid classId, string name = "Mikkel Elev")
	{
		await using var scope = services.CreateAsyncScope();
		scope.ServiceProvider.GetRequiredService<HttpTenantContext>().UseBackgroundTenant(tenantId);
		return await scope.ServiceProvider.GetRequiredService<StudentService>()
			.CreateAsync(new StudentsController.UpsertStudentRequest(name, classId, false), CancellationToken.None)
			?? throw new InvalidOperationException("The klasse isn't at this school.");
	}

	public static async Task<CoursesController.CourseDto> CreateCourseAsync(
		IServiceProvider services, Guid tenantId, string name = "Dansk", SubjectCategory? category = null,
		List<CoursesController.CategoryShareDto>? categoryShares = null)
	{
		await using var scope = services.CreateAsyncScope();
		scope.ServiceProvider.GetRequiredService<HttpTenantContext>().UseBackgroundTenant(tenantId);
		return await scope.ServiceProvider.GetRequiredService<CourseService>()
			.CreateCourseAsync(new CoursesController.UpsertCourseRequest(name, null, null, category, categoryShares), CancellationToken.None)
			?? throw new InvalidOperationException("The category shares are invalid.");
	}

	/// <summary>Adds a time slot to the school's lektionsstruktur, which classes and schemas inherit.</summary>
	public static async Task<TimeSlotDto> CreateTimeSlotAsync(
		IServiceProvider services, Guid tenantId,
		TimeOnly start, TimeOnly end, int sortOrder = 1)
	{
		await using var scope = services.CreateAsyncScope();
		scope.ServiceProvider.GetRequiredService<HttpTenantContext>().UseBackgroundTenant(tenantId);
		var timeSlots = scope.ServiceProvider.GetRequiredService<TimeSlotService>();
		var slots = (await timeSlots.GetForSchoolAsync(CancellationToken.None))
			.Select(s => new UpsertTimeSlotRequest(s.SortOrder, s.StartTime, s.EndTime, s.Label, s.IsBreak))
			.Append(new UpsertTimeSlotRequest(sortOrder, start, end, Label: null))
			.ToList();
		return (await timeSlots.ReplaceAsync(null, null, slots, deleteLessons: 0, CancellationToken.None)).Slots[^1];
	}

	public static async Task<CalendarEntry> CreateCalendarEntryAsync(
		IServiceProvider services, Guid tenantId,
		CalendarEntryType type, string title, DateOnly startDate, DateOnly endDate)
	{
		using var scope = services.CreateScope();
		var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
		var entry = new CalendarEntry
		{
			Id = Guid.NewGuid(),
			TenantId = tenantId,
			Type = type,
			Title = title,
			StartDate = startDate,
			EndDate = endDate,
		};
		db.CalendarEntries.Add(entry);
		await db.SaveChangesAsync();
		return entry;
	}

	public static async Task<SchoolFile> CreateSchoolFileAsync(
		IServiceProvider services, Guid tenantId, string fileName = "test.pdf")
	{
		using var scope = services.CreateScope();
		var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
		var file = new SchoolFile
		{
			Id = Guid.NewGuid(),
			TenantId = tenantId,
			FileName = fileName,
			ContentType = "application/pdf",
			SizeBytes = 1024,
			StorageKey = $"test/{Guid.NewGuid()}/{fileName}",
			Url = $"https://storage.example.com/{fileName}",
			UploadedBy = "test@skole.dk",
		};
		db.SchoolFiles.Add(file);
		await db.SaveChangesAsync();
		return file;
	}

	public static async Task<(ClassesController.ClassDto klass, SchemaDto schema)> CreateClassWithSchemaAsync(
		IServiceProvider services, Guid tenantId,
		string className = "2.b", string schemaName = "Skema 2024")
	{
		var klass = await CreateClassAsync(services, tenantId, className);

		var today = DateOnly.FromDateTime(DateTime.UtcNow);
		var schema = await CreateSchemaAsync(services, tenantId, klass.Id, schemaName, today.AddMonths(-1), today.AddMonths(11));

		return (klass, schema);
	}

	public static async Task<SchemaDto> CreateSchemaAsync(
		IServiceProvider services, Guid tenantId, Guid classId, string name, DateOnly? startDate, DateOnly? endDate)
	{
		await using var scope = services.CreateAsyncScope();
		scope.ServiceProvider.GetRequiredService<HttpTenantContext>().UseBackgroundTenant(tenantId);
		var schemas = scope.ServiceProvider.GetRequiredService<SchemaService>();
		var schema = (await schemas.CreateAsync(classId, new CreateSchemaRequest(name), CancellationToken.None))!;
		return (await schemas.SetDateRangeAsync(
			classId, schema.Id, new SetDateRangeRequest(startDate, endDate), CancellationToken.None)).Schema!;
	}

	public static async Task<SchemaSlotDto> CreateSchemaSlotAsync(
		IServiceProvider services, Guid tenantId,
		Guid schemaId, Guid timeSlotId, Guid courseId, Guid teacherId,
		DayOfWeek weekday = DayOfWeek.Monday, params Guid[] otherStaffIds)
	{
		await using var scope = services.CreateAsyncScope();
		scope.ServiceProvider.GetRequiredService<HttpTenantContext>().UseBackgroundTenant(tenantId);
		var classId = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Schemas
			.Where(s => s.Id == schemaId).Select(s => s.ClassId).SingleAsync();
		var schemas = scope.ServiceProvider.GetRequiredService<SchemaService>();
		if ((await schemas.GetSlotsAsync(classId, schemaId, CancellationToken.None))!
			.Any(s => s.TimeSlotId == timeSlotId && s.Weekday == weekday))
		{
			throw new InvalidOperationException("The cell already has a lektion, which this one would replace.");
		}

		var (status, _) = await schemas.UpsertSlotAsync(
			classId, schemaId, new UpsertSlotRequest(timeSlotId, weekday, courseId, null, [teacherId, .. otherStaffIds]), CancellationToken.None);
		if (status != SchemaService.SaveSlotStatus.Ok)
		{
			throw new InvalidOperationException($"The lektion could not be placed: {status}");
		}

		return (await schemas.GetSlotsAsync(classId, schemaId, CancellationToken.None))!
			.Single(s => s.TimeSlotId == timeSlotId && s.Weekday == weekday);
	}

	/// <summary>
	/// Gives the school a paid (non-trial) subscription with exactly <paramref name="modules"/>.
	/// A completed checkout without a Stripe subscription id activates it without calling Stripe.
	/// </summary>
	public static async Task CreateActiveSubscriptionAsync(
		IServiceProvider services, Guid tenantId, params SubscriptionModule[] modules)
	{
		await using var scope = services.CreateAsyncScope();
		var subscriptions = scope.ServiceProvider.GetRequiredService<SubscriptionService>();
		await subscriptions.GetOrCreateAsync(tenantId);
		await subscriptions.HandleWebhookAsync(new Stripe.Event
		{
			Type = Stripe.EventTypes.CheckoutSessionCompleted,
			Data = new Stripe.EventData
			{
				Object = new Stripe.Checkout.Session { Metadata = new Dictionary<string, string> { ["school_id"] = tenantId.ToString() } },
			},
		});

		foreach (var module in modules)
		{
			await subscriptions.GrantModuleOverrideAsync(tenantId, module);
		}
	}

	/// <summary>Starts a fresh 30-day trial, which has every module.</summary>
	public static async Task CreateTrialSubscriptionAsync(IServiceProvider services, Guid tenantId)
	{
		await using var scope = services.CreateAsyncScope();
		await scope.ServiceProvider.GetRequiredService<SubscriptionService>().GetOrCreateAsync(tenantId);
	}

	public static async Task RemoveModuleAsync(IServiceProvider services, Guid tenantId, SubscriptionModule module)
	{
		await using var scope = services.CreateAsyncScope();
		await scope.ServiceProvider.GetRequiredService<SubscriptionService>().RemoveModuleAsync(tenantId, module);
	}

	public static async Task<RoomsController.RoomDto> CreateRoomAsync(
		IServiceProvider services, Guid tenantId, string name = "Lokale 1")
	{
		await using var scope = services.CreateAsyncScope();
		scope.ServiceProvider.GetRequiredService<HttpTenantContext>().UseBackgroundTenant(tenantId);
		return await scope.ServiceProvider.GetRequiredService<RoomService>()
			.CreateRoomAsync(new RoomsController.UpsertRoomRequest(name, null, null), CancellationToken.None);
	}

	public static async Task<VacationRegistrationController.WindowDto> CreateVacationWindowAsync(
		IServiceProvider services,
		Guid tenantId,
		bool isOpen = true,
		int deadlineInDays = 30,
		string title = "Sommerferie tilmelding")
	{
		await using var scope = services.CreateAsyncScope();
		scope.ServiceProvider.GetRequiredService<HttpTenantContext>().UseBackgroundTenant(tenantId);
		// The API compares deadlines with the Danish date, so "today" must be the Danish date too.
		var today = SchoolDayCalendar.Today();
		return await scope.ServiceProvider.GetRequiredService<VacationRegistrationService>()
			.CreateWindowAsync(new VacationRegistrationController.CreateWindowRequest(
				title,
				today.AddDays(deadlineInDays),
				today.AddDays(60),
				today.AddDays(90),
				VacationRegistrationGranularity.Weeks,
				isOpen), CancellationToken.None);
	}
}
