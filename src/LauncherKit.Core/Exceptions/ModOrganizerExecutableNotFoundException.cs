namespace LauncherKit.Core.Exceptions;

/// <summary>The Mod Organizer executable of the configured Skyrim directory is missing.</summary>
// The path is mandatory diagnostic data; message-only constructors would create an invalid exception.
#pragma warning disable CA1032
public sealed class ModOrganizerExecutableNotFoundException : InvalidOperationException
{
	public string Path { get; }

	public ModOrganizerExecutableNotFoundException(string path)
		: base($"Mod Organizer executable {path} is not found")
	{
		Path = path;
	}
}
