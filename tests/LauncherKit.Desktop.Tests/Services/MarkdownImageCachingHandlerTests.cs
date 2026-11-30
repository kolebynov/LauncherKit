using System.Net;
using System.Net.Http.Headers;
using LauncherKit.Desktop.Controls;
using LauncherKit.Desktop.Services;
using LauncherKit.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Polly.Timeout;
using RichardSzalay.MockHttp;

namespace LauncherKit.Desktop.Tests.Services;

[TestFixture]
public sealed class MarkdownImageCachingHandlerTests
{
	private const string Image = "https://img.test/images/logo.png";
	private static readonly byte[] Body = [1, 2, 3, 4];

	[Test]
	public async Task SendAsync_SameUrlWithinLifetime_ServesCachedImageWithoutRequest()
	{
		// Arrange
		using var http = MockHttpClientFactory.StrictHandler();
		http.Expect(HttpMethod.Get, Image).Respond("image/png", new MemoryStream(Body));
		using var client = CreateClient(http, new FakeTimeProvider());
		await client.GetByteArrayAsync(new Uri(Image));

		// Act
		using var response = await client.GetAsync(new Uri(Image + "#fragment"));
		var cached = await response.Content.ReadAsByteArrayAsync();

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(cached, Is.EqualTo(Body));
			Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("image/png"));
			http.VerifyNoOutstandingExpectation();
		});
	}

	[Test]
	public async Task SendAsync_ReadUntilLifetimeEnds_RequestsAgainExactlyAtExpiry()
	{
		// Arrange
		using var http = MockHttpClientFactory.StrictHandler();
		var request = http.When(HttpMethod.Get, Image);
		request.Respond("image/png", _ => new MemoryStream(Body));
		var time = new FakeTimeProvider();
		using var client = CreateClient(http, time);
		await client.GetByteArrayAsync(new Uri(Image));

		// Act
		time.Advance(TimeSpan.FromMinutes(4));
		await client.GetByteArrayAsync(new Uri(Image));
		time.Advance(TimeSpan.FromMinutes(1) - TimeSpan.FromTicks(1));
		await client.GetByteArrayAsync(new Uri(Image));
		var requestsBeforeExpiry = http.GetMatchCount(request);
		time.Advance(TimeSpan.FromTicks(1));
		await client.GetByteArrayAsync(new Uri(Image));

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(requestsBeforeExpiry, Is.EqualTo(1));
			Assert.That(http.GetMatchCount(request), Is.EqualTo(2));
		});
	}

	[Test]
	public async Task SendAsync_NoStoreResponse_RequestsEveryTime()
	{
		// Arrange
		using var http = MockHttpClientFactory.StrictHandler();
		var request = http.When(HttpMethod.Get, Image);
		request.Respond(_ =>
		{
			var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Body) };
			response.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true };
			return response;
		});
		using var client = CreateClient(http, new FakeTimeProvider());

		// Act
		await client.GetByteArrayAsync(new Uri(Image));
		await client.GetByteArrayAsync(new Uri(Image));

		// Assert
		Assert.That(http.GetMatchCount(request), Is.EqualTo(2));
	}

	[Test]
	public async Task SendAsync_UnparsedCacheControl_RequestsEveryTime()
	{
		// Arrange
		using var http = MockHttpClientFactory.StrictHandler();
		var request = http.When(HttpMethod.Get, Image);
		request.Respond(_ =>
		{
			var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Body) };
			response.Headers.TryAddWithoutValidation("Cache-Control", "max-age=2147483648, no-store");
			return response;
		});
		using var client = CreateClient(http, new FakeTimeProvider());

		// Act
		await client.GetByteArrayAsync(new Uri(Image));
		await client.GetByteArrayAsync(new Uri(Image));

		// Assert
		Assert.That(http.GetMatchCount(request), Is.EqualTo(2));
	}

	[Test]
	public async Task SendAsync_VaryOriginResponse_IsCached()
	{
		// Arrange
		using var http = MockHttpClientFactory.StrictHandler();
		var request = http.When(HttpMethod.Get, Image);
		request.Respond(_ =>
		{
			var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Body) };
			response.Content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
			response.Headers.Vary.Add("Origin");
			response.Headers.CacheControl = new CacheControlHeaderValue { MaxAge = TimeSpan.FromSeconds(14400) };
			response.Headers.Age = TimeSpan.FromSeconds(5971);
			return response;
		});
		using var client = CreateClient(http, new FakeTimeProvider());

		// Act
		await client.GetByteArrayAsync(new Uri(Image));
		await client.GetByteArrayAsync(new Uri(Image));

		// Assert
		Assert.That(http.GetMatchCount(request), Is.EqualTo(1));
	}

	[Test]
	public async Task SendAsync_TotalSizeExceeded_EvictsLeastRecentlyReadImage()
	{
		// Arrange
		var largest = new byte[MarkdownImageCache.MaxEntryBytes];
		var fitting = (int)(MarkdownImageCache.MaxTotalBytes / largest.Length);
		using var http = MockHttpClientFactory.StrictHandler();
		var requests = Enumerable.Range(0, fitting + 1)
			.Select(i => http.When(HttpMethod.Get, Url(i)))
			.ToList();
		foreach (var request in requests)
		{
			request.Respond(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(largest) });
		}

		using var client = CreateClient(http, new FakeTimeProvider());
		for (var i = 0; i < fitting; i++)
		{
			await Load(client, Url(i));
		}

		// Act
		await Load(client, Url(0));
		await Load(client, Url(fitting));
		await Load(client, Url(0));
		await Load(client, Url(1));

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(http.GetMatchCount(requests[0]), Is.EqualTo(1));
			Assert.That(http.GetMatchCount(requests[1]), Is.EqualTo(2));
		});

		static string Url(int index) => $"https://img.test/{index}.png";
	}

	[Test]
	public async Task SendAsync_OversizedBodyOfUnknownLength_ReturnsWholeBodyUncached()
	{
		// Arrange
		var body = new byte[MarkdownImageCache.MaxEntryBytes + 1];
		body[^1] = 42;
		using var http = MockHttpClientFactory.StrictHandler();
		var request = http.When(HttpMethod.Get, Image);
		request.Respond(_ =>
			new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new UnknownLengthStream(body)) });
		using var client = CreateClient(http, new FakeTimeProvider());

		// Act
		var first = await client.GetByteArrayAsync(new Uri(Image));
		await client.GetByteArrayAsync(new Uri(Image));

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(first, Is.EqualTo(body));
			Assert.That(http.GetMatchCount(request), Is.EqualTo(2));
		});
	}

	[Test]
	public async Task SendAsync_TransferFails_DoesNotCacheImage()
	{
		// Arrange
		using var http = MockHttpClientFactory.StrictHandler();
		var calls = 0;
		var request = http.When(HttpMethod.Get, Image);
		request.Respond(_ => new HttpResponseMessage(HttpStatusCode.OK)
		{
			Content = ++calls == 1 ? new StreamContent(new FailingStream(Body)) : new ByteArrayContent(Body),
		});
		using var client = CreateClient(http, new FakeTimeProvider());
		Assert.That(async () => await client.GetByteArrayAsync(new Uri(Image)), Throws.InstanceOf<HttpRequestException>());

		// Act
		var loaded = await client.GetByteArrayAsync(new Uri(Image));

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(loaded, Is.EqualTo(Body));
			Assert.That(http.GetMatchCount(request), Is.EqualTo(2));
		});
	}

	[Test]
	public async Task SendAsync_BodyStallsAfterHeaders_TimesOut()
	{
		// Arrange
		var time = new FakeTimeProvider();
		var bodyReadStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		using var http = MockHttpClientFactory.StrictHandler();
		http.When(HttpMethod.Get, Image).Respond(_ => new HttpResponseMessage(HttpStatusCode.OK)
		{
			Content = new StreamContent(new StallingStream(bodyReadStarted)),
		});
		using var client = CreateClient(http, time);

		// Act
		var request = client.GetByteArrayAsync(new Uri(Image));
		// The timeout is started before the body read, so the clock can move past it now.
		await bodyReadStarted.Task;
		time.Advance(TimeSpan.FromSeconds(30));

		// Assert
		// The real-time limit only keeps a broken timeout from hanging the run.
		Assert.That(async () => await request.WaitAsync(TimeSpan.FromSeconds(30)), Throws.InstanceOf<TimeoutRejectedException>());
	}

	private static async Task Load(HttpClient client, string url)
	{
		using var response = await client.GetAsync(new Uri(url));
		response.EnsureSuccessStatusCode();
	}

	/// <summary>Creates the registered Markdown image client over <paramref name="http"/> as its primary handler.</summary>
	private static HttpClient CreateClient(MockHttpMessageHandler http, FakeTimeProvider time)
	{
		var services = new ServiceCollection();
		services.AddSingleton<TimeProvider>(time);
		services.AddMarkdownImageHttpClient().ConfigurePrimaryHttpMessageHandler(() => http);
		return services.BuildServiceProvider()
			.GetRequiredService<IHttpClientFactory>()
			.CreateClient(MarkdownImagePathResolver.HttpClientName);
	}

	/// <summary>A body whose length the content cannot compute, as with a chunked transfer.</summary>
	private sealed class UnknownLengthStream(byte[] body) : MemoryStream(body)
	{
		public override bool CanSeek => false;
	}

	/// <summary>A body whose transfer breaks after its first bytes.</summary>
	private sealed class FailingStream(byte[] start) : MemoryStream(start)
	{
		public override bool CanSeek => false;

		// A derived MemoryStream reads spans through this overload.
		public override int Read(byte[] buffer, int offset, int count) =>
			Position < Capacity ? base.Read(buffer, offset, count) : throw new IOException("Connection reset");

		public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
			Task.FromResult(Read(buffer, offset, count));

		public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
			ValueTask.FromResult(Read(buffer.Span));
	}

	/// <summary>A body whose reads never complete until cancelled; the first read completes <c>readStarted</c>.</summary>
	private sealed class StallingStream(TaskCompletionSource readStarted) : Stream
	{
		public override bool CanRead => true;
		public override bool CanSeek => false;
		public override bool CanWrite => false;
		public override long Length => throw new NotSupportedException();
		public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

		public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
		{
			readStarted.TrySetResult();
			await Task.Delay(Timeout.Infinite, cancellationToken);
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
