using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using Microsoft.Extensions.Logging.Abstractions;
using Skoleoverblikket.Api.Llm;
using Skoleoverblikket.Api.Services;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Writer;

namespace Skoleoverblikket.Pseudonymize;

/// <summary>A file with the names replaced. <paramref name="Texts"/> is all text in it, for `scan`.</summary>
internal sealed record ReplacedFile(string Extension, byte[] Content, IReadOnlyList<string> Texts);

internal static partial class SchoolFile
{
	public static async Task<ReplacedFile> ReplaceAsync(string path, Pseudonymizer pseudonymizer)
	{
		var content = await File.ReadAllBytesAsync(path);
		switch (Path.GetExtension(path).ToLowerInvariant())
		{
			case ".csv":
				var csv = Csv.Rewrite(ScheduleFileReader.ReadCsv(new MemoryStream(content)), pseudonymizer.Replace);
				return new ReplacedFile(".csv", [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(csv)], [csv]);
			case ".xlsx":
				return ReplaceExcel(content, pseudonymizer);
			case ".pdf":
				var text = await ReadPdfAsync(Path.GetFileName(path), content, pseudonymizer);
				return new ReplacedFile(".txt", Encoding.UTF8.GetBytes(text), [text]);
			case var other:
				throw new UserError($"Can't read '{other}' files. Save it as .csv, .xlsx or .pdf first: {path}");
		}
	}

	/// <summary>
	/// Copies values, formatting and layout to a new workbook, and nothing else. Changing the original would carry
	/// along what ClosedXML doesn't know: text boxes, comments' authors, pivot caches, links, document properties.
	/// </summary>
	private static ReplacedFile ReplaceExcel(byte[] content, Pseudonymizer pseudonymizer)
	{
		using var source = new XLWorkbook(new MemoryStream(content));
		using var target = new XLWorkbook();
		var texts = new List<string>();
		foreach (var from in source.Worksheets)
		{
			var name = pseudonymizer.Replace(from.Name);
			texts.Add(name);
			var isValid = name.Length <= 31 && name.IndexOfAny([':', '\\', '/', '?', '*', '[', ']']) < 0 && !target.Worksheets.Contains(name);
			var to = target.Worksheets.Add(isValid ? name : $"Ark-{from.Position}");
			to.ColumnWidth = from.ColumnWidth;
			to.RowHeight = from.RowHeight;

			foreach (var cell in from.CellsUsed(XLCellsUsedOptions.All))
			{
				var copy = to.Cell(cell.Address.RowNumber, cell.Address.ColumnNumber);
				copy.Style = cell.Style;
				if (FontName(cell.Style.Font.FontName, pseudonymizer) is var font && font != cell.Style.Font.FontName)
				{
					copy.Style.Font.FontName = font;
				}

				CopyValue(cell, copy, pseudonymizer);
				if (copy.Value.IsText)
				{
					texts.Add(copy.GetText());
				}
			}

			foreach (var merged in from.MergedRanges)
			{
				to.Range(merged.RangeAddress.ToString()!).Merge();
			}

			foreach (var column in Enumerable.Range(1, from.LastColumnUsed(XLCellsUsedOptions.All)?.ColumnNumber() ?? 0).Select(from.Column))
			{
				var copy = to.Column(column.ColumnNumber());
				copy.Width = column.Width;
				if (column.IsHidden)
				{
					copy.Hide();
				}
			}

			foreach (var row in from.RowsUsed(XLCellsUsedOptions.All))
			{
				var copy = to.Row(row.RowNumber());
				if (Math.Abs(row.Height - from.RowHeight) > 0.01)
				{
					copy.Height = row.Height;
				}

				if (row.IsHidden)
				{
					copy.Hide();
				}
			}

			to.Visibility = from.Visibility;
		}

		using var output = new MemoryStream();
		target.SaveAs(output);
		return new ReplacedFile(".xlsx", output.ToArray(), texts);
	}

	/// <summary>
	/// A font can be called anything, also a name. "Times New Roman" goes too at a school with a Roman, or the check
	/// would stop the file.
	/// </summary>
	private static string FontName(string name, Pseudonymizer pseudonymizer) =>
		pseudonymizer.Replace(name) == Words.Clean(name) ? name : "Calibri";

	/// <summary>
	/// A formula becomes its result, because its text can hold names. So does a number format with words in it:
	/// Excel shows 5 as "Hanne 5" with the format "Hanne "0.
	/// </summary>
	private static void CopyValue(IXLCell from, IXLCell to, Pseudonymizer pseudonymizer)
	{
		var value = ValueOf(from);
		if (value.IsText)
		{
			to.Value = pseudonymizer.Replace(value.GetText());
		}
		else
		{
			to.Value = value;

			// A phone or CPR number typed as a number. The format can show it with spaces, or with the first zero.
			var number = value.IsNumber && double.IsInteger(value.GetNumber()) ? value.GetNumber().ToString("0", CultureInfo.InvariantCulture) : "";
			var shown = value.IsBlank ? "" : to.GetFormattedString();
			if (WordsInFormat().IsMatch(to.Style.NumberFormat.Format)
				|| pseudonymizer.Replace(number) != number
				|| pseudonymizer.Replace(shown) != Words.Clean(shown))
			{
				to.Value = value.IsBlank ? value : pseudonymizer.Replace(pseudonymizer.Replace(number) != number ? number : shown);
				to.Style.NumberFormat.Format = "";
			}
		}

		if (WordsInFormat().IsMatch(to.Style.NumberFormat.Format))
		{
			to.Style.NumberFormat.Format = "";
		}
	}

	/// <summary>Calculates a formula only when the file has no result for it. ClosedXML can't calculate all of Excel's.</summary>
	private static XLCellValue ValueOf(IXLCell cell)
	{
		try
		{
			return cell.Value;
		}
		catch (Exception) when (cell.HasFormula)
		{
			return cell.CachedValue;
		}
	}

	/// <summary>The same text as the schedule import gets, a scan included.</summary>
	private static async Task<string> ReadPdfAsync(string fileName, byte[] content, Pseudonymizer pseudonymizer)
	{
		var maskPatterns = RedactedText.Redactor(new Dictionary<string, string>());
		RedactedText Redact(string raw) => maskPatterns(pseudonymizer.ReplaceWithTokens(raw));

		// Expanded, because a replaced name is only placeholder signs until then.
		bool HasText(RedactedText read) => pseudonymizer.Expand(read.Value).Any(char.IsLetter);

		var text = ScheduleFileReader.Read(fileName, new MemoryStream(content), className: "", int.MaxValue, Redact);
		if (!ScheduleFileReader.NamesWeekdays(text))
		{
			if (await ReadPicturesAsync(content) is { } pages)
			{
				var scanned = ScheduleFileReader.ReadScan(pages, int.MaxValue, Redact);
				text = ScheduleFileReader.NamesWeekdays(scanned) || !HasText(text) ? scanned : text;
			}
			else if (HasText(text))
			{
				Console.WriteLine($"Note: {fileName} has no weekdays as text, and its pictures could not be read. Only its text is used.");
			}
		}

		return HasText(text)
			? pseudonymizer.Expand(text.Value)
			: throw new UserError($"No text found in {fileName}. A scan needs Tesseract (with Danish) and Poppler (pdftoppm) on PATH.");
	}

	/// <summary>One page at a time, because the reader stops after 30 seconds and the import's limit of three pages is about waiting.</summary>
	private static async Task<IReadOnlyList<PageContent>?> ReadPicturesAsync(byte[] content)
	{
		var ocr = new ScheduleOcr(NullLogger<ScheduleOcr>.Instance);
		var pages = new List<PageContent>();
		using var document = PdfDocument.Open(content);
		for (var number = 1; number <= document.NumberOfPages; number++)
		{
			using var builder = new PdfDocumentBuilder();
			builder.AddPage(document, number);
			if (await ocr.ReadAsync(builder.Build(), pageCount: 1, CancellationToken.None) is not { } page)
			{
				return null;
			}

			pages.AddRange(page);
		}

		return pages;
	}

	[GeneratedRegex(@"""[^""]*\p{L}{2}[^""]*""|\\\p{L}")]
	private static partial Regex WordsInFormat();
}
