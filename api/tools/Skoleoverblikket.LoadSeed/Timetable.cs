namespace Skoleoverblikket.LoadSeed;

/// <summary>
/// Places every class's weekly lessons without conflicts: no teacher, aide, room or class is in two places
/// at once, like a finished real schema. Greedy with a seeded random, so the same input gives the same week.
/// </summary>
internal sealed class Timetable(Random random, int teacherCount, int aideCount, int lessonsPerDay)
{
	public const int Days = 5;

	public sealed record ClassInput(int Index, Dictionary<string, int> Lessons, Guid Homeroom, bool WithAides);

	public sealed record Lesson(int Class, int Day, int Slot, string Subject, int Teacher, Guid Room, int? Aide);

	private readonly bool[,,] _teacherBusy = new bool[teacherCount, Days, lessonsPerDay];
	private readonly bool[,,] _aideBusy = new bool[Math.Max(aideCount, 1), Days, lessonsPerDay];
	private readonly int[] _teacherLoad = new int[teacherCount];
	private readonly int[] _aideLoad = new int[Math.Max(aideCount, 1)];
	private readonly Dictionary<Guid, bool[,]> _roomBusy = [];

	/// <summary>Which subjects each teacher can teach: one main subject and one or two more, weighted by demand.</summary>
	public static List<HashSet<string>> Competences(Random random, int teacherCount, Dictionary<string, int> demand)
	{
		var subjects = demand.Keys.Order().ToList();
		var total = demand.Values.Sum();
		string Weighted()
		{
			var roll = random.Next(total);
			foreach (var subject in subjects)
			{
				roll -= demand[subject];
				if (roll < 0)
				{
					return subject;
				}
			}

			return subjects[^1];
		}

		var competences = Enumerable.Range(0, teacherCount).Select(_ => new HashSet<string> { Weighted() }).ToList();
		foreach (var set in competences)
		{
			for (var extra = random.Next(1, 3); extra > 0; extra--)
			{
				set.Add(Weighted());
			}
		}

		// Enough teachers for each subject that nobody needs more than ~20 lessons in it.
		foreach (var subject in subjects)
		{
			var needed = Math.Min(teacherCount, Math.Max(1, (int)Math.Ceiling(demand[subject] / 20.0)));
			while (competences.Count(c => c.Contains(subject)) < needed)
			{
				competences[random.Next(teacherCount)].Add(subject);
			}
		}

		return competences;
	}

	public List<Lesson> Place(IReadOnlyList<ClassInput> classes, List<HashSet<string>> competences, Dictionary<string, List<Guid>> subjectRooms)
	{
		var lessons = new List<Lesson>();
		foreach (var klass in classes)
		{
			lessons.AddRange(PlaceClass(klass, competences, subjectRooms));
		}

		return lessons;
	}

	private List<Lesson> PlaceClass(ClassInput klass, List<HashSet<string>> competences, Dictionary<string, List<Guid>> subjectRooms)
	{
		var total = klass.Lessons.Values.Sum();
		var free = new bool[Days, lessonsPerDay];
		for (var day = 0; day < Days; day++)
		{
			var length = Math.Min(lessonsPerDay, total / Days + (day < total % Days ? 1 : 0));
			for (var slot = 0; slot < length; slot++)
			{
				free[day, slot] = true;
			}
		}

		// One teacher per subject in this class: a qualified one with the lightest load.
		var teacherFor = klass.Lessons.Keys.ToDictionary(s => s, s => LightestTeacher(competences, s));

		var blocks = klass.Lessons
			.SelectMany(l => Blocks(l.Key, l.Value))
			.OrderByDescending(b => b.Size)
			.ThenBy(_ => random.Next())
			.ToList();

		var perDay = new Dictionary<(string, int), int>();
		var placed = new List<Lesson>();
		foreach (var (subject, size) in blocks)
		{
			var spot = FindSpot(free, subject, size, teacherFor[subject], perDay)
				?? competences.Select((c, i) => (c, i)).Where(t => t.c.Contains(subject)).OrderBy(t => _teacherLoad[t.i])
					.Select(t => FindSpot(free, subject, size, t.i, perDay)).FirstOrDefault(s => s is not null)
				?? Enumerable.Range(0, teacherCount).OrderBy(i => _teacherLoad[i])
					.Select(i => FindSpot(free, subject, size, i, perDay)).FirstOrDefault(s => s is not null);

			if (spot is null && size == 2)
			{
				// No aligned pair left: two single lessons instead.
				for (var i = 0; i < 2; i++)
				{
					var single = Enumerable.Range(0, teacherCount).OrderBy(t => t == teacherFor[subject] ? -1 : _teacherLoad[t])
						.Select(t => FindSpot(free, subject, 1, t, perDay)).FirstOrDefault(s => s is not null);
					if (single is { } one)
					{
						placed.Add(Book(klass, free, subject, one.Day, one.Slot, 1, one.Teacher, subjectRooms, perDay)[0]);
					}
				}

				continue;
			}

			if (spot is { } found)
			{
				placed.AddRange(Book(klass, free, subject, found.Day, found.Slot, size, found.Teacher, subjectRooms, perDay));
			}
		}

		return placed;
	}

	private static IEnumerable<(string Subject, int Size)> Blocks(string subject, int lessons)
	{
		var doubles = Content.DoubleLessonSubjects.Contains(subject) ? lessons / 2 : 0;
		for (var i = 0; i < doubles; i++)
		{
			yield return (subject, 2);
		}

		for (var i = 0; i < lessons - doubles * 2; i++)
		{
			yield return (subject, 1);
		}
	}

	private int LightestTeacher(List<HashSet<string>> competences, string subject) =>
		Enumerable.Range(0, teacherCount)
			.Where(i => competences[i].Contains(subject))
			.OrderBy(i => _teacherLoad[i] + random.Next(3))
			.DefaultIfEmpty(0)
			.First();

	private (int Day, int Slot, int Teacher)? FindSpot(bool[,] free, string subject, int size, int teacher, Dictionary<(string, int), int> perDay)
	{
		(int Day, int Slot, int Teacher)? best = null;
		var bestScore = int.MaxValue;
		for (var day = 0; day < Days; day++)
		{
			for (var slot = 0; slot + size <= lessonsPerDay; slot += size)
			{
				var ok = true;
				for (var i = 0; i < size && ok; i++)
				{
					ok = free[day, slot + i] && !_teacherBusy[teacher, day, slot + i];
				}

				if (!ok)
				{
					continue;
				}

				// Spread a subject over the week.
				var score = perDay.GetValueOrDefault((subject, day)) * 10 + random.Next(4);
				if (score < bestScore)
				{
					bestScore = score;
					best = (day, slot, teacher);
				}
			}
		}

		return best;
	}

	private List<Lesson> Book(
		ClassInput klass, bool[,] free, string subject, int day, int slot, int size, int teacher,
		Dictionary<string, List<Guid>> subjectRooms, Dictionary<(string, int), int> perDay)
	{
		var room = subjectRooms.TryGetValue(subject, out var rooms)
			? rooms.FirstOrDefault(r => RoomFree(r, day, slot, size), klass.Homeroom)
			: klass.Homeroom;

		int? aide = null;
		if (klass.WithAides && aideCount > 0 && random.Next(2) == 0)
		{
			aide = Enumerable.Range(0, aideCount)
				.Where(a => Enumerable.Range(slot, size).All(s => !_aideBusy[a, day, s]))
				.OrderBy(a => _aideLoad[a])
				.Cast<int?>()
				.FirstOrDefault();
		}

		var booked = new List<Lesson>();
		for (var s = slot; s < slot + size; s++)
		{
			free[day, s] = false;
			_teacherBusy[teacher, day, s] = true;
			_teacherLoad[teacher]++;
			RoomGrid(room)[day, s] = true;
			if (aide is { } a)
			{
				_aideBusy[a, day, s] = true;
				_aideLoad[a]++;
			}

			booked.Add(new Lesson(klass.Index, day, s, subject, teacher, room, aide));
		}

		perDay[(subject, day)] = perDay.GetValueOrDefault((subject, day)) + 1;
		return booked;
	}

	private bool RoomFree(Guid room, int day, int slot, int size) =>
		Enumerable.Range(slot, size).All(s => !RoomGrid(room)[day, s]);

	private bool[,] RoomGrid(Guid room) =>
		_roomBusy.TryGetValue(room, out var grid) ? grid : _roomBusy[room] = new bool[Days, lessonsPerDay];
}
