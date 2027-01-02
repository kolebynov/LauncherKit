using System.ComponentModel;
using System.Text.Json.Serialization;
using LauncherKit.FeedEditor.Feed.Json;

namespace LauncherKit.FeedEditor.Feed;

/// <summary>A feed-defined section of mods, as the launcher's <c>ModCategoryFeedData</c>.</summary>
public sealed class ModCategoryModel : FeedEntity
{
	/// <summary>Stable identifier that <see cref="ModModel.CategoryId"/> references.</summary>
	[Description("Stable unique category identifier referenced by each mod's CategoryId.")]
	public string Id { get; set; } = string.Empty;

	[Description("Inline section title.")]
	public Dictionary<string, string> Title { get; init => field = value ?? []; } = [];

	/// <summary>
	/// Markdown shown in the section header beside the title, e.g. links with icons; relative links and images resolve
	/// against the feed server. Null means no description.
	/// </summary>
	[Description("Inline Markdown beside the category title. Relative links and images resolve against the feed root.")]
	public IReadOnlyDictionary<string, string>? Description { get; set; }

	/// <summary>Only one mod of the category can be installed at a time.</summary>
	[Description("Allow only one installed mod in this category at a time. Does not automatically replace an installed mod.")]
	public bool IsExclusive { get; set; }
}

/// <summary>A mod, shown in its category and offered by installation components.</summary>
public sealed class ModModel : FeedEntity
{
	[Description("Stable Mod Organizer directory name and feed reference, unique across categories ignoring case.")]
	public string Name { get; set; } = string.Empty;

	[Description("Exact Id of an existing entry in ModCategories.")]
	public string CategoryId { get; set; } = string.Empty;

	[Description("Inline mod label; omit the map to show Name.")]
	public IReadOnlyDictionary<string, string>? DisplayName { get; set; }

	[Description("Bucket-relative image path for the mod logo.")]
	public string LogoPath { get; set; } = string.Empty;

	[Description("Mod description: bucket-relative Markdown path, not inline text.")]
	public Dictionary<string, string> DescriptionPath { get; init => field = value ?? []; } = [];

	/// <summary>
	/// Ordered bucket-relative screenshot paths (WebP preferred, PNG and JPEG supported); empty means none.
	/// </summary>
	[Description("Optional ordered bucket-relative screenshot keys (WebP preferred, PNG and JPEG supported) shown on the mod page and in modpack choices. Every key must be a safe relative path without leading/trailing whitespace, control characters, backslashes, ? or #, absolute or network paths, dot segments or encoded separators; omit when empty.")]
	[OmitWhenEmpty]
	public List<string> ScreenshotPaths { get; init => field = value ?? []; } = [];

	/// <summary>
	/// No new versions will be released: the launcher hides the mod for modpack versions none of its versions supports
	/// instead of showing it as not yet updated.
	/// </summary>
	[Description("Hide this retired mod where no version supports the modpack, rather than showing it as awaiting an update.")]
	public bool IsDiscontinued { get; set; }

	[Description("Warn that first installation or removal requires a new game. Updates do not use this warning.")]
	/// <summary>Installing the mod for the first time or uninstalling it requires a new game.</summary>
	public bool RequiresNewGame { get; set; }

	[Description("Mod releases with their own compatibility ranges, dependencies and patches.")]
	public List<ModItemModel> Items { get; init; } = [];
}

public enum ModPlacementKind
{
	UnderSeparator,
	NextToMod,
}

/// <summary>A side of another mod in Mod Organizer's list, as the launcher's <c>ModListSide</c>.</summary>
public enum ModListSide
{
	Above,
	Below,
}

/// <summary>
/// The launcher's <c>ModPlacement</c> closed hierarchy: <see cref="Separator"/> is used only by
/// <see cref="ModPlacementKind.UnderSeparator"/>, <see cref="ModName"/> and <see cref="Side"/> only by
/// <see cref="ModPlacementKind.NextToMod"/>, so a mod goes either under a separator or next to a mod, never both.
/// </summary>
[JsonConverter(typeof(ModPlacementJsonConverter))]
public sealed class ModPlacementModel
{
	public ModPlacementKind Kind { get; set; } = ModPlacementKind.UnderSeparator;

	/// <summary>Separator name as shown, without the <c>_separator</c> suffix; created when missing.</summary>
	public string Separator { get; set; } = string.Empty;

	/// <summary>The mod placed next to; when it is not in the list, the launcher keeps the default placement.</summary>
	public string ModName { get; set; } = string.Empty;

	public ModListSide Side { get; set; } = ModListSide.Below;
}

public sealed class ModItemModel : FeedEntity
{
	[Description("NuGet version of this mod's base archive, before patches. Preserve published version identities for rollback.")]
	public string Version { get; set; } = string.Empty;

	/// <summary>
	/// The main archive of the mod; the launcher downloads it and installs it as the mod before running
	/// <see cref="InstallSteps"/>: a FOMOD archive is configured by the user, any other archive is extracted whole.
	/// </summary>
	[Description("Main mod archive installed before InstallSteps. FOMOD archives prompt for configuration.")]
	public DownloadInfoModel ArchiveDownloadInfo { get; set; } = new();

	/// <summary>Where the launcher puts the mod in the mod list; <see langword="null"/> for the default placement.</summary>
	[Description("Position of this mod in Mod Organizer. Omit for default placement.")]
	public ModPlacementModel? Placement { get; set; }

	/// <summary>Optional extra steps run in order after the main archive is installed.</summary>
	[OmitWhenEmpty]
	[Description("Ordered steps after installing the main mod archive and before applying patches.")]
	public List<ModInstallStepModel> InstallSteps { get; init => field = value ?? []; } = [];

	/// <summary>Patches applied in version order after the version is installed, or to the installed version as an update.</summary>
	[Description("Incremental mod updates applied in ascending version order. Existing installations can apply just the missing patches.")]
	[OmitWhenEmpty]
	public List<ModPatchModel> Patches { get; init => field = value ?? []; } = [];

	/// <summary>
	/// Dependencies the launcher installs before this version, in order; patches use their version's. Each entry is
	/// required and satisfied by any one of its alternatives.
	/// </summary>
	[Description("All entries are required; one alternative satisfies each. Patches inherit these requirements. Component installs ignore them.")]
	[OmitWhenEmpty]
	public List<ModDependencyModel> Dependencies { get; init => field = value ?? []; } = [];

	[Description("NuGet range of modpack versions compatible with this mod release and its patches.")]
	public string SupportedModpackVersion { get; set; } = string.Empty;

	/// <summary>The launcher offers to uninstall this version, rolling back its rollbackable steps.</summary>
	[Description("Offer uninstall for this release and its patches (default false). Only steps marked CanRollback are reversed.")]
	public bool SupportsUninstall { get; set; }

	[Description("Warn when updating from another release to this release. Excludes patch-only updates, first installation and removal.")]
	public bool RequiresNewGameOnUpdate { get; set; }
}

/// <summary>The launcher's <c>ModDependency</c> closed hierarchy, written with <c>$type</c> first.</summary>
public abstract class ModDependencyModel : FeedEntity;

/// <summary>Requires another mod: any one of <see cref="Mods"/>, the first being the preferred one.</summary>
public sealed class AnotherModDependency : ModDependencyModel
{
	[Description("Ordered alternatives. At least one must satisfy the dependency; list each mod only once.")]
	public List<ModDependencyAlternativeModel> Mods { get; init => field = value ?? []; } = [];
}

/// <summary>A mod satisfying a dependency when its installed version is within <see cref="VersionRange"/>.</summary>
public sealed class ModDependencyAlternativeModel : FeedEntity
{
	[Description("Name of another feed mod, not this mod or a display name.")]
	public string ModName { get; set; } = string.Empty;

	[Description("Non-floating NuGet range over the dependency mod's own versions and patches, not modpack versions.")]
	/// <summary>A NuGet version range over the dependency mod's own (version or patch) versions.</summary>
	public string VersionRange { get; set; } = string.Empty;
}

public sealed class ModPatchModel : FeedEntity
{
	[Description("Unique NuGet patch version above the base mod version and below its next release, if any.")]
	public string Version { get; set; } = string.Empty;

	/// <summary>The patch archive, extracted whole into the mod directory before the <see cref="InstallSteps"/>.</summary>
	[Description("Patch archive extracted into the mod directory, not the Skyrim root.")]
	public DownloadInfoModel DownloadInfo { get; set; } = new();

	/// <summary>
	/// Steps run in order after the patch archive is extracted; their rollbackable steps are rolled back, newest patch
	/// first, before the version's own steps when the mod is uninstalled or updated.
	/// </summary>
	[Description("Ordered steps after mod patch extraction. Rollback runs eligible patch steps newest patch first, before base steps.")]
	[OmitWhenEmpty]
	public List<ModInstallStepModel> InstallSteps { get; init => field = value ?? []; } = [];
}

public sealed class ModInstallStepModel : FeedEntity
{
	[Description("Actions run in list order. Keep published indices stable because rollback records identify actions by position.")]
	public List<ModInstallActionModel> Actions { get; init; } = [];

	[Description("Run this step only when an earlier step's result matches. Omit to run unconditionally.")]
	public ModInstallConditionModel? Condition { get; set; }

	[Description("Reverse this step on mod removal or replacement and back up affected files where supported. Defaults to false; ignored for modpack patches.")]
	public bool CanRollback { get; set; }
}

public sealed class ModInstallConditionModel : FeedEntity
{
	/// <summary>
	/// The key a <c>SelectRequiredMod</c> action publishes: the mod it picked. A <c>SelectChoices</c> action publishes its
	/// option IDs instead.
	/// </summary>
	public const string SelectedModKey = "SelectedMod";

	[Description("Zero-based index of an earlier step in this same InstallSteps list.")]
	public int StepIndex { get; set; }

	[Description("SelectedMod for SelectRequiredMod, or an option Id from SelectChoices in the referenced step.")]
	public string Key { get; set; } = SelectedModKey;

	[Description("Compare the recorded string with Value. A missing key never matches, even with NotEqual.")]
	public CompareOperator Operator { get; set; }

	[Description("Selected mod name or the string 'true' or 'false' for a choice option.")]
	public string Value { get; set; } = string.Empty;
}

public enum CompareOperator
{
	Equal,
	NotEqual,
}
