using System.Diagnostics;
using Microsoft.Extensions.Options;
using LauncherKit.Infrastructure;

namespace LauncherKit.Core.Utils;

public sealed class SkyrimInstallationChecker(IOptions<LauncherProductOptions> product) : ISkyrimInstallationChecker
{
	public SkyrimDirectoryCheckResult CheckSkyrimDirectory(string? directory)
	{
		if (string.IsNullOrEmpty(directory))
		{
			return SkyrimDirectoryCheckResult.NotSkyrimDirectory.Instance;
		}

		var skyrimSePath = Path.Combine(directory, "SkyrimSE.exe");
		if (!File.Exists(skyrimSePath))
		{
			return SkyrimDirectoryCheckResult.NotSkyrimDirectory.Instance;
		}

		var versionInfo = FileVersionInfo.GetVersionInfo(skyrimSePath);

		// The product version resource string is authoritative: Skyrim's numeric product fields do not
		// match the shipped build. A malformed or suffixed string ("1.5.97.0 beta") falls back to those
		// numeric fields instead of throwing, so directory selection never aborts on an odd executable.
		var version = Version.TryParse(versionInfo.ProductVersion, out var productVersion)
			? productVersion
			: new Version(
				versionInfo.ProductMajorPart,
				versionInfo.ProductMinorPart,
				versionInfo.ProductBuildPart,
				versionInfo.ProductPrivatePart);

		return new SkyrimDirectoryCheckResult.SkyrimDirectory(version);
	}

	public SkyrimInstallationCheckResult CheckSkyrimInstallation(string? directory)
	{
		var requiredVersion = Version.Parse(product.Value.RequiredSkyrimVersion);
		return CheckSkyrimDirectory(directory) switch
		{
			SkyrimDirectoryCheckResult.NotSkyrimDirectory => new SkyrimInstallationCheckResult.Missing(requiredVersion),
			SkyrimDirectoryCheckResult.SkyrimDirectory(var detectedVersion) when detectedVersion == requiredVersion =>
				SkyrimInstallationCheckResult.Installed.Instance,
			SkyrimDirectoryCheckResult.SkyrimDirectory(var detectedVersion) =>
				new SkyrimInstallationCheckResult.VersionMismatch(detectedVersion, requiredVersion),
		};
	}
}
