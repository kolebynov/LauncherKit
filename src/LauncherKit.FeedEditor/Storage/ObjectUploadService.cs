using System.Globalization;
using System.Net;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Options;

namespace LauncherKit.FeedEditor.Storage;

public sealed record SignedUploadPart(Uri Url, IReadOnlyDictionary<string, string> Headers);

public sealed class UploadConflictException : Exception
{
	public UploadConflictException()
	{
	}

	public UploadConflictException(string message)
		: base(message)
	{
	}

	public UploadConflictException(string message, Exception innerException)
		: base(message, innerException)
	{
	}
}

/// <summary>Direct-to-bucket uploads. The caller owns the client and the upload lifetime.</summary>
public interface IObjectUploadService
{
	Task EnsureMissingAsync(IAmazonS3 client, string key, CancellationToken cancellationToken);
	Task<ObjectUpload> StartAsync(IAmazonS3 client, string key, long length, string? contentType, CancellationToken cancellationToken);
	Task<SignedUploadPart> SignAsync(IAmazonS3 client, ObjectUpload upload, int partNumber, bool createOnly);
	Task CompleteAsync(IAmazonS3 client, ObjectUpload upload, IReadOnlyList<string?> partETags, bool createOnly, CancellationToken cancellationToken);
	Task AbortAsync(IAmazonS3 client, ObjectUpload upload, CancellationToken cancellationToken);
}

internal sealed class ObjectUploadService(IOptions<R2Settings> settings, ILogger<ObjectUploadService> logger) : IObjectUploadService
{
	private readonly R2Settings _settings = settings.Value;

	public async Task EnsureMissingAsync(IAmazonS3 client, string key, CancellationToken cancellationToken)
	{
		if (await HeadAsync(client, key, cancellationToken) is not null)
		{
			throw new UploadConflictException("The destination already exists.");
		}
	}

	public async Task<ObjectUpload> StartAsync(IAmazonS3 client, string key, long length, string? contentType, CancellationToken cancellationToken)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(key);
		ArgumentOutOfRangeException.ThrowIfNegative(length);
		if (length > ObjectUpload.MaxLength)
		{
			throw new FeedStorageException("Файл слишком большой: R2 допускает не более 10 000 частей по 128 МиБ.");
		}

		contentType = string.IsNullOrEmpty(contentType) ? null : contentType;
		if (length <= ObjectUpload.PartSize)
		{
			return new ObjectUpload(key, length, contentType, UploadId: null, [new UploadPart(1, 0, length)]);
		}

		InitiateMultipartUploadResponse response;
		try
		{
			response = await client.InitiateMultipartUploadAsync(
				new InitiateMultipartUploadRequest { BucketName = _settings.BucketName, Key = key, ContentType = contentType },
				cancellationToken);
		}
		catch (Exception e) when (IsStorageFailure(e, cancellationToken))
		{
			throw UploadFailed(key, e);
		}

		if (string.IsNullOrWhiteSpace(response.UploadId))
		{
			throw new FeedStorageException($"R2 не вернул идентификатор загрузки {_settings.BucketName}/{key}.");
		}

		var partCount = (int)((length + ObjectUpload.PartSize - 1) / ObjectUpload.PartSize);
		var parts = new UploadPart[partCount];
		for (var i = 0; i < partCount; i++)
		{
			var offset = i * ObjectUpload.PartSize;
			parts[i] = new UploadPart(i + 1, offset, Math.Min(ObjectUpload.PartSize, length - offset));
		}

		return new ObjectUpload(key, length, contentType, response.UploadId, parts);
	}

	public async Task<SignedUploadPart> SignAsync(IAmazonS3 client, ObjectUpload upload, int partNumber, bool createOnly)
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(partNumber, 1);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(partNumber, upload.Parts.Count);
		var request = new GetPreSignedUrlRequest
		{
			BucketName = _settings.BucketName,
			Key = upload.Key,
			Verb = HttpVerb.PUT,
			// Issued URLs survive ticket revocation. Sign just before each part and keep that window short.
			Expires = DateTime.UtcNow.AddMinutes(createOnly ? 5 : 60),
			Protocol = _settings.ServiceUrl.Scheme == Uri.UriSchemeHttp ? Protocol.HTTP : Protocol.HTTPS,
		};
		if (upload.UploadId is null)
		{
			request.ContentType = upload.ContentType;
			if (createOnly)
			{
				request.Headers["If-None-Match"] = "*";
			}
		}
		else
		{
			request.UploadId = upload.UploadId;
			request.PartNumber = partNumber;
		}

		if (createOnly)
		{
			request.Headers["Content-Length"] = upload.Parts[partNumber - 1].Length.ToString(CultureInfo.InvariantCulture);
		}

		try
		{
			var url = await client.GetPreSignedURLAsync(request);
			var headers = request.Headers.Keys.ToDictionary(key => key, key => request.Headers[key], StringComparer.OrdinalIgnoreCase);
			return new SignedUploadPart(new Uri(url), headers);
		}
		catch (Exception e) when (IsStorageFailure(e, CancellationToken.None))
		{
			throw UploadFailed(upload.Key, e);
		}
	}

	public async Task CompleteAsync(IAmazonS3 client, ObjectUpload upload, IReadOnlyList<string?> partETags, bool createOnly, CancellationToken cancellationToken)
	{
		ArgumentOutOfRangeException.ThrowIfNotEqual(partETags.Count, upload.Parts.Count);
		if (upload.UploadId is null)
		{
			if (createOnly)
			{
				var stored = await HeadAsync(client, upload.Key, cancellationToken);
				if (stored is null || stored.ContentLength != upload.Length || string.IsNullOrWhiteSpace(stored.ETag) || stored.ETag != partETags[0])
				{
					throw new UploadConflictException("The destination does not match the uploaded object.");
				}
			}

			return;
		}

		if (partETags.Any(string.IsNullOrWhiteSpace))
		{
			throw new FeedStorageException(
				$"R2 не вернул ETag частей {_settings.BucketName}/{upload.Key}: добавьте ETag в ExposeHeaders CORS-правил бакета.");
		}

		try
		{
			await client.CompleteMultipartUploadAsync(
				new CompleteMultipartUploadRequest
				{
					BucketName = _settings.BucketName,
					Key = upload.Key,
					UploadId = upload.UploadId,
					// Only completion publishes the object. The earlier HEAD cannot prevent a concurrent write.
					IfNoneMatch = createOnly ? "*" : null,
					PartETags = [.. upload.Parts.Select(x => new PartETag(x.Number, partETags[x.Number - 1]))],
				},
				cancellationToken);
		}
		catch (AmazonServiceException e) when (createOnly && e.StatusCode is HttpStatusCode.PreconditionFailed or HttpStatusCode.Conflict)
		{
			throw new UploadConflictException("Another writer changed the destination.", e);
		}
		catch (Exception e) when (IsStorageFailure(e, cancellationToken))
		{
			throw UploadFailed(upload.Key, e);
		}
	}

	public async Task AbortAsync(IAmazonS3 client, ObjectUpload upload, CancellationToken cancellationToken)
	{
		if (upload.UploadId is not { } uploadId)
		{
			return;
		}

		try
		{
			await client.AbortMultipartUploadAsync(
				new AbortMultipartUploadRequest { BucketName = _settings.BucketName, Key = upload.Key, UploadId = uploadId },
				cancellationToken);
		}
		catch (Exception e) when (IsStorageFailure(e, cancellationToken))
		{
			// R2 also removes abandoned multipart uploads after a week. SDK messages may contain credentials.
			logger.LogWarning("Failed to abort multipart upload ({ExceptionType})", e.GetType().Name);
		}
	}

	private async Task<GetObjectMetadataResponse?> HeadAsync(IAmazonS3 client, string key, CancellationToken cancellationToken)
	{
		try
		{
			return await client.GetObjectMetadataAsync(
				new GetObjectMetadataRequest { BucketName = _settings.BucketName, Key = key }, cancellationToken);
		}
		catch (AmazonServiceException e) when (e.StatusCode == HttpStatusCode.NotFound && e.ErrorCode != "NoSuchBucket")
		{
			return null;
		}
		catch (Exception e) when (IsStorageFailure(e, cancellationToken))
		{
			throw UploadFailed(key, e);
		}
	}

	private static bool IsStorageFailure(Exception e, CancellationToken cancellationToken) =>
		e is AmazonServiceException or AmazonClientException or HttpRequestException or IOException or TimeoutException
		|| (e is OperationCanceledException && !cancellationToken.IsCancellationRequested);

	private FeedStorageException UploadFailed(string key, Exception e) =>
		new($"Не удалось загрузить файл {_settings.BucketName}/{key}.", e);
}
