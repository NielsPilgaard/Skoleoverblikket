using System.Text.Json.Serialization;
using Skoleoverblikket.Api.Tenancy;
using Microsoft.AspNetCore.Mvc;

namespace Skoleoverblikket.Api.Services;

public static class ServicesExtensions
{
	public static IServiceCollection AddDomainServices(this IServiceCollection services)
	{
		services.AddScoped<ConflictDetectionService>();
		services.AddScoped<StaffInvitationService>();
		services.AddScoped<StaffService>();
		services.AddScoped<ScheduleService>();
		services.AddScoped<SchoolLoginService>();
		services.AddScoped<AccountService>();
		services.AddScoped<ParentInvitationService>();
		services.AddScoped<BoardMemberInvitationService>();
		services.AddScoped<ExcelReportBuilder>();
		services.AddScoped<PartnerService>();
		services.AddScoped<SubscriptionService>();
		services.AddScoped<FileUploadService>();
		services.AddScoped<ClassMembershipService>();
		services.AddScoped<ClassChatService>();
		services.AddScoped<ClassPermissionService>();
		services.AddScoped<ClassService>();
		services.AddScoped<StudentService>();
		services.AddScoped<ParentService>();
		services.AddScoped<ImportService>();
		services.AddScoped<SearchService>();
		services.AddScoped<ComplianceCoverageService>();
		services.AddSingleton(TimeProvider.System);
		services.AddScoped<AbsenceService>();
		services.AddScoped<AbsenceStatsService>();
		services.AddScoped<StaffAbsenceService>();
		services.AddScoped<SubstituteService>();
		services.AddScoped<WeekPlanService>();
		services.AddScoped<RoomService>();
		services.AddScoped<TimeSlotService>();
		services.AddScoped<SchemaService>();
		services.AddScoped<SchemaImportService>();
		services.AddScoped<ScheduleImportService>();
		services.AddScoped<WeekPlanSuggestionService>();
		// One for the whole API: it reads one file at a time.
		services.AddSingleton<ScheduleOcr>();
		services.AddScoped<CourseService>();
		services.AddScoped<DemoRequestService>();
		services.AddScoped<VacationRegistrationService>();
		services.AddScoped<SchoolDeletionService>();
		services.AddScoped<SchoolExportService>();
		services.AddScoped<DataProcessingAgreementService>();
		services.AddScoped<SchoolSignupService>();
#pragma warning disable EXTEXP0001 // Experimental, but the only way to remove a default handler from one client.
		services.AddHttpClient<CompanyLookupService>(client =>
		{
			client.BaseAddress = new Uri("https://apicvr.dk/");
			// Signup waits for this, and the fields can be typed by hand.
			client.Timeout = TimeSpan.FromSeconds(5);
			client.DefaultRequestHeaders.UserAgent.ParseAdd("Skoleoverblikket (CVR-opslag)");
		})
		// No retries: they would ignore a "slow down" from the register, and the next letter typed searches again.
		.RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001
		services.AddScoped<ExternalLinkService>();
		services.AddScoped<OnboardingService>();
		services.AddScoped<SchoolSettingsService>();
		services.AddScoped<MessageRecipientService>();
		services.AddScoped<ContactThreadService>();
		services.AddScoped<ContactDirectoryService>();
		services.AddScoped<INotificationService, NotificationService>();
		services.AddSingleton<NotificationEmailQueue>();
		services.AddHostedService(sp => sp.GetRequiredService<NotificationEmailQueue>());
		services.AddSingleton<UvmTimetableService>();
		services.AddSingleton<HelpArticleService>();
		services.AddBackupStatus();

		services.AddHostedService<ClassChatAttachmentSweeper>();
		services.AddHostedService<AbsenceRetentionJob>();
		services.AddHostedService<SchoolRetentionJob>();
		services.AddHostedService<WelcomeEmailJob>();

		services.AddOptions<ApplicationOptions>()
			.BindConfiguration(ApplicationOptions.SectionName)
			.ValidateDataAnnotations()
			.ValidateOnStart();

		services.AddProblemDetails();

		services.AddControllers(options =>
			{
				// Order matters: an expired subscription blocks writes before module checks run.
				options.Filters.AddService<SubscriptionAccessFilter>();
				options.Filters.AddService<ModuleAccessFilter>();
			})
			.AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));

		return services;
	}
}
