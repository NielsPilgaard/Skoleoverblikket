using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Tenancy;

namespace Skoleoverblikket.Api.Services;

public enum ScheduleImportAction { Use, Create, Skip }

/// <summary>The admin's answer to what a name in the file is. TargetId only with Use.</summary>
public sealed record ScheduleImportChoice(
	ScheduleImportKind Kind,
	[Required, StringLength(200, MinimumLength = 1)] string Key,
	ScheduleImportAction Action,
	Guid? TargetId);

/// <param name="StartDate">Today or earlier changes the skema the klasse follows now. Later makes a new one from that day.</param>
public sealed record ScheduleImportRequest(
	[Required] ImportedSchedule Schedule,
	DateOnly StartDate,
	[Required, MaxLength(7000)] IReadOnlyList<ScheduleImportChoice> Choices);

/// <param name="ConfirmedLosses">The <see cref="ScheduleImportPreview.LostVersion"/> of the list the admin has seen and accepted.</param>
public sealed record ApplyScheduleImportRequest([Required] ScheduleImportRequest Import, [StringLength(100)] string? ConfirmedLosses);

/// <param name="Action">Null when we can't tell what it is, and the admin has to answer.</param>
public sealed record ScheduleImportItemDto(
	ScheduleImportKind Kind, string Key, string Name, ScheduleImportAction? Action, Guid? TargetId, int LessonCount);

public sealed record ScheduleImportLessonDto(
	DayOfWeek Weekday, TimeOnly StartTime, TimeOnly EndTime, string CourseName, string? RoomName, IReadOnlyList<string> StaffNames);

public sealed record ScheduleImportChangeDto(ScheduleImportLessonDto Before, ScheduleImportLessonDto After);

/// <param name="CurrentSchemaName">The skema that is changed or replaced. Null when the klasse has none.</param>
/// <param name="NewSchemaFrom">When a new skema starts. Null when the current one is changed.</param>
public sealed record ScheduleImportClassDto(
	Guid ClassId,
	string ClassName,
	bool IsNew,
	string? CurrentSchemaName,
	DateOnly? NewSchemaFrom,
	IReadOnlyList<ScheduleImportLessonDto> Added,
	IReadOnlyList<ScheduleImportChangeDto> Changed,
	IReadOnlyList<ScheduleImportLessonDto> Removed,
	int UnchangedCount);

/// <summary>One lektion several klasser have together.</summary>
public sealed record SharedLessonDto(DayOfWeek Weekday, int Period, string CourseName, IReadOnlyList<string> ClassNames);

public sealed record LeftOutLessonDto(
	string ClassName, DayOfWeek Weekday, int Period, string? CourseName, string? TeacherName, LeftOutReason Reason);

/// <param name="HasWeekPlan">The ugeplan has text, lektier, files or another fag for the lektion that day.</param>
public sealed record LostDateDto(DateOnly Date, bool HasWeekPlan, IReadOnlyList<string> Substitutes);

/// <summary>What an import deletes along with a lektion that goes away, or the vikarer of one that gets a new time or that someone is taken off.</summary>
/// <param name="EarlierWeeks">How many past weeks of ugeplan are deleted too.</param>
public sealed record LostContentDto(
	string ClassName, DayOfWeek Weekday, TimeOnly StartTime, string CourseName, IReadOnlyList<LostDateDto> Dates, int EarlierWeeks);

/// <summary>Everything after <paramref name="TimeSlots"/> is empty until every item has an answer.</summary>
/// <param name="LostVersion">Stands for exactly what <paramref name="Lost"/> says. Null when nothing is lost.</param>
public sealed record ScheduleImportPreview(
	IReadOnlyList<ScheduleImportItemDto> Items,
	IReadOnlyList<TimeSlotDto> TimeSlots,
	IReadOnlyList<ScheduleImportClassDto> Classes,
	IReadOnlyList<ConflictInfo> Conflicts,
	IReadOnlyList<SharedLessonDto> Shared,
	IReadOnlyList<LeftOutLessonDto> LeftOut,
	IReadOnlyList<LostContentDto> Lost,
	string? LostVersion);

public sealed record ScheduleImportResult(int ClassCount, int LessonCount);

/// <summary>
/// Imports the skema of a whole school from its skemaprogram: finds out what each name in the file is here, shows what
/// would change, and saves it. A new import of a changed file updates the lektioner instead of adding them again.
/// The file itself is never stored. Lektioner and new klasser, fag, medarbejdere and lokaler are written by the
/// services that own them; this one owns <see cref="ScheduleImportMatch"/>.
/// </summary>
public sealed class ScheduleImportService(
	AppDbContext db,
	ITenantContext tenant,
	SchemaService schemas,
	WeekPlanService weekPlans,
	TimeSlotService timeSlots,
	ConflictDetectionService conflicts,
	ClassService classes,
	CourseService courses,
	StaffService staff,
	RoomService rooms,
	OnboardingService onboarding)
{
	public enum Status { Ok, NoTimeSlots, InvalidChoice, Unanswered, LosesContent }

	private static readonly CultureInfo Danish = CultureInfo.GetCultureInfo("da-DK");

	/// <summary>What a name in the file is. No target: left out. Not in the answers at all: unknown.</summary>
	private sealed record Target(Guid Id, string Name, bool IsNew = false, StaffRole Role = StaffRole.Teacher);

	private sealed record Names(
		List<ScheduleImportItemDto> Items, Dictionary<(ScheduleImportKind Kind, string Key), Target?> Targets, List<TimeSlot> SchoolLessons)
	{
		public Target? Find(ScheduleImportKind kind, string? key) => key is null ? null : Targets.GetValueOrDefault((kind, key));
	}

	private sealed record CurrentSchema(Guid Id, string Name, DateOnly? StartDate, DateOnly? EndDate);

	private sealed record ClassPlan(
		Target Class, CurrentSchema? Current, bool InPlace, DateOnly StartDate, List<TimeSlot> TimeSlots, ScheduleImportPlan.Result Result);

	public async Task<(Status Status, ScheduleImportPreview? Preview)> PreviewAsync(
		ScheduleImportRequest request, CancellationToken cancellationToken)
	{
		var (status, names) = await ResolveNamesAsync(request, cancellationToken);
		if (names is null)
		{
			return (status, null);
		}

		var lessonDtos = names.SchoolLessons.ConvertAll(s => new TimeSlotDto(s.Id, s.ClassId, s.SortOrder, s.StartTime, s.EndTime, s.Label, s.IsBreak));
		if (names.Items.Exists(i => i.Action is null))
		{
			return (Status.Ok, new ScheduleImportPreview(names.Items, lessonDtos, [], [], [], [], [], null));
		}

		var plans = await PlanAsync(request, names, cancellationToken);
		var labels = await LabelsAsync(names, cancellationToken);
		var (conflictInfos, shared) = await CheckConflictsAsync(plans, labels, cancellationToken);
		var lost = await FindLostContentAsync(plans, labels, cancellationToken);
		return (Status.Ok, new ScheduleImportPreview(
			names.Items,
			lessonDtos,
			plans.ConvertAll(p => ToDto(p, labels)),
			conflictInfos,
			shared,
			[.. plans.SelectMany(p => p.Result.LeftOut, (p, l) => new LeftOutLessonDto(
				p.Class.Name, l.Row.Source.Weekday, l.Row.Source.Period,
				l.Row.CourseId is { } courseId ? labels[courseId] : l.Row.Source.CourseKey,
				l.Row.Teacher?.Name ?? l.Row.Source.TeacherKey, l.Reason))],
			lost,
			VersionOf(lost)));
	}

	/// <summary>All of the school's klasser are saved, or none.</summary>
	/// <returns>With LosesContent nothing is saved: the ugeplaner changed after the admin saw the preview.</returns>
	public async Task<(Status Status, ScheduleImportResult? Result)> ApplyAsync(
		ApplyScheduleImportRequest request, CancellationToken cancellationToken)
	{
		await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
		var (status, names) = await ResolveNamesAsync(request.Import, cancellationToken);
		if (names is null)
		{
			return (status, null);
		}

		if (names.Items.Exists(i => i.Action is null))
		{
			return (Status.Unanswered, null);
		}

		// Held from here until the commit, so nothing is written in an ugeplan after the check and deleted unseen.
		await SchemaLocks.HoldAllAsync(db, tenant.TenantId, cancellationToken);
		var plans = await PlanAsync(request.Import, names, cancellationToken);
		await weekPlans.LockContentAsync(FindAffected(plans).ConvertAll(a => a.Slot.Id), cancellationToken);
		var lost = await FindLostContentAsync(plans, await LabelsAsync(names, cancellationToken), cancellationToken);
		if (lost.Count > 0 && VersionOf(lost) != request.ConfirmedLosses)
		{
			return (Status.LosesContent, null);
		}

		await CreateMissingAsync(request.Import.Schedule, names, cancellationToken);
		foreach (var plan in plans)
		{
			await schemas.ImportAsync(
				new SchemaImport(
					plan.Class.Id, plan.Current?.Id, plan.InPlace, plan.StartDate,
					$"Skema fra {plan.StartDate.ToString("d. MMMM yyyy", Danish)}",
					[.. plan.Result.Lessons.Select(l => l.Lesson)]),
				cancellationToken);
		}

		await RememberAsync(request.Import.Choices, names, cancellationToken);
		await transaction.CommitAsync(cancellationToken);
		await onboarding.RefreshAsync(cancellationToken);
		return (Status.Ok, new ScheduleImportResult(plans.Count, plans.Sum(p => p.Result.Lessons.Count)));
	}

	/// <summary>The admin's answer first, then the answer from an earlier import, then a name that fits exactly one.</summary>
	private async Task<(Status Status, Names? Names)> ResolveNamesAsync(ScheduleImportRequest request, CancellationToken cancellationToken)
	{
		var schoolLessons = (await timeSlots.GetUsedAsync(null, null, cancellationToken)).Where(s => !s.IsBreak).ToList();
		if (schoolLessons.Count == 0)
		{
			return (Status.NoTimeSlots, null);
		}

		var schedule = request.Schedule;
		var staffRows = await db.Staff.AsNoTracking().Select(s => new { s.Id, s.Name, s.Email, s.Role }).ToListAsync(cancellationToken);
		var known = new Dictionary<ScheduleImportKind, Dictionary<Guid, Target>>
		{
			[ScheduleImportKind.Class] = await db.Classes.AsNoTracking()
				.ToDictionaryAsync(c => c.Id, c => new Target(c.Id, c.Name), cancellationToken),
			[ScheduleImportKind.Course] = await db.Courses.AsNoTracking()
				.ToDictionaryAsync(c => c.Id, c => new Target(c.Id, c.Name), cancellationToken),
			[ScheduleImportKind.Room] = await db.Rooms.AsNoTracking()
				.ToDictionaryAsync(r => r.Id, r => new Target(r.Id, r.Name), cancellationToken),
			[ScheduleImportKind.Teacher] = staffRows.ToDictionary(s => s.Id, s => new Target(s.Id, s.Name, Role: s.Role)),
			[ScheduleImportKind.Period] = schoolLessons.ToDictionary(s => s.Id, s => new Target(s.Id, s.Label ?? "")),
		};
		var candidates = known.ToDictionary(
			k => k.Key,
			k => k.Value.Values.Where(t => t.Role != StaffRole.Substitute).Select(t => new ScheduleMatcher.Candidate(t.Id, t.Name)).ToList());
		var remembered = await db.ScheduleImportMatches.AsNoTracking()
			.ToDictionaryAsync(m => (m.Kind, m.Key), m => m.TargetId, cancellationToken);
		var choices = request.Choices.GroupBy(c => (c.Kind, c.Key)).ToDictionary(g => g.Key, g => g.Last());
		var names = new Names([], [], schoolLessons);

		Guid? Match(ScheduleImportKind kind, ScheduleItem item) => kind switch
		{
			ScheduleImportKind.Class =>
				ScheduleMatcher.MatchClass(item.Name, candidates[kind]) ?? ScheduleMatcher.MatchClass(item.Key, candidates[kind]),
			ScheduleImportKind.Teacher =>
				(item.Email is { } email
					? ImportMatcher.ByEmail(email, staffRows.Select(s => new ImportMatcher.Known(s.Id, s.Name, s.Email))).Id
					: null)
				?? ScheduleMatcher.MatchTeacher(item.Name, candidates[kind]) ?? ScheduleMatcher.MatchTeacher(item.Key, candidates[kind]),
			ScheduleImportKind.Period =>
				int.Parse(item.Key, CultureInfo.InvariantCulture) is >= 1 and var number && number <= schoolLessons.Count
					? schoolLessons[number - 1].Id
					: null,
			_ => ScheduleMatcher.MatchName(item.Name, candidates[kind]) ?? ScheduleMatcher.MatchName(item.Key, candidates[kind]),
		};

		bool Resolve(ScheduleImportKind kind, IEnumerable<ScheduleItem> items, IEnumerable<string?> used)
		{
			var counts = used.OfType<string>().CountBy(k => k).ToDictionary();
			foreach (var item in items.DistinctBy(i => i.Key).Where(i => counts.ContainsKey(i.Key)))
			{
				ScheduleImportAction? action;
				Guid? targetId;
				if (choices.TryGetValue((kind, item.Key), out var choice))
				{
					if ((choice.Action == ScheduleImportAction.Use && (choice.TargetId is not { } id || !known[kind].ContainsKey(id)))
						|| (choice.Action == ScheduleImportAction.Create && kind == ScheduleImportKind.Period))
					{
						return false;
					}

					(action, targetId) = (choice.Action, choice.Action == ScheduleImportAction.Use ? choice.TargetId : null);
				}
				else if (remembered.TryGetValue((kind, item.Key), out var earlier) && (earlier is null || known[kind].ContainsKey(earlier.Value)))
				{
					(action, targetId) = (earlier is null ? ScheduleImportAction.Skip : ScheduleImportAction.Use, earlier);
				}
				else
				{
					targetId = Match(kind, item);
					action = targetId is null ? null : ScheduleImportAction.Use;
				}

				names.Items.Add(new ScheduleImportItemDto(kind, item.Key, item.Name, action, targetId, counts[item.Key]));
				if (action is null)
				{
					continue;
				}

				names.Targets[(kind, item.Key)] = action switch
				{
					ScheduleImportAction.Use => known[kind][targetId!.Value],
					// Two short names can stand for the same fag. Two people can have the same name, so they stay two.
					ScheduleImportAction.Create =>
						(kind == ScheduleImportKind.Teacher ? null : names.Targets.FirstOrDefault(t =>
							t.Key.Kind == kind && t.Value is { IsNew: true } && t.Value.Name == item.Name).Value)
						?? new Target(Guid.NewGuid(), item.Name, IsNew: true),
					_ => null,
				};
			}

			// A lektion that points at a name the lists don't have can't come from our reader.
			return counts.Keys.All(k => names.Items.Exists(i => i.Kind == kind && i.Key == k));
		}

		if (!Resolve(ScheduleImportKind.Class, schedule.Classes, schedule.Lessons.Select(l => l.ClassKey)))
		{
			return (Status.InvalidChoice, null);
		}

		// The names of a klasse left out don't matter.
		var rows = schedule.Lessons
			.Where(l => !names.Targets.TryGetValue((ScheduleImportKind.Class, l.ClassKey), out var target) || target is not null)
			.ToList();
		var periods = rows.Select(l => l.Period).Distinct().Order()
			.Select(p => new ScheduleItem(p.ToString(CultureInfo.InvariantCulture), $"{p}. lektion", null));
		return Resolve(ScheduleImportKind.Period, periods, rows.Select(l => l.Period.ToString(CultureInfo.InvariantCulture)))
			&& Resolve(ScheduleImportKind.Course, schedule.Courses, rows.Select(l => l.CourseKey))
			&& Resolve(ScheduleImportKind.Teacher, schedule.Teachers, rows.Select(l => l.TeacherKey))
			&& Resolve(ScheduleImportKind.Room, schedule.Rooms, rows.Select(l => l.RoomKey))
				? (Status.Ok, names)
				: (Status.InvalidChoice, null);
	}

	private async Task<List<ClassPlan>> PlanAsync(ScheduleImportRequest request, Names names, CancellationToken cancellationToken)
	{
		var today = SchoolDayCalendar.Today();
		var rowsByClass = request.Schedule.Lessons
			.Select(l => (Row: l, Class: names.Find(ScheduleImportKind.Class, l.ClassKey)))
			.Where(l => l.Class is not null)
			.GroupBy(l => l.Class!.Id)
			.ToList();
		var classIds = rowsByClass.ConvertAll(g => g.Key);
		var timeline = await ActiveSchemas.LoadAsync(db, cancellationToken, classIds);
		var schemaById = await db.Schemas.AsNoTracking()
			.Where(s => classIds.Contains(s.ClassId))
			.ToDictionaryAsync(s => s.Id, s => new CurrentSchema(s.Id, s.Name, s.StartDate, s.EndDate), cancellationToken);
		var currentByClass = classIds.ToDictionary(
			id => id,
			id => timeline.ForClassOn(id, request.StartDate > today ? request.StartDate : today) is { } schemaId ? schemaById[schemaId] : null);
		var currentIds = currentByClass.Values.OfType<CurrentSchema>().Select(s => s.Id).ToList();
		var slotsBySchema = (await db.SchemaSlots.AsNoTracking()
			.Where(s => currentIds.Contains(s.SchemaId))
			.OrderBy(s => s.TimeSlot.StartTime)
			.Select(s => new
			{
				s.SchemaId,
				Slot = new ScheduleImportPlan.Existing(
					s.Id, s.Weekday, s.TimeSlotId, s.CourseId, s.RoomId, s.ExternalKey,
					s.Staff.OrderBy(t => t.Position).Select(t => new ScheduleImportPlan.Person(t.StaffId, t.Staff.Name, t.Staff.Role)).ToList()),
			})
			.ToListAsync(cancellationToken))
			.ToLookup(s => s.SchemaId, s => s.Slot);

		var plans = new List<ClassPlan>();
		foreach (var group in rowsByClass)
		{
			var klasse = group.First().Class!;
			var current = currentByClass[klasse.Id];
			var used = await timeSlots.GetUsedAsync(klasse.Id, current?.Id, cancellationToken);
			var rows = group
				// A lektion the admin leaves out, by its fag or its time, needs no explanation afterwards.
				.Where(l => !IsLeftOut(names, ScheduleImportKind.Course, l.Row.CourseKey)
					&& !IsLeftOut(names, ScheduleImportKind.Period, l.Row.Period.ToString(CultureInfo.InvariantCulture)))
				.Select(l => new ScheduleImportPlan.Row(
					l.Row,
					names.Find(ScheduleImportKind.Course, l.Row.CourseKey)?.Id,
					names.Find(ScheduleImportKind.Teacher, l.Row.TeacherKey) is { } t ? new(t.Id, t.Name, t.Role) : null,
					names.Find(ScheduleImportKind.Room, l.Row.RoomKey)?.Id,
					TimeSlotFor(names, l.Row.Period, used)))
				.ToList();

			// A skema that already starts that day is changed: a second one from the same day would never be followed.
			var inPlace = current is not null && (request.StartDate <= today || current.StartDate == request.StartDate);
			var start = current is null && timeline.ForClassOn(klasse.Id, request.StartDate) is not null ? today : request.StartDate;
			plans.Add(new ClassPlan(
				klasse, current, inPlace, start, used,
				ScheduleImportPlan.Create(rows, current is null ? [] : [.. slotsBySchema[current.Id]])));
		}

		return plans;
	}

	private static bool IsLeftOut(Names names, ScheduleImportKind kind, string? key) =>
		key is not null && names.Targets.TryGetValue((kind, key), out var target) && target is null;

	/// <summary>The time slot in the klasse's own lektionsstruktur that a lesson number covers at least half of.</summary>
	private static Guid? TimeSlotFor(Names names, int period, List<TimeSlot> used)
	{
		if (names.Find(ScheduleImportKind.Period, period.ToString(CultureInfo.InvariantCulture)) is not { } target)
		{
			return null;
		}

		var school = names.SchoolLessons.Find(s => s.Id == target.Id)!;
		var best = used.Where(s => !s.IsBreak).MaxBy(s => s.Id == school.Id ? TimeSpan.MaxValue : Overlap(s, school));
		return best is not null && (best.Id == school.Id || Overlap(best, school) * 2 >= school.EndTime - school.StartTime) ? best.Id : null;
	}

	private static TimeSpan Overlap(TimeSlot a, TimeSlot b)
	{
		var start = a.StartTime > b.StartTime ? a.StartTime : b.StartTime;
		var end = a.EndTime < b.EndTime ? a.EndTime : b.EndTime;
		return end > start ? end - start : TimeSpan.Zero;
	}

	/// <summary>Names to show for every fag, medarbejder and lokale a lektion can point at, before and after.</summary>
	private async Task<Dictionary<Guid, string>> LabelsAsync(Names names, CancellationToken cancellationToken)
	{
		var labels = await db.Courses.AsNoTracking().Select(c => new { c.Id, c.Name })
			.Concat(db.Staff.Select(s => new { s.Id, s.Name }))
			.Concat(db.Rooms.Select(r => new { r.Id, r.Name }))
			.ToDictionaryAsync(x => x.Id, x => x.Name, cancellationToken);
		foreach (var target in names.Targets.Values.OfType<Target>().Where(t => t.IsNew))
		{
			labels[target.Id] = target.Name;
		}

		return labels;
	}

	/// <summary>
	/// A lektion klasser have together isn't a double booking, so it is listed apart. The skemabygger still
	/// shows it as one after the import, until lektioner can be linked (task 94).
	/// </summary>
	private async Task<(IReadOnlyList<ConflictInfo> Conflicts, IReadOnlyList<SharedLessonDto> Shared)> CheckConflictsAsync(
		List<ClassPlan> plans, Dictionary<Guid, string> labels, CancellationToken cancellationToken)
	{
		var lessons = plans.SelectMany(plan => plan.Result.Lessons, (plan, planned) => (Plan: plan, Planned: planned)).ToList();
		var together = lessons
			.Where(l => l.Planned.Lesson.ExternalKey is not null)
			.GroupBy(l => (l.Planned.Lesson.ExternalKey, l.Planned.Lesson.Weekday, l.Planned.Period))
			.Where(g => g.Count() > 1)
			.ToList();

		var own = new List<(ConflictLesson Lesson, DateOnly? Until)>();
		var sourceById = new Dictionary<Guid, (string? Key, DayOfWeek Weekday, int Period)>();
		foreach (var (plan, planned) in lessons)
		{
			var lesson = planned.Lesson;
			var time = plan.TimeSlots.Find(s => s.Id == lesson.TimeSlotId)!;
			var id = Guid.NewGuid();
			sourceById.Add(id, (lesson.ExternalKey, lesson.Weekday, planned.Period));
			own.Add((new ConflictLesson(
				id, lesson.Weekday, time.StartTime, time.EndTime,
				lesson.RoomId, Label(labels, lesson.RoomId),
				labels[lesson.CourseId], plan.Class.Name,
				[.. lesson.StaffIds.Select(id => new LessonPersonDto(id, labels[id]))]), plan.Current?.EndDate));
		}

		var from = plans.Select(p => p.StartDate).Append(SchoolDayCalendar.Today()).Max();
		var found = ConflictDetectionService.Find(own.ConvertAll(l => l.Lesson), []).ToList();
		// Changed or replaced, a skema keeps its end date. Another klasse's skema after that doesn't meet it.
		foreach (var period in own.GroupBy(l => l.Until, l => l.Lesson))
		{
			var others = await conflicts.GetLessonsOfOthersAsync(plans.ConvertAll(p => p.Class.Id), from, period.Key, cancellationToken);
			found.AddRange(ConflictDetectionService.FindBetween([.. period], others));
		}

		bool IsShared(ConflictInfo c) =>
			sourceById.TryGetValue(c.SlotAId, out var a) && sourceById.TryGetValue(c.SlotBId, out var b) && a.Key is not null && a == b;

		return (
			[.. found.Where(c => !IsShared(c))],
			[.. together.Select(g => new SharedLessonDto(
				g.Key.Weekday, g.Key.Period, labels[g.First().Planned.Lesson.CourseId], [.. g.Select(l => l.Plan.Class.Name)]))]);
	}

	/// <param name="LeaverIds">Who is taken off a lektion that keeps its time. Null when all of its vikarer go.</param>
	private sealed record Affected(ClassPlan Plan, ScheduleImportPlan.Existing Slot, bool IsRemoved, IReadOnlySet<Guid>? LeaverIds);

	/// <summary>Lektioner that go away, those that get a new time, and those someone is taken off.</summary>
	private static List<Affected> FindAffected(List<ClassPlan> plans) =>
		[.. plans.SelectMany(p => p.Result.Removed.Select(e => new Affected(p, e, true, null))
			.Concat(p.Result.Lessons
				.Where(l => l.IsMoved || l.Leavers.Any())
				.Select(l => new Affected(p, l.Current!, false, l.IsMoved ? null : l.Leavers.Select(s => s.Id).ToHashSet()))))];

	private static string? VersionOf(IReadOnlyList<LostContentDto> lost) =>
		lost.Count == 0 ? null : Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(lost)));

	/// <summary>
	/// Ugeplan content and vikarer the import takes away. A lektion removed from a skema takes all its weeks with it.
	/// When a new skema takes over, earlier weeks stay with the old one.
	/// </summary>
	private async Task<List<LostContentDto>> FindLostContentAsync(
		List<ClassPlan> plans, Dictionary<Guid, string> labels, CancellationToken cancellationToken)
	{
		var today = SchoolDayCalendar.Today();
		var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
		var affected = FindAffected(plans);
		var ids = affected.ConvertAll(a => a.Slot.Id);
		var content = (await db.WeekPlanSlots.AsNoTracking()
			.Where(s => ids.Contains(s.SchemaSlotId))
			.Select(s => new
			{
				s.SchemaSlotId,
				s.WeekPlan.IsoYear,
				s.WeekPlan.IsoWeek,
				HasWeekPlan = (s.Description != null && s.Description != "") || (s.Lektier != null && s.Lektier != "")
					|| s.OverrideCourseId != null || s.Files.Any(),
				Substitutes = s.Substitutes.OrderBy(x => x.Substitute.Name).Select(x => new { x.AbsentStaffId, x.Substitute.Name }).ToList(),
			})
			.ToListAsync(cancellationToken))
			.ToLookup(s => s.SchemaSlotId);

		var lost = new List<LostContentDto>();
		foreach (var (plan, slot, isRemoved, leaverIds) in affected)
		{
			var days = content[slot.Id]
				.Select(c => new LostDateDto(
					DateOnly.FromDateTime(ISOWeek.ToDateTime(c.IsoYear, c.IsoWeek, slot.Weekday)),
					isRemoved && c.HasWeekPlan,
					[.. c.Substitutes.Where(x => leaverIds?.Contains(x.AbsentStaffId) != false).Select(x => x.Name)]))
				.Where(d => d.HasWeekPlan || d.Substitutes.Count > 0)
				.OrderBy(d => d.Date)
				.ToList();
			// A moved lektion loses this week's vikarer from Monday on, see SubstituteService.ClearFromThisWeekAsync.
			// Someone taken off it only loses theirs from today on, see SubstituteService.ClearForLeaversAsync.
			var from = !plan.InPlace ? plan.StartDate : isRemoved || leaverIds is not null ? today : monday;
			var dates = days.Where(d => d.Date >= from).ToList();
			var earlier = isRemoved && plan.InPlace ? days.Count - dates.Count : 0;
			if (dates.Count > 0 || earlier > 0)
			{
				lost.Add(new LostContentDto(
					plan.Class.Name, slot.Weekday, StartTimeOf(plan, slot.TimeSlotId), labels[slot.CourseId], dates, earlier));
			}
		}

		return lost;
	}

	private async Task CreateMissingAsync(ImportedSchedule schedule, Names names, CancellationToken cancellationToken)
	{
		List<Target> New(ScheduleImportKind kind) =>
			[.. names.Targets.Where(t => t.Key.Kind == kind && t.Value is { IsNew: true }).Select(t => t.Value!).DistinctBy(t => t.Id)];

		await classes.ImportAsync(
			[.. New(ScheduleImportKind.Class).Select(t => new ClassService.ClassImport(t.Id, IsNew: true, t.Name, null, null))], cancellationToken);
		await courses.ImportAsync([.. New(ScheduleImportKind.Course).Select(t => (t.Id, t.Name))], cancellationToken);
		await rooms.ImportAsync(
			[.. New(ScheduleImportKind.Room).Select(t => new RoomService.RoomImport(t.Id, IsNew: true, t.Name, null, null))], cancellationToken);

		// One login per email, so a shared or known one is left out. Such a medarbejder gets it by hand.
		var emails = (await db.Staff.Where(s => s.Email != null).Select(s => s.Email!).ToListAsync(cancellationToken))
			.ToHashSet(StringComparer.OrdinalIgnoreCase);
		var emailById = schedule.Teachers
			.Where(t => t.Email is { } email && ImportService.IsValidEmail(email) && names.Find(ScheduleImportKind.Teacher, t.Key) is { IsNew: true })
			.DistinctBy(t => t.Key)
			.Where(t => emails.Add(t.Email!))
			.ToDictionary(t => names.Find(ScheduleImportKind.Teacher, t.Key)!.Id, t => t.Email);
		await staff.ImportAsync(
			[.. New(ScheduleImportKind.Teacher).Select((t, i) => new StaffService.StaffImport(
				i + 1, t.Id, IsNew: true, t.Name, emailById.GetValueOrDefault(t.Id), null, StaffRole.Teacher, IsAdmin: false))],
			currentSubject: null, cancellationToken);
	}

	/// <summary>
	/// Keeps the admin's answers for the next import. For a klasse only that it is left out: after årsrul the
	/// klasse "3A" stood for is 4.a.
	/// </summary>
	private async Task RememberAsync(IReadOnlyList<ScheduleImportChoice> choices, Names names, CancellationToken cancellationToken)
	{
		var stored = await db.ScheduleImportMatches.ToDictionaryAsync(m => (m.Kind, m.Key), cancellationToken);
		foreach (var key in choices.Select(c => (c.Kind, c.Key)).Distinct())
		{
			if (!names.Targets.TryGetValue(key, out var target))
			{
				continue;
			}

			if (key.Kind == ScheduleImportKind.Class && target is not null)
			{
				if (stored.TryGetValue(key, out var old))
				{
					db.ScheduleImportMatches.Remove(old);
				}

				continue;
			}

			if (!stored.TryGetValue(key, out var match))
			{
				match = new ScheduleImportMatch { Id = Guid.NewGuid(), TenantId = tenant.TenantId, Kind = key.Kind, Key = key.Key };
				db.ScheduleImportMatches.Add(match);
			}

			match.TargetId = target?.Id;
		}

		await db.SaveChangesAsync(cancellationToken);
	}

	private static ScheduleImportClassDto ToDto(ClassPlan plan, Dictionary<Guid, string> labels)
	{
		ScheduleImportLessonDto Show(DayOfWeek weekday, Guid timeSlotId, Guid courseId, Guid? roomId, IEnumerable<Guid> staffIds) => new(
			weekday, StartTimeOf(plan, timeSlotId), plan.TimeSlots.Find(s => s.Id == timeSlotId)?.EndTime ?? default,
			labels[courseId], Label(labels, roomId), [.. staffIds.Select(id => labels[id])]);
		ScheduleImportLessonDto After(SchemaImportLesson l) => Show(l.Weekday, l.TimeSlotId, l.CourseId, l.RoomId, l.StaffIds);
		ScheduleImportLessonDto Before(ScheduleImportPlan.Existing e) => Show(e.Weekday, e.TimeSlotId, e.CourseId, e.RoomId, e.Staff.Select(p => p.Id));

		return new ScheduleImportClassDto(
			plan.Class.Id,
			plan.Class.Name,
			plan.Class.IsNew,
			plan.Current?.Name,
			plan.InPlace ? null : plan.StartDate,
			[.. plan.Result.Lessons.Where(l => l.Current is null).Select(l => After(l.Lesson)).OrderBy(l => l.Weekday).ThenBy(l => l.StartTime)],
			[.. plan.Result.Lessons.Where(l => l.IsChanged).Select(l => new ScheduleImportChangeDto(Before(l.Current!), After(l.Lesson)))
				.OrderBy(c => c.After.Weekday).ThenBy(c => c.After.StartTime)],
			[.. plan.Result.Removed.Select(Before).OrderBy(l => l.Weekday).ThenBy(l => l.StartTime)],
			plan.Result.Lessons.Count(l => l.Current is not null && !l.IsChanged));
	}

	// A lektion can sit on a time slot that is no longer in the klasse's lektionsstruktur, hidden in the skemabygger.
	private static TimeOnly StartTimeOf(ClassPlan plan, Guid timeSlotId) =>
		plan.TimeSlots.Find(s => s.Id == timeSlotId)?.StartTime ?? default;

	private static string? Label(Dictionary<Guid, string> labels, Guid? id) => id is { } known ? labels[known] : null;
}
