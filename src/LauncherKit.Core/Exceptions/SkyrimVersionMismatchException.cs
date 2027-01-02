namespace LauncherKit.Core.Exceptions;

/// <summary>
/// The configured Skyrim directory contains SkyrimSE.exe of another version than the product requires. Both editions
/// fail the action instead of overwriting an incompatible installation, and the task stays queued so retrying checks
/// the installation again.
/// </summary>
// The detected and required versions are mandatory UI-mapping data; message-only constructors would create an
// invalid exception.
#pragma warning disable CA1032
public sealed class SkyrimVersionMismatchException : InvalidOperationException
#pragma warning restore CA1032
{
	public Version DetectedVersion { get; }

	public Version RequiredVersion { get; }

	public SkyrimVersionMismatchException(Version detectedVersion, Version requiredVersion)
		: base($"Skyrim {detectedVersion} was found, but version {requiredVersion} is required. Install the required version of Skyrim and retry.")
	{
		DetectedVersion = detectedVersion;
		RequiredVersion = requiredVersion;
	}
}
