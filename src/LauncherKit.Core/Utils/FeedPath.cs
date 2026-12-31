using System.Text;

namespace LauncherKit.Core.Utils;

/// <summary>
/// Validates and resolves feed-relative paths (bucket object keys) before any request is made. Feed requests carry the
/// feed server's credentials, so only normalized relative paths that resolve under the same HTTP(S) origin and feed
/// root path are accepted.
/// </summary>
public static class FeedPath
{
	private const int MaxDecodePasses = 5;

	/// <summary>
	/// Validates <paramref name="path"/> as a feed-relative key and resolves it through <paramref name="feedUtils"/> at
	/// call time as a URI reference, keeping the existing behavior for Markdown and other document paths. Returns
	/// <see langword="false"/> for blank, rooted, absolute, off-origin, traversal or otherwise unsafe paths.
	/// </summary>
	public static bool TryResolve(IFeedUtils feedUtils, string? path, out Uri uri) =>
		TryResolveCore(feedUtils, path, escapeLiteralPercent: false, out uri);

	/// <summary>
	/// Validates <paramref name="path"/> as a feed-relative bucket object key and resolves it through
	/// <paramref name="feedUtils"/> at call time. Literal percent signs are escaped before URI composition, so the
	/// request targets the exact object key (e.g. a key containing <c>%20</c> is requested as <c>%2520</c>). Returns
	/// <see langword="false"/> for blank, rooted, absolute, off-origin, traversal or otherwise unsafe paths.
	/// </summary>
	public static bool TryResolveObjectKey(IFeedUtils feedUtils, string? path, out Uri uri) =>
		TryResolveCore(feedUtils, path, escapeLiteralPercent: true, out uri);

	private static bool TryResolveCore(IFeedUtils feedUtils, string? path, bool escapeLiteralPercent, out Uri uri)
	{
		ArgumentNullException.ThrowIfNull(feedUtils);
		uri = null!;
		if (!IsValidRelativePath(path))
		{
			return false;
		}

		try
		{
			var root = feedUtils.GetUri(string.Empty);
			var candidate = escapeLiteralPercent
				? path!.Replace("%", "%25", StringComparison.Ordinal)
				: path!;
			var resolved = feedUtils.GetUri(candidate);
			if (!IsSameHttpOrigin(root, resolved) || resolved.Query.Length != 0 || resolved.Fragment.Length != 0)
			{
				return false;
			}

			// FeedUtils resolves relative paths against the base URI's directory, not its last segment.
			var rootPath = root.AbsolutePath.AsSpan();
			var directory = rootPath[..(rootPath.LastIndexOf('/') + 1)];
			if (!resolved.AbsolutePath.AsSpan().StartsWith(directory, StringComparison.Ordinal))
			{
				return false;
			}

			uri = resolved;
			return true;
		}
		catch (UriFormatException)
		{
			return false;
		}
	}

	private static bool IsValidRelativePath(string? path)
	{
		if (string.IsNullOrEmpty(path) || char.IsWhiteSpace(path[0]) || char.IsWhiteSpace(path[^1]) ||
			path[0] == '/' || path.Contains('\\', StringComparison.Ordinal) ||
			path.Contains('?', StringComparison.Ordinal) || path.Contains('#', StringComparison.Ordinal) ||
			HasControlCharacter(path) || Uri.TryCreate(path, UriKind.Absolute, out _))
		{
			return false;
		}

		var segments = path.Split('/');
		for (var index = 0; index < segments.Length; index++)
		{
			var isFirst = index == 0;
			if (!IsValidSegment(segments[index], isFirst) || !IsSafeDecodedSegment(segments[index], isFirst))
			{
				return false;
			}
		}

		return true;
	}

	private static bool IsValidSegment(string segment, bool isFirst) =>
		segment.Length > 0 && segment is not "." and not ".." && !char.IsWhiteSpace(segment[0]) &&
		!char.IsWhiteSpace(segment[^1]) && !HasControlCharacter(segment) &&
		!segment.Contains('\\', StringComparison.Ordinal) && !segment.Contains('?', StringComparison.Ordinal) &&
		!segment.Contains('#', StringComparison.Ordinal) &&
		!(isFirst && segment.Contains(':', StringComparison.Ordinal));

	/// <summary>
	/// Decodes percent-escapes repeatedly and requires every stage to stay one safe segment: encoded separators,
	/// traversal, query/fragment indicators, controls and malformed or re-encoded escapes are rejected. The first
	/// segment also rejects a colon so a scheme-like path is never treated as a relative key.
	/// </summary>
	private static bool IsSafeDecodedSegment(string segment, bool isFirst)
	{
		var decoded = segment;
		for (var pass = 0; pass < MaxDecodePasses; pass++)
		{
			if (!TryPercentDecode(decoded, out var next) || !IsValidSegment(next, isFirst) ||
				next.Contains('/', StringComparison.Ordinal))
			{
				return false;
			}

			if (string.Equals(next, decoded, StringComparison.Ordinal))
			{
				return true;
			}

			decoded = next;
		}

		return false;
	}

	private static bool TryPercentDecode(string value, out string decoded)
	{
		if (!value.Contains('%', StringComparison.Ordinal))
		{
			decoded = value;
			return true;
		}

		var builder = new StringBuilder(value.Length);
		for (var i = 0; i < value.Length; i++)
		{
			var character = value[i];
			if (character != '%')
			{
				builder.Append(character);
				continue;
			}

			if (i + 2 >= value.Length || !TryHex(value[i + 1], out var high) || !TryHex(value[i + 2], out var low))
			{
				decoded = value;
				return false;
			}

			builder.Append((char)((high << 4) | low));
			i += 2;
		}

		decoded = builder.ToString();
		return true;
	}

	private static bool TryHex(char character, out int value)
	{
		if (character is >= '0' and <= '9')
		{
			value = character - '0';
			return true;
		}

		if (character is >= 'a' and <= 'f')
		{
			value = character - 'a' + 10;
			return true;
		}

		if (character is >= 'A' and <= 'F')
		{
			value = character - 'A' + 10;
			return true;
		}

		value = 0;
		return false;
	}

	private static bool HasControlCharacter(string value)
	{
		foreach (var character in value)
		{
			if (char.IsControl(character))
			{
				return true;
			}
		}

		return false;
	}

	private static bool IsSameHttpOrigin(Uri root, Uri resolved) =>
		root.IsAbsoluteUri && resolved.IsAbsoluteUri && IsHttpScheme(root.Scheme) &&
		string.Equals(root.Scheme, resolved.Scheme, StringComparison.OrdinalIgnoreCase) &&
		string.Equals(root.Authority, resolved.Authority, StringComparison.OrdinalIgnoreCase);

	private static bool IsHttpScheme(string scheme) =>
		string.Equals(scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
		string.Equals(scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
}
