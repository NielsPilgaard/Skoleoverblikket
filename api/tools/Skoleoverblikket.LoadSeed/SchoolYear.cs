using System.Globalization;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Services;

namespace Skoleoverblikket.LoadSeed;

/// <summary>The current Danish school year: first and last day, the usual holidays and the school days left.</summary>
internal sealed class SchoolYear
{
	private static readonly TimeZoneInfo Danish = TimeZoneInfo.FindSystemTimeZoneById("Europe/Copenhagen");

	public int StartYear { get; }
	public DateOnly FirstDay { get; }
	public DateOnly LastDay { get; }
	public List<(CalendarEntryType Type, string Title, DateOnly Start, DateOnly End)> Entries { get; } = [];
	public List<DateOnly> SchoolDays { get; }

	public SchoolYear(DateOnly today)
	{
		StartYear = SchoolDayCalendar.SchoolYearStart(today);
		var next = StartYear + 1;
		FirstDay = Monday(StartYear, 33);
		LastDay = new DateOnly(next, 6, 26);
		while (LastDay.DayOfWeek != DayOfWeek.Friday)
		{
			LastDay = LastDay.AddDays(-1);
		}

		var easter = EasterSunday(next);
		var autumn = Monday(StartYear, 42);
		var winter = Monday(next, 7);
		Ferie("Efterårsferie", autumn, autumn.AddDays(6));
		Ferie("Juleferie", new DateOnly(StartYear, 12, 21), new DateOnly(next, 1, 1));
		Ferie("Vinterferie", winter, winter.AddDays(6));
		Ferie("Påskeferie", easter.AddDays(-6), easter.AddDays(1));
		Ferie("Kristi himmelfart", easter.AddDays(39), easter.AddDays(40));
		Ferie("2. pinsedag", easter.AddDays(50), easter.AddDays(50));
		Ferie("Grundlovsdag", new DateOnly(next, 6, 5), new DateOnly(next, 6, 5));
		Ferie("Sommerferie", LastDay.AddDays(1), Monday(next, 33).AddDays(-1));

		SchoolDays = [.. Enumerable.Range(0, LastDay.DayNumber - FirstDay.DayNumber + 1)
			.Select(FirstDay.AddDays)
			.Where(d => d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
			.Where(d => !Entries.Any(e => e.Type == CalendarEntryType.Ferie && e.Start <= d && d <= e.End))];

		Event("Skolefoto", FirstDay.AddDays(28));
		Event("Motionsdag", autumn.AddDays(-3));
		Event("Juleafslutning i kirken", SchoolDays.Last(d => d < new DateOnly(StartYear, 12, 21)));
		Event("Fastelavn", winter.AddDays(-3));
		Event("Forårskoncert", easter.AddDays(-12));
		Event("Sidste skoledag", LastDay);
	}

	public static DateTimeOffset At(DateOnly date, TimeOnly time)
	{
		var local = date.ToDateTime(time);
		return new DateTimeOffset(local, Danish.GetUtcOffset(local)).ToUniversalTime(); // Npgsql stores timestamptz as UTC only.
	}

	private void Ferie(string title, DateOnly start, DateOnly end) => Entries.Add((CalendarEntryType.Ferie, title, start, end));

	private void Event(string title, DateOnly day) => Entries.Add((CalendarEntryType.Begivenhed, title, day, day));

	private static DateOnly Monday(int year, int isoWeek) => DateOnly.FromDateTime(ISOWeek.ToDateTime(year, isoWeek, DayOfWeek.Monday));

	/// <summary>Gregorian Easter Sunday (Anonymous Gregorian algorithm).</summary>
	private static DateOnly EasterSunday(int year)
	{
		var a = year % 19;
		var b = year / 100;
		var c = year % 100;
		var d = b / 4;
		var e = b % 4;
		var f = (b + 8) / 25;
		var g = (b - f + 1) / 3;
		var h = (19 * a + b - d - g + 15) % 30;
		var i = c / 4;
		var k = c % 4;
		var l = (32 + 2 * e + 2 * i - h - k) % 7;
		var m = (a + 11 * h + 22 * l) / 451;
		var month = (h + l - 7 * m + 114) / 31;
		var day = (h + l - 7 * m + 114) % 31 + 1;
		return new DateOnly(year, month, day);
	}
}
