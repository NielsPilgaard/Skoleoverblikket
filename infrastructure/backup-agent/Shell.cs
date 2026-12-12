using System.Diagnostics;

namespace Skoleoverblikket.BackupAgent;

public sealed record ShellResult(int ExitCode, IReadOnlyList<string> Output)
{
	public bool Ok => ExitCode == 0;

	public string Tail(int lines = 5) => string.Join('\n', Output.TakeLast(lines));
}

/// <summary>Runs pgBackRest, pg_ctl and friends. Arguments are passed as a list, never through a shell.</summary>
public static class Shell
{
	private const int KeptLines = 2000;

	public static async Task<ShellResult> RunAsync(
		string fileName,
		IEnumerable<string> arguments,
		Action<string>? onLine = null,
		CancellationToken cancellationToken = default,
		IReadOnlyDictionary<string, string?>? environment = null,
		string? input = null,
		Action<string>? onStdout = null)
	{
		using var process = Start(fileName, arguments, environment, redirectInput: input is not null);
		var output = new List<string>();

		// Only the last lines are kept; onStdout sees every stdout line, for output longer than that.
		void Collect(string? line, bool stdout)
		{
			if (line is null)
			{
				return;
			}

			if (stdout)
			{
				onStdout?.Invoke(line);
			}

			lock (output)
			{
				output.Add(line);
				if (output.Count > KeptLines)
				{
					output.RemoveAt(0);
				}
			}

			onLine?.Invoke(line);
		}

		process.OutputDataReceived += (_, e) => Collect(e.Data, stdout: true);
		process.ErrorDataReceived += (_, e) => Collect(e.Data, stdout: false);
		process.BeginOutputReadLine();
		process.BeginErrorReadLine();
		if (input is not null)
		{
			// Secrets (rclone obscure) go in on stdin, never as arguments, which other processes can read.
			await process.StandardInput.WriteAsync(input);
			process.StandardInput.Close();
		}

		try
		{
			await process.WaitForExitAsync(cancellationToken);
		}
		catch (OperationCanceledException)
		{
			process.Kill(entireProcessTree: true);
			throw;
		}

		// WaitForExitAsync can return before the last redirected lines are delivered.
		process.WaitForExit();
		lock (output)
		{
			return new ShellResult(process.ExitCode, [.. output]);
		}
	}

	/// <summary>
	/// Starts a long-running process (pg_receivewal). The caller owns and disposes it.
	/// <paramref name="environment"/> changes the inherited environment: a null value removes the variable.
	/// </summary>
	public static Process Start(string fileName, IEnumerable<string> arguments, IReadOnlyDictionary<string, string?>? environment = null, bool redirectInput = false)
	{
		var info = new ProcessStartInfo(fileName)
		{
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			RedirectStandardInput = redirectInput,
			UseShellExecute = false,
		};
		foreach (var argument in arguments)
		{
			info.ArgumentList.Add(argument);
		}

		foreach (var (name, value) in environment ?? new Dictionary<string, string?>())
		{
			if (value is null)
			{
				info.Environment.Remove(name);
			}
			else
			{
				info.Environment[name] = value;
			}
		}

		return Process.Start(info) ?? throw new InvalidOperationException($"Could not start {fileName}");
	}
}
