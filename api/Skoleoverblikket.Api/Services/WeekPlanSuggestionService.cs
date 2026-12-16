using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Llm;

namespace Skoleoverblikket.Api.Services;

/// <summary>
/// "Foreslå indhold" in the ugeplan: drafts one lesson's Beskrivelse and Lektier from the klasse's latest lessons
/// in the same fag, with names removed. Saves nothing but the cost of the call; the draft is the teacher's to edit.
/// </summary>
public sealed partial class WeekPlanSuggestionService(AppDbContext db, LlmClient llm)
{
	public const string Feature = "WeekPlanSuggestion";
	public const int DailyLimitPerUser = 30;

	private const int MaxLessons = 12;
	private const int MaxWeeksBack = 6;
	private const int MinLessonsForHistory = 2;

	/// <summary>Per field in the history. Keeps a long Beskrivelse from crowding out the rest, and the cost down.</summary>
	private const int MaxFieldChars = 1500;

	private const int MaxOutputChars = 8000;

	public enum Status { Ok, NotFound, NotConfigured, Disabled, DailyLimit, BudgetExceeded, FreeBudgetExceeded, Failed }

	public sealed record PreviousSuggestion(
		[StringLength(8000)] string? Description,
		[StringLength(8000)] string? Lektier);

	public sealed record SuggestRequest(
		int IsoYear,
		int IsoWeek,
		Guid SchemaSlotId,
		[StringLength(8000)] string? CurrentDescription,
		[StringLength(8000)] string? CurrentLektier,
		PreviousSuggestion? PreviousSuggestion);

	/// <summary>A field is null when the teacher already filled it, so it was left alone.</summary>
	public sealed record SuggestionResponse(string? Description, string? Lektier, bool LimitedHistory);

	/// <summary>What the model answers. Danish keys, as in the instructions.</summary>
	private sealed record Answer(string? Beskrivelse, string? Lektier);

	private enum FillMode { Both, LektierOnly, DescriptionOnly }

	private sealed record Lesson(DateOnly Date, TimeOnly Start, string? Description, string? Lektier);

	private static readonly string[] WeekdayNames = ["søndag", "mandag", "tirsdag", "onsdag", "torsdag", "fredag", "lørdag"];

	/// <summary>Whether the button shows: the model is set up and the school allows AI.</summary>
	public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) => llm.IsAllowedAsync(cancellationToken);

	public async Task<(Status Status, SuggestionResponse? Suggestion)> SuggestAsync(
		Guid classId, SuggestRequest request, string userId, CancellationToken cancellationToken)
	{
		if (!llm.IsConfigured)
		{
			return (Status.NotConfigured, null);
		}

		var klass = await db.Classes.AsNoTracking().Where(c => c.Id == classId)
			.Select(c => new { c.GradeLevel }).SingleOrDefaultAsync(cancellationToken);
		var slot = await db.SchemaSlots.AsNoTracking()
			.Where(s => s.Id == request.SchemaSlotId && s.Schema.ClassId == classId)
			.Select(s => new { s.Weekday, s.CourseId, s.TimeSlot.StartTime })
			.SingleOrDefaultAsync(cancellationToken);
		if (klass is null || slot is null)
		{
			return (Status.NotFound, null);
		}

		// The fag this week: a swapped fag counts, as in the week view.
		var courseId = await db.WeekPlanSlots.AsNoTracking()
			.Where(s => s.SchemaSlotId == request.SchemaSlotId && s.WeekPlan.ClassId == classId
				&& s.WeekPlan.IsoYear == request.IsoYear && s.WeekPlan.IsoWeek == request.IsoWeek)
			.Select(s => s.OverrideCourseId).SingleOrDefaultAsync(cancellationToken) ?? slot.CourseId;
		var courseName = await db.Courses.Where(c => c.Id == courseId).Select(c => c.Name).SingleAsync(cancellationToken);

		var targetDate = DateOnly.FromDateTime(ISOWeek.ToDateTime(request.IsoYear, request.IsoWeek, slot.Weekday));
		var history = await HistoryAsync(classId, courseId, targetDate, slot.StartTime, cancellationToken);
		var notes = await WeekNotesAsync(classId, history.Select(l => l.Date).Append(targetDate), cancellationToken);

		if (await llm.CallsTodayAsync(Feature, userId, cancellationToken) >= DailyLimitPerUser)
		{
			return (Status.DailyLimit, null);
		}

		var mode = (Blank(request.CurrentDescription), Blank(request.CurrentLektier)) switch
		{
			(false, true) => FillMode.LektierOnly,
			(true, false) => FillMode.DescriptionOnly,
			_ => FillMode.Both,
		};

		var redact = await RedactorAsync(classId, cancellationToken);
		// Each field is redacted whole before it's cut, so a name across the cut can't leave its last name behind.
		var input = redact(Input(text => redact(text).Value, history, notes, targetDate, mode, request));
		// A course can be named after a pupil, e.g. a support course.
		var instructions = Instructions(redact(courseName).Value, klass.GradeLevel, targetDate, mode, request.PreviousSuggestion is not null);
		// A new suggestion for the same input should differ from the last.
		var temperature = request.PreviousSuggestion is null ? 0.3f : 0.9f;

		var answer = await llm.CompleteAsync<Answer>(Feature, instructions, input, userId, temperature, cancellationToken);
		if (answer.Status != LlmStatus.Ok)
		{
			return (answer.Status switch
			{
				LlmStatus.Disabled => Status.Disabled,
				LlmStatus.NotConfigured => Status.NotConfigured,
				LlmStatus.BudgetExceeded => Status.BudgetExceeded,
				LlmStatus.FreeBudgetExceeded => Status.FreeBudgetExceeded,
				_ => Status.Failed,
			}, null);
		}

		return (Status.Ok, new SuggestionResponse(
			mode == FillMode.LektierOnly ? null : Clean(answer.Value!.Beskrivelse),
			mode == FillMode.DescriptionOnly ? null : Clean(answer.Value!.Lektier),
			history.Count < MinLessonsForHistory));
	}

	/// <summary>
	/// The klasse's latest lessons in the fag with text, before the target lesson: up to 12, at most 6 weeks back.
	/// Counting lessons, not weeks, so a holiday doesn't leave the history empty. Oldest first.
	/// </summary>
	private async Task<List<Lesson>> HistoryAsync(
		Guid classId, Guid courseId, DateOnly targetDate, TimeOnly targetStart, CancellationToken cancellationToken)
	{
		var first = targetDate.AddDays(-7 * MaxWeeksBack);
		var firstKey = WeekKey(first);
		var lastKey = WeekKey(targetDate);

		var rows = await db.WeekPlanSlots.AsNoTracking()
			.Where(s => s.WeekPlan.ClassId == classId
				&& (s.OverrideCourseId ?? s.SchemaSlot.CourseId) == courseId
				&& (!string.IsNullOrWhiteSpace(s.Description) || !string.IsNullOrWhiteSpace(s.Lektier))
				&& s.WeekPlan.IsoYear * 100 + s.WeekPlan.IsoWeek >= firstKey
				&& s.WeekPlan.IsoYear * 100 + s.WeekPlan.IsoWeek <= lastKey)
			.Select(s => new
			{
				s.WeekPlan.IsoYear,
				s.WeekPlan.IsoWeek,
				s.SchemaSlot.Weekday,
				s.SchemaSlot.TimeSlot.StartTime,
				s.Description,
				s.Lektier,
			})
			.ToListAsync(cancellationToken);

		return [.. rows
			.Select(r => new Lesson(
				DateOnly.FromDateTime(ISOWeek.ToDateTime(r.IsoYear, r.IsoWeek, r.Weekday)), r.StartTime, r.Description, r.Lektier))
			// Before the target lesson, also earlier the same day. The target lesson itself isn't before itself.
			.Where(l => l.Date >= first && (l.Date, l.Start).CompareTo((targetDate, targetStart)) < 0)
			.OrderByDescending(l => l.Date).ThenByDescending(l => l.Start)
			.Take(MaxLessons)
			.Reverse()];
	}

	private async Task<List<(DateOnly Monday, string Notes)>> WeekNotesAsync(
		Guid classId, IEnumerable<DateOnly> dates, CancellationToken cancellationToken)
	{
		var weeks = dates.Select(d => WeekKey(d)).Distinct().ToList();
		var rows = await db.WeekPlans.AsNoTracking()
			.Where(w => w.ClassId == classId && weeks.Contains(w.IsoYear * 100 + w.IsoWeek) && w.Notes != null && w.Notes != "")
			.Select(w => new { w.IsoYear, w.IsoWeek, w.Notes })
			.ToListAsync(cancellationToken);
		return [.. rows
			.Select(w => (DateOnly.FromDateTime(ISOWeek.ToDateTime(w.IsoYear, w.IsoWeek, DayOfWeek.Monday)), w.Notes!))
			.OrderBy(w => w.Item1)];
	}

	/// <summary>
	/// Staff become "[lærer]", pupils "[elev]". Every pupil's full name; for this klasse also the first name and
	/// first name with the last name's initial, the way a ugeplan mentions them.
	/// </summary>
	private async Task<Func<string, RedactedText>> RedactorAsync(Guid classId, CancellationToken cancellationToken)
	{
		const string Teacher = "[lærer]";
		const string Pupil = "[elev]";
		var staff = await db.Staff.AsNoTracking().Select(s => s.Name).ToListAsync(cancellationToken);
		var students = await db.Students.AsNoTracking().Select(s => new { s.Name, s.ClassId }).ToListAsync(cancellationToken);

		var replacements = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach (var name in staff)
		{
			var words = PiiRedactor.SplitWords(name);
			replacements.TryAdd(string.Join(' ', words), Teacher);
			if (words is [{ Length: >= 3 } firstName, ..])
			{
				replacements.TryAdd(firstName, Teacher);
			}
		}

		foreach (var student in students)
		{
			var words = PiiRedactor.SplitWords(student.Name);
			replacements.TryAdd(string.Join(' ', words), Pupil);
			// Any length, unlike staff: a pupil called Bo is named in the ugeplan. One letter is an initial, not a name.
			if (student.ClassId == classId && words is [{ Length: >= 2 } firstName, ..])
			{
				replacements.TryAdd(firstName, Pupil);
				if (words.Length > 1)
				{
					replacements.TryAdd($"{firstName} {words[^1][0]}", Pupil);
					replacements.TryAdd($"{firstName} {words[^1][0]}.", Pupil);
				}
			}
		}

		// Typed by hand, so a lowercase "lukas" goes too. That also removes the month "maj" if a pupil is called Maj (D4).
		return RedactedText.Redactor(replacements, anyCase: true);
	}

	private static string Input(
		Func<string, string> redact, List<Lesson> history, List<(DateOnly Monday, string Notes)> notes, DateOnly targetDate, FillMode mode, SuggestRequest request)
	{
		var text = new StringBuilder();
		text.AppendLine("# Tidligere lektioner i faget");
		if (history.Count == 0)
		{
			text.AppendLine("(ingen)");
		}

		foreach (var lesson in history)
		{
			text.AppendLine(CultureInfo.InvariantCulture, $"## {Day(lesson.Date)}");
			text.AppendLine(CultureInfo.InvariantCulture, $"Beskrivelse: {Field(redact, lesson.Description)}");
			text.AppendLine(CultureInfo.InvariantCulture, $"Lektier: {Field(redact, lesson.Lektier)}");
		}

		if (notes.Count > 0)
		{
			text.AppendLine().AppendLine("# Generelt for ugen");
			foreach (var (monday, weekNotes) in notes)
			{
				text.AppendLine(CultureInfo.InvariantCulture, $"## Uge {ISOWeek.GetWeekOfYear(monday.ToDateTime(TimeOnly.MinValue))}");
				text.AppendLine(Field(redact, weekNotes));
			}
		}

		text.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"# Lektionen der skal planlægges: {Day(targetDate)}");
		if (mode == FillMode.LektierOnly)
		{
			text.AppendLine(CultureInfo.InvariantCulture, $"Beskrivelse (skrevet af læreren): {request.CurrentDescription!.Trim()}");
		}

		if (mode == FillMode.DescriptionOnly)
		{
			text.AppendLine(CultureInfo.InvariantCulture, $"Lektier (skrevet af læreren): {request.CurrentLektier!.Trim()}");
		}

		if (request.PreviousSuggestion is { } previous)
		{
			text.AppendLine().AppendLine("# Dit forrige forslag, som læreren vil have et alternativ til");
			text.AppendLine(CultureInfo.InvariantCulture, $"Beskrivelse: {Field(redact, previous.Description)}");
			text.AppendLine(CultureInfo.InvariantCulture, $"Lektier: {Field(redact, previous.Lektier)}");
		}

		return text.ToString();
	}

	private static string Instructions(string courseName, int? gradeLevel, DateOnly targetDate, FillMode mode, bool again)
	{
		var task = mode switch
		{
			FillMode.LektierOnly => "Læreren har skrevet beskrivelsen. Foreslå kun lektier, der passer til den. Sæt \"beskrivelse\" til \"\".",
			FillMode.DescriptionOnly => "Læreren har skrevet lektierne. Foreslå kun beskrivelsen. Sæt \"lektier\" til \"\".",
			_ => "Foreslå både beskrivelse og lektier.",
		};
		var grade = gradeLevel is { } level ? $"{level}. klasse" : "ukendt klassetrin";
		return $$"""
			Du hjælper en lærer på en dansk skole med at skrive ugeplanen. Faget er {{courseName}}, {{grade}}.
			Foreslå indholdet af lektionen {{Day(targetDate)}} ud fra klassens tidligere lektioner i faget: det naturlige næste skridt.
			{{task}}
			{{(again ? "Giv et andet bud end dit forrige forslag." : "")}}

			Regler:
			- Skriv på dansk, kort og i en lærers tone, som til forældre og elever.
			- Beskrivelse: højst 5 linjer i Markdown: målet for lektionen og 2-4 aktiviteter.
			- Lektier: højst 2 linjer. Har klassen ikke haft lektier for i faget, så skriv "".
			- Hold dig til niveauet for klassetrinnet. Henvis ikke til bestemte Fælles Mål.
			- Nævn aldrig elever eller lærere ved navn. [elev] og [lærer] står for navne, der er fjernet: skriv dem aldrig.
			- Er der ingen tidligere lektioner, så foreslå en almindelig lektion i faget for klassetrinnet.

			Svar kun med JSON: {"beskrivelse": "...", "lektier": "..."}
			""";
	}

	private static string Day(DateOnly date) =>
		$"{WeekdayNames[(int)date.DayOfWeek]} {date.ToString("d. MMMM yyyy", CultureInfo.GetCultureInfo("da-DK"))}";

	private static string Field(Func<string, string> redact, string? text)
	{
		var trimmed = redact(text ?? "").Trim();
		return trimmed.Length == 0 ? "(tom)" : trimmed.Length > MaxFieldChars ? trimmed[..MaxFieldChars] + " …" : trimmed;
	}

	/// <summary>Takes out the placeholders for removed names, in case the model wrote them anyway.</summary>
	private static string Clean(string? text)
	{
		var cleaned = Placeholder().Replace(text ?? "", "").Trim();
		return cleaned.Length > MaxOutputChars ? cleaned[..MaxOutputChars] : cleaned;
	}

	private static bool Blank(string? text) => string.IsNullOrWhiteSpace(text);

	private static int WeekKey(DateOnly date)
	{
		var day = date.ToDateTime(TimeOnly.MinValue);
		return ISOWeek.GetYear(day) * 100 + ISOWeek.GetWeekOfYear(day);
	}

	[GeneratedRegex(@" ?\[(?:elev|lærer|fjernet)\]", RegexOptions.IgnoreCase)]
	private static partial Regex Placeholder();
}
