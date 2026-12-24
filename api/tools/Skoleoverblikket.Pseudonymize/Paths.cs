using System.Security.Cryptography;

namespace Skoleoverblikket.Pseudonymize;

/// <summary>Something the developer can fix. Only the message is shown.</summary>
internal sealed class UserError(string message) : Exception(message);

internal static class Paths
{
	/// <summary>Real names, and the files made from them, must never be one `git add` away from a public repo.</summary>
	public static void RefuseGit(string path, string what)
	{
		for (var folder = new DirectoryInfo(Path.GetFullPath(path)); folder is not null; folder = folder.Parent)
		{
			// A link's own parents don't show where it leads. A drive itself can't be asked.
			if (folder.Parent is not null && folder.Exists && folder.ResolveLinkTarget(returnFinalTarget: true) is { } target)
			{
				RefuseGit(target.FullName, what);
			}

			// .git is a file in a worktree.
			if (Path.Exists(Path.Combine(folder.FullName, ".git")))
			{
				throw new UserError($"{what} can't be inside a git repo: {folder.FullName}");
			}
		}
	}

	public static async Task<string> Sha256Async(string path)
	{
		await using var stream = File.OpenRead(path);
		return Convert.ToHexString(await SHA256.HashDataAsync(stream));
	}
}
