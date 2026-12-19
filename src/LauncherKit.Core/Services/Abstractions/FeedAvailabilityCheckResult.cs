namespace LauncherKit.Core.Services.Abstractions;

/// <summary>Which download server the availability check found to work.</summary>
public union FeedAvailabilityCheckResult(
	FeedAvailabilityCheckResult.Main, FeedAvailabilityCheckResult.Proxy, FeedAvailabilityCheckResult.Unavailable)
{
	/// <summary>The main server served the test file.</summary>
	public sealed record Main;

	/// <summary>The main server failed and the proxy served the test file.</summary>
	public sealed record Proxy;

	/// <summary>No download server served the test file.</summary>
	public sealed record Unavailable;
}
