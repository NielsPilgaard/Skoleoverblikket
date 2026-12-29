using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Skoleoverblikket.Api.Services;

/// <summary>A klasse, fag, medarbejder or lokale in the file. The name is the short name when the file has no other.</summary>
public sealed record ScheduleItem(
	[Required, StringLength(200, MinimumLength = 1)] string Key,
	[Required, StringLength(200, MinimumLength = 1)] string Name,
	[StringLength(200)] string? Email);

/// <summary>One line of the timetable. A lektion with two klasser or two lærere is on two lines with the same lesson key.</summary>
/// <param name="LessonKey">Which lektion it is in the skemaprogram, the same from one export to the next.</param>
public sealed record ScheduleRow(
	[StringLength(ScheduleRow.MaxLessonKeyLength)] string? LessonKey,
	[Required, StringLength(200, MinimumLength = 1)] string ClassKey,
	[StringLength(200)] string? TeacherKey,
	[StringLength(200)] string? CourseKey,
	[StringLength(200)] string? RoomKey,
	[EnumDataType(typeof(DayOfWeek))] DayOfWeek Weekday,
	[Range(0, 99)] int Period)
{
	public const int MaxLessonKeyLength = 100;
}

/// <summary>A whole school's skema, whatever program it comes from. Only what the lektioner use is listed.</summary>
/// <param name="SkippedRows">Lines without a klasse or a time, such as meetings and lektioner not placed yet.</param>
public sealed record ImportedSchedule(
	[Required, MaxLength(500)] IReadOnlyList<ScheduleItem> Classes,
	[Required, MaxLength(2000)] IReadOnlyList<ScheduleItem> Courses,
	[Required, MaxLength(2000)] IReadOnlyList<ScheduleItem> Teachers,
	[Required, MaxLength(2000)] IReadOnlyList<ScheduleItem> Rooms,
	[Required, MinLength(1), MaxLength(UntisReader.MaxRows)] IReadOnlyList<ScheduleRow> Lessons,
	int SkippedRows);

/// <summary>
/// Reads the text files gp-Untis exports ("DIF"). GPU001 is the timetable: lesson number, klasse, lærer, fag, lokale,
/// day and period. GPU003–GPU006 give the names behind the short names and are optional. No file has clock times.
/// Field order: https://webhelp.untis.com/HTML/WebHelp/uk/untis/hid_export.htm
/// </summary>
public static partial class UntisReader
{
	/// <summary>A school of 800 students has about 2,000.</summary>
	public const int MaxRows = 20_000;

	public enum Status { Ok, StudentFile, NoTimetable, UnknownFormat, Unreadable, TooLarge }

	private const int Timetable = 1;

	/// <summary>Students, their course choices and their exams.</summary>
	private static readonly int[] StudentFiles = [10, 15, 17];

	public static (Status Status, ImportedSchedule? Schedule) Read(IReadOnlyList<(string Name, Stream Content)> files)
	{
		// Before anything is read: a school that exports everything has these too.
		if (files.Any(f => StudentFiles.Contains(FileNumber(f.Name) ?? 0)))
		{
			return (Status.StudentFile, null);
		}

		var tables = new Dictionary<int, List<string[]>>();
		foreach (var (name, content) in files)
		{
			// A file the school has renamed is the timetable or nothing: only that one can be told by its content.
			var number = FileNumber(name) ?? Timetable;
			if (number is not (Timetable or >= 3 and <= 6))
			{
				continue;
			}

			List<string[]> rows;
			try
			{
				rows = Split(ScheduleFileReader.ReadCsv(content));
			}
			catch (InvalidDataException)
			{
				return (Status.Unreadable, null);
			}

			if (number == Timetable && !rows.Any(r => TimeOf(r) is not null))
			{
				return (Status.UnknownFormat, null);
			}

			if (!tables.TryAdd(number, rows))
			{
				tables[number].AddRange(rows);
			}
		}

		if (!tables.TryGetValue(Timetable, out var timetable))
		{
			return (Status.NoTimetable, null);
		}

		var lessons = timetable
			.Where(r => TimeOf(r) is not null && Field(r, 2) is not null)
			.Select(r => new ScheduleRow(
				Field(r, 1) is { } number and not "0" ? $"untis:{number}" : null,
				Field(r, 2)!, Field(r, 3), Field(r, 4), Field(r, 5), TimeOf(r)!.Value.Weekday, TimeOf(r)!.Value.Period))
			.Distinct()
			.ToList();
		if (lessons.Count > MaxRows)
		{
			return (Status.TooLarge, null);
		}

		// A lesson number that long is something else. Cut short, two could become the same lektion.
		return lessons.Count == 0 || lessons.Exists(l => l.LessonKey?.Length > ScheduleRow.MaxLessonKeyLength)
			? (Status.UnknownFormat, null)
			: (Status.Ok, new ImportedSchedule(
				WithOwnNames(Items(lessons.Select(l => l.ClassKey), tables.GetValueOrDefault(3), NameField)),
				Items(lessons.Select(l => l.CourseKey), tables.GetValueOrDefault(6), NameField),
				Items(lessons.Select(l => l.TeacherKey), tables.GetValueOrDefault(4), TeacherName, r => Field(r, 33)),
				WithOwnNames(Items(lessons.Select(l => l.RoomKey), tables.GetValueOrDefault(5), NameField)),
				lessons,
				timetable.Count(r => TimeOf(r) is null || Field(r, 2) is null)));
	}

	private static List<ScheduleItem> Items(
		IEnumerable<string?> used, List<string[]>? table, Func<string[], string?> name, Func<string[], string?>? email = null)
	{
		var rows = (table ?? []).Where(r => Field(r, 1) is not null).DistinctBy(r => Field(r, 1)).ToDictionary(r => Field(r, 1)!);
		return [.. used
			.OfType<string>()
			.Distinct()
			.Select(key => rows.TryGetValue(key, out var row)
				? new ScheduleItem(key, name(row) ?? key, email?.Invoke(row))
				: new ScheduleItem(key, key, null))];
	}

	/// <summary>
	/// Two klasser called "2. klasse", or two lokaler called "Klasselokale", are told apart by their short names.
	/// Otherwise they would become one.
	/// </summary>
	private static List<ScheduleItem> WithOwnNames(List<ScheduleItem> items)
	{
		var shared = items.CountBy(i => i.Name).Where(n => n.Value > 1).Select(n => n.Key).ToHashSet();
		return items.ConvertAll(i => shared.Contains(i.Name) ? i with { Name = i.Key } : i);
	}

	private static string? NameField(string[] row) => Field(row, 2);

	/// <summary>"Full Name" is often only the last name, with the first name in its own field.</summary>
	private static string? TeacherName(string[] row) =>
		(Field(row, 29), Field(row, 2)) switch
		{
			(null, var full) => full,
			(var first, null) => first,
			// Whole words: "Hansen" doesn't have the first name of Hans Hansen.
			var (first, full) => Words(first).Except(Words(full), StringComparer.OrdinalIgnoreCase).Any() ? $"{first} {full}" : full,
		};

	private static string[] Words(string name) => name.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);

	private static (DayOfWeek Weekday, int Period)? TimeOf(string[] row) =>
		int.TryParse(Field(row, 6), NumberStyles.None, CultureInfo.InvariantCulture, out var day) && day is >= 1 and <= 7
		&& int.TryParse(Field(row, 7), NumberStyles.None, CultureInfo.InvariantCulture, out var period) && period <= 99
			? ((DayOfWeek)(day % 7), period)
			: null;

	/// <summary>Numbered from 1, as in the Untis manual. "?" and "?-1" are how Untis writes a lærer not chosen yet.</summary>
	private static string? Field(string[] row, int number) =>
		row.Length >= number && row[number - 1].Trim() is { Length: > 0 and <= 200 } value && value[0] != '?' ? value : null;

	private static int? FileNumber(string fileName) =>
		GpuNumber().Match(fileName) is { Success: true } match ? int.Parse(match.Groups[1].ValueSpan, CultureInfo.InvariantCulture) : null;

	/// <summary>The separator and the quotes can be chosen in Untis: comma, semicolon or tab, and " or '.</summary>
	private static List<string[]> Split(string text)
	{
		var firstLine = text.Split('\n').FirstOrDefault(l => l.Trim().Length > 0) ?? "";
		var separator = new[] { ',', ';', '\t' }.MaxBy(c => firstLine.Count(x => x == c));
		var quote = firstLine.Contains('"') || !firstLine.Contains($"{separator}'") ? '"' : '\'';

		var rows = new List<string[]>();
		var row = new List<string>();
		var field = new StringBuilder();
		var quoted = false;

		void EndRow()
		{
			row.Add(field.ToString());
			field.Clear();
			if (row.Any(f => f.Trim().Length > 0))
			{
				rows.Add([.. row]);
			}

			row.Clear();
		}

		for (var i = 0; i < text.Length; i++)
		{
			var c = text[i];
			if (c == quote && quoted && i + 1 < text.Length && text[i + 1] == quote)
			{
				// Written twice, it is part of the text.
				field.Append(c);
				i++;
			}
			// A field starts with the quote, so 5" in a room's name is only a sign.
			else if (c == quote && (quoted || field.Length == 0))
			{
				quoted = !quoted;
			}
			else if (c == separator && !quoted)
			{
				row.Add(field.ToString());
				field.Clear();
			}
			else if (c == '\n' && !quoted)
			{
				EndRow();
			}
			else if (c != '\r')
			{
				field.Append(c);
			}
		}

		EndRow();
		return rows;
	}

	[GeneratedRegex(@"GPU(\d{3})", RegexOptions.IgnoreCase)]
	private static partial Regex GpuNumber();
}
