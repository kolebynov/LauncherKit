using System.ComponentModel;
using LauncherKit.FeedEditor.Feed.Json;

namespace LauncherKit.FeedEditor.Feed;

public sealed class ModpackModel : FeedEntity
{
	[Description("NuGet update threshold and lower boundary of this update line. Installations below it need the full archive; those at or above it use newer patches only. For a new line it equals Version.")]
	public string InitialVersion { get; set; } = string.Empty;

	[Description("NuGet version of the full modpack archive before patches. Declares the release version and prerelease access, not the version after patches.")]
	public string Version { get; set; } = string.Empty;

	[Description("Full modpack archive for initial installs and major updates.")]
	public DownloadInfoModel DownloadInfo { get; set; } = new();

	[Description("Apply patches in ascending version order above the installed version, or above the archive Version on full install.")]
	[OmitWhenEmpty]
	public List<ModpackPatchModel> Patches { get; init => field = value ?? []; } = [];

	/// <summary>
	/// A beta version hidden behind beta codes that sponsors (<see cref="FeedModel.SponsorRoleIds"/>) get without a
	/// code.
	/// </summary>
	[Description("Grant SponsorRoleIds access without a beta code. Only valid for prereleases with sponsor roles configured; clear it when Version becomes stable.")]
	public bool IsAvailableForSponsors { get; set; }
}

public sealed class ModpackPatchModel : FeedEntity
{
	[Description("NuGet modpack version reached after applying this patch.")]
	public string Version { get; set; } = string.Empty;

	/// <summary>The patch archive, extracted whole into the Skyrim directory before the <see cref="InstallSteps"/>.</summary>
	[Description("Patch archive extracted into the Skyrim directory. The version file is applied after InstallSteps.")]
	public DownloadInfoModel DownloadInfo { get; set; } = new();

	[Description("Warn that a patch-only update containing this patch requires a new game.")]
	public bool RequireNewGame { get; set; }

	/// <summary>Steps run in order after the patch archive is extracted; a patch is never rolled back.</summary>
	[Description("Ordered steps after modpack patch extraction. Must be safe to retry; never rolled back.")]
	[OmitWhenEmpty]
	public List<ModInstallStepModel> InstallSteps { get; init => field = value ?? []; } = [];
}

public sealed class ModpackChangelogModel : FeedEntity
{
	[Description("NuGet modpack release or patch version described by these notes.")]
	public string Version { get; set; } = string.Empty;

	[Description("Modpack changelog: bucket-relative Markdown path.")]
	public Dictionary<string, string> Path { get; init => field = value ?? []; } = [];
}
