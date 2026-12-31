using System.Globalization;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Tenancy;

namespace Skoleoverblikket.Api.Services;

public sealed record AvailableStaffDto(Guid Id, string Name, StaffRole Role);

public sealed record BusyStaffDto(Guid Id, string Name, StaffRole Role, string ConflictDescription);

public sealed record StaffAvailabilityDto(IReadOnlyList<AvailableStaffDto> Available, IReadOnlyList<BusyStaffDto> Busy);

/// <param name="AbsentStaffId">Who on the lektion the vikar stands in for.</param>
/// <param name="SubstituteId">Null removes the vikar.</param>
public sealed record AssignSubstituteRequest(Guid AbsentStaffId, Guid? SubstituteId);

public sealed record MySubstitutionDto(
	DateOnly Date, TimeOnly StartTime, TimeOnly EndTime, string ClassName, string CourseName, string? RoomName, string AbsentStaffName);

public sealed record RemovedSubstituteDto(string Name, DateOnly Date);

public sealed record SubstituteBooking(string ClassName, DateOnly Date);

/// <summary>The vikarer on one lektion in one week, by the person they stand in for.</summary>
public sealed record LessonCover(IReadOnlyDictionary<Guid, LessonPersonDto> ByAbsentStaff)
{
	public LessonPersonDto? For(Guid absentStaffId) => ByAbsentStaff.GetValueOrDefault(absentStaffId);

	/// <summary>Whether they already cover someone else on the lektion.</summary>
	public bool CoversAnother(Guid substituteId, Guid absentStaffId) =>
		ByAbsentStaff.Any(c => c.Value.Id == substituteId && c.Key != absentStaffId);
}

/// <summary>One lektion on a date to find free vikar candidates for, and who they are to stand in for.</summary>
public sealed record CandidateLesson(DateOnly Date, Guid SchemaSlotId, TimeOnly Start, TimeOnly End, Guid AbsentStaffId);

public enum AssignLessonResult { Assigned, LessonNotFound, NotOnLesson, CandidateNotFound, CandidateBusy, AlreadyCovered }

/// <summary>
/// Vikar cover. The only writer of <see cref="WeekPlanSlotSubstitute"/>: one vikar for each absent person, per
/// lektion per week. The recurring <see cref="SchemaSlot"/> template is never touched. Availability treats a staff
/// member as busy when they are on an overlapping lektion that day, already cover one as vikar, or are themself
/// registered absent.
/// </summary>
public sealed class SubstituteService(AppDbContext db, ITenantContext tenant, WeekPlanService weekPlans, INotificationService notifications)
{
	private static readonly CultureInfo Danish = CultureInfo.GetCultureInfo("da-DK");

	/// <summary>Free/busy for every staff member at a weekday + time slot in an ISO week.</summary>
	public async Task<StaffAvailabilityDto?> GetAvailabilityAsync(
		int isoYear, int isoWeek, DayOfWeek weekday, Guid timeSlotId, CancellationToken cancellationToken)
	{
		var timeSlot = await db.TimeSlots
			.AsNoTracking()
			.Where(t => t.Id == timeSlotId)
			.Select(t => new { t.StartTime, t.EndTime })
			.FirstOrDefaultAsync(cancellationToken);

		if (timeSlot is null)
		{
			return null;
		}

		var date = DateOnly.FromDateTime(ISOWeek.ToDateTime(isoYear, isoWeek, weekday));
		var conflicts = await GetConflictsAsync(date, timeSlot.StartTime, timeSlot.EndTime, cancellationToken);

		var allStaff = await db.Staff
			.AsNoTracking()
			.OrderBy(s => s.Name)
			.Select(s => new { s.Id, s.Name, s.Role })
			.ToListAsync(cancellationToken);

		var available = new List<AvailableStaffDto>();
		var busy = new List<BusyStaffDto>();
		foreach (var s in allStaff)
		{
			if (conflicts.TryGetValue(s.Id, out var reason))
			{
				busy.Add(new BusyStaffDto(s.Id, s.Name, s.Role, reason));
			}
			else
			{
				available.Add(new AvailableStaffDto(s.Id, s.Name, s.Role));
			}
		}

		return new StaffAvailabilityDto(available, busy);
	}

	/// <summary>
	/// Free staff for each lektion on its date, ranked: vikarer first, then everyone else, by name. The
	/// absent staff member is never a candidate (they are busy by their own absence). The lektion
	/// itself does not make anyone busy, so its pædagog can be offered to take over from the lærer, but a
	/// vikar who already covers someone else on it can't cover this one too.
	/// Staff and the bookings for every date are each loaded in one go, so the query count is fixed
	/// however many days and lektioner there are. Results are in the same order as <paramref name="lessons"/>.
	/// </summary>
	public async Task<List<List<AvailableStaffDto>>> GetCandidatesAsync(
		IReadOnlyList<CandidateLesson> lessons, CancellationToken cancellationToken)
	{
		var allStaff = (await db.Staff
				.AsNoTracking()
				.Select(s => new AvailableStaffDto(s.Id, s.Name, s.Role))
				.ToListAsync(cancellationToken))
			.OrderBy(s => s.Role == StaffRole.Substitute ? 0 : 1)
			.ThenBy(s => s.Name, StringComparer.Create(Danish, CompareOptions.None))
			.ToList();

		if (lessons.Count == 0)
		{
			return [];
		}

		var bookings = await LoadBookingsAsync(lessons.Select(l => l.Date).Distinct().ToList(), cancellationToken);
		var covers = await GetAssignmentsAsync(lessons.Select(l => l.SchemaSlotId).Distinct().ToList(), cancellationToken);
		var bookingsByDate = new Dictionary<DateOnly, DayBookings>();
		var result = new List<List<AvailableStaffDto>>(lessons.Count);
		foreach (var lesson in lessons)
		{
			if (!bookingsByDate.TryGetValue(lesson.Date, out var day))
			{
				day = bookings.On(lesson.Date);
				bookingsByDate[lesson.Date] = day;
			}

			var conflicts = day.ConflictsAt(lesson.Start, lesson.End, ignoreSchemaSlotId: lesson.SchemaSlotId);
			var cover = CoverOn(covers, lesson.Date, lesson.SchemaSlotId);
			result.Add(allStaff
				.Where(s => !conflicts.ContainsKey(s.Id) && cover?.CoversAnother(s.Id, lesson.AbsentStaffId) != true)
				.ToList());
		}

		return result;
	}

	public Task<Guid?> GetWeekPlanClassIdAsync(Guid weekPlanId, CancellationToken cancellationToken) =>
		db.WeekPlans
			.Where(w => w.Id == weekPlanId)
			.Select(w => (Guid?)w.ClassId)
			.FirstOrDefaultAsync(cancellationToken);

	/// <summary>Sets or removes the vikar for one person on an existing week plan slot (the ugeplan's "Tildel vikar" panel).</summary>
	public async Task<AssignLessonResult> SetWeekPlanSlotSubstituteAsync(
		Guid weekPlanId, Guid slotId, AssignSubstituteRequest req, CancellationToken cancellationToken)
	{
		var slot = await db.WeekPlanSlots
			.AsNoTracking()
			.Where(s => s.Id == slotId && s.WeekPlanId == weekPlanId)
			.Select(s => new
			{
				s.WeekPlan.IsoYear,
				s.WeekPlan.IsoWeek,
				s.SchemaSlot.Weekday,
				Lesson = new LessonToCover(
					s.SchemaSlotId, s.SchemaSlot.SchemaId, s.WeekPlan.ClassId, s.SchemaSlot.TimeSlot.StartTime, s.SchemaSlot.TimeSlot.EndTime),
			})
			.FirstOrDefaultAsync(cancellationToken);
		return slot is null
			? AssignLessonResult.LessonNotFound
			: await SetCoverAsync(
				slot.Lesson, DateOnly.FromDateTime(ISOWeek.ToDateTime(slot.IsoYear, slot.IsoWeek, slot.Weekday)),
				req.AbsentStaffId, req.SubstituteId, notify: true, onlyIfEmpty: false, cancellationToken, slotId);
	}

	/// <summary>
	/// Assigns (or with a null <paramref name="staffId"/> removes) the vikar for one person on one lektion on one
	/// date. Removing also works on a skema the class no longer follows, and for someone who has left the lektion.
	/// With <paramref name="notify"/> false the caller notifies the vikar itself, e.g. once for many lektioner.
	/// With <paramref name="onlyIfEmpty"/> a vikar already booked for the person is never replaced.
	/// </summary>
	public async Task<AssignLessonResult> AssignForLessonAsync(
		DateOnly date, Guid schemaSlotId, Guid absentStaffId, Guid? staffId, bool notify, CancellationToken cancellationToken,
		bool onlyIfEmpty = false)
	{
		var inUse = await ActiveSchemas.InUseOnAsync(db, date, cancellationToken);
		var lesson = await db.SchemaSlots
			.AsNoTracking()
			.Where(s => s.Id == schemaSlotId && s.Weekday == date.DayOfWeek && (staffId == null || inUse.Contains(s.SchemaId)))
			.Select(s => new LessonToCover(s.Id, s.SchemaId, s.Schema.ClassId, s.TimeSlot.StartTime, s.TimeSlot.EndTime))
			.FirstOrDefaultAsync(cancellationToken);
		return lesson is null
			? AssignLessonResult.LessonNotFound
			: await SetCoverAsync(lesson, date, absentStaffId, staffId, notify, onlyIfEmpty, cancellationToken);
	}

	private sealed record LessonToCover(Guid SchemaSlotId, Guid SchemaId, Guid ClassId, TimeOnly StartTime, TimeOnly EndTime);

	/// <summary>
	/// The checks and the write run while the skema's staff can't change, and under a PostgreSQL advisory lock on the
	/// candidate, so two admins cannot book the same person into overlapping lektioner. The week plan slot is held
	/// too, so two bookings for the same person come one after the other. With a <paramref name="weekPlanSlotId"/>, that
	/// slot must still belong to the lektion: an import can have given it another one meanwhile.
	/// </summary>
	private async Task<AssignLessonResult> SetCoverAsync(
		LessonToCover lesson, DateOnly date, Guid absentStaffId, Guid? staffId, bool notify, bool onlyIfEmpty, CancellationToken cancellationToken,
		Guid? weekPlanSlotId = null)
	{
		if (staffId.HasValue && !await db.Staff.AnyAsync(s => s.Id == staffId.Value, cancellationToken))
		{
			return AssignLessonResult.CandidateNotFound;
		}

		var isoYear = ISOWeek.GetYear(date.ToDateTime(TimeOnly.MinValue));
		var isoWeek = ISOWeek.GetWeekOfYear(date.ToDateTime(TimeOnly.MinValue));
		var weekPlan = await weekPlans.GetOrCreateWeekPlanAsync(lesson.ClassId, isoYear, isoWeek, cancellationToken);

		await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
		await SchemaLocks.KeepStaffAsync(db, tenant.TenantId, lesson.SchemaId, cancellationToken);
		if (weekPlanSlotId is { } slotId
			&& !await db.WeekPlanSlots.AnyAsync(s => s.Id == slotId && s.SchemaSlotId == lesson.SchemaSlotId, cancellationToken))
		{
			return AssignLessonResult.LessonNotFound;
		}

		if (staffId is { } candidateId)
		{
			if (!await db.SchemaSlotStaff.AnyAsync(s => s.SchemaSlotId == lesson.SchemaSlotId && s.StaffId == absentStaffId, cancellationToken))
			{
				return AssignLessonResult.NotOnLesson;
			}

			var lockKey = BitConverter.ToInt64(candidateId.ToByteArray(), 0);
			await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({lockKey})", cancellationToken);

			var conflicts = await GetConflictsAsync(
				date, lesson.StartTime, lesson.EndTime, cancellationToken, ignoreSchemaSlotId: lesson.SchemaSlotId);
			var cover = CoverOn(await GetAssignmentsAsync([lesson.SchemaSlotId], cancellationToken), date, lesson.SchemaSlotId);
			if (candidateId == absentStaffId || conflicts.ContainsKey(candidateId) || cover?.CoversAnother(candidateId, absentStaffId) == true)
			{
				return AssignLessonResult.CandidateBusy;
			}
		}

		var slot = await weekPlans.GetOrAddSlotAsync(weekPlan, lesson.SchemaSlotId, cancellationToken);
		if (db.Entry(slot).State == EntityState.Added)
		{
			try
			{
				await db.SaveChangesAsync(cancellationToken);
			}
			catch (DbUpdateException ex) when (ex.InnerException is PostgresException
			{
				SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_WeekPlanSlots_WeekPlanId_SchemaSlotId",
			})
			{
				// A concurrent request created the slot first. EF rolled back to its savepoint, so the
				// transaction is still usable: continue on the winner's row like any existing slot.
				db.Entry(slot).State = EntityState.Detached;
				slot = await db.WeekPlanSlots
					.FirstAsync(s => s.WeekPlanId == weekPlan.Id && s.SchemaSlotId == lesson.SchemaSlotId, cancellationToken);
			}
		}

		await db.Database.ExecuteSqlAsync(
			$"SELECT 1 FROM \"WeekPlanSlots\" WHERE \"Id\" = {slot.Id} AND \"TenantId\" = {tenant.TenantId} FOR UPDATE", cancellationToken);
		var row = db.WeekPlanSlotSubstitutes.Where(s => s.WeekPlanSlotId == slot.Id && s.AbsentStaffId == absentStaffId);
		var before = await row.Select(s => (Guid?)s.SubstituteId).FirstOrDefaultAsync(cancellationToken);
		if (onlyIfEmpty && before is not null)
		{
			return AssignLessonResult.AlreadyCovered;
		}

		await row.ExecuteDeleteAsync(cancellationToken);
		if (staffId is { } substituteId)
		{
			var added = new WeekPlanSlotSubstitute
			{
				TenantId = tenant.TenantId,
				WeekPlanSlotId = slot.Id,
				AbsentStaffId = absentStaffId,
				SubstituteId = substituteId,
			};
			db.WeekPlanSlotSubstitutes.Add(added);
			await db.SaveChangesAsync(cancellationToken);
			// The next booking in this request deletes the row in the database, behind EF's back.
			db.Entry(added).State = EntityState.Detached;
		}

		await transaction.CommitAsync(cancellationToken);
		if (notify && staffId.HasValue && staffId != before)
		{
			await NotifyAssignedAsync(staffId.Value, lesson.SchemaSlotId, date, cancellationToken);
		}

		return AssignLessonResult.Assigned;
	}

	/// <summary>One notification for a vikar booked into several lektioner at once, instead of one per lektion.</summary>
	public async Task NotifyAssignedManyAsync(
		Guid staffId, IReadOnlyList<(DateOnly Date, Guid SchemaSlotId)> lessons, CancellationToken cancellationToken)
	{
		if (lessons.Count <= 1)
		{
			foreach (var (date, schemaSlotId) in lessons)
			{
				await NotifyAssignedAsync(staffId, schemaSlotId, date, cancellationToken);
			}

			return;
		}

		var first = lessons.Min(l => l.Date);
		var last = lessons.Max(l => l.Date);
		var when = first == last
			? first.ToString("dddd d. MMMM", Danish)
			: $"{first.ToString("d. MMMM", Danish)}–{last.ToString("d. MMMM", Danish)}";
		var body = $"Du er vikar i {lessons.Count} lektioner {when}";
		await notifications.CreateAsync(
			staffId, RecipientType.Staff, NotificationType.SubstituteAssigned, lessons[0].SchemaSlotId, body, cancellationToken);
	}

	/// <summary>
	/// Removes the vikarer from this week on for lektioner about to get a new time, in the caller's transaction.
	/// Earlier weeks keep theirs: that is who taught. Days already held this week don't, since a booking has
	/// no day of its own: moved from Monday to Friday, Monday's vikar would show up as booked on Friday.
	/// Returns the bookings from today on, which are the ones someone still counts on.
	/// </summary>
	public Task<IReadOnlyList<RemovedSubstituteDto>> ClearFromThisWeekAsync(
		IReadOnlyCollection<Guid> schemaSlotIds, CancellationToken cancellationToken)
	{
		var today = SchoolDayCalendar.Today();
		var daysSinceMonday = ((int)today.DayOfWeek + 6) % 7;
		return ClearFromAsync(schemaSlotIds, today.AddDays(-daysSinceMonday), cancellationToken);
	}

	/// <summary>The same from a date on, for lektioner that get their new time that day.</summary>
	public Task<IReadOnlyList<RemovedSubstituteDto>> ClearFromAsync(
		IReadOnlyCollection<Guid> schemaSlotIds, DateOnly from, CancellationToken cancellationToken) =>
		RemoveAsync(s => schemaSlotIds.Contains(s.WeekPlanSlot.SchemaSlotId), from, cancellationToken);

	/// <summary>
	/// Removes the vikarer from today on for people who are no longer on these lektioner: there is nobody to cover,
	/// but the vikar would still count as busy. Past weeks keep theirs. Call it in the transaction that changes who
	/// is on them, after saving, with the skema held. Returns what it removed.
	/// </summary>
	public Task<IReadOnlyList<RemovedSubstituteDto>> ClearForLeaversAsync(
		IReadOnlyCollection<Guid> schemaSlotIds, CancellationToken cancellationToken) =>
		RemoveAsync(
			s => schemaSlotIds.Contains(s.WeekPlanSlot.SchemaSlotId)
				&& !s.WeekPlanSlot.SchemaSlot.Staff.Any(t => t.StaffId == s.AbsentStaffId),
			SchoolDayCalendar.Today(), cancellationToken);

	private async Task<IReadOnlyList<RemovedSubstituteDto>> RemoveAsync(
		Expression<Func<WeekPlanSlotSubstitute, bool>> filter, DateOnly from, CancellationToken cancellationToken)
	{
		var covers = (await db.WeekPlanSlotSubstitutes
				.AsNoTracking()
				.Where(filter)
				// ISO years can straddle calendar years by a few days, hence the margin.
				.Where(s => s.WeekPlanSlot.WeekPlan.IsoYear >= from.Year - 1)
				.Select(s => new
				{
					s.WeekPlanSlotId,
					s.Substitute.Name,
					s.WeekPlanSlot.WeekPlan.IsoYear,
					s.WeekPlanSlot.WeekPlan.IsoWeek,
					s.WeekPlanSlot.SchemaSlot.Weekday,
				})
				.ToListAsync(cancellationToken))
			.Select(s => (s.WeekPlanSlotId, s.Name, Date: DateOnly.FromDateTime(ISOWeek.ToDateTime(s.IsoYear, s.IsoWeek, s.Weekday))))
			.Where(s => s.Date >= from)
			.ToList();
		if (covers.Count == 0)
		{
			return [];
		}

		var weekPlanSlotIds = covers.Select(s => s.WeekPlanSlotId).Distinct().ToList();
		await db.WeekPlanSlotSubstitutes
			.Where(filter)
			.Where(s => weekPlanSlotIds.Contains(s.WeekPlanSlotId))
			.ExecuteDeleteAsync(cancellationToken);
		var today = SchoolDayCalendar.Today();
		return covers.Where(s => s.Date >= today).OrderBy(s => s.Date).Select(s => new RemovedSubstituteDto(s.Name, s.Date)).ToList();
	}

	/// <summary>The vikarer on a lektion on a date, from <see cref="GetAssignmentsAsync"/>. Null when it has none.</summary>
	public static LessonCover? CoverOn(
		IReadOnlyDictionary<(int IsoYear, int IsoWeek, Guid SchemaSlotId), LessonCover> assignments, DateOnly date, Guid schemaSlotId)
	{
		var dateTime = date.ToDateTime(TimeOnly.MinValue);
		return assignments.GetValueOrDefault((ISOWeek.GetYear(dateTime), ISOWeek.GetWeekOfYear(dateTime), schemaSlotId));
	}

	/// <summary>Current vikarer per (date, lektion) for the given ISO weeks — keyed by week plan.</summary>
	public async Task<Dictionary<(int IsoYear, int IsoWeek, Guid SchemaSlotId), LessonCover>> GetAssignmentsAsync(
		IReadOnlyCollection<Guid> schemaSlotIds, CancellationToken cancellationToken)
	{
		var rows = await db.WeekPlanSlotSubstitutes
			.AsNoTracking()
			.Where(s => schemaSlotIds.Contains(s.WeekPlanSlot.SchemaSlotId))
			.Select(s => new
			{
				s.WeekPlanSlot.WeekPlan.IsoYear,
				s.WeekPlanSlot.WeekPlan.IsoWeek,
				s.WeekPlanSlot.SchemaSlotId,
				s.AbsentStaffId,
				Person = new LessonPersonDto(s.SubstituteId, s.Substitute.Name),
			})
			.ToListAsync(cancellationToken);

		return rows
			.GroupBy(r => (r.IsoYear, r.IsoWeek, r.SchemaSlotId))
			.ToDictionary(g => g.Key, g => new LessonCover(g.ToDictionary(r => r.AbsentStaffId, r => r.Person)));
	}

	/// <summary>
	/// Lektioner the caller covers as vikar from <paramref name="from"/> through <paramref name="to"/>.
	/// Empty when the caller has no staff record.
	/// </summary>
	public async Task<List<MySubstitutionDto>> GetMySubstitutionsAsync(
		string? subject, DateOnly from, DateOnly to, CancellationToken cancellationToken)
	{
		var staffId = await db.Staff
			.AsNoTracking()
			.Where(s => s.KeycloakSubject == subject)
			.Select(s => (Guid?)s.Id)
			.FirstOrDefaultAsync(cancellationToken);

		if (staffId is null)
		{
			return [];
		}

		// ISO years can straddle calendar years by a few days, hence the ±1 margin.
		var minYear = from.Year - 1;
		var maxYear = to.Year + 1;
		var rows = await db.WeekPlanSlotSubstitutes
			.AsNoTracking()
			.Where(s => s.SubstituteId == staffId
				&& s.WeekPlanSlot.WeekPlan.IsoYear >= minYear && s.WeekPlanSlot.WeekPlan.IsoYear <= maxYear)
			.Select(s => new
			{
				s.WeekPlanSlot.WeekPlan.IsoYear,
				s.WeekPlanSlot.WeekPlan.IsoWeek,
				s.WeekPlanSlot.SchemaSlot.Weekday,
				s.WeekPlanSlot.SchemaSlot.SchemaId,
				s.WeekPlanSlot.SchemaSlot.TimeSlot.StartTime,
				s.WeekPlanSlot.SchemaSlot.TimeSlot.EndTime,
				ClassName = s.WeekPlanSlot.WeekPlan.Class.Name,
				CourseName = s.WeekPlanSlot.OverrideCourse != null ? s.WeekPlanSlot.OverrideCourse.Name : s.WeekPlanSlot.SchemaSlot.Course.Name,
				RoomName = s.WeekPlanSlot.SchemaSlot.Room != null ? s.WeekPlanSlot.SchemaSlot.Room.Name : null,
				AbsentName = s.AbsentStaff.Name,
			})
			.ToListAsync(cancellationToken);

		// Cover on a skema the class no longer follows that day is not a lektion the vikar teaches.
		var timeline = await ActiveSchemas.LoadAsync(db, cancellationToken);
		return rows
			.Select(r => (Row: r, Date: DateOnly.FromDateTime(ISOWeek.ToDateTime(r.IsoYear, r.IsoWeek, r.Weekday))))
			.Where(r => r.Date >= from && r.Date <= to && timeline.InUse(r.Row.SchemaId, r.Date))
			.Select(r => new MySubstitutionDto(
				r.Date, r.Row.StartTime, r.Row.EndTime, r.Row.ClassName, r.Row.CourseName, r.Row.RoomName, r.Row.AbsentName))
			.OrderBy(r => r.Date)
			.ThenBy(r => r.StartTime)
			.ToList();
	}

	/// <summary>
	/// Removes every vikar booking <paramref name="staffId"/> holds from <paramref name="from"/> through
	/// <paramref name="to"/> — used when the vikar is themself reported absent, so the lektioner they
	/// were covering show up as uncovered again. With a time window, only lektioner overlapping it are
	/// released. Returns how many bookings were removed.
	/// </summary>
	public async Task<int> ReleaseBookingsAsync(
		Guid staffId, DateOnly from, DateOnly to, TimeOnly? start, TimeOnly? end, CancellationToken cancellationToken)
	{
		// ISO years can straddle calendar years by a few days, hence the ±1 margin.
		var minYear = from.Year - 1;
		var maxYear = to.Year + 1;
		var covers = await db.WeekPlanSlotSubstitutes
			.AsNoTracking()
			.Where(s => s.SubstituteId == staffId
				&& s.WeekPlanSlot.WeekPlan.IsoYear >= minYear && s.WeekPlanSlot.WeekPlan.IsoYear <= maxYear)
			.Select(s => new
			{
				s.WeekPlanSlotId,
				s.WeekPlanSlot.WeekPlan.IsoYear,
				s.WeekPlanSlot.WeekPlan.IsoWeek,
				s.WeekPlanSlot.SchemaSlot.Weekday,
				s.WeekPlanSlot.SchemaSlot.TimeSlot.StartTime,
				s.WeekPlanSlot.SchemaSlot.TimeSlot.EndTime,
			})
			.ToListAsync(cancellationToken);

		var released = covers
			.Where(c =>
			{
				var date = DateOnly.FromDateTime(ISOWeek.ToDateTime(c.IsoYear, c.IsoWeek, c.Weekday));
				return date >= from && date <= to && (start is not { } s || end is not { } e || (c.StartTime < e && s < c.EndTime));
			})
			.Select(c => c.WeekPlanSlotId)
			.Distinct()
			.ToList();
		if (released.Count > 0)
		{
			await db.WeekPlanSlotSubstitutes
				.Where(s => s.SubstituteId == staffId && released.Contains(s.WeekPlanSlotId))
				.ExecuteDeleteAsync(cancellationToken);
		}

		return released.Count;
	}

	/// <summary>
	/// The lektioner the ugeplan names <paramref name="staffId"/> as vikar on, by date. Bookings it doesn't show, on
	/// a holiday, in a break or in a skema the class doesn't follow that day, are removed: nobody can take them off
	/// there. Call it in the transaction that deletes the person.
	/// </summary>
	public async Task<IReadOnlyList<SubstituteBooking>> RemoveHiddenBookingsAsync(Guid staffId, CancellationToken cancellationToken)
	{
		var bookings = (await db.WeekPlanSlotSubstitutes
				.AsNoTracking()
				.Where(s => s.SubstituteId == staffId)
				.Select(s => new
				{
					s.WeekPlanSlotId,
					s.WeekPlanSlot.WeekPlan.IsoYear,
					s.WeekPlanSlot.WeekPlan.IsoWeek,
					s.WeekPlanSlot.SchemaSlot.Weekday,
					s.WeekPlanSlot.SchemaSlot.SchemaId,
					s.WeekPlanSlot.SchemaSlot.TimeSlot.IsBreak,
					ClassName = s.WeekPlanSlot.WeekPlan.Class.Name,
				})
				.ToListAsync(cancellationToken))
			.ConvertAll(s => (Row: s, Date: DateOnly.FromDateTime(ISOWeek.ToDateTime(s.IsoYear, s.IsoWeek, s.Weekday))));
		if (bookings.Count == 0)
		{
			return [];
		}

		var timeline = await ActiveSchemas.LoadAsync(db, cancellationToken);
		var holidays = await weekPlans.GetHolidaysAsync(bookings.Min(b => b.Date), bookings.Max(b => b.Date), cancellationToken);
		var shown = bookings.ToLookup(b =>
			!b.Row.IsBreak && timeline.InUse(b.Row.SchemaId, b.Date) && !holidays.Exists(h => h.StartDate <= b.Date && h.EndDate >= b.Date));

		var hiddenIds = shown[false].Select(b => b.Row.WeekPlanSlotId).ToList();
		await db.WeekPlanSlotSubstitutes
			.Where(s => s.SubstituteId == staffId && hiddenIds.Contains(s.WeekPlanSlotId))
			.ExecuteDeleteAsync(cancellationToken);
		return [.. shown[true].Select(b => new SubstituteBooking(b.Row.ClassName, b.Date)).Distinct().OrderBy(b => b.Date).ThenBy(b => b.ClassName)];
	}

	/// <summary>Staff id → why they are busy for a time range on a date.</summary>
	private async Task<Dictionary<Guid, string>> GetConflictsAsync(
		DateOnly date, TimeOnly start, TimeOnly end, CancellationToken cancellationToken, Guid? ignoreSchemaSlotId = null) =>
		(await LoadBookingsAsync([date], cancellationToken)).On(date).ConflictsAt(start, end, ignoreSchemaSlotId);

	/// <summary>
	/// Everything that can make a staff member busy on any of <paramref name="dates"/>: absences,
	/// lektioner and vikar cover. Three queries however many dates; <see cref="Bookings.On"/> picks one day.
	/// </summary>
	private async Task<Bookings> LoadBookingsAsync(IReadOnlyCollection<DateOnly> dates, CancellationToken cancellationToken)
	{
		var first = dates.Min();
		var last = dates.Max();
		var weekdays = dates.Select(d => d.DayOfWeek).Distinct().ToList();
		var weekKeys = dates.Select(WeekKey).Distinct().ToList();

		var absences = await db.StaffAbsences
			.AsNoTracking()
			.Where(a => a.Date <= last && (a.EndDate ?? a.Date) >= first)
			.Select(a => new AbsenceBooking(a.StaffId, a.Date, a.EndDate ?? a.Date, a.StartTime, a.EndTime))
			.ToListAsync(cancellationToken);

		var timeline = await ActiveSchemas.LoadAsync(db, cancellationToken);
		var inUse = timeline.Between(first, last);
		var lessons = await db.SchemaSlots
			.AsNoTracking()
			.Where(s => inUse.Contains(s.SchemaId) && weekdays.Contains(s.Weekday))
			.Select(s => new ScheduledLesson(
				s.Weekday, s.SchemaId,
				new LessonBooking(s.Id, s.TimeSlot.StartTime, s.TimeSlot.EndTime,
					s.Staff.Select(t => t.StaffId).ToList(), s.Schema.Class.Name, s.Course.Name)))
			.ToListAsync(cancellationToken);

		var covering = await db.WeekPlanSlots
			.AsNoTracking()
			.Where(s => weekKeys.Contains(s.WeekPlan.IsoYear * 100 + s.WeekPlan.IsoWeek)
					 && weekdays.Contains(s.SchemaSlot.Weekday)
					 && s.Substitutes.Any())
			.Select(s => new CoverBooking(
				s.WeekPlan.IsoYear * 100 + s.WeekPlan.IsoWeek, s.SchemaSlot.Weekday, s.SchemaSlot.SchemaId,
				new LessonBooking(
					s.SchemaSlotId, s.SchemaSlot.TimeSlot.StartTime, s.SchemaSlot.TimeSlot.EndTime,
					s.Substitutes.Select(x => x.SubstituteId).ToList(),
					s.WeekPlan.Class.Name, s.SchemaSlot.Course.Name)))
			.ToListAsync(cancellationToken);

		return new Bookings(absences, lessons, covering, timeline);
	}

	/// <summary>ISO year and week as one comparable number (2026 week 41 → 202641), so a set of weeks filters in SQL.</summary>
	private static int WeekKey(DateOnly date)
	{
		var dateTime = date.ToDateTime(TimeOnly.MinValue);
		return ISOWeek.GetYear(dateTime) * 100 + ISOWeek.GetWeekOfYear(dateTime);
	}

	private sealed record AbsenceBooking(Guid StaffId, DateOnly Date, DateOnly LastDate, TimeOnly? StartTime, TimeOnly? EndTime);

	/// <summary>A lektion on the day: the people on it, or the vikarer covering it.</summary>
	private sealed record LessonBooking(
		Guid SchemaSlotId, TimeOnly StartTime, TimeOnly EndTime, List<Guid> StaffIds, string ClassName, string CourseName);

	/// <summary>A recurring lektion, held on its weekday while its schema is active.</summary>
	private sealed record ScheduledLesson(DayOfWeek Weekday, Guid SchemaId, LessonBooking Booking);

	/// <summary>Vikar cover booked on one weekday of one ISO week (<see cref="WeekKey"/>).</summary>
	private sealed record CoverBooking(int WeekKey, DayOfWeek Weekday, Guid SchemaId, LessonBooking Booking);

	private sealed record Bookings(
		List<AbsenceBooking> Absences, List<ScheduledLesson> Lessons, List<CoverBooking> Covering, SchemaTimeline Timeline)
	{
		public DayBookings On(DateOnly date)
		{
			var weekKey = WeekKey(date);
			return new DayBookings(
				Absences.Where(a => a.Date <= date && a.LastDate >= date).ToList(),
				Lessons
					.Where(l => l.Weekday == date.DayOfWeek && Timeline.InUse(l.SchemaId, date))
					.Select(l => l.Booking)
					.ToList(),
				Covering
					.Where(c => c.WeekKey == weekKey && c.Weekday == date.DayOfWeek && Timeline.InUse(c.SchemaId, date))
					.Select(c => c.Booking)
					.ToList());
		}
	}

	private sealed record DayBookings(
		List<AbsenceBooking> Absences, List<LessonBooking> Lessons, List<LessonBooking> Covering)
	{
		public Dictionary<Guid, string> ConflictsAt(TimeOnly start, TimeOnly end, Guid? ignoreSchemaSlotId)
		{
			var conflicts = new Dictionary<Guid, string>();

			// A partial-day absence only makes them busy when its window overlaps the lektion.
			foreach (var a in Absences.Where(a => a.StartTime is null || a.EndTime is null || (a.StartTime < end && start < a.EndTime)))
			{
				conflicts.TryAdd(a.StaffId, "Fraværende");
			}

			Add(Lessons, "Optaget");
			Add(Covering, "Vikar");
			return conflicts;

			void Add(List<LessonBooking> bookings, string label)
			{
				foreach (var b in bookings.Where(b => b.StartTime < end && start < b.EndTime && b.SchemaSlotId != ignoreSchemaSlotId))
				{
					var reason = $"{label}: {b.ClassName} – {b.CourseName}";
					foreach (var staffId in b.StaffIds)
					{
						conflicts.TryAdd(staffId, reason);
					}
				}
			}
		}
	}

	private async Task NotifyAssignedAsync(Guid staffId, Guid schemaSlotId, DateOnly date, CancellationToken cancellationToken)
	{
		var lesson = await db.SchemaSlots
			.AsNoTracking()
			.Where(s => s.Id == schemaSlotId)
			.Select(s => new { s.TimeSlot.StartTime, ClassName = s.Schema.Class.Name, CourseName = s.Course.Name })
			.FirstAsync(cancellationToken);

		var body = $"Du er vikar i {lesson.ClassName} ({lesson.CourseName}) {date.ToString("dddd d. MMMM", Danish)} kl. {lesson.StartTime:HH\\:mm}";
		await notifications.CreateAsync(staffId, RecipientType.Staff, NotificationType.SubstituteAssigned, schemaSlotId, body, cancellationToken);
	}
}
