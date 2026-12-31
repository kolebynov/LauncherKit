using System.Net;
using System.Net.Sockets;
using System.Text;
using LauncherKit.Core.Extensions;
using LauncherKit.Core.Services;
using LauncherKit.Core.Services.Abstractions;
using LauncherKit.Core.Utils;
using LauncherKit.TestSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using NuGet.Versioning;
using Polly.Timeout;
using RichardSzalay.MockHttp;

namespace LauncherKit.Core.Tests.Services;

[TestFixture]
public sealed class FeedScreenshotLoaderTests
{
	private const string FeedRoot = "https://feed.test/feed/";
	private const string MainFeedRoot = "https://main.example/feed/";
	private const string ProxyFeedRoot = "https://proxy.example/feed/";

	[Test]
	public async Task Load_ValidPath_ReturnsResponseBytes()
	{
		// Arrange
		var bytes = new byte[] { 1, 2, 3, 4 };
		using var handler = MockHttpClientFactory.StrictHandler();
		var request = handler.When(HttpMethod.Get, FeedRoot + "Shots/a.png")
			.Respond("image/png", _ => new MemoryStream(bytes));
		var mocker = CreateUnitMocker(handler);
		var sut = mocker.CreateInstance<FeedScreenshotLoader>();

		// Act
		var result = await sut.Load("Shots/a.png", CancellationToken.None);

		// Assert
		Assert.That(result, Is.EqualTo(bytes));
		Assert.That(handler.GetMatchCount(request), Is.EqualTo(1));
	}

	[TestCase("Shots/a%20b.png", "/feed/Shots/a%2520b.png")]
	[TestCase("Shots/a b.png", "/feed/Shots/a%20b.png")]
	[TestCase("Shots/%D0%BC.png", "/feed/Shots/%25D0%25BC.png")]
	public async Task Load_ObjectKeyPath_RequestsExactBucketKeyPath(string path, string expectedFeedPath)
	{
		// Arrange
		var bytes = new byte[] { 9, 8, 7 };
		Uri? requested = null;
		using var handler = MockHttpClientFactory.StrictHandler();
		handler.When(HttpMethod.Get, "https://main.example" + expectedFeedPath).Respond(request =>
		{
			requested = request.RequestUri;
			return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
		});
		await using var provider = BuildProvider(handler);
		var sut = provider.GetRequiredService<IFeedScreenshotLoader>();

		// Act
		var result = await sut.Load(path, CancellationToken.None);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(result, Is.EqualTo(bytes));
			Assert.That(requested, Is.Not.Null);
			Assert.That(requested!.AbsolutePath, Is.EqualTo(expectedFeedPath));
		});
	}

	[TestCase("")]
	[TestCase(" ")]
	[TestCase("https://evil.test/Shots/a.png")]
	[TestCase("/Shots/a.png")]
	[TestCase("//evil.test/Shots/a.png")]
	[TestCase("Shots/../a.png")]
	[TestCase("Shots%2Fa.png")]
	[TestCase("Shots\\a.png")]
	[TestCase("Shots/a.png?x=1")]
	[TestCase("Shots/a.png#fragment")]
	public async Task Load_UnsafePath_ThrowsArgumentExceptionWithoutRequest(string path)
	{
		// Arrange
		using var handler = MockHttpClientFactory.StrictHandler();
		var mocker = CreateUnitMocker(handler);
		var sut = mocker.CreateInstance<FeedScreenshotLoader>();

		// Act & Assert
		Assert.That(async () => await sut.Load(path, CancellationToken.None), Throws.ArgumentException);
	}

	[Test]
	public async Task Load_NullPath_ThrowsArgumentExceptionWithoutRequest()
	{
		// Arrange
		using var handler = MockHttpClientFactory.StrictHandler();
		var mocker = CreateUnitMocker(handler);
		var sut = mocker.CreateInstance<FeedScreenshotLoader>();

		// Act & Assert
		Assert.That(async () => await sut.Load(null!, CancellationToken.None), Throws.ArgumentException);
	}

	[Test]
	public async Task Load_HttpErrorStatus_ThrowsHttpRequestException()
	{
		// Arrange
		using var handler = MockHttpClientFactory.StrictHandler();
		handler.When(HttpMethod.Get, FeedRoot + "Shots/a.png").Respond(HttpStatusCode.NotFound);
		var mocker = CreateUnitMocker(handler);
		var sut = mocker.CreateInstance<FeedScreenshotLoader>();

		// Act & Assert
		Assert.That(async () => await sut.Load("Shots/a.png", CancellationToken.None),
			Throws.InstanceOf<HttpRequestException>());
	}

	[Test]
	public async Task Load_EmptyBody_ThrowsInvalidDataException()
	{
		// Arrange
		using var handler = MockHttpClientFactory.StrictHandler();
		handler.When(HttpMethod.Get, FeedRoot + "Shots/a.png").Respond("image/png", _ => new MemoryStream());
		var mocker = CreateUnitMocker(handler);
		var sut = mocker.CreateInstance<FeedScreenshotLoader>();

		// Act & Assert
		Assert.That(async () => await sut.Load("Shots/a.png", CancellationToken.None),
			Throws.InstanceOf<InvalidDataException>());
	}

	[Test]
	public async Task Load_NetworkFailure_Propagates()
	{
		// Arrange
		using var handler = MockHttpClientFactory.StrictHandler();
		handler.When(HttpMethod.Get, FeedRoot + "Shots/a.png").Throw(new HttpRequestException("offline"));
		var mocker = CreateUnitMocker(handler);
		var sut = mocker.CreateInstance<FeedScreenshotLoader>();

		// Act & Assert
		Assert.That(async () => await sut.Load("Shots/a.png", CancellationToken.None),
			Throws.InstanceOf<HttpRequestException>().With.Message.EqualTo("offline"));
	}

	[Test]
	public async Task Load_CancelledToken_ThrowsOperationCanceledException()
	{
		// Arrange
		using var handler = MockHttpClientFactory.StrictHandler();
		var mocker = CreateUnitMocker(handler);
		var sut = mocker.CreateInstance<FeedScreenshotLoader>();
		using var cancellation = new CancellationTokenSource();
		await cancellation.CancelAsync();

		// Act & Assert
		Assert.That(async () => await sut.Load("Shots/a.png", cancellation.Token),
			Throws.InstanceOf<OperationCanceledException>());
	}

	[Test]
	public async Task Load_DiRegistered_IsSingletonAndUsesFeedBearerAndPreferredServerAtCallTime()
	{
		// Arrange
		var bytes = new byte[] { 5, 6, 7 };
		using var handler = MockHttpClientFactory.StrictHandler();
		Uri? proxyUri = null;
		string? proxyScheme = null;
		string? proxyParameter = null;
		var proxyUserAgents = new List<string>();
		handler.When(HttpMethod.Get, ProxyFeedRoot + "Shots/a.png").Respond(request =>
		{
			proxyUri = request.RequestUri;
			proxyScheme = request.Headers.Authorization?.Scheme;
			proxyParameter = request.Headers.Authorization?.Parameter;
			proxyUserAgents.Add(request.Headers.UserAgent.ToString());
			return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
		});
		Uri? mainUri = null;
		handler.When(HttpMethod.Get, MainFeedRoot + "Shots/a.png").Respond(request =>
		{
			mainUri = request.RequestUri;
			return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
		});
		await using var provider = BuildProvider(handler, proxyUrl: ProxyFeedRoot);
		var sut = provider.GetRequiredService<IFeedScreenshotLoader>();
		await using var scope = provider.CreateAsyncScope();
		var urlResolver = provider.GetRequiredService<IUrlResolver>();

		// Act
		urlResolver.PreferredServer = DownloadServer.Proxy;
		var proxyResult = await sut.Load("Shots/a.png", CancellationToken.None);
		urlResolver.PreferredServer = DownloadServer.Main;
		var mainResult = await sut.Load("Shots/a.png", CancellationToken.None);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(sut, Is.TypeOf<FeedScreenshotLoader>());
			Assert.That(scope.ServiceProvider.GetRequiredService<IFeedScreenshotLoader>(), Is.SameAs(sut));
			Assert.That(proxyResult, Is.EqualTo(bytes));
			Assert.That(mainResult, Is.EqualTo(bytes));
			Assert.That(proxyUri, Is.EqualTo(new Uri(ProxyFeedRoot + "Shots/a.png")));
			Assert.That(mainUri, Is.EqualTo(new Uri(MainFeedRoot + "Shots/a.png")));
			Assert.That(proxyScheme, Is.EqualTo("Bearer"));
			Assert.That(proxyParameter, Is.EqualTo("feed-token"));
			Assert.That(proxyUserAgents.Single(), Does.Contain("ExampleLauncher").And.Contain("1.0.0"));
		});
	}

	[Test]
	public async Task Load_DeclaredBodyOverLimit_ThrowsHttpRequestExceptionWithoutReadingBody()
	{
		// Arrange
		var stream = new RepeatingStream(10);
		using var handler = MockHttpClientFactory.StrictHandler();
		handler.When(HttpMethod.Get, MainFeedRoot + "Shots/a.png").Respond(_ =>
		{
			var content = new StreamContent(stream);
			content.Headers.ContentLength = FeedScreenshotLoader.MaxEncodedBytes + 1L;
			return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
		});
		await using var provider = BuildProvider(handler);
		var sut = provider.GetRequiredService<IFeedScreenshotLoader>();

		// Act & Assert
		Assert.That(async () => await sut.Load("Shots/a.png", CancellationToken.None),
			Throws.TypeOf<HttpRequestException>().With.Property(nameof(HttpRequestException.HttpRequestError))
				.EqualTo(HttpRequestError.ConfigurationLimitExceeded));
		Assert.That(stream.BytesRead, Is.Zero);
	}

	[Test]
	public async Task Load_OffOriginResolvedUri_ThrowsArgumentExceptionWithoutRequest()
	{
		// Arrange
		using var handler = MockHttpClientFactory.StrictHandler();
		var mocker = new AutoMocker(MockBehavior.Strict);
		var feedUtils = mocker.GetMock<IFeedUtils>();
		feedUtils.Setup(x => x.GetUri(string.Empty)).Returns(new Uri(FeedRoot));
		feedUtils.Setup(x => x.GetUri("Shots/a.png")).Returns(new Uri("https://evil.test/Shots/a.png"));
		MockHttpClientFactory.Factory(mocker, AppConstants.ScreenshotHttpClient, handler);
		var sut = mocker.CreateInstance<FeedScreenshotLoader>();

		// Act & Assert
		Assert.That(async () => await sut.Load("Shots/a.png", CancellationToken.None), Throws.ArgumentException);
	}

	[Test]
	public async Task Load_BodyAtLimit_ReturnsWholeBody()
	{
		// Arrange
		var bytes = new byte[FeedScreenshotLoader.MaxEncodedBytes];
		bytes[0] = 1;
		bytes[^1] = 2;
		using var handler = MockHttpClientFactory.StrictHandler();
		handler.When(HttpMethod.Get, MainFeedRoot + "Shots/a.png")
			.Respond(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
		await using var provider = BuildProvider(handler);
		var sut = provider.GetRequiredService<IFeedScreenshotLoader>();

		// Act
		var result = await sut.Load("Shots/a.png", CancellationToken.None);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(result, Has.Length.EqualTo(FeedScreenshotLoader.MaxEncodedBytes));
			Assert.That(result[0], Is.EqualTo(1));
			Assert.That(result[^1], Is.EqualTo(2));
		});
	}

	[Test]
	public async Task Load_StreamedBodyOverLimit_ThrowsHttpRequestExceptionAndStopsReading()
	{
		// Arrange
		var stream = new RepeatingStream(FeedScreenshotLoader.MaxEncodedBytes + 1L);
		long? declaredLength = 0;
		using var handler = MockHttpClientFactory.StrictHandler();
		handler.When(HttpMethod.Get, MainFeedRoot + "Shots/a.png").Respond(_ =>
		{
			var content = new StreamContent(stream);
			declaredLength = content.Headers.ContentLength;
			return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
		});
		await using var provider = BuildProvider(handler);
		var sut = provider.GetRequiredService<IFeedScreenshotLoader>();

		// Act & Assert
		Assert.That(async () => await sut.Load("Shots/a.png", CancellationToken.None),
			Throws.TypeOf<HttpRequestException>().With.Property(nameof(HttpRequestException.HttpRequestError))
				.EqualTo(HttpRequestError.ConfigurationLimitExceeded));
		Assert.Multiple(() =>
		{
			Assert.That(declaredLength, Is.Null);
			Assert.That(stream.BytesRead, Is.LessThanOrEqualTo(FeedScreenshotLoader.MaxEncodedBytes + 64 * 1024L));
		});
	}

	[Test]
	public async Task Load_ErrorResponseBodyOverLimit_ThrowsHttpRequestExceptionWithoutRetry()
	{
		// Arrange
		var stream = new RepeatingStream(FeedScreenshotLoader.MaxEncodedBytes + 1L);
		using var handler = MockHttpClientFactory.StrictHandler();
		var request = handler.When(HttpMethod.Get, MainFeedRoot + "Shots/a.png").Respond(_ =>
			new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StreamContent(stream) });
		await using var provider = BuildProvider(handler);
		var sut = provider.GetRequiredService<IFeedScreenshotLoader>();

		// Act & Assert
		Assert.That(async () => await sut.Load("Shots/a.png", CancellationToken.None),
			Throws.TypeOf<HttpRequestException>().With.Property(nameof(HttpRequestException.HttpRequestError))
				.EqualTo(HttpRequestError.ConfigurationLimitExceeded));
		Assert.That(handler.GetMatchCount(request), Is.EqualTo(1));
	}

	[Test]
	public async Task Load_ErrorResponseWithSmallBody_ThrowsHttpRequestException()
	{
		// Arrange
		using var handler = MockHttpClientFactory.StrictHandler();
		handler.When(HttpMethod.Get, MainFeedRoot + "Shots/a.png").Respond(HttpStatusCode.BadGateway);
		await using var provider = BuildProvider(handler);
		var sut = provider.GetRequiredService<IFeedScreenshotLoader>();

		// Act & Assert
		Assert.That(async () => await sut.Load("Shots/a.png", CancellationToken.None),
			Throws.InstanceOf<HttpRequestException>());
	}

	[Test]
	public async Task Load_RedirectResponse_IsNotFollowedAndThrowsHttpRequestException()
	{
		// Arrange: the real ScreenshotClient SocketsHttpHandler must not follow the redirect to another path.
		using var listener = new TcpListener(IPAddress.Loopback, 0);
		listener.Start();
		var port = ((IPEndPoint)listener.LocalEndpoint).Port;
		using var serverCancellation = new CancellationTokenSource();
		var requestCount = 0;
		var serverTask = Task.Run(async () =>
		{
			try
			{
				while (!serverCancellation.IsCancellationRequested)
				{
					using var client = await listener.AcceptTcpClientAsync(serverCancellation.Token);
					Interlocked.Increment(ref requestCount);
					using var stream = client.GetStream();
					var buffer = new byte[4096];
					var request = new StringBuilder();
					while (!request.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
					{
						var read = await stream.ReadAsync(buffer, serverCancellation.Token);
						if (read == 0)
						{
							break;
						}
						request.Append(Encoding.ASCII.GetString(buffer, 0, read));
					}
					var path = request.ToString().Split("\r\n", 2)[0].Split(' ')[1];
					var response = path == "/feed/Shots/a.png"
						? "HTTP/1.1 302 Found\r\nLocation: /redirected.png\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
						: "HTTP/1.1 200 OK\r\nContent-Type: image/png\r\nContent-Length: 3\r\nConnection: close\r\n\r\nabc";
					await stream.WriteAsync(Encoding.ASCII.GetBytes(response), serverCancellation.Token);
					await stream.FlushAsync(serverCancellation.Token);
				}
			}
			catch (OperationCanceledException)
			{
			}
			catch (IOException)
			{
			}
			catch (SocketException)
			{
			}
			catch (ObjectDisposedException)
			{
			}
		});
		await using var provider = BuildProvider(mainUrl: $"http://127.0.0.1:{port}/feed/");
		var sut = provider.GetRequiredService<IFeedScreenshotLoader>();

		try
		{
			// Act & Assert
			Assert.That(async () => await sut.Load("Shots/a.png", CancellationToken.None),
				Throws.InstanceOf<HttpRequestException>());
			Assert.That(Volatile.Read(ref requestCount), Is.EqualTo(1));
		}
		finally
		{
			await serverCancellation.CancelAsync();
			listener.Stop();
			await serverTask.WaitAsync(TimeSpan.FromSeconds(5));
		}
	}

	[Test]
	public async Task Load_StalledBody_TimesOutThroughPipeline()
	{
		// Arrange
		var timeProvider = new FakeTimeProvider();
		var bodyReadStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		await using var provider = BuildProvider(new StallingBodyHandler(bodyReadStarted), timeProvider);
		var sut = provider.GetRequiredService<IFeedScreenshotLoader>();

		// Act
		var load = sut.Load("Shots/a.png", CancellationToken.None);
		await bodyReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
		timeProvider.Advance(TimeSpan.FromSeconds(15));

		// Assert
		Assert.That(async () => await load.WaitAsync(TimeSpan.FromSeconds(30)),
			Throws.InstanceOf<TimeoutRejectedException>());
	}

	[Test]
	public async Task Load_CancelledWhileReadingBody_ThrowsOperationCanceledException()
	{
		// Arrange
		var bodyReadStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		await using var provider = BuildProvider(new StallingBodyHandler(bodyReadStarted));
		var sut = provider.GetRequiredService<IFeedScreenshotLoader>();
		using var cancellation = new CancellationTokenSource();

		// Act
		var load = sut.Load("Shots/a.png", cancellation.Token);
		await bodyReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
		await cancellation.CancelAsync();

		// Assert
		Assert.That(async () => await load.WaitAsync(TimeSpan.FromSeconds(30)),
			Throws.InstanceOf<OperationCanceledException>());
	}

	private static AutoMocker CreateUnitMocker(MockHttpMessageHandler handler)
	{
		var mocker = new AutoMocker(MockBehavior.Strict);
		var feedUtils = mocker.GetMock<IFeedUtils>();
		var root = new Uri(FeedRoot);
		feedUtils.Setup(x => x.GetUri(string.Empty)).Returns(root);
		feedUtils.Setup(x => x.GetUri("Shots/a.png")).Returns(new Uri(root, "Shots/a.png"));
		MockHttpClientFactory.Factory(mocker, AppConstants.ScreenshotHttpClient, handler);
		return mocker;
	}

	private static ServiceProvider BuildProvider(HttpMessageHandler? primary = null, TimeProvider? timeProvider = null,
		string mainUrl = MainFeedRoot, string? proxyUrl = null)
	{
		var values = new Dictionary<string, string?>
		{
			["Urls:Feed:MainUrl"] = mainUrl,
			["Urls:Feed:BearerToken"] = "feed-token",
		};
		if (proxyUrl is not null)
		{
			values["Urls:Feed:ProxyUrl"] = proxyUrl;
		}

		var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.GetMock<IAppVersionProvider>().SetupGet(x => x.Version).Returns(NuGetVersion.Parse("1.0.0"));
		var services = new ServiceCollection();
		services.AddLogging();
		if (timeProvider is not null)
		{
			services.AddSingleton(timeProvider);
		}
		services.AddSingleton(mocker.GetMock<IAppVersionProvider>().Object);
		services.AddLauncherKitCore(configuration, ProductTestSupport.CreateProduct());
		if (primary is not null)
		{
			services.AddHttpClient(AppConstants.ScreenshotHttpClient)
				.ConfigurePrimaryHttpMessageHandler(() => primary);
		}

		return services.BuildServiceProvider();
	}

	private sealed class RepeatingStream(long length) : Stream
	{
		private long _remaining = length;

		public long BytesRead { get; private set; }
		public override bool CanRead => true;
		public override bool CanSeek => false;
		public override bool CanWrite => false;
		public override long Length => throw new NotSupportedException();
		public override long Position
		{
			get => throw new NotSupportedException();
			set => throw new NotSupportedException();
		}

		public override int Read(byte[] buffer, int offset, int count) => Fill(buffer.AsSpan(offset, count));

		public override int Read(Span<byte> buffer) => Fill(buffer);

		public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
		{
			cancellationToken.ThrowIfCancellationRequested();
			return ValueTask.FromResult(Fill(buffer.Span));
		}

		public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
			ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

		public override void Flush()
		{
		}

		public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

		public override void SetLength(long value) => throw new NotSupportedException();

		public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

		private int Fill(Span<byte> buffer)
		{
			var count = (int)Math.Min(buffer.Length, _remaining);
			if (count == 0)
			{
				return 0;
			}

			buffer[..count].Fill(7);
			_remaining -= count;
			BytesRead += count;
			return count;
		}
	}

	private sealed class StallingBodyHandler(TaskCompletionSource bodyReadStarted) : HttpMessageHandler
	{
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			var content = new StreamContent(new StallingStream(bodyReadStarted));
			content.Headers.ContentLength = 1000;
			return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
		}
	}

	private sealed class StallingStream(TaskCompletionSource readStarted) : Stream
	{
		public override bool CanRead => true;
		public override bool CanSeek => false;
		public override bool CanWrite => false;
		public override long Length => throw new NotSupportedException();
		public override long Position
		{
			get => throw new NotSupportedException();
			set => throw new NotSupportedException();
		}

		public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
		{
			readStarted.TrySetResult();
			await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
			return 0;
		}

		public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
			ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

		public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
		public override void Flush() => throw new NotSupportedException();
		public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
		public override void SetLength(long value) => throw new NotSupportedException();
		public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
	}
}
