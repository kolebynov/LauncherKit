using System.Buffers;
using System.Globalization;
using System.Text;
using NuGet.Versioning;
using LauncherKit.Infrastructure;

namespace LauncherKit.FeedEditor.Feed;

/// <summary>
/// Field rules mirroring what the launcher's JSON converters accept. Each returns an error message or null; the
/// same delegates drive inline field validation and <see cref="FeedValidator"/>.
/// </summary>
public static class FeedRules
{
	public const int Sha256HexLength = 64;

	private const int MaxPercentDecodePasses = 5;

	private static readonly SearchValues<char> InvalidFileNameChars = SearchValues.Create("<>:\"/\\|?*");

	public static readonly Func<string?, string?> Required =
		value => string.IsNullOrWhiteSpace(value) ? "Обязательное поле." : null;

	/// <summary>
	/// Optional screenshot key: a safe bucket-relative path, as requested by the launcher's screenshot loader. The
	/// launcher rejects absolute, rooted, traversing, percent-encoded-separator and query/fragment paths before making
	/// a request.
	/// </summary>
	public static readonly Func<string?, string?> ScreenshotPath =
		value => string.IsNullOrWhiteSpace(value) ? "Обязательное поле."
			: IsSafeBucketKey(value) ? null
			: "Недопустимый путь: нужен путь относительно корня бакета без абсолютных и сетевых путей, «..», «\\», «?», «#» и экранированных разделителей.";

	public static readonly Func<string?, string?> Language = ValidateLanguage;

	/// <summary>Canonical edition keys of a launcher's downloads map, in display order.</summary>
	public static readonly IReadOnlyList<string> LauncherEditions =
		[nameof(LauncherEdition.Standard), nameof(LauncherEdition.Community)];

	public static readonly Func<string?, string?> LauncherEditionKey =
		value => value is not null && LauncherEditions.Contains(value, StringComparer.Ordinal)
			? null
			: $"Издание должно быть {nameof(LauncherEdition.Standard)} или {nameof(LauncherEdition.Community)}.";

	private static string? ValidateLanguage(string? value)
	{
		if (string.IsNullOrWhiteSpace(value)) return "Обязательное поле.";
		try
		{
			return CultureInfo.GetCultureInfo(value).Name.Length == 0 ? "Укажите код языка." : null;
		}
		catch (CultureNotFoundException)
		{
			return "Некорректный код языка.";
		}
	}

	public static readonly Func<string?, string?> Version =
		value => string.IsNullOrWhiteSpace(value) ? "Обязательное поле."
			: NuGetVersion.TryParse(value, out _) ? null
			: "Некорректная версия (например, 3.1.0 или 3.2.0-beta.1).";

	public static readonly Func<string?, string?> VersionRange =
		value => string.IsNullOrWhiteSpace(value) ? "Обязательное поле."
			: NuGet.Versioning.VersionRange.TryParse(value, out _) ? null
			: "Некорректный диапазон версий (например, [3.1.0, 3.2.0)).";

	/// <summary>
	/// A mod dependency's range: a standard range (bracketed, exact or minimum), without floating versions such as
	/// <c>1.*</c>, which the launcher rejects.
	/// </summary>
	public static readonly Func<string?, string?> DependencyVersionRange =
		value => VersionRange(value) ?? (NuGet.Versioning.VersionRange.Parse(value!).IsFloating
			? "Плавающие версии (например, 1.*) не поддерживаются, укажите диапазон (например, [1.0.0, 2.0.0))."
			: null);

	/// <summary>Optional download hash: empty, or a hex SHA-256 as accepted by the launcher's <c>Sha256Hash</c>.</summary>
	public static readonly Func<string?, string?> OptionalSha256 =
		value => string.IsNullOrEmpty(value) || IsSha256Hex(value) ? null : "Нужно 64 шестнадцатеричных символа (SHA-256).";

	public static readonly Func<string?, string?> Sha256 =
		value => IsSha256Hex(value) ? null : "Нужно 64 шестнадцатеричных символа (SHA-256).";

	/// <summary>A Discord snowflake ID, as the launcher reads it.</summary>
	public static readonly Func<string?, string?> DiscordId =
		value => ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? null
			: "Нужен числовой ID Discord (ПКМ по роли → «Копировать ID роли»).";

	/// <summary>
	/// Mod Organizer separator name as shown, which the launcher turns into the directory <c>{name}_separator</c>, so it
	/// must be a valid Windows file name without that suffix.
	/// </summary>
	public static readonly Func<string?, string?> Separator =
		value => string.IsNullOrWhiteSpace(value) ? "Обязательное поле."
			: value.EndsWith("_separator", StringComparison.OrdinalIgnoreCase) ? "Укажите имя без суффикса _separator."
			: value.AsSpan().ContainsAny(InvalidFileNameChars) || value.Any(char.IsControl) ? "Имя не должно содержать символы < > : \" / \\ | ? *."
			: null;

	/// <summary>
	/// Mirrors the launcher's <c>FeedPath.TryResolve</c> relative-key checks so an editor-approved key is never rejected
	/// before a request is made.
	/// </summary>
	private static bool IsSafeBucketKey(string path)
	{
		if (char.IsWhiteSpace(path[0]) || char.IsWhiteSpace(path[^1]) || path[0] == '/' || path.Contains('\\', StringComparison.Ordinal)
			|| path.Contains('?', StringComparison.Ordinal) || path.Contains('#', StringComparison.Ordinal) || path.Any(char.IsControl)
			|| Uri.TryCreate(path, UriKind.Absolute, out _))
		{
			return false;
		}

		var segments = path.Split('/');
		for (var index = 0; index < segments.Length; index++)
		{
			var isFirst = index == 0;
			if (!IsValidBucketKeySegment(segments[index], isFirst) || !IsSafeDecodedBucketKeySegment(segments[index], isFirst))
			{
				return false;
			}
		}

		return true;
	}

	private static bool IsValidBucketKeySegment(string segment, bool isFirst) =>
		segment.Length > 0 && segment is not "." and not ".." && !char.IsWhiteSpace(segment[0])
		&& !char.IsWhiteSpace(segment[^1]) && !segment.Any(char.IsControl)
		&& !segment.Contains('\\', StringComparison.Ordinal) && !segment.Contains('?', StringComparison.Ordinal)
		&& !segment.Contains('#', StringComparison.Ordinal)
		&& !(isFirst && segment.Contains(':', StringComparison.Ordinal));

	/// <summary>
	/// Decodes percent-escapes repeatedly and requires every stage to stay one safe segment: encoded separators,
	/// traversal, query/fragment indicators, controls and malformed or re-encoded escapes are rejected. The first
	/// segment also rejects a colon so a scheme-like path is never accepted as relative.
	/// </summary>
	private static bool IsSafeDecodedBucketKeySegment(string segment, bool isFirst)
	{
		var decoded = segment;
		for (var pass = 0; pass < MaxPercentDecodePasses; pass++)
		{
			if (!TryPercentDecode(decoded, out var next) || !IsValidBucketKeySegment(next, isFirst)
				|| next.Contains('/', StringComparison.Ordinal))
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

	private static bool IsSha256Hex(string? value) => value is { Length: Sha256HexLength } && value.All(char.IsAsciiHexDigit);
}
