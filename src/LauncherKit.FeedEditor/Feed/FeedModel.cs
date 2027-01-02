using System.ComponentModel;
using System.Text.Json.Serialization;
using LauncherKit.FeedEditor.Feed.Json;

namespace LauncherKit.FeedEditor.Feed;

/// <summary>
/// Editable counterpart of the launcher's <c>FeedData</c>. Versions and version ranges are kept as the original text
/// and checked by <see cref="FeedRules"/>, so unchanged values are written back byte-for-byte.
/// </summary>
public sealed class FeedModel : FeedEntity
{
	[Description("Fallback language code. Every localized map must include this exact key with a nonblank value.")]
	public string DefaultLanguage { get; set; } = string.Empty;

	[Description("Optional mod choices offered during full modpack installation. Component installs ignore mod dependencies.")]
	public List<InstallComponentModel> InstallComponents { get; init => field = value ?? []; } = [];

	[Description("Prerequisite installers and their command-line arguments.")]
	public List<PrerequisiteModel> Prerequisites { get; init => field = value ?? []; } = [];

	[Description("Skyrim distribution for game installation.")]
	public DownloadInfoModel SkyrimDownloadInfo { get; set; } = new();

	[Description("7-Zip distribution used for archive extraction.")]
	public DownloadInfoModel SevenZipDownloadInfo { get; set; } = new();

	[Description("Full modpack releases and their patch chains. Automatic updates target the highest accessible archive Version.")]
	public List<ModpackModel> Modpacks { get; init => field = value ?? []; } = [];

	[Description("Release notes keyed by modpack or patch version, separate from the archives.")]
	public List<ModpackChangelogModel> ModpackChangelogs { get; init => field = value ?? []; } = [];

	[Description("Launcher releases. Updates install the newest available version.")]
	public List<LauncherModel> Launchers { get; init => field = value ?? []; } = [];

	[Description("Mod sections in display order. Preserve IDs referenced by Mods.")]
	[OmitWhenEmpty]
	public List<ModCategoryModel> ModCategories { get; init => field = value ?? []; } = [];

	[Description("Mods in display order within each category. Names identify installations and references across the feed.")]
	[OmitWhenEmpty]
	public List<ModModel> Mods { get; init => field = value ?? []; } = [];

	[Description("Maps salted SHA-256 beta code hashes (uppercase hex, never plaintext) to NuGet modpack version ranges.")]
	[OmitWhenEmpty]
	[JsonConverter(typeof(BetaVersionsJsonConverter))]
	public List<BetaVersionModel> BetaVersions { get; init => field = value ?? []; } = [];

	/// <summary>
	/// IDs of the sponsor roles on the modpack Discord server; their members get the modpack beta versions marked
	/// <see cref="ModpackModel.IsAvailableForSponsors"/>. Written as JSON strings, like Discord's snowflakes.
	/// </summary>
	[Description("Unique Discord role IDs as decimal strings granting access to prereleases marked IsAvailableForSponsors.")]
	[OmitWhenEmpty]
	public List<string> SponsorRoleIds { get; init => field = value ?? []; } = [];

	/// <summary>
	/// IDs of the modpack developer roles on the modpack Discord server; their members get every modpack beta version hidden
	/// behind a beta code, whether or not it is <see cref="ModpackModel.IsAvailableForSponsors"/>. Written as JSON strings.
	/// </summary>
	[Description("Unique Discord role IDs as decimal strings granting access to all modpack prereleases.")]
	[OmitWhenEmpty]
	public List<string> DeveloperRoleIds { get; init => field = value ?? []; } = [];
}

public sealed class DownloadInfoModel : FeedEntity
{
	[Description("Bucket-relative object key of the download, not a URL or local path.")]
	public string S3Path { get; set; } = string.Empty;

	[Description("SHA-256 of the downloaded bytes, exactly 64 hexadecimal digits with no whitespace. Required by MCP authoring (preview/save); optional in the browser editor and launcher. Replace a stale hash when the file changes; never invent one or use an ETag.")]
	public string? Hash
	{
		get;
		set => field = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
	}
}

public sealed class LauncherModel : FeedEntity
{
	[Description("NuGet version of the launcher installer, compared with the running launcher.")]
	public string Version { get; set; } = string.Empty;

	[Description("Launcher setup executables keyed by edition name: Standard and/or Community, at least one. Unknown keys are rejected; Version, ChangelogPath and SupportsNewModpackVersions are shared by the editions.")]
	public Dictionary<string, DownloadInfoModel> Downloads { get; init => field = value ?? []; } = [];

	/// <summary>Null means this launcher has no changelog.</summary>
	[Description("Launcher changelog: bucket-relative Markdown path.")]
	public IReadOnlyDictionary<string, string>? ChangelogPath { get; set; }

	[Description("Tell users this update is needed for new modpacks, even if the launcher skips this intermediate release. Defaults to false.")]
	public bool SupportsNewModpackVersions { get; set; }
}

/// <summary>One entry of the feed's <c>BetaVersions</c> map: hashed beta code to the modpack versions it unlocks.</summary>
public sealed class BetaVersionModel
{
	public string Hash { get; set; } = string.Empty;

	public string VersionRange { get; set; } = string.Empty;
}
