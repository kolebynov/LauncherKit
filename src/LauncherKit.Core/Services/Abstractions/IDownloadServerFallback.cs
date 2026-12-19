namespace LauncherKit.Core.Services.Abstractions;

public interface IDownloadServerFallback
{
	/// <summary>
	/// Runs <paramref name="operation"/> with the base URL of <paramref name="endpointKey"/> on
	/// <paramref name="firstServer"/> when supplied, otherwise on <see cref="IUrlResolver.PreferredServer"/>, and, when
	/// it fails because of the server (failed request, broken or stalled transfer, timeout), with the base URL on the
	/// other server. When the other server succeeds it becomes <see cref="IUrlResolver.PreferredServer"/> for the rest
	/// of the launcher run; with <paramref name="firstServer"/> supplied and a proxy configured, the server that succeeds
	/// becomes preferred even when the first attempt succeeded. A key without a proxy runs once, with its main URL, and
	/// leaves the preferred server as is.
	/// </summary>
	/// <param name="endpointKey">The <c>Urls</c> key (<see cref="UrlKeys"/>) whose servers to use.</param>
	/// <param name="operation">Receives the key's base URL on the server being tried.</param>
	/// <param name="firstServer">The server to try first, or <see langword="null"/> for the preferred server.</param>
	/// <param name="cancellationToken">
	/// Cancels the operation; a cancellation the caller did not request counts as a server failure. Caller
	/// cancellation propagates the operation's failure unchanged without retrying or changing the preferred server; a
	/// result arriving after cancellation throws <see cref="OperationCanceledException"/>.
	/// </param>
	/// <returns>The operation's result and the server that produced it.</returns>
	/// <exception cref="Exceptions.DownloadServersUnavailableException">Every server of the key failed.</exception>
	Task<DownloadServerResult<T>> Execute<T>(
		string endpointKey, Func<Uri, CancellationToken, Task<T>> operation, DownloadServer? firstServer,
		CancellationToken cancellationToken);
}
