using Amazon.S3;
using Amazon.S3.Model;

namespace LauncherKit.FeedEditor.Storage;

internal sealed record StoredFeed(string Json, string ETag, string? ContentType, string? CacheControl)
{
	public static async Task<StoredFeed> LoadAsync(IAmazonS3 client, R2Settings settings, CancellationToken cancellationToken)
	{
		using var response = await client.GetObjectAsync(
			new GetObjectRequest { BucketName = settings.BucketName, Key = settings.FeedKey }, cancellationToken);
		using var reader = new StreamReader(response.ResponseStream);
		var json = await reader.ReadToEndAsync(cancellationToken);
		return new StoredFeed(json, response.ETag, response.Headers.ContentType, response.Headers.CacheControl);
	}

	public Task<PutObjectResponse> SaveAsync(IAmazonS3 client, R2Settings settings, string json, bool overwrite, CancellationToken cancellationToken)
	{
		var request = new PutObjectRequest
		{
			BucketName = settings.BucketName,
			Key = settings.FeedKey,
			ContentBody = json,
			ContentType = ContentType ?? "application/json",
			IfMatch = overwrite ? null : ETag,
			// R2 does not support streaming (chunked) SigV4 uploads; the feed is small enough to sign whole.
			UseChunkEncoding = false,
		};
		request.Headers.CacheControl = CacheControl;
		return client.PutObjectAsync(request, cancellationToken);
	}
}
