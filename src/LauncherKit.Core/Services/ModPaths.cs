using System.Buffers;
using LauncherKit.Core.Exceptions;
using LauncherKit.Infrastructure;

namespace LauncherKit.Core.Services;

/// <summary>
/// Validates mod names as direct children of the Mod Organizer mods directory and performs the detection and checked
/// deletion shared by ordinary and FOMOD installations.
/// </summary>
internal static class ModPaths
{
	private static readonly SearchValues<char> InvalidFileNameChars = SearchValues.Create(Path.GetInvalidFileNameChars());
	private static readonly StringComparison PathComparison =
		OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

	public static string GetModDirectory(string modsDirectory, string modName)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(modsDirectory);
		ArgumentException.ThrowIfNullOrWhiteSpace(modName);
		// Windows strips trailing periods and spaces, so such a name would alias another mod directory.
		if (modName is "." or ".." || Path.IsPathRooted(modName) || modName != Path.GetFileName(modName) ||
		    modName.AsSpan().ContainsAny(InvalidFileNameChars) || modName[^1] is '.' or ' ')
		{
			throw new ArgumentException($"Mod name {modName} is not a valid directory name", nameof(modName));
		}

		var modsRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modsDirectory));
		var modDirectory = Path.GetFullPath(Path.Combine(modsRoot, modName));
		if (!string.Equals(Path.GetDirectoryName(modDirectory), modsRoot, PathComparison))
		{
			throw new ArgumentException($"Mod name {modName} is not a direct child of the mods directory", nameof(modName));
		}

		return modDirectory;
	}

	public static bool IsInstalled(string modsDirectory, string modName, IFileSystemUtils fileSystemUtils)
	{
		var modDirectory = GetModDirectory(modsDirectory, modName);
		return fileSystemUtils.DirectoryExists(modDirectory) && !fileSystemUtils.IsDirectoryEmpty(modDirectory);
	}

	public static void DeleteModDirectory(string modsDirectory, string modName, IFileSystemUtils fileSystemUtils)
	{
		var modDirectory = GetModDirectory(modsDirectory, modName);
		if (fileSystemUtils.SafeDeleteDirectory(modDirectory) is FileSystemUtils.SafeDeleteResult.Error(var exception))
		{
			throw new ModDeletionException(modName, exception);
		}
	}
}
