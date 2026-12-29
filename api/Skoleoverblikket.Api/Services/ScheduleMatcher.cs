using System.Globalization;
using System.Text.RegularExpressions;

namespace Skoleoverblikket.Api.Services;

/// <summary>
/// Matches names and times from an imported schedule to the school's own. Two equally good matches give no
/// match: a wrong lærer is harder to spot than a missing one.
/// </summary>
public static partial class ScheduleMatcher
{
	public sealed record Candidate(Guid Id, string Name);

	public sealed record Lesson(Guid Id, TimeOnly Start, TimeOnly End, string? Label);

	private static readonly TimeSpan StartTolerance = TimeSpan.FromMinutes(10);

	/// <summary>Fag or lokale: same name, then one name inside the other ("12" in "Lokale 12"), then one wrong letter.</summary>
	public static Guid? MatchName(string? name, IReadOnlyList<Candidate> candidates) =>
		FirstUnique(Normalize(name), candidates, IsSame, IsPartOf, IsTypoOf);

	/// <summary>
	/// Initials, full name or part of it. Mette Holm Jensen can be MHJ, MJ, MEJ or MEJE. No typos here:
	/// Line Madsen and Lise Madsen are two people.
	/// </summary>
	public static Guid? MatchTeacher(string? name, IReadOnlyList<Candidate> teachers) =>
		FirstUnique(Normalize(name), teachers, (known, wanted) => Initials(known).Contains(wanted), IsSame, IsPartOf);

	/// <summary>"3A", "3.a" and "3. klasse A" are the same klasse. No guessing beyond that: 3.a is not 3.b.</summary>
	public static Guid? MatchClass(string? name, IReadOnlyList<Candidate> classes) =>
		FirstUnique(Normalize(name), classes, (known, wanted) => ClassLetters(known) == ClassLetters(wanted));

	private static string ClassLetters(string normalizedName) =>
		string.Concat(normalizedName.Split(' ').Where(w => w is not "klasse" and not "kl"));

	/// <summary>The first rule that fits anyone decides, and only if it fits exactly one.</summary>
	private static Guid? FirstUnique(string wanted, IReadOnlyList<Candidate> candidates, params Func<string, string, bool>[] rules)
	{
		if (wanted.Length == 0)
		{
			return null;
		}

		foreach (var rule in rules)
		{
			var matches = candidates.Where(c => rule(Normalize(c.Name), wanted)).ToList();
			if (matches.Count > 0)
			{
				return matches.Count == 1 ? matches[0].Id : null;
			}
		}

		return null;
	}

	private static bool IsSame(string known, string wanted) => known == wanted;

	// Padded so only whole words count: "Lokale 1" is not part of "Lokale 12".
	private static bool IsPartOf(string known, string wanted) =>
		$" {known} ".Contains($" {wanted} ", StringComparison.Ordinal) || $" {wanted} ".Contains($" {known} ", StringComparison.Ordinal);

	/// <summary>
	/// The lessons a time covers. A double lesson covers two. Uses the time when the file has one, otherwise
	/// the lesson number. Empty when nothing fits, e.g. because the school's lesson times have changed.
	/// </summary>
	public static IReadOnlyList<Guid> MatchLessons(string? start, string? end, string? label, IReadOnlyList<Lesson> lessons)
	{
		if (ParseTime(start) is { } from)
		{
			if (ParseTime(end) is { } to && to > from)
			{
				return [.. lessons.Where(l => Overlap(l, from, to) * 2 >= l.End - l.Start).Select(l => l.Id)];
			}

			var nearest = lessons.MinBy(l => Gap(l.Start, from));
			return nearest is not null && Gap(nearest.Start, from) <= StartTolerance ? [nearest.Id] : [];
		}

		if (string.IsNullOrWhiteSpace(label))
		{
			return [];
		}

		var sameLabel = lessons.Where(l => Normalize(l.Label) == Normalize(label)).ToList();
		if (sameLabel.Count == 1)
		{
			return [sameLabel[0].Id];
		}

		if (LessonNumbers().Match(label) is not { Success: true } numbers)
		{
			return [];
		}

		var first = int.Parse(numbers.Groups[1].ValueSpan, CultureInfo.InvariantCulture);
		var last = numbers.Groups[3].Success ? int.Parse(numbers.Groups[3].ValueSpan, CultureInfo.InvariantCulture) : first;
		if (first < 1 || last < first || last > lessons.Count)
		{
			return [];
		}

		var isRange = numbers.Groups[2].Success;
		return [.. lessons.Where((_, i) => isRange ? i + 1 >= first && i + 1 <= last : i + 1 == first || i + 1 == last).Select(l => l.Id)];
	}

	private static TimeSpan Overlap(Lesson lesson, TimeOnly from, TimeOnly to)
	{
		var start = lesson.Start > from ? lesson.Start : from;
		var end = lesson.End < to ? lesson.End : to;
		return end > start ? end - start : TimeSpan.Zero;
	}

	// TimeOnly subtraction wraps around midnight, so take the later minus the earlier.
	private static TimeSpan Gap(TimeOnly a, TimeOnly b) => a > b ? a - b : b - a;

	private static TimeOnly? ParseTime(string? text) =>
		TimeOnly.TryParseExact(
			text?.Trim().Replace('.', ':'), ["HH:mm", "H:mm", "HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
			? time
			: null;

	private static string Normalize(string? text) =>
		string.Join(' ', NotLetterOrDigit().Split((text ?? "").ToLowerInvariant()).Where(w => w.Length > 0));

	// Numbers must be equal: Lokale 11 is not a typo of Lokale 12.
	private static bool IsTypoOf(string known, string wanted) =>
		Math.Min(known.Length, wanted.Length) >= 5 && Digits(known) == Digits(wanted) && Levenshtein(known, wanted) <= 1;

	private static string Digits(string text) => string.Concat(text.Where(char.IsDigit));

	private static int Levenshtein(string a, string b)
	{
		var previous = Enumerable.Range(0, b.Length + 1).ToArray();
		for (var i = 1; i <= a.Length; i++)
		{
			var current = new int[b.Length + 1];
			current[0] = i;
			for (var j = 1; j <= b.Length; j++)
			{
				var substitution = previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1);
				current[j] = Math.Min(Math.Min(previous[j] + 1, current[j - 1] + 1), substitution);
			}

			previous = current;
		}

		return previous[b.Length];
	}

	private static HashSet<string> Initials(string normalizedName)
	{
		var words = normalizedName.Split(' ');
		if (words.Length < 2)
		{
			return [];
		}

		var (first, last) = (words[0], words[^1]);
		return
		[
			string.Concat(words.Select(w => w[0])),
			$"{first[0]}{last[0]}",
			$"{first[..Math.Min(2, first.Length)]}{last[0]}",
			$"{first[..Math.Min(2, first.Length)]}{last[..Math.Min(2, last.Length)]}",
		];
	}

	[GeneratedRegex(@"[^\p{L}\p{N}]+")]
	private static partial Regex NotLetterOrDigit();

	// "3", "3.", "3. lektion", "1+2", "1. og 2. lektion". Only a dash, group 2, is a range: "1.-3."
	[GeneratedRegex(@"^\D*(\d{1,2})\b\.?\s*(?:(?:(-|–)|\+|&|/|og)\s*(\d{1,2})\b)?")]
	private static partial Regex LessonNumbers();
}
