using LauncherKit.Core.Models;

namespace LauncherKit.Core.Services.Abstractions;

public interface ISevenZipService
{
	/// <summary>
	/// Extracts the whole archive. <paramref name="progress"/> receives the extracted fraction (0-1) while extraction
	/// runs, and 1 only after it succeeds.
	/// </summary>
	Task ExtractArchive(string archivePath, string destinationDirectory, Action<double>? progress,
		CancellationToken cancellationToken);

	/// <summary>
	/// Extracts the whole archive except the entry <paramref name="excludedEntryPath"/> (its path in the archive), e.g. a
	/// version file that must change only after the following install steps succeed. Reports progress like
	/// <see cref="ExtractArchive"/>.
	/// </summary>
	Task ExtractArchiveExcept(string archivePath, string destinationDirectory, string excludedEntryPath,
		Action<double>? progress, CancellationToken cancellationToken);

	/// <summary>Extracts the given entries. Reports progress like <see cref="ExtractArchive"/>.</summary>
	Task ExtractEntriesFromArchive(IEnumerable<string> entryPathsInArchive, string archivePath,
		string destinationDirectory, bool preserveFullPath, Action<double>? progress, CancellationToken cancellationToken);

	Task<bool> ContainsEntry(string archivePath, string entryPathInArchive, CancellationToken cancellationToken);

	/// <summary>Every file and directory entry of the archive, with paths relative to the archive root.</summary>
	IAsyncEnumerable<ArchiveEntry> ListArchiveEntries(string archivePath, CancellationToken cancellationToken);
}
