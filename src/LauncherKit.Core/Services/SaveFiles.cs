namespace LauncherKit.Core.Services;

/// <summary>
/// Save selection shared by deleting and collecting saves: the top-level game files (<c>.ess</c>) of a saves directory,
/// newest first by write time, and their SKSE co-saves (<c>.skse</c>), matched by file name without extension.
/// </summary>
internal static class SaveFiles
{
	private const string SaveExtension = ".ess";
	private const string CoSaveExtension = ".skse";

	public static FileInfo[] GetFiles(DirectoryInfo savesDirectory) =>
		savesDirectory.GetFiles("*", new EnumerationOptions { MatchType = MatchType.Simple });

	/// <summary>The game files, newest first; equal write times are ordered by descending name.</summary>
	public static IEnumerable<FileInfo> GetSavesNewestFirst(IEnumerable<FileInfo> files) => files
		.Where(x => x.Extension.Equals(SaveExtension, StringComparison.OrdinalIgnoreCase))
		.OrderByDescending(x => x.LastWriteTimeUtc)
		.ThenByDescending(x => x.Name, StringComparer.OrdinalIgnoreCase);

	/// <summary>The co-saves by their file name without extension, compared case-insensitively.</summary>
	public static Dictionary<string, FileInfo> GetCoSavesByName(IEnumerable<FileInfo> files) => files
		.Where(x => x.Extension.Equals(CoSaveExtension, StringComparison.OrdinalIgnoreCase))
		.ToDictionary(x => Path.GetFileNameWithoutExtension(x.Name), StringComparer.OrdinalIgnoreCase);
}
