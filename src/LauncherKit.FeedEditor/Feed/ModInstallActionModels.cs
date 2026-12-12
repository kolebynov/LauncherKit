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
public sealed class InstallModAction : ModInstallActionModel
{
	[Description("Archive of the additional mod to install.")]
	public DownloadInfoModel DownloadInfo { get; set; } = new();

	[Description("Mod Organizer name for the additional mod; do not name the mod being installed.")]
	public string ModName { get; set; } = string.Empty;

	/// <summary>Where the launcher puts the mod in the mod list; <see langword="null"/> for the default placement.</summary>
	[Description("Position of the additional mod in Mod Organizer. Omit for default placement.")]
	public ModPlacementModel? Placement { get; set; }
}

public sealed class SelectRequiredModAction : ModInstallActionModel
{
	[Description("Candidate mod names. SelectRequiredMod records the chosen installed mod as SelectedMod, preferring an active one.")]
	public List<string> Mods { get; init; } = [];
}

/// <summary>
/// Asks the user to go through <see cref="Steps"/> in a dialog titled <see cref="Title"/>; each option's
/// <see cref="ChoiceOptionModel.Id"/> then holds <see cref="Selected"/> or <see cref="NotSelected"/> for the conditions of
/// later steps.
/// </summary>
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

public sealed class ActivateModsAction : ModInstallActionModel
{
	[Description("True enables the listed mods in the selected profile; false disables them.")]
	public bool Activate { get; set; } = true;

	[Description("Mod Organizer names whose activation state ActivateMods changes.")]
	public List<string> Mods { get; init; } = [];
}

public sealed class ActivatePluginsAction : ModInstallActionModel
{
	[Description("True enables the listed plugins in the selected profile; false disables them.")]
	public bool Activate { get; set; } = true;

	[Description("Plugin filenames to enable or disable in the selected profile.")]
	public List<string> Plugins { get; init; } = [];
}

/// <summary>
/// Deletes the files and directories <see cref="Paths"/>, relative to the Skyrim directory, in order. A path that
/// cannot be deleted fails the installation when <see cref="FailOnFailedDelete"/> is set (the launcher's default when
/// missing); otherwise it is skipped.
/// </summary>
public sealed class RemoveFileSystemItemAction : ModInstallActionModel
{
	[Description("Files or directories to delete in order, relative to the Skyrim directory. Missing paths are skipped.")]
	public List<string> Paths { get; init; } = [];

	[Description("Stop on a failed deletion (default true); false skips failures.")]
	public bool FailOnFailedDelete { get; set; } = true;
}

/// <summary>
/// Downloads an archive and extracts it whole into <see cref="DestinationPath"/>, relative to the Skyrim directory
/// (empty for the Skyrim directory itself).
/// </summary>
public sealed class ExtractArchiveAction : ModInstallActionModel
{
	[Description("Archive to extract in full into DestinationPath.")]
	public DownloadInfoModel DownloadInfo { get; set; } = new();

	[Description("Extraction directory relative to Skyrim; use an empty string for the Skyrim directory itself.")]
	public string DestinationPath { get; set => field = value ?? string.Empty; } = string.Empty;
}

/// <summary>
/// Downloads a <c>plugins.txt</c>, possibly listing only some plugins, and merges it into the selected profile's
/// <c>plugins.txt</c>: its plugins get its relative order and active state (missing ones are added next to the plugin
/// preceding them), the other plugins keep their places, and <c>loadorder.txt</c> is rebuilt.
/// </summary>
public sealed class MergePluginsAction : ModInstallActionModel
{
	[Description("plugins.txt to merge into the selected profile, applying listed plugins' order and activation state.")]
	public DownloadInfoModel DownloadInfo { get; set; } = new();
}

public sealed class ChangeProfileAction : ModInstallActionModel
{
	[Description("Mod Organizer profile to select. Rollback selects the modpack profile.")]
	public string ProfileName { get; set; } = string.Empty;
}
