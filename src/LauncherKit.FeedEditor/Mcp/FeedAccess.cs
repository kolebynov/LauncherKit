using System.Net.Http.Headers;
using System.Text;
using Amazon.S3;
using LauncherKit.FeedEditor.Storage;

namespace LauncherKit.FeedEditor.Mcp;

internal sealed class FeedAccess(RequestDelegate next)
{
	public async Task InvokeAsync(HttpContext context)
	{
		var request = context.Request;
		var authorization = request.Headers.Authorization;
		request.Headers.Remove("Authorization");
		context.Response.Headers.CacheControl = "no-store";
		if (!request.IsHttps || (request.Headers.TryGetValue("Origin", out var origin)
			&& !string.Equals(origin, $"https://{request.Host}", StringComparison.OrdinalIgnoreCase)))
		{
			context.Response.StatusCode = StatusCodes.Status403Forbidden;
			return;
		}

		if (request.Path.StartsWithSegments("/uploader", StringComparison.OrdinalIgnoreCase))
		{
			await next(context);
			return;
		}

		if (request.Path.StartsWithSegments(UploadEndpoints.ApiPath, StringComparison.OrdinalIgnoreCase))
		{
			if (authorization.Count != 1 || !AuthenticationHeaderValue.TryParse(authorization[0], out var header)
				|| !header.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase)
				|| header.Parameter is not { Length: 64 } ticket || !ticket.All(char.IsAsciiHexDigitUpper))
			{
				context.Response.StatusCode = StatusCodes.Status401Unauthorized;
				context.Response.Headers.WWWAuthenticate = "Bearer";
				return;
			}

			context.Features.Set(new UploadAuthorization(ticket));
			await next(context);
			return;
		}

		if (authorization.Count != 1 || Parse(authorization[0]) is not { } credentials)
		{
			context.Response.StatusCode = StatusCodes.Status401Unauthorized;
			context.Response.Headers.WWWAuthenticate = "Basic realm=\"Feed editor\"";
			return;
		}

		context.Features.Set(credentials);
		await next(context);
	}

	private static Credentials? Parse(string? header)
	{
		if (!AuthenticationHeaderValue.TryParse(header, out var value)
			|| !value.Scheme.Equals("Basic", StringComparison.OrdinalIgnoreCase) || value.Parameter is not { } encoded)
		{
			return null;
		}

		// R2 keys are printable ASCII. Reject whitespace, empty fields and ambiguous separators.
		Span<byte> bytes = stackalloc byte[512];
		if (!Convert.TryFromBase64String(encoded, bytes, out var length))
		{
			return null;
		}

		bytes = bytes[..length];
		var separator = bytes.IndexOf((byte)':');
		if (separator <= 0 || separator == length - 1 || bytes.LastIndexOf((byte)':') != separator
			|| bytes.ContainsAnyExceptInRange((byte)'!', (byte)'~'))
		{
			return null;
		}

		return new Credentials(Encoding.ASCII.GetString(bytes[..separator]), Encoding.ASCII.GetString(bytes[(separator + 1)..]));
	}

	internal sealed class UploadAuthorization(string ticket)
	{
		public string Ticket { get; } = ticket;
	}

	internal sealed class Credentials(string accessKeyId, string secretAccessKey)
	{
		public IAmazonS3 Open(IR2ClientFactory factory) => factory.Create(accessKeyId, secretAccessKey);
	}
}
