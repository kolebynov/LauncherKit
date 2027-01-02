using NuGet.Versioning;

namespace LauncherKit.Core.Feed;

/// <summary>A launcher release resolved for the running product edition, with that edition's download.</summary>
public sealed class LauncherFeedItem
{
	public required NuGetVersion Version { get; init; }

	/// <summary>The download for the running product edition.</summary>
	public required DownloadInfo DownloadInfo { get; init; }

	public LocalizedText? ChangelogPath { get; init; }

	/// <summary>
	/// This launcher version is the first one able to install or update to new modpack versions,
	/// so users of older launchers must update to get them.
	/// </summary>
	public bool SupportsNewModpackVersions { get; init; }
}