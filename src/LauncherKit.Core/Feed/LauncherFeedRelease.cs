using NuGet.Versioning;
using LauncherKit.Infrastructure;

namespace LauncherKit.Core.Feed;

/// <summary>
/// A launcher release as published in the feed. Its changelog path and new-modpack-versions flag are shared by the
/// release; each edition has its own download, and the running launcher resolves only its own edition's entry into a
/// <see cref="LauncherFeedItem"/>.
/// </summary>
public sealed class LauncherFeedRelease
{
	public required NuGetVersion Version { get; init; }

	/// <summary>
	/// Downloads keyed by the edition name (<see cref="LauncherEdition.Standard"/> or
	/// <see cref="LauncherEdition.Community"/>); at least one edition is provided.
	/// </summary>
	public required IReadOnlyDictionary<string, DownloadInfo> Downloads { get; init; }

	public LocalizedText? ChangelogPath { get; init; }

	/// <summary>
	/// This launcher version is the first one able to install or update to new modpack versions,
	/// so users of older launchers must update to get them.
	/// </summary>
	public bool SupportsNewModpackVersions { get; init; }
}
