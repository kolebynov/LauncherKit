namespace LauncherKit.Core.Models;

/// <summary>The outcome of opening the selected profile's saves directory.</summary>
public union OpenSavesDirectoryResult(OpenSavesDirectoryResult.Opened, OpenSavesDirectoryResult.Missing)
{
	public sealed record Opened(string Directory);

	/// <summary>The directory does not exist; it was not created.</summary>
	public sealed record Missing(string Directory);
}
