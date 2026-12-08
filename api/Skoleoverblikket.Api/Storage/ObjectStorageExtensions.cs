namespace Skoleoverblikket.Api.Storage;

public static class ObjectStorageExtensions
{
	/// <summary>
	/// Turns a stored plain bucket URL (avatars, the school logo) into a signed link the browser can
	/// load, since the bucket doesn't serve unsigned reads. A URL that isn't in our bucket comes back as is.
	/// </summary>
	public static string? SignedUrl(this IObjectStorage storage, string? storedUrl) =>
		storedUrl is not null && storage.GetKeyFromPublicUrl(storedUrl) is { } key
			? storage.GetDownloadUrl(key)
			: storedUrl;
}
