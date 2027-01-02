﻿namespace LauncherKit.Core.Utils;

public union SkyrimDirectoryCheckResult(SkyrimDirectoryCheckResult.NotSkyrimDirectory, SkyrimDirectoryCheckResult.SkyrimDirectory)
{
	public sealed record NotSkyrimDirectory;

	public sealed record SkyrimDirectory(Version SkyrimVersion);
}

/// <summary>Outcome of checking a directory against the product's required Skyrim installation.</summary>
public union SkyrimInstallationCheckResult(
	SkyrimInstallationCheckResult.Installed,
	SkyrimInstallationCheckResult.Missing,
	SkyrimInstallationCheckResult.VersionMismatch)
{
	/// <summary>The directory contains SkyrimSE.exe with the product's required version.</summary>
	public sealed record Installed;

	/// <summary>The directory does not contain SkyrimSE.exe.</summary>
	public sealed record Missing(Version RequiredVersion);

	/// <summary>The directory contains SkyrimSE.exe with another version.</summary>
	public sealed record VersionMismatch(Version DetectedVersion, Version RequiredVersion);
}

public interface ISkyrimInstallationChecker
{
	SkyrimDirectoryCheckResult CheckSkyrimDirectory(string? directory);

	/// <summary>Checks <paramref name="directory"/> against the product's required Skyrim version.</summary>
	SkyrimInstallationCheckResult CheckSkyrimInstallation(string? directory);
}
