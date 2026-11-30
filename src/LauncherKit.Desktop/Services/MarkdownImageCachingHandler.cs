using System.Net;

namespace LauncherKit.Desktop.Services;

/// <summary>
/// Serves GET requests of the Markdown image client from <see cref="MarkdownImageCache"/> and stores successful responses
/// there, except <c>Cache-Control: no-store</c> ones, ones whose <c>Cache-Control</c> header cannot be parsed (it may
/// hide a <c>no-store</c>) and bodies over <see cref="MarkdownImageCache.MaxEntryBytes"/>. Its inner handlers buffer the
/// whole body, so a response it sees is complete. Entries are keyed by URL without fragment and <c>Vary</c> is ignored:
/// the client sends no credentials, cookies or <c>Origin</c> and the same headers for every request, so responses do
/// not vary by request beyond it.
/// </summary>
internal sealed class MarkdownImageCachingHandler : DelegatingHandler
{
	private readonly MarkdownImageCache _cache;

	public MarkdownImageCachingHandler(MarkdownImageCache cache) => _cache = cache;

	protected override async Task<HttpResponseMessage> SendAsync(
		HttpRequestMessage request, CancellationToken cancellationToken)
	{
		if (request.Method != HttpMethod.Get || request.Headers.Authorization != null || request.RequestUri is not { } uri)
		{
			return await base.SendAsync(request, cancellationToken);
		}

		var key = uri.GetComponents(UriComponents.HttpRequestUrl, UriFormat.UriEscaped);
		if (_cache.TryGet(key, out var entry))
		{
			var cached = new ByteArrayContent(entry.Body);
			if (entry.ContentType != null)
			{
				cached.Headers.TryAddWithoutValidation("Content-Type", entry.ContentType);
			}

			return new HttpResponseMessage(HttpStatusCode.OK) { Content = cached, RequestMessage = request };
		}

		var response = await base.SendAsync(request, cancellationToken);
		var content = response.Content;
		var headers = response.Headers;
		if (response.StatusCode == HttpStatusCode.OK &&
		    (headers.CacheControl is { } cacheControl ? !cacheControl.NoStore : !headers.NonValidated.Contains("Cache-Control")) &&
		    content.Headers.ContentLength <= MarkdownImageCache.MaxEntryBytes)
		{
			_cache.Add(key, await content.ReadAsByteArrayAsync(cancellationToken), content.Headers.ContentType?.ToString());
		}

		return response;
	}
}
