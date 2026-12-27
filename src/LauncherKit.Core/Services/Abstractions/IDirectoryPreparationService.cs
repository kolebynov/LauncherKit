using R3;
using LauncherKit.Infrastructure;

namespace LauncherKit.Core.Services.Abstractions;

/// <summary>The setting whose directory could not be prepared.</summary>
public enum DirectorySetting
{
	SkyrimDirectory,
	AppDataDirectory,
}

/// <summary>A directory that could not be created or accessed while preparing its setting.</summary>
public sealed record DirectoryFailure(DirectorySetting Setting, string Path);

/// <summary>Outcome of preparing the configured or chosen directories.</summary>
public union DirectoryPreparationResult(DirectoryPreparationResult.Success, DirectoryPreparationResult.Failed)
{
	public sealed record Success;

	public sealed record Failed(IReadOnlyList<DirectoryFailure> Failures);
}

/// <summary>
/// Prepares the launcher's directories through the configured filesystem, reporting expected permission, I/O and
/// invalid-path failures as typed facts instead of exceptions. The configured directories are prepared when the
/// application options are resolved (post-configure), independently for the options monitor and each scoped
/// <see cref="Microsoft.Extensions.Options.IOptionsSnapshot{TOptions}"/>; user choices are prepared before setup advances
/// or settings are saved. The singleton serializes configured and chosen preparation (including
/// <see cref="StartupFailures"/>) under one lock and raises <see cref="ChosenDirectoriesRejected"/> callbacks outside it.
/// </summary>
public interface IDirectoryPreparationService
{
	/// <summary>The failures of the last configured-directory preparation, used for the startup warning.</summary>
	IReadOnlyList<DirectoryFailure> StartupFailures { get; }

	/// <summary>Directory choices rejected by <see cref="PrepareChosenDirectories"/>, raised on the caller's thread.</summary>
	Observable<IReadOnlyList<DirectoryFailure>> ChosenDirectoriesRejected { get; }

	/// <summary>
	/// Normalizes and prepares the configured Skyrim directory with its installation data folder, and the launcher data
	/// directory with its Downloads and Temp folders. Expected failures clear only the affected setting in
	/// <paramref name="settings"/>; other failures propagate.
	/// </summary>
	DirectoryPreparationResult PrepareConfiguredDirectories(AppSettings settings);

	/// <summary>
	/// Validates and prepares user-chosen directories without changing settings. Non-empty Skyrim and launcher data
	/// directories are prepared independently; expected failures are returned and published through
	/// <see cref="ChosenDirectoriesRejected"/>.
	/// </summary>
	DirectoryPreparationResult PrepareChosenDirectories(string? skyrimDirectory, string? appDataDirectory);
}
