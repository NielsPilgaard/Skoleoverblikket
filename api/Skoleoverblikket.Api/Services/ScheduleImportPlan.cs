using Skoleoverblikket.Api.Models;

namespace Skoleoverblikket.Api.Services;

/// <summary>Why a lektion in the file isn't in the skema after an import.</summary>
public enum LeftOutReason
{
	NoCourse,
	NoTeacher,
	Weekend,

	/// <summary>The klasse's own lektionsstruktur has nothing at that time.</summary>
	NoTime,

	/// <summary>The klasse has another lektion at the same time, and a skema holds one.</summary>
	Parallel,
}

/// <summary>
/// Works out one klasse's lektioner from the lines of a file, and which of them it already has.
/// No database and nothing saved: <see cref="ScheduleImportService"/> loads and writes.
/// </summary>
public static class ScheduleImportPlan
{
	public sealed record Person(Guid Id, string Name, StaffRole Role);

	/// <summary>A line of the file with its names looked up. Null is a name the file doesn't have, or one left out.</summary>
	public sealed record Row(ScheduleRow Source, Guid? CourseId, Person? Teacher, Guid? RoomId, Guid? TimeSlotId);

	public sealed record Existing(
		Guid Id, DayOfWeek Weekday, Guid TimeSlotId, Guid CourseId, Guid? RoomId, string? ExternalKey, IReadOnlyList<Person> Staff);

	/// <param name="Current">The lektion the klasse already has, null for a new one.</param>
	/// <param name="Period">The lesson number in the file, to find the same lektion in other klasser.</param>
	public sealed record Planned(SchemaImportLesson Lesson, Existing? Current, int Period)
	{
		public bool IsMoved => Current is not null && (Current.Weekday, Current.TimeSlotId) != (Lesson.Weekday, Lesson.TimeSlotId);

		public bool IsChanged => IsMoved || (Current is not null
			&& ((Current.CourseId, Current.RoomId) != (Lesson.CourseId, Lesson.RoomId)
				|| !Current.Staff.Select(p => p.Id).ToHashSet().SetEquals(Lesson.StaffIds)));

		/// <summary>Those on the lektion today who are no longer on it afterwards.</summary>
		public IEnumerable<Person> Leavers => Current?.Staff.Where(p => !Lesson.StaffIds.Contains(p.Id)) ?? [];
	}

	public sealed record Result(
		IReadOnlyList<Planned> Lessons, IReadOnlyList<Existing> Removed, IReadOnlyList<(Row Row, LeftOutReason Reason)> LeftOut);

	/// <param name="Roles">The roles of those the file puts on it.</param>
	private sealed record FileLesson(SchemaImportLesson Lesson, int Period, IReadOnlySet<StaffRole> Roles);

	public static Result Create(IReadOnlyList<Row> rows, IReadOnlyList<Existing> existing)
	{
		var leftOut = new List<(Row Row, LeftOutReason Reason)>();
		var usable = new List<Row>();
		foreach (var row in rows)
		{
			LeftOutReason? reason = row.Source.Weekday is DayOfWeek.Saturday or DayOfWeek.Sunday ? LeftOutReason.Weekend
				: row.CourseId is null ? LeftOutReason.NoCourse
				: row.TimeSlotId is null ? LeftOutReason.NoTime
				: null;
			if (reason is { } known)
			{
				leftOut.Add((row, known));
			}
			else
			{
				usable.Add(row);
			}
		}

		var existingByCell = existing.GroupBy(e => (e.Weekday, e.TimeSlotId)).ToDictionary(g => g.Key, g => g.First());
		var lessons = new List<FileLesson>();
		foreach (var cell in usable.GroupBy(r => (r.Source.Weekday, TimeSlotId: r.TimeSlotId!.Value)))
		{
			var candidates = new List<(SchemaImportLesson Lesson, List<Row> Rows)>();
			foreach (var sameLesson in cell.GroupBy(r => (r.Source.LessonKey, r.CourseId)).Select(g => g.ToList()))
			{
				// The first is the one shown first, which is a lærer when there is one.
				var staffIds = sameLesson.Select(r => r.Teacher).OfType<Person>()
					.OrderBy(p => p.Role == StaffRole.Aide)
					.Select(p => p.Id)
					.Distinct()
					.ToList();
				if (staffIds.Count == 0)
				{
					leftOut.Add((sameLesson[0], LeftOutReason.NoTeacher));
					continue;
				}

				candidates.Add((new SchemaImportLesson(
					null, cell.Key.Weekday, cell.Key.TimeSlotId, sameLesson[0].CourseId!.Value,
					sameLesson.Select(r => r.RoomId).FirstOrDefault(id => id is not null), sameLesson[0].Source.LessonKey,
					staffIds), sameLesson));
			}

			if (candidates.Count == 0)
			{
				continue;
			}

			// The one already in the skema stays, so importing the same file again changes nothing.
			var currentKey = existingByCell.GetValueOrDefault(cell.Key)?.ExternalKey;
			var chosen = Math.Max(0, candidates.FindIndex(c => currentKey is not null && c.Lesson.ExternalKey == currentKey));
			lessons.Add(new FileLesson(
				candidates[chosen].Lesson, candidates[chosen].Rows[0].Source.Period,
				candidates[chosen].Rows.Select(r => r.Teacher).OfType<Person>().Select(p => p.Role).ToHashSet()));
			leftOut.AddRange(candidates.Where((_, i) => i != chosen).Select(c => (c.Rows[0], LeftOutReason.Parallel)));
		}

		var (planned, removed) = Match(lessons, existing);
		return new Result(planned, removed, leftOut);
	}

	/// <summary>
	/// Finds the lektion each one already is, best evidence first: same lesson in the same cell, the same lesson at
	/// another time, then same fag in the same cell (a skema built by hand, or a new school year's lesson numbers).
	/// In that order, two lektioner of the same fag that swap times each keep their own ugeplan.
	/// </summary>
	private static (List<Planned> Planned, List<Existing> Removed) Match(
		List<FileLesson> lessons, IReadOnlyList<Existing> existing)
	{
		var free = existing.OrderBy(e => e.Weekday).ToList();
		var matches = new Existing?[lessons.Count];
		foreach (var isSame in new Func<SchemaImportLesson, Existing, bool>[]
		{
			(l, e) => IsSameCell(l, e) && l.ExternalKey is not null && l.ExternalKey == e.ExternalKey,
			(l, e) => l.CourseId == e.CourseId && l.ExternalKey is not null && l.ExternalKey == e.ExternalKey,
			(l, e) => IsSameCell(l, e) && l.CourseId == e.CourseId,
		})
		{
			for (var i = 0; i < lessons.Count; i++)
			{
				if (matches[i] is null && free.Find(e => isSame(lessons[i].Lesson, e)) is { } match)
				{
					matches[i] = match;
					free.Remove(match);
				}
			}
		}

		return ([.. lessons.Select((l, i) => new Planned(Keep(l, matches[i]), matches[i], l.Period))], free);
	}

	/// <summary>
	/// A file without a lokale or pædagog says nothing about them, so what was added here stays. Like the other
	/// imports: an empty cell never clears a field. It does say who the lærere are, so one it no longer has goes away,
	/// and so does a pædagog when it names another one.
	/// </summary>
	private static SchemaImportLesson Keep(FileLesson fromFile, Existing? current)
	{
		var lesson = fromFile.Lesson;
		if (current is null)
		{
			return lesson;
		}

		var added = current.Staff.Where(p => p.Role != StaffRole.Teacher && !fromFile.Roles.Contains(p.Role)).Select(p => p.Id);
		var staffIds = lesson.StaffIds.Concat(added).Distinct().ToList();
		var currentIds = current.Staff.Select(p => p.Id).ToList();
		return lesson with
		{
			ExistingSlotId = current.Id,
			RoomId = lesson.RoomId ?? current.RoomId,
			// The same people keep the order they were given here.
			StaffIds = staffIds.ToHashSet().SetEquals(currentIds) ? currentIds : staffIds,
		};
	}

	private static bool IsSameCell(SchemaImportLesson lesson, Existing existing) =>
		(lesson.Weekday, lesson.TimeSlotId) == (existing.Weekday, existing.TimeSlotId);
}
