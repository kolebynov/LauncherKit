namespace LauncherKit.Core.Services.Abstractions;

public interface IFeedAvailabilityChecker
{
	/// <summary>
	/// Downloads a test file through <see cref="IDownloadServerFallback.Execute{T}"/> with
	/// <see cref="DownloadServer.Main"/> as the first-server override, so the main server is tried first on every check
	/// and the proxy only when the main server fails.
	/// </summary>
	/// <param name="cancellationToken">
	/// Cancels the check without falling back or changing the preferred server. A network failure racing with the
	/// cancellation throws <see cref="OperationCanceledException"/>; unrelated failures propagate unchanged.
	/// </param>
	/// <returns>Which server served the test file, or unavailable when every server failed.</returns>
	Task<FeedAvailabilityCheckResult> CheckFeed(CancellationToken cancellationToken);
}
