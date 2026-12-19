using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using LauncherKit.Core.Exceptions;
using LauncherKit.Core.Services;
using LauncherKit.Core.Services.Abstractions;

namespace LauncherKit.Core.Tests.Services;

[TestFixture]
public sealed class DownloadServerFallbackTests
{
	private static readonly Uri MainUri = new("https://main.test/base/");
	private static readonly Uri ProxyUri = new("https://proxy.test/base/");

	[TestCase(DownloadServer.Main)]
	[TestCase(DownloadServer.Proxy)]
	public async Task Execute_PreferredServerWorks_ReturnsItsResultAndServerWithoutTryingOtherServer(
		DownloadServer preferredServer)
	{
		// Arrange
		var mocker = CreateMocker(preferredServer);
		var sut = mocker.CreateInstance<DownloadServerFallback>(enablePrivate: true);
		var uris = new List<Uri>();

		// Act
		var result = await sut.Execute(
			UrlKeys.Feed,
			(uri, _) =>
			{
				uris.Add(uri);
				return Task.FromResult(42);
			},
			null,
			CancellationToken.None);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(result.Result, Is.EqualTo(42));
			Assert.That(result.Server, Is.EqualTo(preferredServer));
			Assert.That(uris, Is.EqualTo(new[] { UriOf(preferredServer) }));
			Assert.That(mocker.Get<IUrlResolver>().PreferredServer, Is.EqualTo(preferredServer));
		});
	}

	[TestCase(DownloadServer.Main, DownloadServer.Proxy)]
	[TestCase(DownloadServer.Proxy, DownloadServer.Main)]
	public async Task Execute_PreferredServerFailsAndOtherWorks_MakesOtherServerPreferred(
		DownloadServer preferredServer, DownloadServer otherServer)
	{
		// Arrange
		var mocker = CreateMocker(preferredServer);
		var sut = mocker.CreateInstance<DownloadServerFallback>(enablePrivate: true);

		// Act
		var result = await sut.Execute(
			UrlKeys.Feed,
			(uri, _) => uri == UriOf(preferredServer)
				? Task.FromException<Uri>(new HttpRequestException("offline"))
				: Task.FromResult(uri),
			null,
			CancellationToken.None);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(result.Result, Is.EqualTo(UriOf(otherServer)));
			Assert.That(result.Server, Is.EqualTo(otherServer));
			Assert.That(mocker.Get<IUrlResolver>().PreferredServer, Is.EqualTo(otherServer));
		});
	}

	[TestCase(DownloadServer.Main)]
	[TestCase(DownloadServer.Proxy)]
	public async Task Execute_BothServersFail_ThrowsWithEachServersFailure(DownloadServer preferredServer)
	{
		// Arrange
		var mocker = CreateMocker(preferredServer);
		var sut = mocker.CreateInstance<DownloadServerFallback>(enablePrivate: true);
		var mainException = new HttpRequestException("main offline");
		var proxyException = new DownloadStalledException(TimeSpan.FromSeconds(30));

		// Act
		var exception = await Assert.ThrowsAsync<DownloadServersUnavailableException>(() => sut.Execute<int>(
			UrlKeys.Feed,
			(uri, _) => Task.FromException<int>(uri == MainUri ? mainException : proxyException),
			null,
			CancellationToken.None));

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(exception!.MainServerException, Is.SameAs(mainException));
			Assert.That(exception.ProxyServerException, Is.SameAs(proxyException));
			Assert.That(mocker.Get<IUrlResolver>().PreferredServer, Is.EqualTo(preferredServer));
		});
	}

	[Test]
	public async Task Execute_FailureNotCausedByServer_PropagatesWithoutTryingOtherServer()
	{
		// Arrange
		var mocker = CreateMocker(DownloadServer.Main);
		var sut = mocker.CreateInstance<DownloadServerFallback>(enablePrivate: true);
		var uris = new List<Uri>();

		// Act
		await Assert.ThrowsAsync<NotEnoughSpaceException>(() => sut.Execute<int>(
			UrlKeys.Feed,
			(uri, _) =>
			{
				uris.Add(uri);
				return Task.FromException<int>(new NotEnoughSpaceException("C:", 10, 1));
			},
			null,
			CancellationToken.None));

		// Assert
		Assert.That(uris, Is.EqualTo(new[] { MainUri }));
	}

	[Test]
	public async Task Execute_CallerCancels_PropagatesCancellationWithoutTryingOtherServer()
	{
		// Arrange
		var mocker = CreateMocker(DownloadServer.Main);
		var sut = mocker.CreateInstance<DownloadServerFallback>(enablePrivate: true);
		using var cts = new CancellationTokenSource();
		var uris = new List<Uri>();

		// Act
		await Assert.ThrowsAsync<OperationCanceledException>(() => sut.Execute<int>(
			UrlKeys.Feed,
			(uri, ct) =>
			{
				uris.Add(uri);
				cts.Cancel();
				ct.ThrowIfCancellationRequested();
				return Task.FromResult(0);
			},
			null,
			cts.Token));

		// Assert
		Assert.That(uris, Is.EqualTo(new[] { MainUri }));
	}

	[Test]
	public async Task Execute_CallerCancelsAndLocalStorageFails_PropagatesOriginalFailureWithoutTryingOtherServer()
	{
		// Arrange
		var mocker = CreateMocker(DownloadServer.Main);
		var sut = mocker.CreateInstance<DownloadServerFallback>(enablePrivate: true);
		using var cts = new CancellationTokenSource();
		var uris = new List<Uri>();
		var storageFailure = new IOException("destination flush failed");

		// Act
		var exception = await Assert.ThrowsAsync<IOException>(() => sut.Execute<int>(
			UrlKeys.Feed,
			(uri, _) =>
			{
				uris.Add(uri);
				cts.Cancel();
				return Task.FromException<int>(storageFailure);
			},
			null,
			cts.Token));

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(exception, Is.SameAs(storageFailure));
			Assert.That(uris, Is.EqualTo(new[] { MainUri }));
			Assert.That(mocker.Get<IUrlResolver>().PreferredServer, Is.EqualTo(DownloadServer.Main));
		});
	}

	[Test]
	public async Task Execute_TimeoutNotRequestedByCaller_TriesOtherServer()
	{
		// Arrange
		var mocker = CreateMocker(DownloadServer.Main);
		var sut = mocker.CreateInstance<DownloadServerFallback>(enablePrivate: true);

		// Act
		var result = await sut.Execute(
			UrlKeys.Feed,
			(uri, _) => uri == MainUri
				? Task.FromException<Uri>(new TaskCanceledException("request timed out"))
				: Task.FromResult(uri),
			null,
			CancellationToken.None);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(result.Result, Is.EqualTo(ProxyUri));
			Assert.That(result.Server, Is.EqualTo(DownloadServer.Proxy));
		});
	}

	[TestCase(DownloadServer.Main)]
	[TestCase(DownloadServer.Proxy)]
	public async Task Execute_KeyWithoutProxy_RunsOnMainServerOnlyAndKeepsPreferredServer(DownloadServer preferredServer)
	{
		// Arrange
		var mocker = CreateMocker(preferredServer, hasProxy: false);
		var sut = mocker.CreateInstance<DownloadServerFallback>(enablePrivate: true);
		var uris = new List<Uri>();

		// Act
		var result = await sut.Execute(
			UrlKeys.Feed,
			(uri, _) =>
			{
				uris.Add(uri);
				return Task.FromResult(42);
			},
			null,
			CancellationToken.None);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(result.Result, Is.EqualTo(42));
			Assert.That(result.Server, Is.EqualTo(DownloadServer.Main));
			Assert.That(uris, Is.EqualTo(new[] { MainUri }));
			Assert.That(mocker.Get<IUrlResolver>().PreferredServer, Is.EqualTo(preferredServer));
		});
	}

	[Test]
	public async Task Execute_KeyWithoutProxyAndMainServerFails_ThrowsServersUnavailableWithoutRetrying()
	{
		// Arrange
		var mocker = CreateMocker(DownloadServer.Main, hasProxy: false);
		var sut = mocker.CreateInstance<DownloadServerFallback>(enablePrivate: true);
		var mainException = new HttpRequestException("main offline");
		var uris = new List<Uri>();

		// Act
		var exception = await Assert.ThrowsAsync<DownloadServersUnavailableException>(() => sut.Execute<int>(
			UrlKeys.Feed,
			(uri, _) =>
			{
				uris.Add(uri);
				return Task.FromException<int>(mainException);
			},
			null,
			CancellationToken.None));

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(uris, Is.EqualTo(new[] { MainUri }));
			Assert.That(exception!.MainServerException, Is.SameAs(mainException));
			Assert.That(exception.ProxyServerException, Is.Null);
		});
	}

	[Test]
	public async Task Execute_MainFirstOverride_PreferredProxyWorksOnMain_TriesMainAndMakesMainPreferred()
	{
		// Arrange
		var mocker = CreateMocker(DownloadServer.Proxy);
		var sut = mocker.CreateInstance<DownloadServerFallback>(enablePrivate: true);
		var uris = new List<Uri>();

		// Act
		var result = await sut.Execute(
			UrlKeys.Feed,
			(uri, _) =>
			{
				uris.Add(uri);
				return Task.FromResult(true);
			},
			DownloadServer.Main,
			CancellationToken.None);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(result.Result, Is.True);
			Assert.That(result.Server, Is.EqualTo(DownloadServer.Main));
			Assert.That(uris, Is.EqualTo(new[] { MainUri }));
			Assert.That(mocker.Get<IUrlResolver>().PreferredServer, Is.EqualTo(DownloadServer.Main));
		});
	}

	[TestCase(DownloadServer.Main)]
	[TestCase(DownloadServer.Proxy)]
	public async Task Execute_MainFirstOverride_MainFailsAndProxyWorks_ReturnsProxyAndMakesProxyPreferred(
		DownloadServer preferredServer)
	{
		// Arrange
		var mocker = CreateMocker(preferredServer);
		var sut = mocker.CreateInstance<DownloadServerFallback>(enablePrivate: true);
		var uris = new List<Uri>();

		// Act
		var result = await sut.Execute(
			UrlKeys.Feed,
			(uri, _) =>
			{
				uris.Add(uri);
				return uri == MainUri
					? Task.FromException<bool>(new HttpRequestException("offline"))
					: Task.FromResult(true);
			},
			DownloadServer.Main,
			CancellationToken.None);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(result.Result, Is.True);
			Assert.That(result.Server, Is.EqualTo(DownloadServer.Proxy));
			Assert.That(uris, Is.EqualTo(new[] { MainUri, ProxyUri }));
			Assert.That(mocker.Get<IUrlResolver>().PreferredServer, Is.EqualTo(DownloadServer.Proxy));
		});
	}

	[TestCase(DownloadServer.Main)]
	[TestCase(DownloadServer.Proxy)]
	public async Task Execute_MainFirstOverride_BothServersFail_ThrowsWithEachServersFailure(
		DownloadServer preferredServer)
	{
		// Arrange
		var mocker = CreateMocker(preferredServer);
		var sut = mocker.CreateInstance<DownloadServerFallback>(enablePrivate: true);
		var mainException = new HttpRequestException("main offline");
		var proxyException = new DownloadStalledException(TimeSpan.FromSeconds(30));
		var uris = new List<Uri>();

		// Act
		var exception = await Assert.ThrowsAsync<DownloadServersUnavailableException>(() => sut.Execute<bool>(
			UrlKeys.Feed,
			(uri, _) =>
			{
				uris.Add(uri);
				return Task.FromException<bool>(uri == MainUri ? mainException : proxyException);
			},
			DownloadServer.Main,
			CancellationToken.None));

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(exception!.MainServerException, Is.SameAs(mainException));
			Assert.That(exception.ProxyServerException, Is.SameAs(proxyException));
			Assert.That(uris, Is.EqualTo(new[] { MainUri, ProxyUri }));
			Assert.That(mocker.Get<IUrlResolver>().PreferredServer, Is.EqualTo(preferredServer));
		});
	}

	[Test]
	public async Task Execute_MainFirstOverride_FailureNotCausedByServer_PropagatesWithoutTryingProxy()
	{
		// Arrange
		var mocker = CreateMocker(DownloadServer.Proxy);
		var sut = mocker.CreateInstance<DownloadServerFallback>(enablePrivate: true);
		var uris = new List<Uri>();

		// Act
		await Assert.ThrowsAsync<NotEnoughSpaceException>(() => sut.Execute<bool>(
			UrlKeys.Feed,
			(uri, _) =>
			{
				uris.Add(uri);
				return Task.FromException<bool>(new NotEnoughSpaceException("C:", 10, 1));
			},
			DownloadServer.Main,
			CancellationToken.None));

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(uris, Is.EqualTo(new[] { MainUri }));
			Assert.That(mocker.Get<IUrlResolver>().PreferredServer, Is.EqualTo(DownloadServer.Proxy));
		});
	}

	[Test]
	public async Task Execute_MainFirstOverride_CallerCancels_PropagatesCancellationWithoutTryingProxy()
	{
		// Arrange
		var mocker = CreateMocker(DownloadServer.Proxy);
		var sut = mocker.CreateInstance<DownloadServerFallback>(enablePrivate: true);
		using var cts = new CancellationTokenSource();
		var uris = new List<Uri>();

		// Act
		await Assert.ThrowsAsync<OperationCanceledException>(() => sut.Execute<bool>(
			UrlKeys.Feed,
			(uri, ct) =>
			{
				uris.Add(uri);
				cts.Cancel();
				ct.ThrowIfCancellationRequested();
				return Task.FromResult(true);
			},
			DownloadServer.Main,
			cts.Token));

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(uris, Is.EqualTo(new[] { MainUri }));
			Assert.That(mocker.Get<IUrlResolver>().PreferredServer, Is.EqualTo(DownloadServer.Proxy));
		});
	}

	[Test]
	public async Task Execute_MainFirstOverride_TimeoutNotRequestedByCaller_TriesProxy()
	{
		// Arrange
		var mocker = CreateMocker(DownloadServer.Main);
		var sut = mocker.CreateInstance<DownloadServerFallback>(enablePrivate: true);

		// Act
		var result = await sut.Execute(
			UrlKeys.Feed,
			(uri, _) => uri == MainUri
				? Task.FromException<bool>(new TaskCanceledException("request timed out"))
				: Task.FromResult(true),
			DownloadServer.Main,
			CancellationToken.None);

		// Assert
		Assert.That(result.Server, Is.EqualTo(DownloadServer.Proxy));
	}

	[TestCase(DownloadServer.Main)]
	[TestCase(DownloadServer.Proxy)]
	public async Task Execute_MainFirstOverride_KeyWithoutProxy_RunsOnMainOnlyAndKeepsPreferredServer(
		DownloadServer preferredServer)
	{
		// Arrange
		var mocker = CreateMocker(preferredServer, hasProxy: false);
		var sut = mocker.CreateInstance<DownloadServerFallback>(enablePrivate: true);
		var uris = new List<Uri>();

		// Act
		var result = await sut.Execute(
			UrlKeys.Feed,
			(uri, _) =>
			{
				uris.Add(uri);
				return Task.FromResult(42);
			},
			DownloadServer.Main,
			CancellationToken.None);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(result.Result, Is.EqualTo(42));
			Assert.That(result.Server, Is.EqualTo(DownloadServer.Main));
			Assert.That(uris, Is.EqualTo(new[] { MainUri }));
			Assert.That(mocker.Get<IUrlResolver>().PreferredServer, Is.EqualTo(preferredServer));
		});
	}

	[Test]
	public async Task Execute_MainFirstOverride_KeyWithoutProxyAndMainFails_ThrowsServersUnavailableWithoutRetrying()
	{
		// Arrange
		var mocker = CreateMocker(DownloadServer.Proxy, hasProxy: false);
		var sut = mocker.CreateInstance<DownloadServerFallback>(enablePrivate: true);
		var mainException = new HttpRequestException("main offline");
		var uris = new List<Uri>();

		// Act
		var exception = await Assert.ThrowsAsync<DownloadServersUnavailableException>(() => sut.Execute<bool>(
			UrlKeys.Feed,
			(uri, _) =>
			{
				uris.Add(uri);
				return Task.FromException<bool>(mainException);
			},
			DownloadServer.Main,
			CancellationToken.None));

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(uris, Is.EqualTo(new[] { MainUri }));
			Assert.That(exception!.MainServerException, Is.SameAs(mainException));
			Assert.That(exception.ProxyServerException, Is.Null);
			Assert.That(mocker.Get<IUrlResolver>().PreferredServer, Is.EqualTo(DownloadServer.Proxy));
		});
	}

	[TestCase(DownloadServer.Main)]
	[TestCase(DownloadServer.Proxy)]
	public async Task Execute_MainFirstOverride_ProxyCancels_PropagatesCancellationWithoutChangingPreferredServer(
		DownloadServer preferredServer)
	{
		// Arrange
		var mocker = CreateMocker(preferredServer);
		var sut = mocker.CreateInstance<DownloadServerFallback>(enablePrivate: true);
		using var cts = new CancellationTokenSource();
		var uris = new List<Uri>();

		// Act
		await Assert.ThrowsAsync<OperationCanceledException>(() => sut.Execute<bool>(
			UrlKeys.Feed,
			(uri, ct) =>
			{
				uris.Add(uri);
				if (uri == MainUri)
				{
					return Task.FromException<bool>(new HttpRequestException("offline"));
				}

				cts.Cancel();
				ct.ThrowIfCancellationRequested();
				return Task.FromResult(true);
			},
			DownloadServer.Main,
			cts.Token));

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(uris, Is.EqualTo(new[] { MainUri, ProxyUri }));
			Assert.That(mocker.Get<IUrlResolver>().PreferredServer, Is.EqualTo(preferredServer));
		});
	}

	[Test]
	public async Task Execute_MainFirstOverride_CallerCancelsAndMainReturnsLateSuccess_ThrowsWithoutChangingPreference()
	{
		// Arrange
		var mocker = CreateMocker(DownloadServer.Proxy);
		var sut = mocker.CreateInstance<DownloadServerFallback>(enablePrivate: true);
		using var cts = new CancellationTokenSource();
		var uris = new List<Uri>();

		// Act
		await Assert.ThrowsAsync<OperationCanceledException>(() => sut.Execute(
			UrlKeys.Feed,
			(uri, _) =>
			{
				uris.Add(uri);
				cts.Cancel();
				return Task.FromResult(true);
			},
			DownloadServer.Main,
			cts.Token));

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(uris, Is.EqualTo(new[] { MainUri }));
			Assert.That(mocker.Get<IUrlResolver>().PreferredServer, Is.EqualTo(DownloadServer.Proxy));
		});
	}

	[Test]
	public async Task Execute_MainFirstOverride_CallerCancelsAndMainThrowsNetworkFailure_PropagatesOriginalFailureWithoutRetrying()
	{
		// Arrange
		var mocker = CreateMocker(DownloadServer.Proxy);
		var sut = mocker.CreateInstance<DownloadServerFallback>(enablePrivate: true);
		using var cts = new CancellationTokenSource();
		var uris = new List<Uri>();
		var networkFailure = new HttpRequestException("offline");

		// Act
		var exception = await Assert.ThrowsAsync<HttpRequestException>(() => sut.Execute<bool>(
			UrlKeys.Feed,
			(uri, _) =>
			{
				uris.Add(uri);
				cts.Cancel();
				return Task.FromException<bool>(networkFailure);
			},
			DownloadServer.Main,
			cts.Token));

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(exception, Is.SameAs(networkFailure));
			Assert.That(uris, Is.EqualTo(new[] { MainUri }));
			Assert.That(mocker.Get<IUrlResolver>().PreferredServer, Is.EqualTo(DownloadServer.Proxy));
		});
	}

	[TestCase(DownloadServer.Main)]
	[TestCase(DownloadServer.Proxy)]
	public async Task Execute_MainFirstOverride_CallerCancelsAndProxyReturnsLateSuccess_ThrowsWithoutChangingPreference(
		DownloadServer preferredServer)
	{
		// Arrange
		var mocker = CreateMocker(preferredServer);
		var sut = mocker.CreateInstance<DownloadServerFallback>(enablePrivate: true);
		using var cts = new CancellationTokenSource();
		var uris = new List<Uri>();

		// Act
		await Assert.ThrowsAsync<OperationCanceledException>(() => sut.Execute(
			UrlKeys.Feed,
			(uri, _) =>
			{
				uris.Add(uri);
				if (uri == MainUri)
				{
					return Task.FromException<bool>(new HttpRequestException("offline"));
				}

				cts.Cancel();
				return Task.FromResult(true);
			},
			DownloadServer.Main,
			cts.Token));

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(uris, Is.EqualTo(new[] { MainUri, ProxyUri }));
			Assert.That(mocker.Get<IUrlResolver>().PreferredServer, Is.EqualTo(preferredServer));
		});
	}

	[Test]
	public async Task Execute_MainFirstOverride_CallerCancelsAndProxyThrowsNetworkFailure_PropagatesOriginalFailureWithoutChangingPreference()
	{
		// Arrange
		var mocker = CreateMocker(DownloadServer.Main);
		var sut = mocker.CreateInstance<DownloadServerFallback>(enablePrivate: true);
		using var cts = new CancellationTokenSource();
		var uris = new List<Uri>();
		var proxyFailure = new HttpRequestException("proxy offline");

		// Act
		var exception = await Assert.ThrowsAsync<HttpRequestException>(() => sut.Execute<bool>(
			UrlKeys.Feed,
			(uri, _) =>
			{
				uris.Add(uri);
				if (uri == MainUri)
				{
					return Task.FromException<bool>(new HttpRequestException("main offline"));
				}

				cts.Cancel();
				return Task.FromException<bool>(proxyFailure);
			},
			DownloadServer.Main,
			cts.Token));

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(exception, Is.SameAs(proxyFailure));
			Assert.That(uris, Is.EqualTo(new[] { MainUri, ProxyUri }));
			Assert.That(mocker.Get<IUrlResolver>().PreferredServer, Is.EqualTo(DownloadServer.Main));
		});
	}

	private static Uri UriOf(DownloadServer server) => server == DownloadServer.Main ? MainUri : ProxyUri;

	private static AutoMocker CreateMocker(DownloadServer preferredServer, bool hasProxy = true)
	{
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.Use<ILogger<DownloadServerFallback>>(NullLogger<DownloadServerFallback>.Instance);
		var urlResolver = mocker.GetMock<IUrlResolver>();
		urlResolver.SetupProperty(x => x.PreferredServer, preferredServer);
		urlResolver.Setup(x => x.HasProxy(UrlKeys.Feed)).Returns(hasProxy);
		urlResolver.Setup(x => x.GetUri(UrlKeys.Feed, DownloadServer.Main)).Returns(MainUri);
		urlResolver.Setup(x => x.GetUri(UrlKeys.Feed, DownloadServer.Proxy)).Returns(ProxyUri);
		return mocker;
	}
}
