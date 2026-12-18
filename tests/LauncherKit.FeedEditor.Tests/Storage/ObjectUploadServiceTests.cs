using System.Net;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using LauncherKit.FeedEditor.Storage;
using LauncherKit.TestSupport;

namespace LauncherKit.FeedEditor.Tests.Storage;

[TestFixture]
public sealed class ObjectUploadServiceTests
{
	private const string Bucket = "launcher";
	private const string Key = "Mods/My Mod [1.0].7z";
	private const long Size = ObjectUpload.PartSize;
	private const string ContentType = "application/x-7z-compressed";

	[TestCase(0L)]
	[TestCase(Size)]
	public async Task StartAsync_FileUpToPartSize_ReturnsSinglePutCoveringWholeFile(long length)
	{
		// Arrange
		var mocker = CreateMocker();
		var sut = mocker.CreateInstance<ObjectUploadService>();

		// Act
		var upload = await sut.StartAsync(mocker.GetMock<IAmazonS3>().Object, Key, length, ContentType, CancellationToken.None);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(upload.UploadId, Is.Null);
			Assert.That(upload.ContentType, Is.EqualTo(ContentType));
			Assert.That(upload.Parts, Is.EqualTo(new[] { new UploadPart(1, 0, length) }));
		});
	}

	[TestCase(Size + 1, 2, 1L)]
	[TestCase((2 * Size) + 5, 3, 5L)]
	[TestCase(ObjectUpload.MaxLength, 10_000, Size)]
	public async Task StartAsync_LargeFile_StartsMultipartUploadWithConsecutiveParts(long length, int count, long lastSize)
	{
		// Arrange
		var mocker = CreateMocker();
		var client = mocker.GetMock<IAmazonS3>();
		client.Setup(x => x.InitiateMultipartUploadAsync(
				It.Is<InitiateMultipartUploadRequest>(r => r.BucketName == Bucket && r.Key == Key && r.ContentType == null), CancellationToken.None))
			.ReturnsAsync(new InitiateMultipartUploadResponse { UploadId = "upload-1" });
		var sut = mocker.CreateInstance<ObjectUploadService>();

		// Act
		var upload = await sut.StartAsync(client.Object, Key, length, contentType: "", CancellationToken.None);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(upload.UploadId, Is.EqualTo("upload-1"));
			Assert.That(upload.Parts, Is.EqualTo(Enumerable.Range(1, count).Select(n => new UploadPart(n, (n - 1) * Size, n == count ? lastSize : Size))));
		});
	}

	[TestCase(ObjectUpload.MaxLength + 1)]
	[TestCase(long.MaxValue)]
	public void StartAsync_TooManyParts_RejectsBeforeStartingMultipartUpload(long length)
	{
		// Arrange
		var mocker = CreateMocker();
		var client = mocker.GetMock<IAmazonS3>();
		var sut = mocker.CreateInstance<ObjectUploadService>();

		// Act & Assert
		Assert.That(async () => await sut.StartAsync(client.Object, Key, length, null, CancellationToken.None), Throws.TypeOf<FeedStorageException>());
		client.VerifyNoOtherCalls();
	}

	[Test]
	public void StartAsync_MultipartUploadRefused_NamesObjectWithoutExposingSdkMessage()
	{
		// Arrange
		var mocker = CreateMocker();
		var client = mocker.GetMock<IAmazonS3>();
		client.Setup(x => x.InitiateMultipartUploadAsync(It.IsAny<InitiateMultipartUploadRequest>(), CancellationToken.None))
			.ThrowsAsync(S3Error(HttpStatusCode.Forbidden));
		var sut = mocker.CreateInstance<ObjectUploadService>();

		// Act & Assert
		Assert.That(async () => await sut.StartAsync(client.Object, Key, Size + 1, null, CancellationToken.None),
			Throws.TypeOf<FeedStorageException>().With.Message.Contains($"{Bucket}/{Key}").And.Message.Not.Contains("sensitive"));
	}

	[TestCase(0L, "0")]
	[TestCase(Size, "134217728")]
	public async Task SignAsync_CreateOnlyPut_SdkSignsConditionLengthAndContentType(long length, string expectedLength)
	{
		// Arrange: exercise the SDK's actual offline SigV4 signer; inspecting the input request cannot prove a header is signed.
		var mocker = CreateMocker();
		using var client = mocker.CreateInstance<R2ClientFactory>().Create("test-key", "test-secret");
		var sut = mocker.CreateInstance<ObjectUploadService>();
		var upload = await sut.StartAsync(client, Key, length, ContentType, CancellationToken.None);

		// Act
		var part = await sut.SignAsync(client, upload, 1, createOnly: true);

		// Assert
		var uri = part.Url;
		var query = QueryHelpers.ParseQuery(uri.Query);
		Assert.Multiple(() =>
		{
			Assert.That(Uri.UnescapeDataString(uri.AbsolutePath), Is.EqualTo($"/{Bucket}/{Key}"));
			Assert.That(query["X-Amz-SignedHeaders"].ToString(), Is.EqualTo("content-length;content-type;host;if-none-match"));
			Assert.That(part.Headers["If-None-Match"], Is.EqualTo("*"));
			Assert.That(part.Headers["Content-Length"], Is.EqualTo(expectedLength));
			Assert.That(part.Headers["Content-Type"], Is.EqualTo(ContentType));
		});
	}

	[TestCase(true, "content-length;host")]
	[TestCase(false, "host")]
	public async Task SignAsync_Multipart_SignsSelectedPartWithoutObjectConditionOrContentType(bool createOnly, string signedHeaders)
	{
		// Arrange
		var mocker = CreateMocker();
		using var client = mocker.CreateInstance<R2ClientFactory>().Create("test-key", "test-secret");
		var sut = mocker.CreateInstance<ObjectUploadService>();

		// Act
		var part = await sut.SignAsync(client, Multipart(), 2, createOnly);

		// Assert
		var query = QueryHelpers.ParseQuery(part.Url.Query);
		Assert.Multiple(() =>
		{
			Assert.That(query["uploadId"].ToString(), Is.EqualTo("upload-1"));
			Assert.That(query["partNumber"].ToString(), Is.EqualTo("2"));
			Assert.That(query["X-Amz-SignedHeaders"].ToString(), Is.EqualTo(signedHeaders));
			Assert.That(part.Headers.GetValueOrDefault("Content-Length"), Is.EqualTo(createOnly ? "1" : null));
		});
	}

	[Test]
	public async Task SignAsync_BrowserPut_SignsPutWithContentTypeButNoPrecondition()
	{
		// Arrange
		var mocker = CreateMocker();
		var client = mocker.GetMock<IAmazonS3>();
		client.Setup(x => x.GetPreSignedURLAsync(It.Is<GetPreSignedUrlRequest>(r => r.BucketName == Bucket && r.Key == Key
			&& r.Verb == HttpVerb.PUT && r.ContentType == ContentType && r.UploadId == null && r.Headers.Count == 1)))
			.ReturnsAsync("https://signed");
		var sut = mocker.CreateInstance<ObjectUploadService>();
		var upload = await sut.StartAsync(client.Object, Key, 3, ContentType, CancellationToken.None);

		// Act
		var part = await sut.SignAsync(client.Object, upload, 1, createOnly: false);

		// Assert
		Assert.That(part.Url.OriginalString, Is.EqualTo("https://signed"));
	}

	[Test]
	public void EnsureMissingAsync_ObjectExists_RejectsDestination()
	{
		// Arrange
		var mocker = CreateMocker();
		SetupHead(mocker, 0, "\"empty\"");
		var sut = mocker.CreateInstance<ObjectUploadService>();

		// Act & Assert
		Assert.That(async () => await sut.EnsureMissingAsync(mocker.GetMock<IAmazonS3>().Object, Key, CancellationToken.None),
			Throws.TypeOf<UploadConflictException>());
	}

	[Test]
	public void EnsureMissingAsync_AccessDenied_DoesNotTreatObjectAsAbsent()
	{
		// Arrange
		var mocker = CreateMocker();
		var client = mocker.GetMock<IAmazonS3>();
		client.Setup(x => x.GetObjectMetadataAsync(It.IsAny<GetObjectMetadataRequest>(), CancellationToken.None))
			.ThrowsAsync(S3Error(HttpStatusCode.Forbidden));
		var sut = mocker.CreateInstance<ObjectUploadService>();

		// Act & Assert
		Assert.That(async () => await sut.EnsureMissingAsync(client.Object, Key, CancellationToken.None),
			Throws.TypeOf<FeedStorageException>().With.InnerException.TypeOf<AmazonS3Exception>());
	}

	[TestCase(2L, "\"etag\"")]
	[TestCase(3L, "\"other\"")]
	public async Task CompleteAsync_DifferentLengthOrETag_RejectsPut(long length, string etag)
	{
		// Arrange
		var mocker = CreateMocker();
		SetupHead(mocker, length, etag);
		var client = mocker.GetMock<IAmazonS3>().Object;
		var sut = mocker.CreateInstance<ObjectUploadService>();
		var upload = await sut.StartAsync(client, Key, 3, ContentType, CancellationToken.None);

		// Act & Assert
		Assert.That(async () => await sut.CompleteAsync(client, upload, ["\"etag\""], true, CancellationToken.None),
			Throws.TypeOf<UploadConflictException>());
	}

	[Test]
	public async Task CompleteAsync_NoPutAfterPreflight_RejectsMissingObject()
	{
		// Arrange
		var mocker = CreateMocker();
		var client = mocker.GetMock<IAmazonS3>();
		client.Setup(x => x.GetObjectMetadataAsync(It.IsAny<GetObjectMetadataRequest>(), CancellationToken.None))
			.ThrowsAsync(S3Error(HttpStatusCode.NotFound));
		var sut = mocker.CreateInstance<ObjectUploadService>();
		await sut.EnsureMissingAsync(client.Object, Key, CancellationToken.None);
		var upload = await sut.StartAsync(client.Object, Key, 0, ContentType, CancellationToken.None);

		// Act & Assert
		Assert.That(async () => await sut.CompleteAsync(client.Object, upload, ["\"etag\""], true, CancellationToken.None),
			Throws.TypeOf<UploadConflictException>());
	}

	[TestCase(true)]
	[TestCase(false)]
	public async Task CompleteAsync_SinglePut_VerifiesOnlyCreateOnlyUploads(bool createOnly)
	{
		// Arrange
		var mocker = CreateMocker();
		SetupHead(mocker, 3, "\"etag\"");
		var client = mocker.GetMock<IAmazonS3>();
		var sut = mocker.CreateInstance<ObjectUploadService>();
		var upload = await sut.StartAsync(client.Object, Key, 3, ContentType, CancellationToken.None);

		// Act
		await sut.CompleteAsync(client.Object, upload, [createOnly ? "\"etag\"" : null], createOnly, CancellationToken.None);

		// Assert
		client.Verify(x => x.GetObjectMetadataAsync(It.IsAny<GetObjectMetadataRequest>(), CancellationToken.None), createOnly ? Times.Once() : Times.Never());
	}

	[TestCase(true, "*")]
	[TestCase(false, null)]
	public async Task CompleteAsync_MultipartUpload_SendsOrderedETagsAndAppliesWritePolicy(bool createOnly, string? condition)
	{
		// Arrange
		var mocker = CreateMocker();
		var client = mocker.GetMock<IAmazonS3>();
		CompleteMultipartUploadRequest? complete = null;
		client.Setup(x => x.CompleteMultipartUploadAsync(It.IsAny<CompleteMultipartUploadRequest>(), CancellationToken.None))
			.Callback<CompleteMultipartUploadRequest, CancellationToken>((r, _) => complete = r)
			.ReturnsAsync(new CompleteMultipartUploadResponse());
		var sut = mocker.CreateInstance<ObjectUploadService>();

		// Act
		await sut.CompleteAsync(client.Object, Multipart(), ["\"part-1\"", "\"part-2\""], createOnly, CancellationToken.None);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That((complete!.BucketName, complete.Key, complete.UploadId), Is.EqualTo((Bucket, Key, "upload-1")));
			Assert.That(complete.IfNoneMatch, Is.EqualTo(condition));
			Assert.That(complete.PartETags.Select(x => (x.PartNumber, x.ETag)), Is.EqualTo(new[] { (1, "\"part-1\""), (2, "\"part-2\"") }));
		});
	}

	[TestCase(HttpStatusCode.PreconditionFailed)]
	[TestCase(HttpStatusCode.Conflict)]
	public void CompleteAsync_ConcurrentWriter_ReportsConflictWithoutOverwriting(HttpStatusCode status)
	{
		// Arrange
		var mocker = CreateMocker();
		var client = mocker.GetMock<IAmazonS3>();
		client.Setup(x => x.CompleteMultipartUploadAsync(It.Is<CompleteMultipartUploadRequest>(r => r.IfNoneMatch == "*"), CancellationToken.None))
			.ThrowsAsync(S3Error(status));
		var sut = mocker.CreateInstance<ObjectUploadService>();

		// Act & Assert
		Assert.That(async () => await sut.CompleteAsync(client.Object, Multipart(), ["one", "two"], true, CancellationToken.None),
			Throws.TypeOf<UploadConflictException>());
		client.Verify(x => x.CompleteMultipartUploadAsync(It.IsAny<CompleteMultipartUploadRequest>(), CancellationToken.None), Times.Once);
	}

	[Test]
	public void CompleteAsync_PartETagNotExposed_ExplainsCorsWithoutCompleting()
	{
		// Arrange
		var mocker = CreateMocker();
		var client = mocker.GetMock<IAmazonS3>();
		var sut = mocker.CreateInstance<ObjectUploadService>();

		// Act & Assert
		Assert.That(async () => await sut.CompleteAsync(client.Object, Multipart(), ["one", null], false, CancellationToken.None),
			Throws.TypeOf<FeedStorageException>().With.Message.Contains("CORS"));
		client.VerifyNoOtherCalls();
	}

	[Test]
	public async Task AbortAsync_AbortRefused_AttemptsCleanupWithoutMaskingUploadFailure()
	{
		// Arrange
		var mocker = CreateMocker();
		var client = mocker.GetMock<IAmazonS3>();
		client.Setup(x => x.AbortMultipartUploadAsync(
				It.Is<AbortMultipartUploadRequest>(r => r.BucketName == Bucket && r.Key == Key && r.UploadId == "upload-1"), CancellationToken.None))
			.ThrowsAsync(S3Error(HttpStatusCode.InternalServerError));
		var sut = mocker.CreateInstance<ObjectUploadService>();

		// Act
		await sut.AbortAsync(client.Object, Multipart(), CancellationToken.None);

		// Assert
		client.Verify(x => x.AbortMultipartUploadAsync(It.IsAny<AbortMultipartUploadRequest>(), CancellationToken.None), Times.Once);
	}

	private static ObjectUpload Multipart() =>
		new(Key, Size + 1, ContentType, "upload-1", [new UploadPart(1, 0, Size), new UploadPart(2, Size, 1)]);

	private static void SetupHead(AutoMocker mocker, long length, string etag) =>
		mocker.GetMock<IAmazonS3>().Setup(x => x.GetObjectMetadataAsync(
				It.Is<GetObjectMetadataRequest>(r => r.BucketName == Bucket && r.Key == Key), CancellationToken.None))
			.ReturnsAsync(new GetObjectMetadataResponse { ContentLength = length, ETag = etag });

	private static AutoMocker CreateMocker()
	{
		var mocker = new AutoMocker(MockBehavior.Strict);
		OptionsStubs.Options(mocker, new R2Settings { ServiceUrl = new Uri("https://account.r2.test"), BucketName = Bucket, FeedKey = "feed.json" });
		mocker.Use<ILogger<ObjectUploadService>>(NullLogger<ObjectUploadService>.Instance);
		return mocker;
	}

	private static AmazonS3Exception S3Error(HttpStatusCode statusCode) =>
		new("sensitive", ErrorType.Sender, statusCode.ToString(), "request-id", statusCode);
}
