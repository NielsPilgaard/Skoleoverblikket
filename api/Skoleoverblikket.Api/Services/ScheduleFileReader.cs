using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using Skoleoverblikket.Api.Llm;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Util;

namespace Skoleoverblikket.Api.Services;

/// <summary>
/// Turns an uploaded schedule (CSV, Excel or PDF) into text a language model can read as a table: one line
/// per row, cells separated by " | ". Throws whatever the file libraries throw on a broken file.
/// Personal data is removed here, cell by cell, because a name can be split over two lines of a cell and
/// is hard to find once the cells are joined.
/// </summary>
public static partial class ScheduleFileReader
{
	/// <summary>A 10 MB .xlsx can unpack to gigabytes. Real schedules are far below this.</summary>
	private const long MaxUnpackedBytes = 100 * 1024 * 1024;

	private const string Separator = " | ";

	private static readonly string[] Weekdays = ["mandag", "tirsdag", "onsdag", "torsdag", "fredag"];

	public static bool IsSupported(string fileName) => Extension(fileName) is ".csv" or ".xlsx" or ".pdf";

	/// <summary>Reading stops soon after <paramref name="maxLength"/>, so the result can be longer than that, never much.</summary>
	public static RedactedText Read(string fileName, Stream content, string className, int maxLength, Func<string, RedactedText> redact) =>
		Extension(fileName) switch
		{
			".csv" => redact(ReadCsv(content)),
			".xlsx" => ReadExcel(content, className, maxLength, redact),
			".pdf" => ReadPdf(content, maxLength, redact),
			var other => throw new NotSupportedException(other),
		};

	public static bool IsPdf(string fileName) => Extension(fileName) == ".pdf";

	public static int CountPages(byte[] pdf)
	{
		using var document = PdfDocument.Open(pdf);
		return document.NumberOfPages;
	}

	/// <summary>
	/// Every schedule names its weekdays. A PDF whose text doesn't is a picture, perhaps with a title or a footer
	/// as text. Short forms need three letters, because "to" and "on" are words too, unless the line is only weekdays:
	/// "M T O T F" in a row, or a header of two days.
	/// </summary>
	public static bool NamesWeekdays(RedactedText text) => NamesWeekdays([text.Value]);

	public static bool NamesWeekdays(IEnumerable<string> texts)
	{
		var lines = texts.SelectMany(text => text.ToLowerInvariant().Split('\n'))
			.Select(line => NotLetterOrDigit().Split(line).Where(w => w.Length > 0).ToList())
			.ToList();
		var initials = Weekdays.Select(day => day[..1]).ToList();
		var words = lines.SelectMany(line => line).Where(w => w.Length >= 3).ToHashSet();
		return words.Select(DayOf).Where(day => day >= 0).Distinct().Count() >= 3
			|| lines.Any(line => line.Index().Any(x => line.Skip(x.Index).Take(initials.Count).SequenceEqual(initials)))
			|| lines.Any(line => line.Count == 2 && line.All(w => w.Length >= 3 && DayOf(w) >= 0) && DayOf(line[0]) != DayOf(line[1]));
	}

	/// <summary>The same as reading a PDF with text, from words found in a picture of each page.</summary>
	public static RedactedText ReadScan(IReadOnlyList<PageContent> pages, int maxLength, Func<string, RedactedText> redact) =>
		ReadPages(pages.Select(Straighten), maxLength, redact);

	private static string Extension(string fileName) => Path.GetExtension(fileName).ToLowerInvariant();

	/// <summary>
	/// Excel in Danish saves CSV as Windows-1252 unless told otherwise, so fall back when it isn't UTF-8.
	/// Its "Unicode text" is UTF-16, which the reader knows by its first bytes.
	/// </summary>
	private static string ReadCsv(Stream content)
	{
		string text;
		try
		{
			using var reader = new StreamReader(content, new UTF8Encoding(false, throwOnInvalidBytes: true), leaveOpen: true);
			text = reader.ReadToEnd();
		}
		catch (DecoderFallbackException)
		{
			content.Position = 0;
			using var reader = new StreamReader(content, CodePagesEncodingProvider.Instance.GetEncoding(1252)!);
			text = reader.ReadToEnd();
		}

		// UTF-16 without its first bytes, or not text at all. Names with a zero between the letters can't be found and removed.
		return text.Contains('\0') ? throw new InvalidDataException("The file isn't text in a known encoding.") : text;
	}

	private static RedactedText ReadExcel(Stream content, string className, int maxLength, Func<string, RedactedText> redact)
	{
		using (var zip = new ZipArchive(content, ZipArchiveMode.Read, leaveOpen: true))
		{
			if (zip.Entries.Sum(e => e.Length) > MaxUnpackedBytes)
			{
				throw new InvalidDataException("The workbook is too large when unpacked.");
			}
		}

		content.Position = 0;
		using var workbook = new XLWorkbook(content);

		// A workbook for the whole school often has a sheet per klasse. Then the other sheets are noise.
		// What is hidden is left out: the admin can't see it, and it is often an old schedule or a filtered-out klasse.
		var sheets = workbook.Worksheets.Where(s => s.Visibility == XLWorksheetVisibility.Visible).ToList();
		var ownSheets = sheets.Where(s => CompactName(s.Name) == CompactName(className)).ToList();

		var text = new List<RedactedText>();
		var length = 0;
		foreach (var sheet in ownSheets.Count > 0 ? ownSheets : sheets)
		{
			if (sheet.RangeUsed() is not { } used)
			{
				continue;
			}

			text.Add(redact($"Ark: {sheet.Name}"));
			foreach (var row in used.Rows().Where(r => !r.WorksheetRow().IsHidden))
			{
				var cells = row.Cells().Where(c => !c.WorksheetColumn().IsHidden).Select(cell => CellText(cell, redact)).ToList();
				if (cells.Any(c => c.Value.Length > 0))
				{
					var line = RedactedText.Join(Separator, cells);
					text.Add(line);
					length += line.Value.Length;
				}

				if (length > maxLength)
				{
					return RedactedText.Join("\n", text);
				}
			}
		}

		return RedactedText.Join("\n", text);
	}

	/// <summary>A double lesson is usually one merged cell, so every cell in the merge gets its text.</summary>
	private static RedactedText CellText(IXLCell cell, Func<string, RedactedText> redact)
	{
		var source = cell.IsMerged() ? cell.MergedRange().FirstCell() : cell;
		return RedactedText.Join(" / ", redact(source.GetFormattedString()).Lines(StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
	}

	private static string CompactName(string name) =>
		string.Concat(name.Where(char.IsLetterOrDigit)).Replace("klasse", "", StringComparison.OrdinalIgnoreCase).ToLowerInvariant();

	private static RedactedText ReadPdf(Stream content, int maxLength, Func<string, RedactedText> redact)
	{
		using var buffer = new MemoryStream();
		content.CopyTo(buffer);
		using var document = PdfDocument.Open(buffer.ToArray());
		return ReadPages(document.GetPages().Select(Content), maxLength, redact);
	}

	/// <summary>
	/// Text on its side is left out: its letters come out apart or backwards, so names in it can't be found and removed.
	/// </summary>
	private static PageContent Content(Page page)
	{
		var upright = page.Letters.Where(l => l.TextOrientation is TextOrientation.Horizontal or TextOrientation.Other).ToList();
		var words = DefaultWordExtractor.Instance.GetWords(upright)
			.Select(w => new PageWord(w.Text, w.BoundingBox.Left, w.BoundingBox.Bottom, w.BoundingBox.Right, w.BoundingBox.Top, w.Letters[0].PointSize));

		// A table line is drawn as a line, as a very flat box, or as the edge of a cell's box.
		var boxes = page.Paths.SelectMany(path => path.Select(part => (path.IsStroked, Box: part.GetBoundingRectangle())));
		var rules = new List<PageRule>();
		foreach (var (isStroked, box) in boxes)
		{
			if (box is not { Width: >= 10 } b)
			{
				continue;
			}

			if (b.Height <= 2)
			{
				rules.Add(new PageRule(b.Left, b.Right, b.Bottom));
			}
			else if (isStroked)
			{
				rules.Add(new PageRule(b.Left, b.Right, b.Bottom));
				rules.Add(new PageRule(b.Left, b.Right, b.Top));
			}
		}

		return new PageContent([.. words], rules);
	}

	private static RedactedText ReadPages(IEnumerable<PageContent> pages, int maxLength, Func<string, RedactedText> redact)
	{
		var text = new List<RedactedText>();
		double[] columnStarts = [];
		foreach (var page in pages)
		{
			var lines = Lines(page.Words).ToList();
			var rowEnds = RowEnds(page.Rules);
			var headers = lines.Index().Where(x => IsHeader(x.Item)).Select(x => x.Index).ToList();

			// The rest of a schedule that was too long for the page before. The weekdays aren't repeated.
			if (headers.Count == 0 && ContinuesGrid(lines, columnStarts))
			{
				text.AddRange(Grid(lines, columnStarts, rowEnds, redact));
			}
			else
			{
				// Text before the first weekday header, e.g. the title. The whole page when there is no grid.
				text.Add(RunningText(lines[..(headers.Count > 0 ? headers[0] : lines.Count)], redact));
			}

			foreach (var (header, next) in headers.Zip(headers.Skip(1).Append(lines.Count)))
			{
				var grid = WithAllWeekdays(lines[header..next]);
				columnStarts = ColumnStarts(grid);
				text.AddRange(Grid(grid, columnStarts, rowEnds, redact));
			}

			if (text.Sum(t => t.Value.Length) > maxLength)
			{
				break;
			}
		}

		return RedactedText.Join("\n", text);
	}

	/// <summary>
	/// Where each weekday's column starts. Text in a PDF grid is only placed by position, so the columns have to
	/// be found to keep a lesson under its day. The first line is the header that names the weekdays.
	/// </summary>
	private static double[] ColumnStarts(List<List<PageWord>> lines)
	{
		var centers = WeekdayCenters(lines[0]);
		var words = lines.SelectMany(line => line).ToList();

		// The times are the first column. A footer can start further left than they do.
		var left = lines.Where(line => RowLabel().IsMatch(line[0].Text)).Select(line => line[0].Left).DefaultIfEmpty(words.Min(w => w.Left)).Min();
		double[] starts = [.. centers.Prepend(left).Zip(centers, (from, to) => Gutter(words, from, to))];

		// Nothing is left of the first weekday when the times are on another page. Don't cut that day in two.
		var firstDay = lines[0].First(w => w.Center >= centers[0]);
		if (words.All(w => w.Right >= firstDay.Left))
		{
			starts[0] = left;
		}

		return starts;
	}

	/// <summary>Three weekdays, or two and nothing else: a wide schedule can have Torsdag and Fredag on a page of their own.</summary>
	private static bool IsHeader(List<PageWord> line) =>
		WeekdayCenters(line).Length is var weekdays && (weekdays >= 3 || (weekdays == 2 && line.Count == 2));

	/// <summary>
	/// A time or lesson number where the grid on the page before had them, left of the weekdays. Not when the page
	/// names a weekday itself, because then its columns can be other days.
	/// </summary>
	private static bool ContinuesGrid(List<List<PageWord>> lines, double[] columnStarts) =>
		columnStarts.Length > 0
		&& !lines.Any(line => WeekdayCenters(line).Length > 0)
		&& lines.Any(line => char.IsDigit(line[0].Text[0]) && line[0].Center < columnStarts[0]);

	private static IEnumerable<RedactedText> Grid(
		List<List<PageWord>> lines, double[] columnStarts, double[] rowEnds, Func<string, RedactedText> redact)
	{
		// Column 0 is everything left of the first weekday: times and lesson numbers.
		int ColumnOf(PageWord word) => columnStarts.Count(start => word.Center >= start);

		// A note or list of initials under the grid runs across the columns and must not be cut up by them.
		// Nor may a name or phone number that crosses a column: its halves would not be recognized.
		var gridLines = lines.TakeWhile(line => !IsRunningText(line, ColumnOf) && !CutsAcrossColumns(line, ColumnOf, redact)).ToList();

		var columns = Enumerable.Range(0, columnStarts.Length + 1)
			.Select(column => string.Join('\n', gridLines.Select(line =>
				string.Join(' ', line.Where(w => ColumnOf(w) == column).Select(w => w.Text)))))
			.Select(column => redact(column).Lines().ToList())
			.ToList();

		foreach (var row in Rows(gridLines, rowEnds, line => string.Join(' ', line.Where(w => ColumnOf(w) == 0).Select(w => w.Text))))
		{
			yield return RedactedText.Join(Separator, columns.Select(column =>
				RedactedText.Join(" / ", column[row].Where(text => text.Value.Length > 0))));
		}

		yield return RunningText(lines[gridLines.Count..], redact);
	}

	/// <summary>
	/// The lines that belong to each row of a grid, so a lesson's fag, lærer and lokale stay with its time. The
	/// time can be at the top of its row or in the middle, with text above it, so two rows are split by the table
	/// line between their times, or where the empty strip is widest when no line is drawn. A line of its own per row
	/// when the grid has no times.
	/// </summary>
	private static IEnumerable<Range> Rows(List<List<PageWord>> lines, double[] rowEnds, Func<List<PageWord>, string> label)
	{
		var labels = new List<int>();
		var endTimeNext = false;
		for (var i = 0; i < lines.Count; i++)
		{
			// "08:00 -" with "08:45" below it is one time.
			var text = label(lines[i]);
			var isEndTime = labels.Count > 0 && (text.StartsWith('-') || endTimeNext);
			if (RowLabel().IsMatch(text) && !isEndTime)
			{
				labels.Add(i);
				endTimeNext = text.EndsWith('-');
			}
			else if (text.Length > 0)
			{
				endTimeNext = false;
			}
		}

		if (labels.Count < 2)
		{
			return Enumerable.Range(0, lines.Count).Select(i => i..(i + 1));
		}

		// The weekdays are the first row. They are missing on a page that continues the one before.
		var first = IsHeader(lines[0]) ? labels.Prepend(0).Distinct().ToList() : labels;
		var starts = first.Zip(first.Skip(1), (from, to) => RowStart(lines, rowEnds, from, to)).Prepend(0).ToList();

		// Text further down than a row is high is not in the last row: a print date, or a list of initials.
		var rowHeight = MedianHeight(lines.SelectMany(line => line)) * 4;
		var end = labels[^1] + 1;
		while (end < lines.Count && Gap(lines, starts[^1], end, end) < rowHeight)
		{
			end++;
		}

		return starts.Zip(starts.Skip(1).Append(end), (from, to) => from..to)
			.Concat(Enumerable.Range(end, lines.Count - end).Select(i => i..(i + 1)));
	}

	private static int RowStart(List<List<PageWord>> lines, double[] rowEnds, int from, int to)
	{
		var drawn = rowEnds.Where(y => y < lines[from].Max(w => w.Middle) && y > lines[to].Min(w => w.Middle)).ToList();
		return drawn.Count > 0
			? Enumerable.Range(from + 1, to - from).First(i => i == to || lines[i][0].Middle < drawn[0])
			: Enumerable.Range(from + 1, to - from).MaxBy(start => Gap(lines, from, start, to));
	}

	/// <summary>
	/// The heights of the lines drawn across the table, top to bottom. Each cell can have its own piece. Short ones
	/// are left out, such as an underlined word. A lesson over two rows breaks the line, so it needn't be whole.
	/// </summary>
	private static double[] RowEnds(IReadOnlyList<PageRule> rules)
	{
		var heights = new List<(double Y, double Length)>();
		foreach (var rule in rules.OrderByDescending(r => r.Y))
		{
			if (heights.Count > 0 && heights[^1].Y - rule.Y < 2)
			{
				heights[^1] = (heights[^1].Y, heights[^1].Length + rule.Right - rule.Left);
			}
			else
			{
				heights.Add((rule.Y, rule.Right - rule.Left));
			}
		}

		return [.. heights.Where(h => h.Length >= heights.Max(x => x.Length) * 0.3).Select(h => h.Y)];
	}

	/// <summary>
	/// How far line <paramref name="start"/> is below the line before it. Measured from the middle of the words,
	/// because a scanned word's box can include the table line above or below it.
	/// </summary>
	private static double Gap(List<List<PageWord>> lines, int from, int start, int to) =>
		lines[from..start].SelectMany(line => line).Min(w => w.Middle) - lines[start..(to + 1)].SelectMany(line => line).Max(w => w.Middle);

	private static double MedianHeight(IEnumerable<PageWord> words) =>
		words.Select(w => w.Height).Order().ToList() is { Count: > 0 } heights ? heights[heights.Count / 2] : 0;

	private static RedactedText RunningText(List<List<PageWord>> lines, Func<string, RedactedText> redact) =>
		redact(string.Join('\n', lines.Select(line => string.Join(Separator, Phrases(line)))));

	/// <summary>
	/// Only a normal space between most of the words that would land in different columns. One such place isn't
	/// enough: a long course name can fill its cell right up to the next.
	/// </summary>
	/// <summary>True when the line, read whole, has a name or number removed that its cells, read one by one, don't.</summary>
	private static bool CutsAcrossColumns(List<PageWord> line, Func<PageWord, int> columnOf, Func<string, RedactedText> redact)
	{
		var cells = new List<List<PageWord>>();
		foreach (var word in line)
		{
			if (cells.Count == 0 || columnOf(cells[^1][0]) != columnOf(word))
			{
				cells.Add([]);
			}

			cells[^1].Add(word);
		}

		return redact(string.Join(' ', line.Select(w => w.Text))).Value
			!= string.Join(' ', cells.Select(cell => redact(string.Join(' ', cell.Select(w => w.Text))).Value));
	}

	private static bool IsRunningText(List<PageWord> line, Func<PageWord, int> columnOf)
	{
		var crossings = line.Zip(line.Skip(1)).Where(pair => columnOf(pair.First) != columnOf(pair.Second)).ToList();
		return crossings.Count(pair => pair.Second.Left - pair.First.Right < pair.First.FontSize * 0.45) * 2 > crossings.Count;
	}

	/// <summary>The middle of the widest strip between two positions that the fewest words cross.</summary>
	private static double Gutter(List<PageWord> words, double from, double to)
	{
		var (best, bestCrossings, bestLength) = ((from + to) / 2, int.MaxValue, 0);
		var (start, length, crossings) = (from, 0, -1);
		for (var x = from; x <= to; x++)
		{
			var here = words.Count(w => w.Left <= x && w.Right >= x);
			(start, length) = here == crossings ? (start, length + 1) : (x, 1);
			crossings = here;
			if (crossings < bestCrossings || (crossings == bestCrossings && length > bestLength))
			{
				(best, bestCrossings, bestLength) = ((start + x) / 2, crossings, length);
			}
		}

		return best;
	}

	/// <summary>
	/// Turns a page that went skewed through the scanner, so a row's words are at the same height. The weekdays in
	/// the header tell how skewed: the middle one of the slopes between them.
	/// </summary>
	private static PageContent Straighten(PageContent page)
	{
		var days = page.Words.Where(w => w.Text.Length >= 3 && DayOf(w.Text) >= 0).ToList();
		var slopes = days
			.SelectMany(a => days.Where(b => b.Left > a.Right).Select(b => (b.Middle - a.Middle) / (b.Center - a.Center)))
			.Where(slope => Math.Abs(slope) < 0.1)
			.Order()
			.ToList();
		if (slopes.Count == 0)
		{
			return page;
		}

		var skew = slopes[slopes.Count / 2];
		return new PageContent(
			[.. page.Words.Select(w =>
			{
				var (right, up) = (w.Middle * skew, -w.Center * skew);
				return w with { Left = w.Left + right, Right = w.Right + right, Bottom = w.Bottom + up, Top = w.Top + up };
			})],
			[.. page.Rules.Select(r => r with { Y = r.Y - (r.Left + r.Right) / 2 * skew })]);
	}

	/// <summary>Words on the same height, top to bottom, each line left to right.</summary>
	private static IEnumerable<List<PageWord>> Lines(IReadOnlyList<PageWord> page)
	{
		var height = MedianHeight(page);
		var line = new List<PageWord>();
		foreach (var word in page.OrderByDescending(w => w.Middle))
		{
			if (line.Count > 0 && line[0].Middle - word.Middle > height / 2)
			{
				yield return [.. line.OrderBy(w => w.Left)];
				line = [];
			}

			line.Add(word);
		}

		if (line.Count > 0)
		{
			yield return [.. line.OrderBy(w => w.Left)];
		}
	}

	/// <summary>
	/// A scan can lose a weekday or make it unreadable. Without its column, its lessons would land on the day before
	/// or after. The columns are equally wide, so the other weekdays tell where it should be, and it is added to the
	/// header if at least two lines have something there.
	/// </summary>
	private static List<List<PageWord>> WithAllWeekdays(List<List<PageWord>> lines)
	{
		var known = lines[0]
			.Select(w => (w.Center, Day: DayOf(w.Text)))
			.Where(x => x.Day >= 0)
			.ToList();
		var pairs = known.Zip(known.Skip(1)).ToList();
		if (known.Count is < 3 or >= 5 || pairs.Any(p => p.Second.Day <= p.First.Day))
		{
			return lines;
		}

		var width = pairs.Max(p => (p.Second.Center - p.First.Center) / (p.Second.Day - p.First.Day));
		var header = lines[0].ToList();
		foreach (var missing in Enumerable.Range(0, Weekdays.Length).Except(known.Select(x => x.Day)))
		{
			var nearest = known.MinBy(x => Math.Abs(x.Day - missing));
			var center = nearest.Center + (missing - nearest.Day) * width;
			bool IsThere(PageWord word) => Math.Abs(word.Center - center) < width / 4;

			// A school week without that day has the days around it next to each other.
			var isRoom = known.All(x => Math.Abs(x.Center - center) > width / 2);
			if (isRoom && lines.Count(line => line.Any(w => IsThere(w) && !RowLabel().IsMatch(w.Text))) >= 2)
			{
				header.RemoveAll(IsThere);
				header.Add(lines[0][0] with { Text = Weekdays[missing], Left = center - 1, Right = center + 1 });
			}
		}

		return [[.. header.OrderBy(w => w.Left)], .. lines.Skip(1)];
	}

	/// <summary>
	/// Where the weekdays named in a line are, left to right. "Man", "ma.", "Mandag" and "M T O T F" all count,
	/// and so does a whole day with one wrong letter, because a scanner can read Onsdag as 0nsdag.
	/// </summary>
	private static double[] WeekdayCenters(List<PageWord> line)
	{
		var texts = line.Select(w => w.Text.ToLowerInvariant()).ToList();
		for (var i = 0; i <= texts.Count - Weekdays.Length; i++)
		{
			if (texts.Skip(i).Take(Weekdays.Length).SequenceEqual(Weekdays.Select(day => day[..1])))
			{
				return [.. line.Skip(i).Take(Weekdays.Length).Select(w => w.Center)];
			}
		}

		return [.. line.Where(w => DayOf(w.Text) >= 0).Select(w => w.Center)];
	}

	/// <summary>0 for Mandag, -1 for other words. One wrong letter only counts last, because Tirsdag is that close to Torsdag.</summary>
	private static int DayOf(string word)
	{
		var text = word.Trim('.', ':', ',').ToLowerInvariant();
		var day = text.Length >= 2 ? Array.FindIndex(Weekdays, d => d.StartsWith(text, StringComparison.Ordinal)) : -1;
		return day >= 0 ? day : Array.FindIndex(Weekdays, d => d.Length == text.Length && d.Zip(text).Count(x => x.First != x.Second) == 1);
	}

	/// <summary>Without a weekday header: words split where the gap is wider than a normal space.</summary>
	private static IEnumerable<string> Phrases(List<PageWord> line)
	{
		var phrase = new StringBuilder(line[0].Text);
		foreach (var (previous, word) in line.Zip(line.Skip(1)))
		{
			if (word.Left - previous.Right > line[0].Height)
			{
				yield return phrase.ToString();
				phrase.Clear();
			}
			else
			{
				phrase.Append(' ');
			}

			phrase.Append(word.Text);
		}

		yield return phrase.ToString();
	}

	// A time, "3." or "3. lektion", or a break. A break's row would otherwise end up in the lesson above or below it.
	[GeneratedRegex(@"\d{1,2}[:.]\d{2}|^\d{1,2}\.?(?:\s*(?:lektion|modul|time))?$|pause|frikvarter|frokost", RegexOptions.IgnoreCase)]
	private static partial Regex RowLabel();

	[GeneratedRegex(@"[^\p{L}\p{N}]+")]
	private static partial Regex NotLetterOrDigit();
}
