using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Skoleoverblikket.Api.Controllers;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Services;
using Skoleoverblikket.Api.Storage;
using Skoleoverblikket.Api.Tenancy;

namespace Skoleoverblikket.LoadSeed;

/// <summary>
/// Builds one school. The school, its admin, subscription, courses and rooms go through their owning
/// services. Everything else is built in memory and bulk-inserted through AppDbContext, because those
/// entities have no create method yet and a load-test school is ~60k rows. This is the one exception to
/// "only the owner creates" (AGENTS.md), allowed because the tool is dev-only and never runs in prod.
/// </summary>
internal static class SchoolWriter
{
	private const int LessonsPerDay = 8;
	private const int MaxClassSize = 28;
	private const int SpecialClassSize = 8;
	private const int InsertBatch = 5000;

	private static readonly TimeOnly[] LessonStarts =
		[new(8, 0), new(8, 45), new(9, 45), new(10, 30), new(11, 45), new(12, 30), new(13, 15), new(14, 0)];

	private sealed record Person(Staff Staff, string First, string Last);

	private sealed class Family(string surname)
	{
		public string Surname { get; } = surname;
		public List<Parent> Parents { get; } = [];
		public List<int?> Grades { get; } = [];
	}

	public static async Task CreateAsync(IServiceProvider services, SchoolSpec spec)
	{
		var clock = Stopwatch.StartNew();
		var random = new Random(StableSeed(spec.Name));
		var domain = Reset.Domain(spec.Name);
		var today = SchoolDayCalendar.Today();
		var year = new SchoolYear(today);
		// Message history ends two days back, so replies (+3 h) and reads (+2 h) are past too, whatever the hour.
		var pastDays = year.SchoolDays.Where(d => d < today.AddDays(-1)).ToList();
		var emails = new HashSet<string>();
		string Email(string first, string last)
		{
			var local = $"{Names.Slug(first)}.{Names.Slug(last)}";
			var email = $"{local}@{domain}";
			for (var n = 2; !emails.Add(email); n++)
			{
				email = $"{local}{n}@{domain}";
			}

			return email;
		}

		// 1. School and admin, through signup like a real school. Hanne is the secretary from docs/PERSONAS.md.
		var adminLast = Names.Surname(random);
		var adminEmail = Email("Hanne", adminLast);
		Guid schoolId;
		await using (var signupScope = services.CreateAsyncScope())
		{
			var result = await signupScope.ServiceProvider.GetRequiredService<SchoolSignupService>().CreateAsync(
				new CreateTenantRequest(spec.Name, adminEmail, "Hanne", adminLast, Logins.Password,
					LegalName: spec.Name, Cvr: "00000000", AcceptDataProcessingAgreement: true),
				CancellationToken.None);
			schoolId = result.Created?.Id ?? throw new InvalidOperationException($"Signup of {spec.Name} failed: {result.Failure}");
		}

		// Written now, so seed-reset finds the school by its id even if this run fails or the school is renamed.
		LoginList.Write(services, new LoginList.School(schoolId, spec.Name, Logins.Password, [adminEmail], [], []));

		await using var scope = services.CreateAsyncScope();
		var sp = scope.ServiceProvider;
		sp.GetRequiredService<HttpTenantContext>().UseBackgroundTenant(schoolId);
		var db = sp.GetRequiredService<AppDbContext>();

		// Free access, so a demo school never runs out of trial. Before change detection is off, or the grant isn't saved.
		var granted = await sp.GetRequiredService<SubscriptionService>().GrantFreeAccessAsync(schoolId, lastDay: null);
		if (granted != FreeAccessResult.Granted)
		{
			throw new InvalidOperationException($"Free access for {spec.Name} failed: {granted}");
		}

		await sp.GetRequiredService<CourseService>().CreateCourseAsync(
			new CoursesController.UpsertCourseRequest(Content.Madkundskab, null, "#e11d48", SubjectCategory.Madkundskab), CancellationToken.None);
		var courses = await db.Courses.ToDictionaryAsync(c => c.Name, c => c.Id);
		var hanne = await db.Staff.AsNoTracking().SingleAsync();

		// From here on only new rows, bulk inserted.
		db.ChangeTracker.AutoDetectChangesEnabled = false;

		// 2. Classes: 0.–9. with as many spor as keep classes at most 28, plus special classes at a large school.
		var specialClasses = spec.Students >= 500 ? 2 : 0;
		var regular = spec.Students - specialClasses * SpecialClassSize;
		var classes = new List<(Class Class, int Size)>();
		for (var grade = 0; grade <= 9; grade++)
		{
			var inGrade = regular / 10 + (grade < regular % 10 ? 1 : 0);
			var spor = (int)Math.Ceiling(inGrade / (double)MaxClassSize);
			for (var s = 0; s < spor; s++)
			{
				var klass = new Class { Id = Guid.NewGuid(), TenantId = schoolId, Name = $"{grade}.{(char)('A' + s)}", GradeLevel = grade };
				classes.Add((klass, inGrade / spor + (s < inGrade % spor ? 1 : 0)));
			}
		}

		for (var s = 0; s < specialClasses; s++)
		{
			classes.Add((new Class { Id = Guid.NewGuid(), TenantId = schoolId, Name = $"Specialklassen {(char)('A' + s)}" }, SpecialClassSize));
		}

		var lessonsByClass = classes
			.Select(c => c.Class.GradeLevel is { } g ? Content.LessonsPerGrade[g] : Content.SpecialClassLessons)
			.ToList();
		var totalLessons = lessonsByClass.Sum(l => l.Values.Sum());

		// 3. Rooms through RoomService: a homeroom per class, faglokaler, and grupperum up to ~1 per 10 students.
		var rooms = sp.GetRequiredService<RoomService>();
		async Task<Guid> Room(string name, int? capacity) =>
			(await rooms.CreateRoomAsync(new RoomsController.UpsertRoomRequest(name, capacity, null), CancellationToken.None)).Id;
		var homerooms = new List<Guid>();
		for (var i = 0; i < classes.Count; i++)
		{
			homerooms.Add(await Room($"{(char)('A' + i / 10)}{i % 10 + 1:00}", MaxClassSize));
		}

		var copies = (classes.Count + 11) / 12;
		var roomsByName = new Dictionary<string, List<Guid>>();
		foreach (var name in Content.SubjectRooms.Values.Distinct())
		{
			roomsByName[name] = [];
			for (var c = 1; c <= copies; c++)
			{
				roomsByName[name].Add(await Room(c == 1 ? name : $"{name} {c}", name == "Idrætshal" ? 60 : MaxClassSize));
			}
		}

		var subjectRooms = Content.SubjectRooms.ToDictionary(r => r.Key, r => roomsByName[r.Value]);
		var roomCount = homerooms.Count + roomsByName.Values.Sum(r => r.Count);
		await Room("Bibliotek", 40);
		for (var g = 1; roomCount + g < spec.Students / 10; g++)
		{
			await Room($"Grupperum {g}", 8);
		}

		db.ChangeTracker.Clear();

		// 4. Staff. Logins are added below, once Keycloak has made them.
		var people = new List<Person>();
		Person NewStaff(StaffRole role, bool isAdmin = false)
		{
			var woman = random.Next(3) > 0;
			var first = Names.Adult(random, woman);
			var last = Names.Surname(random);
			var person = new Person(
				new Staff { Id = Guid.NewGuid(), TenantId = schoolId, Name = $"{first} {last}", Email = Email(first, last), Role = role, IsAdmin = isAdmin },
				first,
				last);
			people.Add(person);
			return person;
		}

		for (var i = spec.Students >= 500 ? 3 : 2; i > 0; i--)
		{
			NewStaff(StaffRole.Teacher, isAdmin: true); // Skoleleder, viceskoleleder, administration.
		}

		var teacherCount = Math.Max((int)Math.Ceiling(totalLessons / 22.0), spec.Students / 10);
		var teachers = Enumerable.Range(0, teacherCount).Select(_ => NewStaff(StaffRole.Teacher).Staff).ToList();
		var aides = Enumerable.Range(0, Math.Max(2, (int)Math.Round(spec.Students / 53.0))).Select(_ => NewStaff(StaffRole.Aide).Staff).ToList();
		var substitutes = Enumerable.Range(0, Math.Max(1, spec.Students / 250)).Select(_ => NewStaff(StaffRole.Substitute).Staff).ToList();

		// 5. Week schema without conflicts.
		var demand = new Dictionary<string, int>();
		foreach (var (subject, count) in lessonsByClass.SelectMany(l => l))
		{
			demand[subject] = demand.GetValueOrDefault(subject) + count;
		}

		var timetable = new Timetable(random, teachers.Count, aides.Count, LessonsPerDay);
		var lessons = timetable.Place(
			[.. classes.Select((c, i) => new Timetable.ClassInput(i, lessonsByClass[i], homerooms[i], c.Class.GradeLevel is null or <= 2))],
			Timetable.Competences(random, teachers.Count, demand),
			subjectRooms);

		var template = new TimeSlotTemplate
		{
			Id = Guid.NewGuid(),
			TenantId = schoolId,
			LessonDurationMinutes = 45,
			DayStartTime = new TimeOnly(8, 0),
			DayEndTime = new TimeOnly(14, 45),
		};
		var breaks = new[] { (new TimeOnly(9, 30), 15), (new TimeOnly(11, 15), 30) }
			.Select(b => new TimeSlotTemplateBreak { Id = Guid.NewGuid(), TenantId = schoolId, TimeSlotTemplateId = template.Id, StartTime = b.Item1, DurationMinutes = b.Item2 })
			.ToList();
		var timeSlots = new List<TimeSlot>();
		var lessonSlotIds = new Guid[LessonsPerDay];
		foreach (var (start, index) in LessonStarts.Select((s, i) => (s, i)))
		{
			var pause = breaks.FirstOrDefault(b => b.StartTime.AddMinutes(b.DurationMinutes) == start);
			if (pause is not null)
			{
				timeSlots.Add(new TimeSlot { Id = Guid.NewGuid(), TenantId = schoolId, SortOrder = timeSlots.Count + 1, StartTime = pause.StartTime, EndTime = start, Label = "Pause", IsBreak = true });
			}

			lessonSlotIds[index] = Guid.NewGuid();
			timeSlots.Add(new TimeSlot { Id = lessonSlotIds[index], TenantId = schoolId, SortOrder = timeSlots.Count + 1, StartTime = start, EndTime = start.AddMinutes(45) });
		}

		var schemaName = $"Skoleåret {SchoolDayCalendar.SchoolYearLabel(year.StartYear)}";
		var schemas = classes
			.Select(c => new Schema { Id = Guid.NewGuid(), TenantId = schoolId, ClassId = c.Class.Id, Name = schemaName, StartDate = year.FirstDay, EndDate = year.LastDay })
			.ToList();
		var slots = lessons.Select(l => (Lesson: l, Slot: new SchemaSlot
		{
			Id = Guid.NewGuid(),
			TenantId = schoolId,
			SchemaId = schemas[l.Class].Id,
			TimeSlotId = lessonSlotIds[l.Slot],
			Weekday = (DayOfWeek)(l.Day + 1),
			CourseId = courses[l.Subject],
			RoomId = l.Room,
		})).ToList();
		foreach (var (lesson, slot) in slots)
		{
			var staffIds = new[] { teachers[lesson.Teacher].Id, lesson.Aide is { } a ? aides[a].Id : (Guid?)null }.OfType<Guid>();
			slot.Staff = [.. staffIds.Select((id, i) => new SchemaSlotStaff { TenantId = schoolId, SchemaSlotId = slot.Id, StaffId = id, Position = i })];
		}

		// The class's Dansk teacher acts as klasselærer: takes attendance and answers parents.
		var mainTeacher = classes.Select((_, i) => teachers[lessons
				.Where(l => l.Class == i)
				.OrderBy(l => l.Subject == "Dansk" ? 0 : 1)
				.First().Teacher])
			.ToList();

		// 6. Students and families. Most families have one child here, some two or three in different grades.
		var students = new List<Student>();
		var families = new List<Family>();
		var familyOf = new Dictionary<Guid, Family>();
		foreach (var (klass, size) in classes)
		{
			for (var seat = 0; seat < size; seat++)
			{
				Family? family = null;
				if (families.Count > 10 && random.NextDouble() < 0.13)
				{
					family = Enumerable.Range(0, 10).Select(_ => families[random.Next(families.Count)])
						.FirstOrDefault(f => f.Grades.Count < 3 && !f.Grades.Contains(klass.GradeLevel));
				}

				if (family is null)
				{
					family = new Family(Names.Surname(random));
					var twoParents = random.NextDouble() < 0.85;
					var firstIsWoman = random.Next(5) > 0;
					for (var p = 0; p < (twoParents ? 2 : 1); p++)
					{
						var woman = p == 0 ? firstIsWoman : random.Next(12) == 0 ? firstIsWoman : !firstIsWoman;
						var first = Names.Adult(random, woman);
						var last = random.Next(10) < 7 ? family.Surname : Names.Surname(random);
						family.Parents.Add(new Parent
						{
							Id = Guid.NewGuid(),
							TenantId = schoolId,
							Name = $"{first} {last}",
							Email = Email(first, last),
							ShareContactInfo = random.Next(2) == 0,
						});
					}

					families.Add(family);
				}

				var student = new Student
				{
					Id = Guid.NewGuid(),
					TenantId = schoolId,
					Name = $"{Names.Child(random)} {family.Surname}",
					ClassId = klass.Id,
					IsEnrolledInSfo = klass.GradeLevel is <= 3 && random.NextDouble() < 0.85,
				};
				family.Grades.Add(klass.GradeLevel);
				familyOf[student.Id] = family;
				students.Add(student);
			}
		}

		var parents = families.SelectMany(f => f.Parents).ToList();
		var parentStudents = students
			.SelectMany(s => familyOf[s.Id].Parents.Select(p => new ParentStudent { TenantId = schoolId, ParentId = p.Id, StudentId = s.Id }))
			.ToList();
		var classIndex = classes.Select((c, i) => (c.Class.Id, i)).ToDictionary(x => x.Id, x => x.i);
		var studentsByClass = students.GroupBy(s => s.ClassId).ToDictionary(g => g.Key, g => g.ToList());

		// 7. Logins, before any row that stores the subject is saved.
		if (spec.AllLogins)
		{
			var loginWatch = Stopwatch.StartNew();
			var logins = sp.GetRequiredService<Logins>();
			var subjects = await logins.CreateAsync(
				[.. people.Select(p => new Logins.Person(p.Staff.Email!, p.First, p.Last)),
					.. parents.Select(p => new Logins.Person(p.Email, p.Name.Split(' ')[0], p.Name[(p.Name.IndexOf(' ') + 1)..]))],
				schoolId);
			foreach (var person in people)
			{
				person.Staff.KeycloakSubject = subjects[person.Staff.Email!];
			}

			foreach (var parent in parents)
			{
				parent.KeycloakSubject = subjects[parent.Email];
			}

			Console.WriteLine($"{spec.Name}: {subjects.Count} logins in {loginWatch.Elapsed:mm\\:ss}");
		}

		// 8. Ugeplan: a WeekPlan per class and week, one entry per lesson on a school day.
		var schoolDaySet = year.SchoolDays.ToHashSet();
		var weeks = year.SchoolDays.Select(d => (Year: ISOWeek.GetYear(d.ToDateTime(TimeOnly.MinValue)), Week: ISOWeek.GetWeekOfYear(d.ToDateTime(TimeOnly.MinValue)))).Distinct().ToList();
		var weekPlans = new List<WeekPlan>();
		var weekPlanSlots = new List<WeekPlanSlot>();
		var weekPlanSlotFor = new Dictionary<(DateOnly, Guid), WeekPlanSlot>();
		var slotsByClass = slots.GroupBy(s => s.Lesson.Class).ToDictionary(g => g.Key, g => g.ToList());
		foreach (var (isoYear, isoWeek) in weeks)
		{
			var monday = DateOnly.FromDateTime(ISOWeek.ToDateTime(isoYear, isoWeek, DayOfWeek.Monday));
			for (var c = 0; c < classes.Count; c++)
			{
				var note = Names.Pick(random, Content.WeekNotes);
				var plan = new WeekPlan
				{
					Id = Guid.NewGuid(),
					TenantId = schoolId,
					ClassId = classes[c].Class.Id,
					IsoYear = isoYear,
					IsoWeek = isoWeek,
					Notes = note.Length == 0 ? null : note,
					NotesUpdatedBy = note.Length == 0 ? null : mainTeacher[c].Name,
					NotesUpdatedAt = note.Length == 0 ? null : SchoolYear.At(monday.AddDays(-3), new TimeOnly(15, 30)),
				};
				weekPlans.Add(plan);
				foreach (var (lesson, slot) in slotsByClass[c])
				{
					var date = monday.AddDays(lesson.Day);
					if (!schoolDaySet.Contains(date))
					{
						continue;
					}

					var entry = new WeekPlanSlot
					{
						Id = Guid.NewGuid(),
						TenantId = schoolId,
						WeekPlanId = plan.Id,
						SchemaSlotId = slot.Id,
						Description = Content.Topic(random, lesson.Subject),
						Lektier = Content.HomeworkFor(random, lesson.Subject),
					};
					weekPlanSlots.Add(entry);
					weekPlanSlotFor[(date, slot.Id)] = entry;
				}
			}
		}

		// 9. Vikardækning: a few teachers away in the coming days, most of their lessons covered.
		var upcoming = year.SchoolDays.Where(d => d >= today).Take(3).ToList();
		var staffAbsences = new List<StaffAbsence>();
		var substituteBusy = new HashSet<(Guid, DateOnly, int)>();
		foreach (var teacher in teachers.OrderBy(_ => random.Next()).Take(Math.Max(1, teachers.Count / 25)))
		{
			if (upcoming.Count == 0)
			{
				break;
			}

			var date = Names.Pick(random, upcoming);
			staffAbsences.Add(new StaffAbsence
			{
				Id = Guid.NewGuid(),
				TenantId = schoolId,
				StaffId = teacher.Id,
				ReportedByStaffId = hanne.Id,
				Date = date,
				Reason = Names.Pick(random, ["Syg", "Kursus", "Barns sygedag"]),
			});
			foreach (var (lesson, slot) in slots.Where(s => s.Slot.Staff.Any(t => t.StaffId == teacher.Id) && s.Slot.Weekday == date.DayOfWeek))
			{
				var substitute = substitutes.FirstOrDefault(s => !substituteBusy.Contains((s.Id, date, lesson.Slot)));
				if (substitute is not null && random.Next(10) < 7 && weekPlanSlotFor.TryGetValue((date, slot.Id), out var entry))
				{
					entry.Substitutes.Add(new WeekPlanSlotSubstitute
					{
						TenantId = schoolId,
						WeekPlanSlotId = entry.Id,
						AbsentStaffId = teacher.Id,
						SubstituteId = substitute.Id,
					});
					substituteBusy.Add((substitute.Id, date, lesson.Slot));
				}
			}
		}

		// 10. Fravær so far this year, attendance taken each morning, and a few leave requests ahead.
		var absences = new List<AbsenceReport>();
		var attendance = new List<AttendanceCheck>();
		var sickUntil = new Dictionary<Guid, DateOnly>();
		foreach (var day in year.SchoolDays.Where(d => d <= today))
		{
			foreach (var student in students)
			{
				if (sickUntil.GetValueOrDefault(student.Id) >= day || random.NextDouble() >= (day == today ? 0.03 : 0.045))
				{
					continue;
				}

				var length = random.Next(10) switch { < 7 => 1, < 9 => 2, _ => 3 };
				var end = day.AddDays(length - 1);
				sickUntil[student.Id] = end;
				var roll = random.Next(20);
				var category = roll < 17 ? AbsenceCategory.Illness : roll < 19 ? AbsenceCategory.ExtraordinaryLeave : AbsenceCategory.Unauthorized;
				var byParent = category != AbsenceCategory.Unauthorized && random.Next(4) > 0;
				var reason = category == AbsenceCategory.ExtraordinaryLeave ? Names.Pick(random, Content.LeaveReasons) : category == AbsenceCategory.Illness ? Names.Pick(random, Content.AbsenceReasons) : null;
				var isLeave = category == AbsenceCategory.ExtraordinaryLeave;
				AbsenceReport Report(DateOnly date, DateOnly? endDate, bool halfDay) => new()
				{
					Id = Guid.NewGuid(),
					TenantId = schoolId,
					StudentId = student.Id,
					ReportedByParentId = byParent ? Names.Pick(random, familyOf[student.Id].Parents).Id : null,
					RegisteredByStaffId = byParent ? null : mainTeacher[classIndex[student.ClassId]].Id,
					Date = date,
					EndDate = endDate,
					Reason = reason,
					Category = category,
					HalfDay = halfDay,
					LeaveStatus = isLeave ? LeaveStatus.Approved : null,
					DecidedByStaffId = isLeave ? hanne.Id : null,
					DecidedAt = isLeave ? SchoolYear.At(date.AddDays(-7), new TimeOnly(10, 0)) : null,
					CreatedAt = SchoolYear.At(isLeave ? date.AddDays(-10) : date, new TimeOnly(7, random.Next(0, 50))),
				};

				if (byParent)
				{
					// A parent reports the whole stretch at once, always full days.
					absences.Add(Report(day, length > 1 ? end : null, halfDay: false));
					continue;
				}

				// Staff mark attendance one school day at a time, as AbsenceService does. Only grades with an
				// end-of-day check get a half-day (afternoon) mark.
				var halfDay = category == AbsenceCategory.Illness && length == 1 && random.Next(10) == 0
					&& AbsenceService.RequiresEndOfDay(classes[classIndex[student.ClassId]].Class.GradeLevel);
				foreach (var date in year.SchoolDays.Where(d => d >= day && d <= end && d <= today))
				{
					absences.Add(Report(date, null, halfDay));
				}
			}

			for (var c = 0; c < classes.Count; c++)
			{
				if (day == today && random.Next(10) < 3)
				{
					continue; // Not every class has taken attendance yet this morning.
				}

				attendance.Add(new AttendanceCheck { Id = Guid.NewGuid(), TenantId = schoolId, ClassId = classes[c].Class.Id, Date = day, Checkpoint = AttendanceCheckpoint.StartOfDay, TakenByStaffId = mainTeacher[c].Id, TakenAt = SchoolYear.At(day, new TimeOnly(8, 5)) });
				if (day < today && AbsenceService.RequiresEndOfDay(classes[c].Class.GradeLevel))
				{
					attendance.Add(new AttendanceCheck { Id = Guid.NewGuid(), TenantId = schoolId, ClassId = classes[c].Class.Id, Date = day, Checkpoint = AttendanceCheckpoint.EndOfDay, TakenByStaffId = mainTeacher[c].Id, TakenAt = SchoolYear.At(day, new TimeOnly(13, 20)) });
				}
			}
		}

		var later = year.SchoolDays.Where(d => d > today.AddDays(14) && d < today.AddDays(60)).ToList();
		foreach (var student in students.Where(_ => random.Next(100) == 0))
		{
			if (later.Count == 0)
			{
				break;
			}

			var day = Names.Pick(random, later);
			absences.Add(new AbsenceReport
			{
				Id = Guid.NewGuid(),
				TenantId = schoolId,
				StudentId = student.Id,
				ReportedByParentId = familyOf[student.Id].Parents[0].Id,
				Date = day,
				EndDate = day.AddDays(random.Next(1, 5)),
				Reason = Names.Pick(random, Content.LeaveReasons),
				Category = AbsenceCategory.ExtraordinaryLeave,
				LeaveStatus = LeaveStatus.Pending,
			});
		}

		// 11. Messages: parents write to the klasselærer, who mostly answers; Hanne sends a few to all parents.
		DateTimeOffset PastMoment(int fromHour, int toHour) =>
			SchoolYear.At(pastDays.Count > 0 ? Names.Pick(random, pastDays) : today.AddDays(-2 - random.Next(7)), new TimeOnly(random.Next(fromHour, toHour), random.Next(60)));
		// Read, except what arrived on the latest day: those wait in the inbox.
		var unreadFrom = pastDays.Count > 0 ? pastDays[^1] : today;
		DateTimeOffset? ReadAfter(DateTimeOffset sent) => DateOnly.FromDateTime(sent.UtcDateTime) < unreadFrom ? sent.AddHours(2) : null;

		var messages = new List<Message>();
		var replies = new List<Message>();
		foreach (var student in students)
		{
			var teacher = mainTeacher[classIndex[student.ClassId]];
			for (var t = random.Next(0, 8); t > 0; t--)
			{
				var parent = Names.Pick(random, familyOf[student.Id].Parents);
				var (subject, body, reply) = Names.Pick(random, Content.ParentMessages);
				var sent = PastMoment(7, 21);
				var message = new Message
				{
					Id = Guid.NewGuid(),
					TenantId = schoolId,
					SenderId = parent.Id,
					SenderType = RecipientType.Parent,
					RecipientId = teacher.Id,
					RecipientType = RecipientType.Staff,
					Subject = subject,
					Body = $"{body} {parent.Name.Split(' ')[0]}",
					SentAt = sent,
					ReadAt = ReadAfter(sent),
				};
				messages.Add(message);
				if (random.Next(5) > 0)
				{
					replies.Add(new Message
					{
						Id = Guid.NewGuid(),
						TenantId = schoolId,
						SenderId = teacher.Id,
						SenderType = RecipientType.Staff,
						RecipientId = parent.Id,
						RecipientType = RecipientType.Parent,
						Subject = $"Sv: {subject}",
						Body = $"{reply} Venlig hilsen {teacher.Name.Split(' ')[0]}",
						SentAt = sent.AddHours(3),
						ReadAt = ReadAfter(sent.AddHours(3)),
						InReplyToId = message.Id,
					});
				}
			}
		}

		var groupMessages = new List<GroupMessage>();
		foreach (var (subject, body) in Content.Broadcasts)
		{
			var sent = PastMoment(9, 15);
			var group = new GroupMessage
			{
				Id = Guid.NewGuid(),
				TenantId = schoolId,
				SenderStaffId = hanne.Id,
				SenderName = hanne.Name,
				Audience = BroadcastAudience.AllParents,
				Subject = subject,
				Body = body,
				RecipientCount = parents.Count,
				SentAt = sent,
			};
			groupMessages.Add(group);
			messages.AddRange(parents.Select(p => new Message
			{
				Id = Guid.NewGuid(),
				TenantId = schoolId,
				SenderId = hanne.Id,
				SenderType = RecipientType.Staff,
				RecipientId = p.Id,
				RecipientType = RecipientType.Parent,
				Subject = subject,
				Body = body,
				SentAt = sent,
				ReadAt = random.Next(10) < 7 ? ReadAfter(sent) : null,
				GroupMessageId = group.Id,
			}));
		}

		var contactThreads = new List<ContactThread>();
		var contactMessages = new List<ContactMessage>();
		foreach (var student in students.Where(_ => random.Next(100) < 15))
		{
			var thread = new ContactThread { Id = Guid.NewGuid(), TenantId = schoolId, StudentId = student.Id, CreatedAt = PastMoment(7, 21) };
			contactThreads.Add(thread);
			var (_, body, reply) = Names.Pick(random, Content.ParentMessages);
			var count = random.Next(1, 4);
			for (var m = 0; m < count; m++)
			{
				var fromParent = m % 2 == 0;
				var sent = thread.CreatedAt.AddHours(m * 3);
				contactMessages.Add(new ContactMessage
				{
					Id = Guid.NewGuid(),
					TenantId = schoolId,
					ThreadId = thread.Id,
					SenderType = fromParent ? SenderType.Parent : SenderType.Staff,
					SenderId = fromParent ? familyOf[student.Id].Parents[0].Id : mainTeacher[classIndex[student.ClassId]].Id,
					Body = fromParent ? body : reply,
					SentAt = sent,
					ReadAt = ReadAfter(sent),
				});
			}
		}

		var classChat = new List<ClassChatMessage>();
		for (var c = 0; c < classes.Count; c++)
		{
			var classParents = studentsByClass[classes[c].Class.Id].SelectMany(s => familyOf[s.Id].Parents).Distinct().ToList();
			for (var m = random.Next(10, 31); m > 0; m--)
			{
				var fromParent = random.Next(5) > 0;
				classChat.Add(new ClassChatMessage
				{
					Id = Guid.NewGuid(),
					TenantId = schoolId,
					ClassId = classes[c].Class.Id,
					SenderType = fromParent ? SenderType.Parent : SenderType.Staff,
					SenderId = fromParent ? Names.Pick(random, classParents).Id : mainTeacher[c].Id,
					Body = Names.Pick(random, Content.ClassChat),
					SentAt = PastMoment(7, 22),
				});
			}
		}

		// 12. SFO: morning and afternoon shifts staffed by the pædagoger.
		var shifts = new List<SfoShift>();
		var shiftStaff = new List<SfoShiftStaff>();
		for (var weekday = 1; weekday <= 5; weekday++)
		{
			foreach (var (start, end, label, staffCount) in new[]
			{
				(new TimeOnly(6, 30), new TimeOnly(8, 0), "Morgen", 2),
				(new TimeOnly(12, 0), new TimeOnly(weekday == 5 ? 16 : 17, 0), "Eftermiddag", 4),
			})
			{
				var shift = new SfoShift { Id = Guid.NewGuid(), TenantId = schoolId, DayOfWeek = weekday, StartTime = start, EndTime = end, Label = label };
				shifts.Add(shift);
				shiftStaff.AddRange(aides.OrderBy(_ => random.Next()).Take(staffCount)
					.Select(a => new SfoShiftStaff { Id = Guid.NewGuid(), TenantId = schoolId, ShiftId = shift.Id, StaffId = a.Id }));
			}
		}

		// 13. Files: a folder per subject, ~2.5 files per student.
		var storage = sp.GetRequiredService<IObjectStorage>();
		var pdf = TinyPdf("Eksempelfil fra Skoleoverblikket");
		var folders = demand.Keys.Order().Select(s => new SchoolFileFolder { Id = Guid.NewGuid(), TenantId = schoolId, Name = s, CourseId = courses[s] }).ToList();
		var files = new List<SchoolFile>();
		for (var f = 0; f < spec.Students * 5 / 2; f++)
		{
			var folder = Names.Pick(random, folders);
			var klass = Names.Pick(random, classes).Class;
			var id = Guid.NewGuid();
			var key = $"files/{schoolId}/{id}.pdf";
			var (_, publicUrl) = await storage.GeneratePresignedUploadUrlAsync(key, "application/pdf", pdf.Length, TimeSpan.FromMinutes(5));
			files.Add(new SchoolFile
			{
				Id = id,
				TenantId = schoolId,
				FileName = $"{Names.Pick(random, Content.Files)} {klass.Name} {folder.Name}.pdf",
				ContentType = "application/pdf",
				SizeBytes = pdf.Length,
				StorageKey = key,
				Url = publicUrl,
				CourseId = folder.CourseId,
				FolderId = folder.Id,
				UploadedBy = Names.Pick(random, teachers).Name,
				UploadedAt = PastMoment(8, 16),
			});
		}

		// 14. Save, parents before children. Calendar entries are the same for every generated school.
		var calendar = year.Entries.Select(e => new CalendarEntry { Id = Guid.NewGuid(), TenantId = schoolId, Type = e.Type, Title = e.Title, StartDate = e.Start, EndDate = e.End });
		await InsertAsync(db, db.Classes, classes.Select(c => c.Class));
		await InsertAsync(db, db.Staff, people.Select(p => p.Staff));
		await InsertAsync(db, db.TimeSlotTemplates, [template]);
		await InsertAsync(db, db.TimeSlotTemplateBreaks, breaks);
		await InsertAsync(db, db.TimeSlots, timeSlots);
		await InsertAsync(db, db.Students, students);
		await InsertAsync(db, db.Parents, parents);
		await InsertAsync(db, db.Set<ParentStudent>("ParentStudents"), parentStudents);
		await InsertAsync(db, db.Schemas, schemas);
		await InsertAsync(db, db.SchemaSlots, slots.Select(s => s.Slot));
		await InsertAsync(db, db.WeekPlans, weekPlans);
		await InsertAsync(db, db.WeekPlanSlots, weekPlanSlots);
		await InsertAsync(db, db.StaffAbsences, staffAbsences);
		await InsertAsync(db, db.AbsenceReports, absences);
		await InsertAsync(db, db.AttendanceChecks, attendance);
		await InsertAsync(db, db.CalendarEntries, calendar);
		await InsertAsync(db, db.GroupMessages, groupMessages);
		await InsertAsync(db, db.Messages, messages);
		await InsertAsync(db, db.Messages, replies);
		await InsertAsync(db, db.ContactThreads, contactThreads);
		await InsertAsync(db, db.ContactMessages, contactMessages);
		await InsertAsync(db, db.ClassChatMessages, classChat);
		await InsertAsync(db, db.SfoShifts, shifts);
		await InsertAsync(db, db.SfoShiftStaff, shiftStaff);
		await InsertAsync(db, db.SchoolFileFolders, folders);
		await InsertAsync(db, db.SchoolFiles, files);

		if (spec.UploadFiles)
		{
			await Parallel.ForEachAsync(files, new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (file, ct) =>
				await storage.UploadAsync(file.StorageKey, file.ContentType, new MemoryStream(pdf), ct));
		}

		var sample = new StringBuilder()
			.Append($"{spec.Name}: {students.Count} elever, {classes.Count} klasser, {people.Count + 1} ansatte, {parents.Count} forældre, ")
			.Append($"{slots.Count} lektioner, {weekPlanSlots.Count} ugeplanspunkter, {absences.Count} fravær, {messages.Count + replies.Count} beskeder ")
			.AppendLine($"in {clock.Elapsed:mm\\:ss}")
			.AppendLine($"  Admin (Hanne): {adminEmail}");
		if (spec.AllLogins)
		{
			sample.AppendLine($"  Lærer: {teachers[0].Email}").AppendLine($"  Forælder: {parents[0].Email}");
		}

		Console.Write(sample);
		LoginList.Write(services, new LoginList.School(
			schoolId,
			spec.Name,
			Logins.Password,
			// Only Hanne has a login unless every staff member got one.
			spec.AllLogins ? [adminEmail, .. people.Where(p => p.Staff.IsAdmin).Select(p => p.Staff.Email!)] : [adminEmail],
			spec.AllLogins ? [.. people.Where(p => !p.Staff.IsAdmin).Select(p => p.Staff.Email!)] : [],
			spec.AllLogins ? [.. parents.Select(p => p.Email)] : []));
	}

	private static async Task InsertAsync<T>(AppDbContext db, DbSet<T> set, IEnumerable<T> rows) where T : class
	{
		foreach (var batch in rows.Chunk(InsertBatch))
		{
			set.AddRange(batch);
			await db.SaveChangesAsync();
			db.ChangeTracker.Clear();
		}
	}

	/// <summary>FNV-1a, because string.GetHashCode differs per process and runs must be comparable.</summary>
	private static int StableSeed(string text)
	{
		var hash = 2166136261u;
		foreach (var c in text)
		{
			hash = (hash ^ c) * 16777619u;
		}

		return (int)(hash & 0x7fffffff);
	}

	/// <summary>A one-page PDF with a line of text, so file previews open.</summary>
	private static byte[] TinyPdf(string text)
	{
		var content = $"BT /F1 18 Tf 72 760 Td ({text}) Tj ET";
		var objects = new[]
		{
			"<< /Type /Catalog /Pages 2 0 R >>",
			"<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
			"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
			$"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
			"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
		};
		var pdf = new StringBuilder("%PDF-1.4\n");
		var offsets = new List<int>();
		for (var i = 0; i < objects.Length; i++)
		{
			offsets.Add(pdf.Length);
			pdf.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
		}

		var xref = pdf.Length;
		pdf.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
		foreach (var offset in offsets)
		{
			pdf.Append($"{offset:0000000000} 00000 n \n");
		}

		pdf.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
		return Encoding.ASCII.GetBytes(pdf.ToString());
	}
}
