using NuGet.Versioning;
using LauncherKit.Core.Feed.Install;

namespace LauncherKit.Core.Feed.Modpacks;

public sealed class ModpackPatchFeedItem
{
	public required NuGetVersion Version { get; init; }

	/// <summary>
	/// The patch archive, extracted into the Skyrim directory except the modpack version file before the
	/// <see cref="InstallSteps"/> run; afterwards the version file is extracted from the archive when present, otherwise
	/// the patch version is written.
	/// </summary>
	public required DownloadInfo DownloadInfo { get; init; }

	public bool RequireNewGame { get; init; }

	/// <summary>
	/// Optional steps run in order after the patch archive is extracted; <see langword="null"/> when missing. A patch is
	/// never rolled back, so <see cref="InstallStep.CanRollback"/> has no effect.
	/// </summary>
	public IReadOnlyList<InstallStep>? InstallSteps { get; init; }
}
