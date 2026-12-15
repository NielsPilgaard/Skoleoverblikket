using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Skoleoverblikket.Api.Services;

/// <summary>A word and where it is on its page, in points from the bottom left corner.</summary>
public sealed record PageWord(string Text, double Left, double Bottom, double Right, double Top, double FontSize)
{
	public double Center => (Left + Right) / 2;

	public double Middle => (Bottom + Top) / 2;

	public double Height => Top - Bottom;
}

/// <summary>A piece of a drawn horizontal line, at the height <paramref name="Y"/>.</summary>
public sealed record PageRule(double Left, double Right, double Y);

public sealed record PageContent(IReadOnlyList<PageWord> Words, IReadOnlyList<PageRule> Rules);

/// <summary>
/// Reads the words in a PDF that is only pictures: a scan, or a page printed with "Microsoft Print to PDF".
/// Runs pdftoppm (Poppler) and Tesseract, both installed in the API's image, so the picture never leaves the
/// server. As separate programs they can be stopped, and a broken file can't take the API down. Nothing is
/// written to disk.
/// </summary>
public sealed partial class ScheduleOcr(ILogger<ScheduleOcr> logger)
{
	public const int MaxPages = 3;

	/// <summary>About 340 dpi on A4. A fixed size, so a page that claims to be ten meters wide can't use up the memory.</summary>
	private const int LongSidePixels = 4000;

	private const double PointsPerPixel = 842.0 / LongSidePixels;

	/// <summary>Below this Tesseract is guessing, typically at icons and table lines.</summary>
	private const double MinConfidence = 20;

	/// <summary>For all pages, about 5 seconds each, and for waiting in line. Comes before the language model's own deadline.</summary>
	private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);

	// Reading a page takes a whole CPU core, and the server has few.
	private readonly SemaphoreSlim _oneAtATime = new(1);

	/// <summary>The words on each page. Null when they can't be read, also when the programs aren't installed.</summary>
	public async Task<IReadOnlyList<PageContent>?> ReadAsync(byte[] pdf, int pageCount, CancellationToken cancellationToken)
	{
		using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		deadline.CancelAfter(Deadline);
		var hasTurn = false;
		try
		{
			await _oneAtATime.WaitAsync(deadline.Token);
			hasTurn = true;
			var pages = new List<PageContent>();
			for (var page = 1; page <= pageCount; page++)
			{
				var number = page.ToString(CultureInfo.InvariantCulture);
				var size = LongSidePixels.ToString(CultureInfo.InvariantCulture);
				var picture = await RunAsync("pdftoppm", ["-f", number, "-l", number, "-gray", "-scale-to", size, "-"], pdf, deadline.Token);

				picture = Turn(picture, await DegreesToTurnAsync(picture, deadline.Token));
				var withoutLines = (byte[])picture.Clone();
				var rules = RemoveTableLines(withoutLines);
				var words = await ReadWordsAsync(withoutLines, deadline.Token);
				if (!ScheduleFileReader.NamesWeekdays(words.Select(w => w.Text)))
				{
					// Removing the lines can ruin a dark header with white text.
					words = await ReadWordsAsync(picture, deadline.Token);
				}

				pages.Add(new PageContent(words, rules));
			}

			return pages;
		}
		catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
		{
			// Only the type: the programs' messages can quote the file.
			logger.LogWarning("Could not read the pictures in an imported schedule: {Error}", ex.GetType().Name);
			return null;
		}
		finally
		{
			if (hasTurn)
			{
				_oneAtATime.Release();
			}
		}
	}

	/// <summary>11 is "find as much text as possible, in no order". The other modes expect lines that run across the page.</summary>
	private static async Task<List<PageWord>> ReadWordsAsync(byte[] picture, CancellationToken cancellationToken) =>
		ParseWords(Encoding.UTF8.GetString(
			await RunAsync("tesseract", ["stdin", "stdout", "-l", "dan", "--psm", "11", "tsv"], picture, cancellationToken)));

	/// <summary>How far to turn the page clockwise before its text is upright: a schedule is often scanned sideways.</summary>
	private static async Task<int> DegreesToTurnAsync(byte[] picture, CancellationToken cancellationToken)
	{
		try
		{
			var answer = await RunAsync("tesseract", ["stdin", "stdout", "-l", "osd", "--psm", "0"], picture, cancellationToken);
			return TurnAnswer().Match(Encoding.UTF8.GetString(answer)) is { Success: true } match
				? int.Parse(match.Groups[1].ValueSpan, CultureInfo.InvariantCulture)
				: 0;
		}
		catch (InvalidDataException)
		{
			// Too little text to tell.
			return 0;
		}
	}

	/// <summary>
	/// Paints over the lines between the cells. Tesseract otherwise takes them for part of the words next to them:
	/// the words get too tall to tell the rows apart, and some are misread. Returns the horizontal ones, because they
	/// show where each row ends. Only thin lines with paper around them, because a header can be white text on a dark bar.
	/// </summary>
	private static List<PageRule> RemoveTableLines(byte[] picture)
	{
		// Longer than any letter at this size, and thinner than the strokes of a large title.
		const int MinLength = 120;
		const int MaxThickness = 12;
		const int Edge = 2;

		var (start, width, height) = Size(picture);
		var pixels = picture.AsSpan(start);
		var counts = new int[256];
		foreach (var pixel in pixels)
		{
			counts[pixel]++;
		}

		// The paper is the most common shade.
		var paper = (byte)Array.IndexOf(counts, counts.Max());
		var across = DarkRuns(pixels, paper - 45, height, width, width, 1);
		var down = DarkRuns(pixels, paper - 45, width, height, 1, width);
		var rules = new List<PageRule>();
		for (var i = 0; i < across.Length; i++)
		{
			if (across[i] >= MinLength && down[i] <= MaxThickness && HasPaperAround(i, width, down))
			{
				var (x, y) = (i % width, i / width);
				if (x == 0 || across[i - 1] == 0)
				{
					var end = x;
					while (end < width && across[i - x + end] > 0)
					{
						end++;
					}

					rules.Add(new PageRule(x * PointsPerPixel, end * PointsPerPixel, (LongSidePixels - y) * PointsPerPixel));
				}

				Paint(picture.AsSpan(start), i, width);
			}
			else if (down[i] >= MinLength && across[i] <= MaxThickness && HasPaperAround(i, 1, across))
			{
				Paint(picture.AsSpan(start), i, 1);
			}
		}

		return rules;

		// Most of the pixels on both sides of a line are paper. Between white letters on a dark bar they aren't.
		static bool HasPaperAround(int pixel, int step, byte[] runs)
		{
			var (dark, total) = (0, 0);
			for (var away = -MinLength / 2; away <= MinLength / 2; away += 4)
			{
				var near = pixel + away * step;
				if (near >= 0 && near < runs.Length)
				{
					total++;
					dark += runs[near] > 0 ? 1 : 0;
				}
			}

			return dark * 2 < total;
		}

		// Also the soft edge of the line.
		void Paint(Span<byte> target, int pixel, int step)
		{
			for (var near = pixel - Edge * step; near <= pixel + Edge * step; near += step)
			{
				if (near >= 0 && near < target.Length)
				{
					target[near] = paper;
				}
			}
		}
	}

	/// <summary>For each pixel, how many dark pixels in a row it is part of, up to 255.</summary>
	private static byte[] DarkRuns(ReadOnlySpan<byte> pixels, int darkerThan, int lines, int length, int nextLine, int nextPixel)
	{
		var runs = new byte[lines * length];
		for (var line = 0; line < lines; line++)
		{
			var run = 0;
			for (var i = 0; i <= length; i++)
			{
				var pixel = line * nextLine + i * nextPixel;
				if (i < length && pixels[pixel] < darkerThan)
				{
					run++;
					continue;
				}

				for (var back = 1; back <= run; back++)
				{
					runs[pixel - back * nextPixel] = (byte)Math.Min(run, 255);
				}

				run = 0;
			}
		}

		return runs;
	}

	/// <summary>
	/// Turns a gray picture. It is "P5", width, height and 255, each followed by one space or line break, and then a
	/// byte per pixel.
	/// </summary>
	private static byte[] Turn(byte[] picture, int degrees)
	{
		if (degrees is not (90 or 180 or 270))
		{
			return picture;
		}

		var (start, width, height) = Size(picture);
		var (newWidth, newHeight) = degrees == 180 ? (width, height) : (height, width);
		var newHeader = Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"P5\n{newWidth} {newHeight}\n255\n"));
		var turned = new byte[newHeader.Length + width * height];
		newHeader.CopyTo(turned, 0);
		for (var y = 0; y < height; y++)
		{
			for (var x = 0; x < width; x++)
			{
				var (newX, newY) = degrees switch
				{
					90 => (height - 1 - y, x),
					180 => (width - 1 - x, height - 1 - y),
					_ => (y, width - 1 - x),
				};
				turned[newHeader.Length + newY * newWidth + newX] = picture[start + y * width + x];
			}
		}

		return turned;
	}

	private static (int Start, int Width, int Height) Size(byte[] picture)
	{
		var header = PictureHeader().Match(Encoding.ASCII.GetString(picture, 0, Math.Min(picture.Length, 50)));
		return header.Success
			? (header.Length, int.Parse(header.Groups[1].ValueSpan, CultureInfo.InvariantCulture), int.Parse(header.Groups[2].ValueSpan, CultureInfo.InvariantCulture))
			: throw new InvalidDataException("pdftoppm didn't return a gray picture.");
	}

	private static async Task<byte[]> RunAsync(string program, string[] arguments, byte[] input, CancellationToken cancellationToken)
	{
		var start = new ProcessStartInfo(program, arguments)
		{
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			Environment = { ["OMP_THREAD_LIMIT"] = "1" },
		};
		using var process = Process.Start(start)!;
		try
		{
			using var output = new MemoryStream();
			await Task.WhenAll(
				WriteInputAsync(process, input, cancellationToken),
				process.StandardOutput.BaseStream.CopyToAsync(output, cancellationToken),
				process.StandardError.BaseStream.CopyToAsync(Stream.Null, cancellationToken));
			await process.WaitForExitAsync(cancellationToken);
			return process.ExitCode == 0 ? output.ToArray() : throw new InvalidDataException($"{program} exited with {process.ExitCode}.");
		}
		finally
		{
			if (!process.HasExited)
			{
				process.Kill(entireProcessTree: true);
			}
		}
	}

	private static async Task WriteInputAsync(Process process, byte[] input, CancellationToken cancellationToken)
	{
		try
		{
			await process.StandardInput.BaseStream.WriteAsync(input, cancellationToken);
			process.StandardInput.Close();
		}
		catch (IOException)
		{
			// The program stopped before it had read everything. Its exit code tells why.
		}
	}

	/// <summary>Tab-separated: level, page, block, paragraph, line, word, left, top, width, height, confidence, text.</summary>
	private static List<PageWord> ParseWords(string tsv)
	{
		var words = new List<PageWord>();
		foreach (var line in tsv.Split('\n').Skip(1))
		{
			var fields = line.TrimEnd('\r').Split('\t');
			// Table lines are read as quotes and bars, alone or stuck to a word.
			var text = fields.Length < 12 ? "" : fields[11].Trim(' ', '|', '\'', '"', '‘', '’', '“', '”', '_');
			if (text.Length == 0 || Number(fields[10]) < MinConfidence)
			{
				continue;
			}

			var (left, top) = (Number(fields[6]), LongSidePixels - Number(fields[7]));
			words.Add(new PageWord(
				text,
				left * PointsPerPixel,
				(top - Number(fields[9])) * PointsPerPixel,
				(left + Number(fields[8])) * PointsPerPixel,
				top * PointsPerPixel,
				// A capital letter is about 0.7 of the font's size.
				Number(fields[9]) * PointsPerPixel / 0.7));
		}

		return words;
	}

	private static double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);

	[GeneratedRegex(@"Rotate: (\d+)")]
	private static partial Regex TurnAnswer();

	[GeneratedRegex(@"^P5\s(\d+)\s(\d+)\s255\s")]
	private static partial Regex PictureHeader();
}
