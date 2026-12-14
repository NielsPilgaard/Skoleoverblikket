using System.IO.Compression;
using System.Text;
using ClosedXML.Excel;
using Skoleoverblikket.Api.Llm;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace Skoleoverblikket.Api.Services;

/// <summary>
/// Turns an uploaded schedule (CSV, Excel or PDF) into text a language model can read as a table: one line
/// per row, cells separated by " | ". Throws whatever the file libraries throw on a broken file.
/// Personal data is removed here, cell by cell, because a name can be split over two lines of a cell and
/// is hard to find once the cells are joined.
/// </summary>
public static class ScheduleFileReader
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

	private static string Extension(string fileName) => Path.GetExtension(fileName).ToLowerInvariant();

	/// <summary>Excel in Danish saves CSV as Windows-1252 unless told otherwise, so fall back when it isn't UTF-8.</summary>
	private static string ReadCsv(Stream content)
	{
		using var buffer = new MemoryStream();
		content.CopyTo(buffer);
		var bytes = buffer.ToArray();
		try
		{
			return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes).TrimStart('﻿');
		}
		catch (DecoderFallbackException)
		{
			return CodePagesEncodingProvider.Instance.GetEncoding(1252)!.GetString(bytes);
		}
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
		var sheets = workbook.Worksheets.ToList();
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
			foreach (var row in used.Rows())
			{
				var cells = row.Cells().Select(cell => CellText(cell, redact)).ToList();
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

		var text = new List<RedactedText>();
		foreach (var page in document.GetPages())
		{
			var lines = Lines(page).ToList();
			var headers = lines.Index().Where(x => WeekdayCenters(x.Item).Length >= 3).Select(x => x.Index).ToList();

			// Text before the first weekday header, e.g. the title. The whole page when there is no grid.
			text.Add(RunningText(lines[..(headers.Count > 0 ? headers[0] : lines.Count)], redact));

			foreach (var (header, next) in headers.Zip(headers.Skip(1).Append(lines.Count)))
			{
				text.AddRange(Grid(lines[header..next], redact));
			}

			if (text.Sum(t => t.Value.Length) > maxLength)
			{
				break;
			}
		}

		return RedactedText.Join("\n", text);
	}

	/// <summary>
	/// Text in a PDF grid is only placed by position, so the columns have to be found to keep a lesson under
	/// its day. The first line is the header that names the weekdays.
	/// </summary>
	private static IEnumerable<RedactedText> Grid(List<List<Word>> lines, Func<string, RedactedText> redact)
	{
		var centers = WeekdayCenters(lines[0]);
		var words = lines.SelectMany(line => line).ToList();
		var left = words.Min(w => w.BoundingBox.Left);
		var columnStarts = centers.Prepend(left).Zip(centers, (from, to) => Gutter(words, from, to)).ToList();

		// Column 0 is everything left of the first weekday: times and lesson numbers.
		int ColumnOf(Word word) => columnStarts.Count(start => Center(word) >= start);

		// A note or list of initials under the grid runs across the columns and must not be cut up by them.
		var gridLines = lines.TakeWhile(line => !IsRunningText(line, ColumnOf)).ToList();

		var columns = Enumerable.Range(0, columnStarts.Count + 1)
			.Select(column => string.Join('\n', gridLines.Select(line =>
				string.Join(' ', line.Where(w => ColumnOf(w) == column).Select(w => w.Text)))))
			.Select(column => redact(column).Lines().ToList())
			.ToList();

		for (var i = 0; i < gridLines.Count; i++)
		{
			yield return RedactedText.Join(Separator, columns.Select(column => column[i]));
		}

		yield return RunningText(lines[gridLines.Count..], redact);
	}

	private static RedactedText RunningText(List<List<Word>> lines, Func<string, RedactedText> redact) =>
		redact(string.Join('\n', lines.Select(line => string.Join(Separator, Phrases(line)))));

	/// <summary>Only a normal space between two words that would land in different columns.</summary>
	private static bool IsRunningText(List<Word> line, Func<Word, int> columnOf) =>
		line.Zip(line.Skip(1)).Any(pair =>
			columnOf(pair.First) != columnOf(pair.Second)
			&& pair.Second.BoundingBox.Left - pair.First.BoundingBox.Right < pair.First.Letters[0].PointSize * 0.45);

	/// <summary>The middle of the widest strip between two positions that the fewest words cross.</summary>
	private static double Gutter(List<Word> words, double from, double to)
	{
		var (best, bestCrossings, bestLength) = ((from + to) / 2, int.MaxValue, 0);
		var (start, length, crossings) = (from, 0, -1);
		for (var x = from; x <= to; x++)
		{
			var here = words.Count(w => w.BoundingBox.Left <= x && w.BoundingBox.Right >= x);
			(start, length) = here == crossings ? (start, length + 1) : (x, 1);
			crossings = here;
			if (crossings < bestCrossings || (crossings == bestCrossings && length > bestLength))
			{
				(best, bestCrossings, bestLength) = ((start + x) / 2, crossings, length);
			}
		}

		return best;
	}

	/// <summary>Words on the same height, top to bottom, each line left to right.</summary>
	private static IEnumerable<List<Word>> Lines(Page page)
	{
		var line = new List<Word>();
		foreach (var word in page.GetWords().OrderByDescending(Middle))
		{
			if (line.Count > 0 && Middle(line[0]) - Middle(word) > line[0].BoundingBox.Height / 2)
			{
				yield return [.. line.OrderBy(w => w.BoundingBox.Left)];
				line = [];
			}

			line.Add(word);
		}

		if (line.Count > 0)
		{
			yield return [.. line.OrderBy(w => w.BoundingBox.Left)];
		}
	}

	/// <summary>Where the weekdays named in a line are, left to right. "Man", "ma." and "Mandag" all count.</summary>
	private static double[] WeekdayCenters(List<Word> line) =>
		[.. line
			.Select(w => (Word: w, Text: w.Text.Trim('.', ':', ',').ToLowerInvariant()))
			.Where(x => x.Text.Length >= 2 && Weekdays.Any(day => day.StartsWith(x.Text, StringComparison.Ordinal)))
			.Select(x => Center(x.Word))];

	/// <summary>Without a weekday header: words split where the gap is wider than a normal space.</summary>
	private static IEnumerable<string> Phrases(List<Word> line)
	{
		var phrase = new StringBuilder(line[0].Text);
		foreach (var (previous, word) in line.Zip(line.Skip(1)))
		{
			if (word.BoundingBox.Left - previous.BoundingBox.Right > line[0].BoundingBox.Height)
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

	private static double Center(Word word) => (word.BoundingBox.Left + word.BoundingBox.Right) / 2;

	private static double Middle(Word word) => (word.BoundingBox.Top + word.BoundingBox.Bottom) / 2;
}
