using Microsoft.Extensions.Logging;
using Polly.Timeout;
using LauncherKit.Core.Exceptions;
using LauncherKit.Core.Services.Abstractions;

namespace LauncherKit.Core.Services;

internal sealed class DownloadServerFallback : IDownloadServerFallback
{
	private readonly IUrlResolver _urlResolver;
	private readonly ILogger<DownloadServerFallback> _logger;

	public DownloadServerFallback(IUrlResolver urlResolver, ILogger<DownloadServerFallback> logger)
	{
		_urlResolver = urlResolver;
		_logger = logger;
	}

	public Task<DownloadServerResult<T>> Execute<T>(
		string endpointKey, Func<Uri, CancellationToken, Task<T>> operation, DownloadServer? firstServer,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(operation);
		return ExecuteOnServers(
			endpointKey, firstServer ?? _urlResolver.PreferredServer, operation, preferFirstSuccess: firstServer is not null,
			cancellationToken);
	}

	private async Task<DownloadServerResult<T>> ExecuteOnServers<T>(
		string endpointKey, DownloadServer firstServer, Func<Uri, CancellationToken, Task<T>> operation,
		bool preferFirstSuccess, CancellationToken cancellationToken)
	{
		if (!_urlResolver.HasProxy(endpointKey))
		{
			try
			{
				var result = await ExecuteOperation(
					_urlResolver.GetUri(endpointKey, DownloadServer.Main), operation, cancellationToken);
				return new DownloadServerResult<T>(result, DownloadServer.Main);
			}
			catch (Exception e) when (!cancellationToken.IsCancellationRequested && IsServerFailure(e))
			{
				_logger.LogError(e, "Download from the {Server} server failed and {EndpointKey} has no proxy",
					DownloadServer.Main, endpointKey);
				throw new DownloadServersUnavailableException(e);
			}
		}

		Exception firstServerException;
		try
		{
			var result = await ExecuteOperation(
				_urlResolver.GetUri(endpointKey, firstServer), operation, cancellationToken);
			if (preferFirstSuccess)
			{
				cancellationToken.ThrowIfCancellationRequested();
				SetPreferredServer(firstServer);
			}
			return new DownloadServerResult<T>(result, firstServer);
		}
		catch (Exception e) when (!cancellationToken.IsCancellationRequested && IsServerFailure(e))
		{
			_logger.LogWarning(e, "Download from the {Server} server failed, trying the other server", firstServer);
			firstServerException = e;
		}

		var secondServer = firstServer == DownloadServer.Main ? DownloadServer.Proxy : DownloadServer.Main;
		T secondResult;
		try
		{
			secondResult = await ExecuteOperation(
				_urlResolver.GetUri(endpointKey, secondServer), operation, cancellationToken);
		}
		catch (Exception e) when (!cancellationToken.IsCancellationRequested && IsServerFailure(e))
		{
			_logger.LogError(e, "Download from the {Server} server failed too", secondServer);
			var (mainException, proxyException) = firstServer == DownloadServer.Main
				? (firstServerException, e)
				: (e, firstServerException);
			throw new DownloadServersUnavailableException(mainException, proxyException);
		}

		cancellationToken.ThrowIfCancellationRequested();
		SetPreferredServer(secondServer);
		return new DownloadServerResult<T>(secondResult, secondServer);
	}

	private static async Task<T> ExecuteOperation<T>(
		Uri baseUri, Func<Uri, CancellationToken, Task<T>> operation, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		var result = await operation(baseUri, cancellationToken);
		cancellationToken.ThrowIfCancellationRequested();
		return result;
	}

	/// <summary>
	/// Whether <paramref name="exception"/> is a server or network failure: only failures caused by the server or the
	/// network between, since anything else, such as a full disk, would fail on the other server the same way. A
	/// cancellation the caller did not request is a timeout. Shared with the availability check, which treats these
	/// failures as cancellation when the caller cancels.
	/// </summary>
	internal static bool IsServerFailure(Exception exception) =>
		exception is HttpRequestException or HttpIOException or TimeoutException or TimeoutRejectedException
			or OperationCanceledException;

	private void SetPreferredServer(DownloadServer server)
	{
		if (_urlResolver.PreferredServer == server)
		{
			return;
		}

		_urlResolver.PreferredServer = server;
		_logger.LogInformation("The {Server} server is now preferred for downloads until the launcher exits", server);
	}
}
