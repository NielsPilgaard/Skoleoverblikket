namespace Skoleoverblikket.Api.Storage;

public interface IObjectStorage
{
	Task UploadAsync(string key, string contentType, Stream content, CancellationToken cancellationToken = default);

	Task<string> UploadPublicAsync(string key, string contentType, Stream content, CancellationToken cancellationToken = default);

	/// <summary>
	/// Returns a presigned PUT URL the client can use to upload directly to S3,
	/// and the public URL the file will have after upload.
	/// </summary>
	Task<(string UploadUrl, string PublicUrl)> GeneratePresignedUploadUrlAsync(
		string key, string contentType, long contentLength, TimeSpan expiry, CancellationToken cancellationToken = default);

	/// <summary>
	/// A presigned GET URL for the object at <paramref name="key"/> that stops working after an hour.
	/// Uploaded files are private, so this is how a browser reads one. Lists refetch on focus, so
	/// an open page gets fresh links; an hour covers a preview clicked long after the list loaded.
	/// With <paramref name="downloadAs"/>, opening the link saves the file under that name instead of showing it.
	/// </summary>
	string GetDownloadUrl(string key, string? downloadAs = null);

	Task DeleteAsync(string key, CancellationToken cancellationToken = default);

	/// <summary>Opens the object at <paramref name="key"/> for reading, or returns null if it does not exist.</summary>
	Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken = default);

	/// <summary>Every object key that starts with <paramref name="prefix"/>.</summary>
	IAsyncEnumerable<string> ListKeysAsync(string prefix, CancellationToken cancellationToken = default);

	/// <summary>Deletes every object whose key starts with <paramref name="prefix"/>. Returns how many were deleted.</summary>
	Task<int> DeleteByPrefixAsync(string prefix, CancellationToken cancellationToken = default);

	/// <summary>
	/// Returns the size in bytes of the object at <paramref name="key"/>, or null if it does not exist.
	/// Used to verify a presigned client upload actually landed before trusting its metadata.
	/// </summary>
	Task<long?> GetObjectSizeAsync(string key, CancellationToken cancellationToken = default);

	/// <summary>
	/// Derives the storage key from a public URL previously returned by UploadPublicAsync.
	/// Returns null if the URL does not belong to this storage backend.
	/// </summary>
	string? GetKeyFromPublicUrl(string publicUrl);
}
