using System.Buffers;

namespace LauncherKit.Core.Fomod;

/// <summary>Validates archive-relative paths for literal 7-Zip selectors and preview images.</summary>
internal static class FomodArchivePath
{
	internal const int MaxSelectorLength = 1024;

	private static readonly SearchValues<char> InvalidCharacters = SearchValues.Create("\"<>:|?*");
	private static readonly string[] ReservedDeviceNames = ["CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$"];

	internal static bool TryNormalizeRelative(string? path, out string normalizedPath,
		bool allowTrailingDirectorySeparator = false)
	{
		normalizedPath = string.Empty;
		if (string.IsNullOrWhiteSpace(path) || path.Length > MaxSelectorLength ||
			ContainsControlCharacter(path) || path.AsSpan().IndexOfAny(InvalidCharacters) >= 0 ||
			Uri.TryCreate(path, UriKind.Absolute, out _) ||
			path[0] is '/' or '\\' or '@' or '-' || Path.IsPathRooted(path))
		{
			return false;
		}

		var forwardSlashPath = path.Replace('\\', '/');
		if (forwardSlashPath.Contains("//", StringComparison.Ordinal))
		{
			return false;
		}

		if (forwardSlashPath[^1] == '/')
		{
			if (!allowTrailingDirectorySeparator)
			{
				return false;
			}

			forwardSlashPath = forwardSlashPath[..^1];
			if (forwardSlashPath.Length == 0 || forwardSlashPath[^1] == '/')
			{
				return false;
			}
		}

		foreach (var segment in forwardSlashPath.Split('/'))
		{
			if (segment.Length == 0 || segment is "." or ".." || segment[^1] is '.' or ' ' ||
				IsReservedDeviceName(segment))
			{
				return false;
			}
		}

		normalizedPath = forwardSlashPath;
		return true;
	}

	internal static bool HasImageExtension(string normalizedPath)
	{
		var extension = Path.GetExtension(normalizedPath);
		return extension.Equals(".webp", StringComparison.OrdinalIgnoreCase) ||
			extension.Equals(".png", StringComparison.OrdinalIgnoreCase) ||
			extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
			extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase);
	}

	private static bool ContainsControlCharacter(string value)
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

	private static bool IsReservedDeviceName(string segment)
	{
		var dotIndex = segment.AsSpan().IndexOf('.');
		var name = (dotIndex >= 0 ? segment[..dotIndex] : segment).TrimEnd(' ');
		if (ReservedDeviceNames.Contains(name, StringComparer.OrdinalIgnoreCase))
		{
			return true;
		}

		return name.Length == 4 &&
			(name.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ||
				name.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) &&
			IsDeviceNumberSuffix(name[3]);
	}

	private static bool IsDeviceNumberSuffix(char value) =>
		value is >= '1' and <= '9' or '⁰' or '¹' or '²' or '³' or '⁴' or '⁵' or '⁶' or '⁷' or '⁸' or '⁹';
}
