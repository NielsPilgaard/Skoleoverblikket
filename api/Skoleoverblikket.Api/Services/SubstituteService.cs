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

public sealed record AssignSubstituteRequest(Guid? SubstituteTeacherId, Guid? SubstituteAideId);

public sealed record SubstituteAssignmentDto(
	Guid Id, Guid? SubstituteTeacherId, string? SubstituteTeacherName, Guid? SubstituteAideId, string? SubstituteAideName);

public sealed record MySubstitutionDto(
	DateOnly Date, TimeOnly StartTime, TimeOnly EndTime, string ClassName, string CourseName, string? RoomName, string AbsentStaffName);

public sealed record RemovedSubstituteDto(string Name, DateOnly Date);

/// <summary>Which seat in the lektion a vikar covers.</summary>
public enum SubstituteSeat { Teacher, Aide, ExtraTeacher }

public sealed record CoverPerson(Guid Id, string Name);

/// <summary>The vikarer on one lektion in one week. Those for extra lærere are by the lærer they stand in for.</summary>
public sealed record LessonCover(CoverPerson? Teacher, CoverPerson? Aide, IReadOnlyDictionary<Guid, CoverPerson> ExtraTeachers)
{
	public CoverPerson? For(SubstituteSeat seat, Guid absentStaffId) => seat switch
	{
		SubstituteSeat.Teacher => Teacher,
		SubstituteSeat.Aide => Aide,
		_ => ExtraTeachers.GetValueOrDefault(absentStaffId),
	};

	/// <summary>Whether they already cover someone else on the lektion than the one in this seat.</summary>
	public bool HasInOtherSeat(Guid substituteId, SubstituteSeat seat, Guid absentStaffId) =>
		(seat != SubstituteSeat.Teacher && Teacher?.Id == substituteId)
		|| (seat != SubstituteSeat.Aide && Aide?.Id == substituteId)
		|| ExtraTeachers.Any(x => x.Value.Id == substituteId && (seat != SubstituteSeat.ExtraTeacher || x.Key != absentStaffId));
}

/// <summary>One lektion on a date to find free vikar candidates for, and whose seat they are to take.</summary>
public sealed record CandidateLesson(
	DateOnly Date, Guid SchemaSlotId, TimeOnly Start, TimeOnly End, SubstituteSeat Seat, Guid AbsentStaffId);

/// <summary>Who is on a lektion, and in which seat.</summary>
public sealed record LessonSeats(Guid TeacherId, Guid? AideId, IReadOnlySet<Guid> ExtraTeacherIds)
{
	/// <summary>The slot's extra lærere must be loaded.</summary>
	public static LessonSeats Of(SchemaSlot slot) =>
		new(slot.TeacherId, slot.AideId, slot.ExtraTeachers.Select(t => t.StaffId).ToHashSet());

	public bool Has(Guid staffId) => staffId == TeacherId || staffId == AideId || ExtraTeacherIds.Contains(staffId);
}

public enum SetSubstituteResult { Saved, NotFound, SamePersonBothRoles, UnknownStaff, StaffBusy }

public enum AssignLessonResult { Assigned, LessonNotFound, CandidateNotFound, CandidateBusy, SeatTaken }

/// <summary>
/// Vikar cover. A vikar is stored per lektion per week on <see cref="WeekPlanSlot"/>
/// (SubstituteTeacherId / SubstituteAideId), and in <see cref="WeekPlanSlotSubstitute"/> for an extra
/// lærer — the recurring <see cref="SchemaSlot"/> template is never touched. The only writer of them. Availability treats a staff member as busy
/// when they teach or assist an overlapping lektion that day, already cover one as vikar, or are
/// themself registered absent.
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
	/// itself does not make anyone busy, so its aide can be offered to take over from the teacher, but a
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
				.Where(s => !conflicts.ContainsKey(s.Id) && cover?.HasInOtherSeat(s.Id, lesson.Seat, lesson.AbsentStaffId) != true)
				.ToList());
		}

		return result;
	}

	public Task<Guid?> GetWeekPlanClassIdAsync(Guid weekPlanId, CancellationToken cancellationToken) =>
		db.WeekPlans
			.Where(w => w.Id == weekPlanId)
			.Select(w => (Guid?)w.ClassId)
			.FirstOrDefaultAsync(cancellationToken);

	/// <summary>Sets or clears the vikar on an existing week plan slot (the ugeplan's "Tildel vikar" panel).</summary>
	public async Task<(SetSubstituteResult Result, SubstituteAssignmentDto? Assignment)> SetWeekPlanSlotSubstituteAsync(
		Guid weekPlanId, Guid slotId, AssignSubstituteRequest req, CancellationToken cancellationToken)
	{
		if (req.SubstituteTeacherId.HasValue && req.SubstituteTeacherId == req.SubstituteAideId)
		{
			return (SetSubstituteResult.SamePersonBothRoles, null);
		}

		foreach (var staffId in new[] { req.SubstituteTeacherId, req.SubstituteAideId })
		{
			if (staffId.HasValue && !await db.Staff.AnyAsync(s => s.Id == staffId.Value, cancellationToken))
			{
				return (SetSubstituteResult.UnknownStaff, null);
			}
		}

		var slot = await db.WeekPlanSlots
			.Include(s => s.WeekPlan)
			.Include(s => s.SchemaSlot).ThenInclude(ss => ss.TimeSlot)
			.FirstOrDefaultAsync(s => s.Id == slotId && s.WeekPlanId == weekPlanId, cancellationToken);

		if (slot is null)
		{
			return (SetSubstituteResult.NotFound, null);
		}

		var newlyAssigned = new[] { req.SubstituteTeacherId, req.SubstituteAideId }
			.Where(id => id.HasValue && id != slot.SubstituteTeacherId && id != slot.SubstituteAideId)
			.Select(id => id!.Value)
			.ToList();

		var date = DateOnly.FromDateTime(ISOWeek.ToDateTime(slot.WeekPlan.IsoYear, slot.WeekPlan.IsoWeek, slot.SchemaSlot.Weekday));

		await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
		if (newlyAssigned.Count > 0)
		{
			// Same lock as AssignForLessonAsync, taken in a fixed order so two requests can't deadlock.
			foreach (var lockKey in newlyAssigned.Select(id => BitConverter.ToInt64(id.ToByteArray(), 0)).Order())
			{
				await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({lockKey})", cancellationToken);
			}

			var conflicts = await GetConflictsAsync(
				date, slot.SchemaSlot.TimeSlot.StartTime, slot.SchemaSlot.TimeSlot.EndTime, cancellationToken,
				ignoreSchemaSlotId: slot.SchemaSlotId);
			// The request sets the lærer's and pædagog's seats, so only an extra lærer's vikar can be on the lektion already.
			if (newlyAssigned.Any(conflicts.ContainsKey)
				|| await db.WeekPlanSlotSubstitutes.AnyAsync(
					s => s.WeekPlanSlotId == slotId && newlyAssigned.Contains(s.SubstituteId), cancellationToken))
			{
				return (SetSubstituteResult.StaffBusy, null);
			}
		}

		slot.SubstituteTeacherId = req.SubstituteTeacherId;
		slot.SubstituteAideId = req.SubstituteAideId;
		slot.UpdatedAt = DateTimeOffset.UtcNow;
		await db.SaveChangesAsync(cancellationToken);
		await transaction.CommitAsync(cancellationToken);

		foreach (var staffId in newlyAssigned)
		{
			await NotifyAssignedAsync(staffId, slot.SchemaSlotId, date, cancellationToken);
		}

		var names = await db.Staff
			.Where(s => s.Id == slot.SubstituteTeacherId || s.Id == slot.SubstituteAideId)
			.ToDictionaryAsync(s => s.Id, s => s.Name, cancellationToken);

		return (SetSubstituteResult.Saved, new SubstituteAssignmentDto(
			slot.Id,
			slot.SubstituteTeacherId,
			slot.SubstituteTeacherId is { } t ? names.GetValueOrDefault(t) : null,
			slot.SubstituteAideId,
			slot.SubstituteAideId is { } a ? names.GetValueOrDefault(a) : null));
	}

	/// <summary>
	/// Assigns (or with a null <paramref name="staffId"/> removes) the vikar for one seat of one
	/// lektion on one date. <paramref name="absentStaffId"/> says which of the extra lærere the seat is. Removing also works on a skema the class no longer follows.
	/// The availability re-check and the write run under a PostgreSQL advisory lock on the candidate,
	/// so two admins cannot book the same person into overlapping lektioner.
	/// With <paramref name="notify"/> false the caller notifies the vikar itself, e.g. once for many lektioner.
	/// With <paramref name="onlyIfEmpty"/> the seat is written only if no one holds it, checked atomically
	/// in the UPDATE so a concurrent booking by any writer is never overwritten. If a concurrent request
	/// creates the week plan slot first, the winner's row is used: with <paramref name="onlyIfEmpty"/> that
	/// returns <see cref="AssignLessonResult.SeatTaken"/> when the winner holds the seat, otherwise it overwrites.
	/// </summary>
	public async Task<AssignLessonResult> AssignForLessonAsync(
		DateOnly date, Guid schemaSlotId, SubstituteSeat seat, Guid absentStaffId, Guid? staffId, bool notify, CancellationToken cancellationToken,
		bool onlyIfEmpty = false)
	{
		var inUse = await ActiveSchemas.InUseOnAsync(db, date, cancellationToken);
		var lesson = await db.SchemaSlots
			.AsNoTracking()
			.Where(s => s.Id == schemaSlotId && s.Weekday == date.DayOfWeek && (staffId == null || inUse.Contains(s.SchemaId)))
			.Select(s => new { s.Id, s.Schema.ClassId, s.TimeSlot.StartTime, s.TimeSlot.EndTime })
			.FirstOrDefaultAsync(cancellationToken);

		if (lesson is null)
		{
			return AssignLessonResult.LessonNotFound;
		}

		if (staffId.HasValue && !await db.Staff.AnyAsync(s => s.Id == staffId.Value, cancellationToken))
		{
			return AssignLessonResult.CandidateNotFound;
		}

		var isoYear = ISOWeek.GetYear(date.ToDateTime(TimeOnly.MinValue));
		var isoWeek = ISOWeek.GetWeekOfYear(date.ToDateTime(TimeOnly.MinValue));
		var weekPlan = await weekPlans.GetOrCreateWeekPlanAsync(lesson.ClassId, isoYear, isoWeek, cancellationToken);

		await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
		if (staffId.HasValue)
		{
			var lockKey = BitConverter.ToInt64(staffId.Value.ToByteArray(), 0);
			await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({lockKey})", cancellationToken);

			var conflicts = await GetConflictsAsync(date, lesson.StartTime, lesson.EndTime, cancellationToken, ignoreSchemaSlotId: schemaSlotId);
			var cover = CoverOn(await GetAssignmentsAsync([schemaSlotId], cancellationToken), date, schemaSlotId);
			if (conflicts.ContainsKey(staffId.Value) || cover?.HasInOtherSeat(staffId.Value, seat, absentStaffId) == true)
			{
				return AssignLessonResult.CandidateBusy;
			}
		}

		var slot = await weekPlans.GetOrAddSlotAsync(weekPlan, schemaSlotId, cancellationToken);
		if (db.Entry(slot).State == EntityState.Added)
		{
			// An extra lærer's vikar has a row of its own, written below once this one exists.
			if (seat != SubstituteSeat.ExtraTeacher)
			{
				SetSeat(slot, seat, staffId);
			}

			slot.UpdatedAt = DateTimeOffset.UtcNow;
			try
			{
				await db.SaveChangesAsync(cancellationToken);
				if (seat != SubstituteSeat.ExtraTeacher)
				{
					await transaction.CommitAsync(cancellationToken);
					if (notify && staffId.HasValue)
					{
						await NotifyAssignedAsync(staffId.Value, schemaSlotId, date, cancellationToken);
					}

					return AssignLessonResult.Assigned;
				}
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
					.FirstAsync(s => s.WeekPlanId == weekPlan.Id && s.SchemaSlotId == schemaSlotId, cancellationToken);
			}
		}

		if (seat == SubstituteSeat.ExtraTeacher)
		{
			var (saved, before) = await SetExtraTeacherCoverAsync(slot.Id, absentStaffId, staffId, onlyIfEmpty, cancellationToken);
			if (!saved)
			{
				return AssignLessonResult.SeatTaken;
			}

			await transaction.CommitAsync(cancellationToken);
			if (notify && staffId.HasValue && staffId != before)
			{
				await NotifyAssignedAsync(staffId.Value, schemaSlotId, date, cancellationToken);
			}

			return AssignLessonResult.Assigned;
		}

		if (onlyIfEmpty)
		{
			// Postgres re-evaluates the WHERE under the row lock, so this loses cleanly to any concurrent writer.
			var now = DateTimeOffset.UtcNow;
			var updated = seat == SubstituteSeat.Teacher
				? await db.WeekPlanSlots
					.Where(s => s.Id == slot.Id && s.SubstituteTeacherId == null)
					.ExecuteUpdateAsync(u => u.SetProperty(s => s.SubstituteTeacherId, staffId).SetProperty(s => s.UpdatedAt, now), cancellationToken)
				: await db.WeekPlanSlots
					.Where(s => s.Id == slot.Id && s.SubstituteAideId == null)
					.ExecuteUpdateAsync(u => u.SetProperty(s => s.SubstituteAideId, staffId).SetProperty(s => s.UpdatedAt, now), cancellationToken);
			if (updated == 0)
			{
				return AssignLessonResult.SeatTaken;
			}

			await transaction.CommitAsync(cancellationToken);
			if (notify && staffId.HasValue)
			{
				await NotifyAssignedAsync(staffId.Value, schemaSlotId, date, cancellationToken);
			}

			return AssignLessonResult.Assigned;
		}

		var previous = seat == SubstituteSeat.Teacher ? slot.SubstituteTeacherId : slot.SubstituteAideId;
		SetSeat(slot, seat, staffId);
		slot.UpdatedAt = DateTimeOffset.UtcNow;
		await db.SaveChangesAsync(cancellationToken);
		await transaction.CommitAsync(cancellationToken);

		if (notify && staffId.HasValue && staffId != previous)
		{
			await NotifyAssignedAsync(staffId.Value, schemaSlotId, date, cancellationToken);
		}

		return AssignLessonResult.Assigned;
	}

	/// <summary>
	/// Writes the vikar for one extra lærer inside the caller's transaction, and returns who had it before. Holds the
	/// week plan slot while it looks, so with <paramref name="onlyIfEmpty"/> a concurrent booking is never overwritten.
	/// </summary>
	private async Task<(bool Saved, Guid? Before)> SetExtraTeacherCoverAsync(
		Guid weekPlanSlotId, Guid absentStaffId, Guid? staffId, bool onlyIfEmpty, CancellationToken cancellationToken)
	{
		await db.Database.ExecuteSqlAsync(
			$"SELECT 1 FROM \"WeekPlanSlots\" WHERE \"Id\" = {weekPlanSlotId} AND \"TenantId\" = {tenant.TenantId} FOR UPDATE", cancellationToken);
		var row = db.WeekPlanSlotSubstitutes.Where(s => s.WeekPlanSlotId == weekPlanSlotId && s.AbsentStaffId == absentStaffId);
		var before = await row.Select(s => (Guid?)s.SubstituteId).FirstOrDefaultAsync(cancellationToken);
		if (onlyIfEmpty && before is not null)
		{
			return (false, before);
		}

		await row.ExecuteDeleteAsync(cancellationToken);
		if (staffId is { } substituteId)
		{
			var cover = AddExtraTeacherCover(weekPlanSlotId, absentStaffId, substituteId);
			await db.SaveChangesAsync(cancellationToken);
			// The next booking in this request deletes the row in the database, behind EF's back.
			db.Entry(cover).State = EntityState.Detached;
		}

		return (true, before);
	}

	private WeekPlanSlotSubstitute AddExtraTeacherCover(Guid weekPlanSlotId, Guid absentStaffId, Guid substituteId)
	{
		var cover = new WeekPlanSlotSubstitute
		{
			TenantId = tenant.TenantId,
			WeekPlanSlotId = weekPlanSlotId,
			AbsentStaffId = absentStaffId,
			SubstituteId = substituteId,
		};
		db.WeekPlanSlotSubstitutes.Add(cover);
		return cover;
	}

	private static void SetSeat(WeekPlanSlot slot, SubstituteSeat seat, Guid? staffId)
	{
		if (seat == SubstituteSeat.Teacher)
		{
			slot.SubstituteTeacherId = staffId;
		}
		else
		{
			slot.SubstituteAideId = staffId;
		}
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
	/// Removes the vikarer from this week on for lektioner about to get a new time, saved by the caller.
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
	public async Task<IReadOnlyList<RemovedSubstituteDto>> ClearFromAsync(
		IReadOnlyCollection<Guid> schemaSlotIds, DateOnly from, CancellationToken cancellationToken)
	{
		var today = SchoolDayCalendar.Today();
		var firstDay = from.ToDateTime(TimeOnly.MinValue);
		var (isoYear, isoWeek) = (ISOWeek.GetYear(firstDay), ISOWeek.GetWeekOfYear(firstDay));
		var slots = await db.WeekPlanSlots
			.Include(s => s.WeekPlan)
			.Include(s => s.SchemaSlot)
			.Include(s => s.SubstituteTeacher)
			.Include(s => s.SubstituteAide)
			.Include(s => s.ExtraSubstitutes).ThenInclude(x => x.Substitute)
			.Where(s => schemaSlotIds.Contains(s.SchemaSlotId)
				&& (s.SubstituteTeacherId != null || s.SubstituteAideId != null || s.ExtraSubstitutes.Any()))
			.Where(s => s.WeekPlan.IsoYear > isoYear || (s.WeekPlan.IsoYear == isoYear && s.WeekPlan.IsoWeek >= isoWeek))
			.ToListAsync(cancellationToken);
		var removed = new List<RemovedSubstituteDto>();
		foreach (var slot in slots)
		{
			var date = DateOnly.FromDateTime(ISOWeek.ToDateTime(slot.WeekPlan.IsoYear, slot.WeekPlan.IsoWeek, slot.SchemaSlot.Weekday));
			if (date < from)
			{
				continue;
			}

			if (date >= today)
			{
				removed.AddRange(new[] { slot.SubstituteTeacher, slot.SubstituteAide }
					.Concat(slot.ExtraSubstitutes.Select(x => x.Substitute))
					.OfType<Staff>()
					.Select(s => new RemovedSubstituteDto(s.Name, date)));
			}

			SetSeat(slot, SubstituteSeat.Teacher, null);
			SetSeat(slot, SubstituteSeat.Aide, null);
			db.WeekPlanSlotSubstitutes.RemoveRange(slot.ExtraSubstitutes.ToList());
			slot.UpdatedAt = DateTimeOffset.UtcNow;
		}

		return removed.OrderBy(r => r.Date).ToList();
	}

	/// <summary>
	/// Keeps every vikar with the person they stand in for when the staff of these lektioner change, in past weeks too.
	/// The main lærer's and the pædagog's vikar are stored by seat, so they move along when someone changes seat. When
	/// someone new takes over a seat from one who leaves, that seat's vikar stays. Vikarer from today on for extra lærere
	/// who are no longer on the lektion are removed: there is nothing to cover, but they would still count as busy.
	/// Call it in the transaction that changes the lektioner, after saving them.
	/// </summary>
	/// <param name="before">Who was on each lektion before the change.</param>
	public async Task FollowStaffAsync(IReadOnlyDictionary<Guid, LessonSeats> before, CancellationToken cancellationToken)
	{
		var ids = before.Keys.ToList();
		await weekPlans.LockContentAsync(ids, cancellationToken);
		var slots = await db.WeekPlanSlots
			.Include(s => s.WeekPlan)
			.Where(s => ids.Contains(s.SchemaSlotId)
				&& (s.SubstituteTeacherId != null || s.SubstituteAideId != null || s.ExtraSubstitutes.Any()))
			.ToListAsync(cancellationToken);
		if (slots.Count == 0)
		{
			return;
		}

		var after = await db.SchemaSlots
			.AsNoTracking()
			.Where(s => ids.Contains(s.Id))
			.Select(s => new { s.Id, s.Weekday, s.TeacherId, s.AideId, Extra = s.ExtraTeachers.Select(t => t.StaffId).ToList() })
			.ToDictionaryAsync(s => s.Id, s => (s.Weekday, Seats: new LessonSeats(s.TeacherId, s.AideId, s.Extra.ToHashSet())), cancellationToken);
		var extraCovers = (await db.WeekPlanSlotSubstitutes
				.Where(s => ids.Contains(s.WeekPlanSlot.SchemaSlotId))
				.ToListAsync(cancellationToken))
			.ToLookup(s => s.WeekPlanSlotId);

		var today = SchoolDayCalendar.Today();
		foreach (var slot in slots)
		{
			var (weekday, now) = after[slot.SchemaSlotId];
			var covers = extraCovers[slot.Id].ToDictionary(c => c.AbsentStaffId, c => c.SubstituteId);
			MoveSeatCovers(slot, before[slot.SchemaSlotId], now, covers);

			var isPast = DateOnly.FromDateTime(ISOWeek.ToDateTime(slot.WeekPlan.IsoYear, slot.WeekPlan.IsoWeek, weekday)) < today;
			foreach (var cover in extraCovers[slot.Id])
			{
				if (covers.Remove(cover.AbsentStaffId, out var substituteId) && (isPast || now.ExtraTeacherIds.Contains(cover.AbsentStaffId)))
				{
					cover.SubstituteId = substituteId;
				}
				else
				{
					db.WeekPlanSlotSubstitutes.Remove(cover);
				}
			}

			foreach (var (absentStaffId, substituteId) in covers.Where(c => isPast || now.ExtraTeacherIds.Contains(c.Key)))
			{
				AddExtraTeacherCover(slot.Id, absentStaffId, substituteId);
			}
		}

		await db.SaveChangesAsync(cancellationToken);
	}

	/// <summary>
	/// Moves the vikarer of those who changed seat between the lærer's and pædagog's seats on <paramref name="slot"/>
	/// and <paramref name="extraCovers"/>, which is by the absent lærer.
	/// </summary>
	private static void MoveSeatCovers(WeekPlanSlot slot, LessonSeats before, LessonSeats now, Dictionary<Guid, Guid> extraCovers)
	{
		bool ChangedSeat(Guid? old, Guid? current) => old != current
			&& ((current is { } c && (before.Has(c) || extraCovers.ContainsKey(c))) || (old is { } o && now.Has(o)));
		var teacherChanged = ChangedSeat(before.TeacherId, now.TeacherId);
		var aideChanged = ChangedSeat(before.AideId, now.AideId);

		// Out of both seats first, so two who swap don't overwrite each other.
		if (teacherChanged && slot.SubstituteTeacherId is { } forTeacher)
		{
			extraCovers[before.TeacherId] = forTeacher;
			slot.SubstituteTeacherId = null;
		}

		if (aideChanged && before.AideId is { } oldAide && slot.SubstituteAideId is { } forAide)
		{
			extraCovers[oldAide] = forAide;
			slot.SubstituteAideId = null;
		}

		if (teacherChanged && extraCovers.Remove(now.TeacherId, out var newTeacherCover))
		{
			slot.SubstituteTeacherId = newTeacherCover;
		}

		if (aideChanged && now.AideId is { } newAide && extraCovers.Remove(newAide, out var newAideCover))
		{
			slot.SubstituteAideId = newAideCover;
		}
	}

	/// <summary>The vikarer on a lektion on a date, from <see cref="GetAssignmentsAsync"/>. Null when it has none.</summary>
	public static LessonCover? CoverOn(
		IReadOnlyDictionary<(int IsoYear, int IsoWeek, Guid SchemaSlotId), LessonCover> assignments, DateOnly date, Guid schemaSlotId)
	{
		var dateTime = date.ToDateTime(TimeOnly.MinValue);
		return assignments.GetValueOrDefault((ISOWeek.GetYear(dateTime), ISOWeek.GetWeekOfYear(dateTime), schemaSlotId));
	}

	/// <summary>Current vikar per (date, lektion) for the given ISO weeks — keyed by week plan.</summary>
	public async Task<Dictionary<(int IsoYear, int IsoWeek, Guid SchemaSlotId), LessonCover>> GetAssignmentsAsync(
		IReadOnlyCollection<Guid> schemaSlotIds, CancellationToken cancellationToken)
	{
		var rows = await db.WeekPlanSlots
			.AsNoTracking()
			.Where(s => schemaSlotIds.Contains(s.SchemaSlotId)
				&& (s.SubstituteTeacherId != null || s.SubstituteAideId != null || s.ExtraSubstitutes.Any()))
			.Select(s => new
			{
				s.WeekPlan.IsoYear,
				s.WeekPlan.IsoWeek,
				s.SchemaSlotId,
				Teacher = s.SubstituteTeacher != null ? new CoverPerson(s.SubstituteTeacher.Id, s.SubstituteTeacher.Name) : null,
				Aide = s.SubstituteAide != null ? new CoverPerson(s.SubstituteAide.Id, s.SubstituteAide.Name) : null,
				Extra = s.ExtraSubstitutes.Select(x => new { x.AbsentStaffId, Person = new CoverPerson(x.SubstituteId, x.Substitute.Name) }).ToList(),
			})
			.ToListAsync(cancellationToken);

		return rows.ToDictionary(
			r => (r.IsoYear, r.IsoWeek, r.SchemaSlotId),
			r => new LessonCover(r.Teacher, r.Aide, r.Extra.ToDictionary(x => x.AbsentStaffId, x => x.Person)));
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
		var rows = await db.WeekPlanSlots
			.AsNoTracking()
			.Where(IsCoveredBy(staffId.Value))
			.Where(s => s.WeekPlan.IsoYear >= minYear && s.WeekPlan.IsoYear <= maxYear)
			.Select(s => new
			{
				s.WeekPlan.IsoYear,
				s.WeekPlan.IsoWeek,
				s.SchemaSlot.Weekday,
				s.SchemaSlot.SchemaId,
				s.SchemaSlot.TimeSlot.StartTime,
				s.SchemaSlot.TimeSlot.EndTime,
				ClassName = s.WeekPlan.Class.Name,
				CourseName = s.OverrideCourse != null ? s.OverrideCourse.Name : s.SchemaSlot.Course.Name,
				RoomName = s.SchemaSlot.Room != null ? s.SchemaSlot.Room.Name : null,
				AbsentName = s.SubstituteTeacherId == staffId
					? s.SchemaSlot.Teacher.Name
					: s.SubstituteAideId == staffId
						? s.SchemaSlot.Aide != null ? s.SchemaSlot.Aide.Name : ""
						: s.ExtraSubstitutes.Where(x => x.SubstituteId == staffId).Select(x => x.AbsentStaff.Name).First(),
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
		var slots = await db.WeekPlanSlots
			.Include(s => s.WeekPlan)
			.Include(s => s.SchemaSlot).ThenInclude(ss => ss.TimeSlot)
			.Include(s => s.ExtraSubstitutes)
			.Where(IsCoveredBy(staffId))
			.Where(s => s.WeekPlan.IsoYear >= minYear && s.WeekPlan.IsoYear <= maxYear)
			.ToListAsync(cancellationToken);

		var released = 0;
		foreach (var slot in slots)
		{
			var date = DateOnly.FromDateTime(ISOWeek.ToDateTime(slot.WeekPlan.IsoYear, slot.WeekPlan.IsoWeek, slot.SchemaSlot.Weekday));
			if (date < from || date > to)
			{
				continue;
			}

			if (start is { } s && end is { } e
				&& !(slot.SchemaSlot.TimeSlot.StartTime < e && s < slot.SchemaSlot.TimeSlot.EndTime))
			{
				continue;
			}

			if (slot.SubstituteTeacherId == staffId)
			{
				slot.SubstituteTeacherId = null;
			}

			if (slot.SubstituteAideId == staffId)
			{
				slot.SubstituteAideId = null;
			}

			db.WeekPlanSlotSubstitutes.RemoveRange(slot.ExtraSubstitutes.Where(x => x.SubstituteId == staffId).ToList());
			slot.UpdatedAt = DateTimeOffset.UtcNow;
			released++;
		}

		if (released > 0)
		{
			await db.SaveChangesAsync(cancellationToken);
		}

		return released;
	}

	/// <summary>The lektioner, in any week, that the person covers as vikar.</summary>
	public static Expression<Func<WeekPlanSlot, bool>> IsCoveredBy(Guid staffId) =>
		s => s.SubstituteTeacherId == staffId || s.SubstituteAideId == staffId || s.ExtraSubstitutes.Any(x => x.SubstituteId == staffId);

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
				new LessonBooking(s.Id, s.TimeSlot.StartTime, s.TimeSlot.EndTime, s.TeacherId, s.AideId,
					s.ExtraTeachers.Select(t => t.StaffId).ToList(), s.Schema.Class.Name, s.Course.Name)))
			.ToListAsync(cancellationToken);

		var covering = await db.WeekPlanSlots
			.AsNoTracking()
			.Where(s => weekKeys.Contains(s.WeekPlan.IsoYear * 100 + s.WeekPlan.IsoWeek)
					 && weekdays.Contains(s.SchemaSlot.Weekday)
					 && (s.SubstituteTeacherId != null || s.SubstituteAideId != null || s.ExtraSubstitutes.Any()))
			.Select(s => new CoverBooking(
				s.WeekPlan.IsoYear * 100 + s.WeekPlan.IsoWeek, s.SchemaSlot.Weekday, s.SchemaSlot.SchemaId,
				new LessonBooking(
					s.SchemaSlotId, s.SchemaSlot.TimeSlot.StartTime, s.SchemaSlot.TimeSlot.EndTime,
					s.SubstituteTeacherId, s.SubstituteAideId, s.ExtraSubstitutes.Select(x => x.SubstituteId).ToList(),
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

	/// <summary>A lektion on the day: its own teachers and aide, or the vikarer covering it.</summary>
	private sealed record LessonBooking(
		Guid SchemaSlotId, TimeOnly StartTime, TimeOnly EndTime, Guid? TeacherId, Guid? AideId, List<Guid> ExtraStaffIds,
		string ClassName, string CourseName);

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
					foreach (var staffId in new[] { b.TeacherId, b.AideId }.OfType<Guid>().Concat(b.ExtraStaffIds))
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
