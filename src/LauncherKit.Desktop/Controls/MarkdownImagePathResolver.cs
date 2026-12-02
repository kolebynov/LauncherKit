using Avalonia.Platform;
using Markdown.Avalonia.Utils;
using Polly.Timeout;

namespace LauncherKit.Desktop.Controls;

/// <summary>
/// Opens Markdown images like <see cref="DefaultPathResolver"/> (absolute paths, then the caller assemblies' Avalonia
/// assets, then paths relative to <see cref="AssetPathRoot"/>), but downloads HTTP(S) images with the application's
/// Markdown image client, which caches them, instead of the library's own uncached client.
/// </summary>
/// <remarks>
/// Its root and assemblies are set per viewer, so each viewer needs its own instance. A failed download (error status,
/// transport failure or timeout) gives <see langword="null"/>, so the viewer shows its missing-image placeholder.
/// </remarks>
internal sealed class MarkdownImagePathResolver : IPathResolver
{
	/// <summary>Name of the <see cref="IHttpClientFactory"/> client that downloads Markdown images.</summary>
	public const string HttpClientName = "MarkdownImages";

	private readonly Func<HttpClient> _createClient;
	private string? _assetPathRoot;
	private IEnumerable<string>? _callerAssemblyNames;

	public MarkdownImagePathResolver(Func<HttpClient> createClient) => _createClient = createClient;

	public string? AssetPathRoot
	{
		set => _assetPathRoot = value;
	}

	public IEnumerable<string>? CallerAssemblyNames
	{
		set => _callerAssemblyNames = value;
	}

	public Task<Stream?> ResolveImageResource(string relativeOrAbsolutePath) => Resolve(relativeOrAbsolutePath);

	private async Task<Stream?> Resolve(string relativeOrAbsolutePath)
	{
		if (Uri.TryCreate(relativeOrAbsolutePath, UriKind.Absolute, out var absolute))
		{
			// A failed download is final: looking the URL up as an asset or relative path would request it again.
			if (absolute.Scheme is "http" or "https")
			{
				return await OpenStream(absolute);
			}

			if (await OpenStream(absolute) is { } absoluteStream)
			{
				return absoluteStream;
			}
		}

		if (_callerAssemblyNames != null)
		{
			foreach (var assemblyName in _callerAssemblyNames)
			{
				if (await OpenStream(new Uri($"avares://{assemblyName}/{relativeOrAbsolutePath}")) is { } assetStream)
				{
					return assetStream;
				}
			}
		}

		if (_assetPathRoot == null)
		{
			return null;
		}

		var relative = Path.IsPathRooted(_assetPathRoot)
			? new Uri(Path.Combine(_assetPathRoot, relativeOrAbsolutePath))
			: new Uri(new Uri(_assetPathRoot), relativeOrAbsolutePath);
		return await OpenStream(relative);
	}

	private async Task<Stream?> OpenStream(Uri uri)
	{
		switch (uri.Scheme)
		{
			case "http" or "https":
				using (var client = _createClient())
				{
					try
					{
						var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead);
						if (!response.IsSuccessStatusCode)
						{
							response.Dispose();
							return null;
						}

						return await response.Content.ReadAsStreamAsync();
					}
					catch (Exception e) when (e is HttpRequestException or TimeoutRejectedException or TaskCanceledException)
					{
						// No token is passed, so a cancellation is the client's own timeout.
						return null;
					}
				}

			case "file":
				return File.Exists(uri.LocalPath) ? File.OpenRead(uri.LocalPath) : null;
			case "avares":
				return AssetLoader.Exists(uri) ? AssetLoader.Open(uri) : null;
			default:
				throw new InvalidDataException($"Unsupported Markdown image scheme '{uri.Scheme}'.");
		}
	}
}
