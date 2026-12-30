using System.Text.Json.Serialization;
using NuGet.Versioning;

namespace LauncherKit.Core.Feed;

[JsonConverter(typeof(JsonStringEnumConverter<InstallComponentKind>))]
public enum InstallComponentKind
{
	/// <summary>One of <see cref="InstallComponent.Options"/>, or none.</summary>
	ModChoice,

	/// <summary>Whether to install the mod <see cref="InstallComponent.ModName"/>.</summary>
	Mod,
}

public sealed class InstallComponent
{
	public required string Id { get; init; }
	public required InstallComponentKind Kind { get; init; }

	/// <summary>The mod of a <see cref="InstallComponentKind.Mod"/> component.</summary>
	public string? ModName { get; init; }

	/// <summary>
	/// Which choice is preselected by default for a <see cref="InstallComponentKind.Mod"/> component;
	/// <see langword="null"/> for <see cref="InstallComponentKind.ModChoice"/>.
	/// </summary>
	public ModComponentDefaultChoice? DefaultChoice { get; init; }

	/// <summary>The mods offered by a <see cref="InstallComponentKind.ModChoice"/> component, in display order.</summary>
	public IReadOnlyList<ModChoiceOption>? Options { get; init; }

	public required LocalizedText Title { get; init; }
	public required LocalizedText Description { get; init; }
	public required VersionRange SupportedModpackVersion { get; init; }
	public int Order { get; init; }
}

/// <summary>
/// Which option of a <see cref="InstallComponentKind.Mod"/> component is preselected when offering modpack components.
/// Written as <c>{"$type":"Nothing"}</c>, <c>{"$type":"Install"}</c>, or <c>{"$type":"NotInstall"}</c>.
/// </summary>
[JsonPolymorphic(InferClosedTypePolymorphism = true)]
public closed record ModComponentDefaultChoice
{
	/// <summary>Neither option is preselected; the user must choose before continuing.</summary>
	public sealed record Nothing : ModComponentDefaultChoice;

	/// <summary>The option to install the mod is preselected (when available).</summary>
	public sealed record Install : ModComponentDefaultChoice;

	/// <summary>The option not to install the mod is preselected.</summary>
	public sealed record NotInstall : ModComponentDefaultChoice;
}

/// <summary>A mod offered by a <see cref="InstallComponentKind.ModChoice"/> component.</summary>
public sealed class ModChoiceOption
{
	public required string ModName { get; init; }

	/// <summary>
	/// Whether the option is selected by default; at most one option of a component is. An unavailable default leaves
	/// none selected.
	/// </summary>
	public bool IsDefault { get; init; }

	/// <summary>Shown in this choice option when installing the modpack, without a trailing period.</summary>
	public LocalizedText? Description { get; init; }
}

public sealed class Prerequisite
{
	public required string Id { get; init; }
	public required DownloadInfo DownloadInfo { get; init; }
	public required string Arguments { get; init; }
}
