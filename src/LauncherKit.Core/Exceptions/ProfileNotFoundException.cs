namespace LauncherKit.Core.Exceptions;

/// <summary>The profile selected in <c>ModOrganizer.ini</c> is missing, invalid or has no <c>settings.ini</c>.</summary>
// The profile is mandatory UI-mapping data; message-only constructors would create an invalid exception.
#pragma warning disable CA1032
public sealed class ProfileNotFoundException : InvalidOperationException
{
	public string Profile { get; }

	public ProfileNotFoundException(string profile)
		: base($"Mod Organizer profile {profile} is not found")
	{
		Profile = profile;
	}
}
