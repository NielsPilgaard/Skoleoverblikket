using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Options;
using System.Net;
using System.Runtime.CompilerServices;

namespace Skoleoverblikket.Api.Storage;

public sealed class S3ObjectStorage(IAmazonS3 s3, IOptions<S3Options> opts) : IObjectStorage, IDisposable
{
	private readonly S3Options _options = opts.Value;

	// SigV4 signs the Host header, so sign for the host the browser talks to. In the docker-compose
	// stack the API reaches S3 at silo:9000 but the browser at localhost:9000. Presigning is local;
	// this client never sends a request. One per scope, so a file list doesn't build one per file.
	private AmazonS3Client? _signer;
	private AmazonS3Client Signer => _signer ??= S3Extensions.CreateClient(_options, _options.PublicEndpoint);

	// The SDK defaults presigned URLs to https whatever the ServiceURL says.
	private Protocol PublicProtocol =>
		new Uri(_options.PublicEndpoint).Scheme == Uri.UriSchemeHttp ? Protocol.HTTP : Protocol.HTTPS;

	public void Dispose() => _signer?.Dispose();

	public async Task UploadAsync(string key, string contentType, Stream content, CancellationToken cancellationToken = default)
	{
		var request = new PutObjectRequest
		{
			BucketName = _options.DefaultBucketName,
			Key = key,
			InputStream = content,
			ContentType = contentType,
			CannedACL = S3CannedACL.NoACL,
		};

		await s3.PutObjectAsync(request, cancellationToken);
	}

	public async Task<string> UploadPublicAsync(string key, string contentType, Stream content, CancellationToken cancellationToken = default)
	{
		var request = new PutObjectRequest
		{
			BucketName = _options.DefaultBucketName,
			Key = key,
			InputStream = content,
			ContentType = contentType,
			CannedACL = S3CannedACL.PublicRead,
		};

		await s3.PutObjectAsync(request, cancellationToken);

		return BuildPublicUrl(key);
	}

	public Task<(string UploadUrl, string PublicUrl)> GeneratePresignedUploadUrlAsync(
		string key, string contentType, long contentLength, TimeSpan expiry, CancellationToken cancellationToken = default)
	{
		var request = new GetPreSignedUrlRequest
		{
			BucketName = _options.DefaultBucketName,
			Key = key,
			Verb = HttpVerb.PUT,
			Expires = DateTime.UtcNow.Add(expiry),
			ContentType = contentType,
			Protocol = PublicProtocol,
		};

		// Signing the length makes S3 reject an upload of any other size, so the size checked against
		// the limit and quota at presign time is the size that gets stored.
		request.Headers.ContentLength = contentLength;

		var uploadUrl = Signer.GetPreSignedURL(request);
		var publicUrl = BuildPublicUrl(key);

		return Task.FromResult((uploadUrl, publicUrl));
	}

	public string GetDownloadUrl(string key, string? downloadAs = null)
	{
		var request = new GetPreSignedUrlRequest
		{
			BucketName = _options.DefaultBucketName,
			Key = key,
			Verb = HttpVerb.GET,
			Expires = DateTime.UtcNow.AddHours(1),
			Protocol = PublicProtocol,
		};

		// An SVG opened as a page runs its scripts (on the storage origin), so it always downloads.
		// Content-Disposition doesn't stop an <img> from showing it.
		if (downloadAs is not null || key.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
		{
			request.ResponseHeaderOverrides = new ResponseHeaderOverrides
			{
				ContentDisposition = AttachmentDisposition(downloadAs ?? Path.GetFileName(key)),
			};
		}

		return Signer.GetPreSignedURL(request);
	}

	// RFC 6266: filename* carries the real (e.g. Danish) name, filename an ASCII fallback.
	private static string AttachmentDisposition(string fileName)
	{
		var ascii = new string(fileName.Select(c => c is >= ' ' and < '\x7f' and not '"' and not '\\' ? c : '_').ToArray());
		return $"attachment; filename=\"{ascii}\"; filename*=UTF-8''{Uri.EscapeDataString(fileName)}";
	}

	public async Task DeleteAsync(string key, CancellationToken cancellationToken = default)
	{
		await s3.DeleteObjectAsync(_options.DefaultBucketName, key, cancellationToken);
	}

	public async Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken = default)
	{
		try
		{
			var response = await s3.GetObjectAsync(_options.DefaultBucketName, key, cancellationToken);
			return response.ResponseStream;
		}
		catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound)
		{
			return null;
		}
	}

	public async IAsyncEnumerable<string> ListKeysAsync(string prefix, [EnumeratorCancellation] CancellationToken cancellationToken = default)
	{
		// An empty prefix would list the whole bucket, across every school.
		ArgumentException.ThrowIfNullOrWhiteSpace(prefix);

		var request = new ListObjectsV2Request { BucketName = _options.DefaultBucketName, Prefix = prefix };
		ListObjectsV2Response page;
		do
		{
			page = await s3.ListObjectsV2Async(request, cancellationToken);
			foreach (var o in page.S3Objects ?? [])
			{
				yield return o.Key;
			}

			request.ContinuationToken = page.NextContinuationToken;
		}
		while (page.IsTruncated == true);
	}

	public async Task<int> DeleteByPrefixAsync(string prefix, CancellationToken cancellationToken = default)
	{
		// An empty prefix would match the whole bucket.
		ArgumentException.ThrowIfNullOrWhiteSpace(prefix);

		var deleted = 0;
		var request = new ListObjectsV2Request { BucketName = _options.DefaultBucketName, Prefix = prefix };
		ListObjectsV2Response page;
		do
		{
			page = await s3.ListObjectsV2Async(request, cancellationToken);
			if (page.S3Objects is { Count: > 0 } objects)
			{
				var response = await s3.DeleteObjectsAsync(new DeleteObjectsRequest
				{
					BucketName = _options.DefaultBucketName,
					Objects = objects.Select(o => new KeyVersion { Key = o.Key }).ToList(),
				}, cancellationToken);

				if (response.DeleteErrors is { Count: > 0 } errors)
				{
					throw new InvalidOperationException(
						$"Could not delete {errors.Count} object(s) under '{prefix}', first: {errors[0].Key} ({errors[0].Code})");
				}

				deleted += objects.Count;
			}

			request.ContinuationToken = page.NextContinuationToken;
		}
		while (page.IsTruncated == true);

		return deleted;
	}

	public async Task<long?> GetObjectSizeAsync(string key, CancellationToken cancellationToken = default)
	{
		try
		{
			var response = await s3.GetObjectMetadataAsync(_options.DefaultBucketName, key, cancellationToken);
			return response.ContentLength;
		}
		catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound)
		{
			return null;
		}
	}

	public string? GetKeyFromPublicUrl(string publicUrl)
	{
		var prefix = $"{_options.SanitizedPublicEndpoint}/{_options.DefaultBucketName}/";

		return !publicUrl.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
				? null
				: WebUtility.UrlDecode(publicUrl[prefix.Length..]);
	}

	private string BuildPublicUrl(string key)
	{
		var encoded = string.Join("/", key.TrimStart('/').Split('/').Select(Uri.EscapeDataString));
		return $"{_options.SanitizedPublicEndpoint}/{_options.DefaultBucketName}/{encoded}";
	}
}
