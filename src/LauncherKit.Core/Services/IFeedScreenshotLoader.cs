namespace LauncherKit.Core.Services;

/// <summary>
/// Loads encoded screenshot image bytes for a feed-relative path through the feed server's screenshot client.
/// Implementations reject unsafe paths before any request, bound the response body and throw on load failure; callers
/// present failures as unavailable images without affecting other screenshots or installation.
/// </summary>
public interface IFeedScreenshotLoader
{
	/// <summary>
	/// Downloads the encoded image at <paramref name="path"/>, a safe feed-relative path resolved through the feed's
	/// preferred server at call time.
	/// </summary>
	/// <returns>The encoded image bytes, from 1 byte to 8 MiB.</returns>
	/// <exception cref="ArgumentException"><paramref name="path"/> is blank or unsafe; no request is made.</exception>
	/// <exception cref="HttpRequestException">
	/// The request failed, returned a non-success status (including redirects), or exceeded the 8 MiB response
	/// limit (<see cref="HttpRequestError.ConfigurationLimitExceeded"/>).
	/// </exception>
	/// <exception cref="InvalidDataException">The response body is empty.</exception>
	/// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
	Task<byte[]> Load(string path, CancellationToken cancellationToken);
}
