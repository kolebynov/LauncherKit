using System.ComponentModel;
using System.Text.Json.Serialization;
using LauncherKit.FeedEditor.Feed.Json;

namespace LauncherKit.FeedEditor.Feed;

public enum InstallComponentKind
{
	/// <summary>One of <see cref="InstallComponentModel.Options"/>, or none.</summary>
	ModChoice,

	/// <summary>Whether to install <see cref="InstallComponentModel.ModName"/>.</summary>
	Mod,
}

/// <summary>
/// Which option of a <see cref="InstallComponentKind.Mod"/> component is preselected when offering modpack components.
/// Written as <c>{"$type":"Nothing"}</c>, <c>{"$type":"Install"}</c>, or <c>{"$type":"NotInstall"}</c>.
/// </summary>
[JsonPolymorphic(InferClosedTypePolymorphism = true)]
public closed record ModComponentDefaultChoice
{
	public sealed record Nothing : ModComponentDefaultChoice;

	public sealed record Install : ModComponentDefaultChoice;

	public sealed record NotInstall : ModComponentDefaultChoice;
}

public sealed class InstallComponentModel : FeedEntity
{
	[Description("Stable unique component ID linking the selection to its install task.")]
	public string Id { get; set; } = string.Empty;
	[Description("ModChoice offers one of Options or none; Mod offers to install or skip ModName.")]
	public InstallComponentKind Kind { get; set; }
	[Description("For Mod, the existing feed mod Name to offer, not its display name.")]
	public string? ModName { get; set; }
	[Description("For Mod, default choice preselected when offering the component (Nothing, Install, or NotInstall). Required for Mod and omitted for ModChoice.")]
	public ModComponentDefaultChoice? DefaultChoice { get; set; }

	/// <summary>The mods a <see cref="InstallComponentKind.ModChoice"/> component offers, in display order.</summary>
	[Description("For ModChoice, distinct mods in display order with at most one default.")]
	[OmitWhenEmpty]
	public List<ModChoiceOptionModel> Options { get; init => field = value ?? []; } = [];

	[Description("Inline component prompt title.")]
	public Dictionary<string, string> Title { get; init => field = value ?? []; } = [];
	[Description("Inline component prompt description.")]
	public Dictionary<string, string> Description { get; init => field = value ?? []; } = [];
	[Description("NuGet range of modpack versions that offer this component, evaluated after patches.")]
	public string SupportedModpackVersion { get; set; } = string.Empty;
	[Description("Component sequence, lowest first. Defaults to zero.")]
	public int Order { get; set; }
}

/// <summary>A mod offered by a <see cref="InstallComponentKind.ModChoice"/> component.</summary>
public sealed class ModChoiceOptionModel : FeedEntity
{
	[Description("Existing feed mod Name to offer as a choice.")]
	public string ModName { get; set; } = string.Empty;

	/// <summary>Selected by default when installing modpack; at most one option of a component is.</summary>
	[Description("Preselect this mod when available; otherwise the default is none.")]
	public bool IsDefault { get; set; }

	/// <summary>Shown in this option when installing modpack; null means none.</summary>
	[Description("Short inline description shown in modpack installation choices.")]
	public IReadOnlyDictionary<string, string>? Description { get; set; }
}

public sealed class PrerequisiteModel : FeedEntity
{
	[Description("Unique prerequisite identifier.")]
	public string Id { get; set; } = string.Empty;
	[Description("Prerequisite installer to download.")]
	public DownloadInfoModel DownloadInfo { get; set; } = new();
	[Description("Command-line arguments for the installer; use an empty string for none.")]
	public string Arguments { get; set; } = string.Empty;
}
