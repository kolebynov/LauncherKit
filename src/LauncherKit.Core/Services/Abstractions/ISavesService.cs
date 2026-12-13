using LauncherKit.Core.Models;

namespace LauncherKit.Core.Services.Abstractions;

/// <summary>
/// Read-only access to the saves of the profile selected in Mod Organizer at the time of each call.
/// Profile discovery failures throw <see cref="Exceptions.ProfileNotFoundException"/> or the I/O exception.
/// </summary>
public interface ISavesService
{
	Task<SavesLocation> GetSavesLocation(CancellationToken cancellationToken);

	/// <summary>
	/// Writes the <paramref name="count"/> newest top-level saves of the profile's local saves directory (fewer when
	/// there are fewer), each with its co-save when present, into <c>collected_saves.zip</c> in a new temporary
	/// directory and opens that directory. Nothing is written without local saves or without saves; a failed write
	/// deletes the temporary directory and throws.
	/// </summary>
	Task<CollectSavesResult> CollectSaves(int count, CancellationToken cancellationToken);

	/// <summary>Opens <see cref="SavesLocation.Directory"/> when it exists.</summary>
	Task<OpenSavesDirectoryResult> OpenSavesDirectory(CancellationToken cancellationToken);
}
