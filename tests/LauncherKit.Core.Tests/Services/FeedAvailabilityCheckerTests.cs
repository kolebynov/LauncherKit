using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using LauncherKit.Core.Exceptions;
using LauncherKit.Core.Feed;
using LauncherKit.Core.FileSources;
using LauncherKit.Core.Services;
using LauncherKit.Core.Services.Abstractions;
using LauncherKit.Core.Tests.TestSupport;
using LauncherKit.Infrastructure;

namespace LauncherKit.Core.Tests.Services;

[TestFixture]
public sealed class FeedAvailabilityCheckerTests
{
	private static readonly Uri MainFeedUri = new("https://main.test/");
	private static readonly Uri ProxyFeedUri = new("https://proxy.test/");

	[Test]
	public async Task CheckFeed_MainServerServesTestFile_ReturnsMain()
	{
		// Arrange
		var mocker = CreateMocker();
		DownloadServerFallbackStubs.SingleCheckServer(mocker, DownloadServer.Main, MainFeedUri);
		ConfigureTestFile(mocker, MainFeedUri);
		var sut = mocker.CreateInstance<FeedAvailabilityChecker>();

		// Act
		var result = await sut.CheckFeed(CancellationToken.None);

		// Assert
		Assert.That(result is FeedAvailabilityCheckResult.Main, Is.True);
	}

	[Test]
	public async Task CheckFeed_ProxyServerServesTestFile_ReturnsProxy()
	{
		// Arrange
		var mocker = CreateMocker();
		DownloadServerFallbackStubs.SingleCheckServer(mocker, DownloadServer.Proxy, ProxyFeedUri);
		ConfigureTestFile(mocker, ProxyFeedUri);
		var sut = mocker.CreateInstance<FeedAvailabilityChecker>();

		// Act
		var result = await sut.CheckFeed(CancellationToken.None);

		// Assert
		Assert.That(result is FeedAvailabilityCheckResult.Proxy, Is.True);
	}

	[Test]
	public async Task CheckFeed_BothServersUnavailable_ReturnsUnavailable()
	{
		// Arrange
		var mocker = CreateMocker();
		mocker.GetMock<IDownloadServerFallback>()
			.Setup(x => x.Execute(
				It.IsAny<string>(), It.IsAny<Func<Uri, CancellationToken, Task<bool>>>(), DownloadServer.Main,
				It.IsAny<CancellationToken>()))
			.ThrowsAsync(new DownloadServersUnavailableException(
				new HttpRequestException("main offline"), new HttpRequestException("proxy offline")));
		var sut = mocker.CreateInstance<FeedAvailabilityChecker>();

		// Act
		var result = await sut.CheckFeed(CancellationToken.None);

		// Assert
		Assert.That(result is FeedAvailabilityCheckResult.Unavailable, Is.True);
	}

	[Test]
	public async Task CheckFeed_FailureNotCausedByServer_Propagates()
	{
		// Arrange
		var mocker = CreateMocker();
		mocker.GetMock<IDownloadServerFallback>()
			.Setup(x => x.Execute(
				It.IsAny<string>(), It.IsAny<Func<Uri, CancellationToken, Task<bool>>>(), DownloadServer.Main,
				It.IsAny<CancellationToken>()))
			.ThrowsAsync(new NotEnoughSpaceException("C:", 10, 1));
		var sut = mocker.CreateInstance<FeedAvailabilityChecker>();

		// Act / Assert
		await Assert.ThrowsAsync<NotEnoughSpaceException>(() => sut.CheckFeed(CancellationToken.None));
	}

	[Test]
	public async Task CheckFeed_CallerCancelsDuringTestDownload_PropagatesCancellation()
	{
		// Arrange
		var mocker = CreateMocker();
		using var cts = new CancellationTokenSource();
		DownloadServerFallbackStubs.SingleCheckServer(mocker, DownloadServer.Main, MainFeedUri);
		var source = mocker.GetMock<IFileSource>();
		var readStarted = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
		mocker.GetMock<IFeedFileSourceFactory>()
			.Setup(x => x.Create(It.Is<DownloadInfo>(info => info.S3Path == "Test.zip"), MainFeedUri))
			.Returns(source.Object);
		source.Setup(x => x.OpenStream(null, null, It.IsAny<CancellationToken>()))
			.ReturnsAsync(new BlockingFileStream(readStarted));
		var sut = mocker.CreateInstance<FeedAvailabilityChecker>();

		// Act
		var check = sut.CheckFeed(cts.Token);
		var linkToken = await readStarted.Task;
		cts.Cancel();

		// Assert
		Assert.That(async () => await check, Throws.InstanceOf<OperationCanceledException>());
		Assert.That(linkToken.IsCancellationRequested, Is.True);
	}

	[Test]
	public async Task CheckFeed_CallerCancelsAndNetworkFails_ThrowsCancellation()
	{
		// Arrange
		var mocker = CreateMocker();
		using var cts = new CancellationTokenSource();
		mocker.GetMock<IDownloadServerFallback>()
			.Setup(x => x.Execute(
				It.IsAny<string>(), It.IsAny<Func<Uri, CancellationToken, Task<bool>>>(), DownloadServer.Main,
				It.IsAny<CancellationToken>()))
			.Returns((string _, Func<Uri, CancellationToken, Task<bool>> _, DownloadServer? _, CancellationToken _) =>
			{
				cts.Cancel();
				return Task.FromException<DownloadServerResult<bool>>(new HttpRequestException("connection reset"));
			});
		var sut = mocker.CreateInstance<FeedAvailabilityChecker>();

		// Act
		var exception = await Assert.ThrowsAsync<OperationCanceledException>(() => sut.CheckFeed(cts.Token));

		// Assert
		Assert.That(exception!.CancellationToken, Is.EqualTo(cts.Token));
	}

	[Test]
	public async Task CheckFeed_CallerCancelsAndLocalStorageFails_PropagatesOriginalFailure()
	{
		// Arrange
		var mocker = CreateMocker();
		using var cts = new CancellationTokenSource();
		var storageFailure = new IOException("destination flush failed");
		mocker.GetMock<IDownloadServerFallback>()
			.Setup(x => x.Execute(
				It.IsAny<string>(), It.IsAny<Func<Uri, CancellationToken, Task<bool>>>(), DownloadServer.Main,
				It.IsAny<CancellationToken>()))
			.Returns((string _, Func<Uri, CancellationToken, Task<bool>> _, DownloadServer? _, CancellationToken _) =>
			{
				cts.Cancel();
				return Task.FromException<DownloadServerResult<bool>>(storageFailure);
			});
		var sut = mocker.CreateInstance<FeedAvailabilityChecker>();

		// Act
		var exception = await Assert.ThrowsAsync<IOException>(() => sut.CheckFeed(cts.Token));

		// Assert
		Assert.That(exception, Is.SameAs(storageFailure));
	}

	[Test]
	public async Task CheckFeed_MainTimesOut_TriesProxyAndReturnsProxy()
	{
		// Arrange
		var timeProvider = new FakeTimeProvider();
		var mocker = CreateMocker(timeProvider);
		var urlResolver = mocker.GetMock<IUrlResolver>();
		urlResolver.Setup(x => x.HasProxy(UrlKeys.Feed)).Returns(true);
		urlResolver.Setup(x => x.GetUri(UrlKeys.Feed, DownloadServer.Main)).Returns(MainFeedUri);
		urlResolver.Setup(x => x.GetUri(UrlKeys.Feed, DownloadServer.Proxy)).Returns(ProxyFeedUri);
		urlResolver.SetupProperty(x => x.PreferredServer, DownloadServer.Main);
		mocker.Use<ILogger<DownloadServerFallback>>(NullLogger<DownloadServerFallback>.Instance);
		mocker.Use<IDownloadServerFallback>(mocker.CreateInstance<DownloadServerFallback>(enablePrivate: true));
		var readStarted = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
		var source = mocker.GetMock<IFileSource>();
		mocker.GetMock<IFeedFileSourceFactory>()
			.Setup(x => x.Create(It.Is<DownloadInfo>(info => info.S3Path == "Test.zip"), MainFeedUri))
			.Returns(source.Object);
		mocker.GetMock<IFeedFileSourceFactory>()
			.Setup(x => x.Create(It.Is<DownloadInfo>(info => info.S3Path == "Test.zip"), ProxyFeedUri))
			.Returns(source.Object);
		source.SetupSequence(x => x.OpenStream(null, null, It.IsAny<CancellationToken>()))
			.ReturnsAsync(new BlockingFileStream(readStarted))
			.ReturnsAsync(new MemoryFileStream([1, 2, 3]));
		var sut = mocker.CreateInstance<FeedAvailabilityChecker>();

		// Act
		var check = sut.CheckFeed(CancellationToken.None);
		var timeoutToken = await readStarted.Task;
		timeProvider.Advance(TimeSpan.FromSeconds(15));
		var result = await check;

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(result is FeedAvailabilityCheckResult.Proxy, Is.True);
			Assert.That(timeoutToken.IsCancellationRequested, Is.True);
		});
	}

	private static void ConfigureTestFile(AutoMocker mocker, Uri feedBaseUri)
	{
		var source = mocker.GetMock<IFileSource>();
		mocker.GetMock<IFeedFileSourceFactory>()
			.Setup(x => x.Create(It.Is<DownloadInfo>(info => info.S3Path == "Test.zip"), feedBaseUri))
			.Returns(source.Object);
		source.Setup(x => x.OpenStream(null, null, It.IsAny<CancellationToken>()))
			.ReturnsAsync(new MemoryFileStream([1, 2, 3]));
	}

	private static AutoMocker CreateMocker(TimeProvider? timeProvider = null)
	{
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.Use<ILogger<FeedAvailabilityChecker>>(NullLogger<FeedAvailabilityChecker>.Instance);
		mocker.Use(timeProvider ?? TimeProvider.System);
		return mocker;
	}

	private sealed class MemoryFileStream(byte[] content) : IFileStream
	{
		private readonly MemoryStream _stream = new(content);

		public long Position => _stream.Position;

		public long FileSize => _stream.Length;

		public ValueTask<int> Read(Memory<byte> buffer, CancellationToken cancellationToken) =>
			_stream.ReadAsync(buffer, cancellationToken);

		public ValueTask DisposeAsync() => _stream.DisposeAsync();
	}

	private sealed class BlockingFileStream(TaskCompletionSource<CancellationToken> readStarted) : IFileStream
	{
		public long Position => 0;

		public async ValueTask<int> Read(Memory<byte> buffer, CancellationToken cancellationToken)
		{
			readStarted.TrySetResult(cancellationToken);
			await Task.Delay(Timeout.Infinite, cancellationToken);
			return 0;
		}

		public ValueTask DisposeAsync() => ValueTask.CompletedTask;
	}
}
