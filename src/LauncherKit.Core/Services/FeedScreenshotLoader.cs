using LauncherKit.Core.Utils;

namespace LauncherKit.Core.Services;

/// <summary>
/// Downloads feed screenshots with the feed server's credentials through the dedicated screenshot client, whose
/// pipeline disables redirects and caps the response body at <see cref="MaxEncodedBytes"/>.
/// </summary>
public sealed class FeedScreenshotLoader : IFeedScreenshotLoader
{
	/// <summary>Maximum encoded screenshot size accepted from the feed server: 8 MiB.</summary>
	public const int MaxEncodedBytes = 8 * 1024 * 1024;

	private readonly IHttpClientFactory _httpClientFactory;
	private readonly IFeedUtils _feedUtils;

	public FeedScreenshotLoader(IHttpClientFactory httpClientFactory, IFeedUtils feedUtils)
	{
		_httpClientFactory = httpClientFactory;
		_feedUtils = feedUtils;
	}

	public async Task<byte[]> Load(string path, CancellationToken cancellationToken)
	{
		if (!FeedPath.TryResolveObjectKey(_feedUtils, path, out var source))
		{
			throw new ArgumentException("Screenshot path is not a safe feed-relative path.", nameof(path));
		}

		using var httpClient = _httpClientFactory.CreateClient(AppConstants.ScreenshotHttpClient);
		using var response = await httpClient.GetAsync(source, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
			.ConfigureAwait(false);
		response.EnsureSuccessStatusCode();
		var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
		if (bytes.Length == 0)
		{
			throw new InvalidDataException($"Screenshot '{path}' has an empty response body.");
		}

		return bytes;
	}
}
