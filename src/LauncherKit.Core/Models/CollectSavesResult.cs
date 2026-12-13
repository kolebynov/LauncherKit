namespace LauncherKit.Core.Models;

/// <summary>The outcome of collecting the selected profile's recent saves into an archive.</summary>
public union CollectSavesResult(CollectSavesResult.Collected, CollectSavesResult.LocalSavesDisabled, CollectSavesResult.NoSaves)
{
	/// <summary>The archive was written and its directory opened.</summary>
	/// <param name="ArchivePath">The written archive.</param>
	/// <param name="Count">The number of saves (game files) in it; their co-saves are not counted.</param>
	public sealed record Collected(string ArchivePath, int Count);

	/// <summary>The profile has no local saves, so nothing was collected.</summary>
	public sealed record LocalSavesDisabled(string Profile);

	/// <summary>The profile has no saves; no archive was written.</summary>
	public sealed record NoSaves;
}
