using LauncherKit.Core.Models;

namespace LauncherKit.Core;

/// <summary>
/// Identifies Skyrim's game program among the programs started through Mod Organizer: only the root
/// <c>skse64_loader.exe</c> of the configured Skyrim directory, compared normalized and case-insensitively. A
/// <see langword="null"/> path opens Mod Organizer itself, and nested files with that name are other programs.
/// </summary>
internal static class GameProgram
{
	private const string SkseLoaderExecutableName = "skse64_loader.exe";
	private static readonly SkyrimRelativePath SkseLoaderPath = new(SkseLoaderExecutableName);

	/// <summary>
	/// Whether <paramref name="absoluteProgramPath"/> is the root SKSE loader of <paramref name="skyrimDirectory"/>.
	/// </summary>
	public static bool IsGame(string? absoluteProgramPath, string skyrimDirectory) =>
		absoluteProgramPath is not null &&
		string.Equals(Path.GetFullPath(absoluteProgramPath), SkseLoaderPath.ToAbsolute(skyrimDirectory),
			StringComparison.OrdinalIgnoreCase);
}
