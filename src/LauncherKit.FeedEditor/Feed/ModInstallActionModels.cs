using System.ComponentModel;

namespace LauncherKit.FeedEditor.Feed;

/// <summary>
/// The launcher's <c>InstallAction</c> closed hierarchy. Each case is a sealed subclass whose <c>$type</c> is the class
/// name without the <c>Action</c> suffix; see <see cref="Json.ModInstallActionJsonConverter"/>.
/// </summary>
public abstract class ModInstallActionModel : FeedEntity;

/// <summary>
/// Downloads an additional mod archive and installs it as the mod <see cref="ModName"/>, at <see cref="Placement"/>
/// when set.
/// </summary>
[Description("Downloads and installs another mod archive as ModName, adding a mod besides the one being installed: a root FOMOD archive prompts for configuration, otherwise the archive is extracted whole. Places the mod using Placement when set and activates the mod and its plugins. Does not resolve dependencies; a dependency retained during replacement may be reused.")]
public sealed class InstallModAction : ModInstallActionModel
{
	[Description("Archive of the additional mod to install.")]
	public DownloadInfoModel DownloadInfo { get; set; } = new();

	[Description("Mod Organizer name for the additional mod; do not name the mod being installed. Dependencies are not resolved automatically.")]
	public string ModName { get; set; } = string.Empty;

	/// <summary>Where the launcher puts the mod in the mod list; <see langword="null"/> for the default placement.</summary>
	[Description("Position of the additional mod in Mod Organizer. Omit for default placement.")]
	public ModPlacementModel? Placement { get; set; }
}

[Description("Picks one installed mod from Mods without installing or activating it: uses an already active match without prompting, otherwise prompts among installed alternatives, and fails when none of them is installed. Publishes the chosen mod name under SelectedMod for later step conditions.")]
public sealed class SelectRequiredModAction : ModInstallActionModel
{
	[Description("Candidate existing mod names. Uses an active match without prompting, otherwise prompts among installed candidates; fails when none is installed. Publishes the chosen name as SelectedMod without installing or activating it.")]
	public List<string> Mods { get; init; } = [];
}

/// <summary>
/// Asks the user to go through <see cref="Steps"/> in a dialog titled <see cref="Title"/>; each option's
/// <see cref="ChoiceOptionModel.Id"/> then holds <see cref="Selected"/> or <see cref="NotSelected"/> for the conditions of
/// later steps.
/// </summary>
[Description("Asks the user to choose among Steps on every installation and publishes each option's Id as the string \"true\" or \"false\" for later step conditions. Option IDs must be unique across all actions and pages in the same step.")]
public sealed class SelectChoicesAction : ModInstallActionModel
{
	public const string Selected = "true";

	public const string NotSelected = "false";

	[Description("Inline title of the selection dialog.")]
	public Dictionary<string, string> Title { get; init => field = value ?? []; } = [];

	[Description("Nonempty list of choice pages shown in order on each installation.")]
	public List<ChoiceStepModel> Steps { get; init => field = value ?? []; } = [];
}

/// <summary>How many options of a choice page the user must select, as the launcher's <c>ChoiceSelectionMode</c>.</summary>
public enum ChoiceSelectionMode
{
	Any,
	AtLeastOne,
	AtMostOne,
	ExactlyOne,
	All,
}

/// <summary>One page of a <see cref="SelectChoicesAction"/>.</summary>
public sealed class ChoiceStepModel : FeedEntity
{
	[Description("Inline title of this choice page.")]
	public Dictionary<string, string> Title { get; init => field = value ?? []; } = [];

	[Description("Inline subtitle of this choice page.")]
	public IReadOnlyDictionary<string, string>? Subtitle { get; set; }

	[Description("How many options the user must or may select on this page.")]
	public ChoiceSelectionMode SelectionMode { get; set; } = ChoiceSelectionMode.ExactlyOne;

	[Description("Nonempty list of choices on this page, in display order.")]
	public List<ChoiceOptionModel> Options { get; init => field = value ?? []; } = [];
}

public sealed class ChoiceOptionModel : FeedEntity
{
	/// <summary>The condition key under which the launcher records whether the option was selected.</summary>
	[Description("Unique result key within this install step. Later conditions read the string 'true' or 'false'.")]
	public string Id { get; set; } = string.Empty;

	[Description("Inline option label.")]
	public Dictionary<string, string> Name { get; init => field = value ?? []; } = [];

	[Description("Inline option explanation.")]
	public IReadOnlyDictionary<string, string>? Description { get; set; }

	[Description("Force selection; at most one required option on ExactlyOne or AtMostOne pages.")]
	public bool IsRequired { get; set; }

	[Description("Start with this option selected, without making it mandatory.")]
	public bool IsSelectedByDefault { get; set; }
}

[Description("Enables or disables the listed installed mods in the selected profile; the mods must already be installed. Enabling a mod also activates its plugins. Rollback applies the opposite state, not a snapshot.")]
public sealed class ActivateModsAction : ModInstallActionModel
{
	[Description("True enables the listed installed mods and activates their plugins in the selected profile; false disables them. Rollback applies the opposite state.")]
	public bool Activate { get; set; } = true;

	[Description("Installed Mod Organizer names whose activation state ActivateMods changes.")]
	public List<string> Mods { get; init; } = [];
}

[Description("Enables or disables the listed plugins in the selected profile's plugins.txt. When Activate is true and any listed plugin is not yet in plugins.txt, runs a one-shot Mod Organizer refresh first; plugins still missing are skipped. Rollback applies the opposite state, not a snapshot.")]
public sealed class ActivatePluginsAction : ModInstallActionModel
{
	[Description("True enables the listed plugins (running a one-shot Mod Organizer refresh first if any are missing from plugins.txt); false disables existing entries. Missing plugins are skipped, and rollback applies the opposite state.")]
	public bool Activate { get; set; } = true;

	[Description("Plugin filenames to enable or disable in the selected profile's plugins.txt; plugins still missing (or absent when disabling) are skipped.")]
	public List<string> Plugins { get; init; } = [];
}

/// <summary>
/// Deletes the files and directories <see cref="Paths"/>, relative to the Skyrim directory, in order. A path that
/// cannot be deleted fails the installation when <see cref="FailOnFailedDelete"/> is set (the launcher's default when
/// missing); otherwise it is skipped.
/// </summary>
[Description("Deletes mixed literal Skyrim-relative files and directories in Paths order; directories are deleted recursively and missing paths are skipped. Stops on the first failed deletion by default, or continues when FailOnFailedDelete is false (false does not suppress invalid paths). Rooted paths and paths containing '..' are rejected, and never target the Skyrim root. Restoring deletions requires a backup in a CanRollback step; modpack patches never roll back.")]
public sealed class RemoveFileSystemItemAction : ModInstallActionModel
{
	[Description("Literal file or directory paths relative to the Skyrim directory, deleted in order. Directories are deleted recursively and missing paths are skipped. Never target the Skyrim root; rooted paths and '..' are rejected at runtime.")]
	public List<string> Paths { get; init; } = [];

	[Description("Stop on the first failed deletion (default true). Set false to continue with the remaining paths; it does not suppress invalid paths or permit targeting the Skyrim root.")]
	public bool FailOnFailedDelete { get; set; } = true;
}

/// <summary>
/// Downloads an archive and extracts it whole into <see cref="DestinationPath"/>, relative to the Skyrim directory
/// (empty for the Skyrim directory itself).
/// </summary>
[Description("Downloads and extracts an archive whole into DestinationPath relative to the Skyrim directory, overwriting existing files when present. An empty DestinationPath extracts into the Skyrim directory itself. Rooted paths and '..' are rejected at runtime. Restoring overwritten files requires a backup in a CanRollback step; modpack patches never roll back.")]
public sealed class ExtractArchiveAction : ModInstallActionModel
{
	[Description("Archive to extract in full into DestinationPath, overwriting existing files.")]
	public DownloadInfoModel DownloadInfo { get; set; } = new();

	[Description("Extraction directory relative to Skyrim; an empty string means the Skyrim directory itself. Must not be rooted or contain '..'.")]
	public string DestinationPath { get; set => field = value ?? string.Empty; } = string.Empty;
}

/// <summary>
/// Downloads a <c>plugins.txt</c>, possibly listing only some plugins, and merges it into the selected profile's
/// <c>plugins.txt</c>: its plugins get its relative order and active state (missing ones are added next to the plugin
/// preceding them), the other plugins keep their places, and <c>loadorder.txt</c> is rebuilt.
/// </summary>
[Description("Downloads a plugins.txt and merges its relative order and enabled states into the selected profile's plugins.txt: missing listed plugins can be added, unlisted plugins keep their relative order, and loadorder.txt is rebuilt. Restoring the previous list requires a backup in a CanRollback step; modpack patches never roll back.")]
public sealed class MergePluginsAction : ModInstallActionModel
{
	[Description("plugins.txt to merge into the selected profile. Listed plugins get its relative order and activation state; missing listed plugins are added, unlisted plugins keep their relative order, and loadorder.txt is rebuilt.")]
	public DownloadInfoModel DownloadInfo { get; set; } = new();
}

[Description("Selects an existing Mod Organizer profile for subsequent actions. Rollback selects the modpack profile.")]
public sealed class ChangeProfileAction : ModInstallActionModel
{
	[Description("Existing Mod Organizer profile to select. Rollback selects the modpack profile.")]
	public string ProfileName { get; set; } = string.Empty;
}
