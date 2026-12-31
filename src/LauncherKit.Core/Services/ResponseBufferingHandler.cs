namespace LauncherKit.Core.Services;

/// <summary>
/// Reads the whole response body before returning the response. Placed inside a client's resilience handler, it brings
/// the body download under its timeouts and retries: they cover only the inner handlers, so a server that sends the
/// headers and then stalls the body would otherwise never time out. With a maximum size, the body is read through
/// that bound and an oversized body (declared, chunked or an error response) fails with
/// <see cref="HttpRequestError.ConfigurationLimitExceeded"/> without buffering beyond the limit.
/// </summary>
internal sealed class ResponseBufferingHandler : DelegatingHandler
{
	private const int CopyBufferSize = 64 * 1024;
	private readonly long? _maxBytes;

	public ResponseBufferingHandler()
	{
	}

	public ResponseBufferingHandler(long maxBytes)
	{
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
		_maxBytes = maxBytes;
	}

	protected override async Task<HttpResponseMessage> SendAsync(
		HttpRequestMessage request, CancellationToken cancellationToken)
	{
		var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
		try
		{
			if (_maxBytes is { } maxBytes)
			{
				await BufferBoundedAsync(response, maxBytes, cancellationToken).ConfigureAwait(false);
			}
			else
			{
				await response.Content.LoadIntoBufferAsync(cancellationToken).ConfigureAwait(false);
			}

			return response;
		}
		catch
		{
			response.Dispose();
			throw;
		}
	}

	private static async Task BufferBoundedAsync(HttpResponseMessage response, long maxBytes,
		CancellationToken cancellationToken)
	{
		var content = response.Content;
		if (content.Headers.ContentLength is { } declaredLength && declaredLength > maxBytes)
		{
			throw new HttpRequestException(HttpRequestError.ConfigurationLimitExceeded,
				$"Response body length {declaredLength} exceeds the {maxBytes} byte limit.");
		}

		var headers = content.Headers.ToArray();
		byte[] bytes;
		using (var buffer = new MemoryStream())
		{
			var rented = System.Buffers.ArrayPool<byte>.Shared.Rent(CopyBufferSize);
			try
			{
				await using (var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
				{
					while (true)
					{
						var read = await stream.ReadAsync(rented.AsMemory(0, CopyBufferSize), cancellationToken)
							.ConfigureAwait(false);
						if (read == 0)
						{
							break;
						}

						if (buffer.Length + read > maxBytes)
						{
							throw new HttpRequestException(HttpRequestError.ConfigurationLimitExceeded,
								$"Response body exceeds the {maxBytes} byte limit.");
						}

						buffer.Write(rented, 0, read);
					}
				}
			}
			finally
			{
				System.Buffers.ArrayPool<byte>.Shared.Return(rented);
			}

			bytes = buffer.ToArray();
		}

		content.Dispose();
		var replacement = new ByteArrayContent(bytes);
		foreach (var header in headers)
		{
			if (!string.Equals(header.Key, "Content-Length", StringComparison.OrdinalIgnoreCase))
			{
				replacement.Headers.TryAddWithoutValidation(header.Key, header.Value);
			}
		}

		response.Content = replacement;
	}
}
