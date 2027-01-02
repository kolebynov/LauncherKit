namespace LauncherKit.Core.Exceptions;

/// <summary>
/// The configured Skyrim directory does not contain SkyrimSE.exe when an action needs an installed game: Community
/// always requires an existing installation, and Standard normally installs a missing game through its installation
/// dependency first, so a Standard action without one (such as a direct launch) fails retryably too. The task stays
/// queued so retrying checks the installation again.
/// </summary>
// The required version is mandatory UI-mapping data; message-only constructors would create an invalid exception.
#pragma warning disable CA1032
public sealed class SkyrimNotInstalledException : InvalidOperationException
#pragma warning restore CA1032
{
	public Version RequiredVersion { get; }

	public SkyrimNotInstalledException(Version requiredVersion)
		: base($"Skyrim {requiredVersion} was not found. Install the required version of Skyrim and retry.")
	{
		RequiredVersion = requiredVersion;
	}
}
