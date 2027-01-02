namespace LauncherKit.Infrastructure;

/// <summary>Required consumer-supplied local product identity. No product names are inferred.</summary>
public sealed class LauncherProductOptions
{
	private LauncherProductOptions(
		string skyrimDataDirectoryName,
		string localDatabaseFileName,
		string oauthTokenEntropy,
		string environmentVariablePrefix,
		string appExecutableName,
		string displayName,
		string userAgentProduct,
		string modOrganizerDirectoryName,
		string modpackProfileName,
		string modpackVersionFile,
		string userModsSeparator,
		string requiredSkyrimVersion,
		string registryKey,
		string version,
		LauncherEdition edition)
	{
		SkyrimDataDirectoryName = Require(skyrimDataDirectoryName, nameof(SkyrimDataDirectoryName));
		LocalDatabaseFileName = Require(localDatabaseFileName, nameof(LocalDatabaseFileName));
		OAuthTokenEntropy = Require(oauthTokenEntropy, nameof(OAuthTokenEntropy));
		EnvironmentVariablePrefix = Require(environmentVariablePrefix, nameof(EnvironmentVariablePrefix));
		AppExecutableName = Require(appExecutableName, nameof(AppExecutableName));
		DisplayName = Require(displayName, nameof(DisplayName));
		UserAgentProduct = Require(userAgentProduct, nameof(UserAgentProduct));
		ModOrganizerDirectoryName = Require(modOrganizerDirectoryName, nameof(ModOrganizerDirectoryName));
		ModpackProfileName = Require(modpackProfileName, nameof(ModpackProfileName));
		ModpackVersionFile = Require(modpackVersionFile, nameof(ModpackVersionFile));
		UserModsSeparator = Require(userModsSeparator, nameof(UserModsSeparator));
		RequiredSkyrimVersion = Require(requiredSkyrimVersion, nameof(RequiredSkyrimVersion));
		RegistryKey = Require(registryKey, nameof(RegistryKey));
		Version = Require(version, nameof(Version));
		Edition = RequireEdition(edition);
	}

	public string SkyrimDataDirectoryName { get; }
	public string LocalDatabaseFileName { get; }
	public string OAuthTokenEntropy { get; }
	public string EnvironmentVariablePrefix { get; }
	public string AppExecutableName { get; }
	public string DisplayName { get; }
	public string UserAgentProduct { get; }
	public string ModOrganizerDirectoryName { get; }
	public string ModpackProfileName { get; }
	public string ModpackVersionFile { get; }
	public string UserModsSeparator { get; }
	public string RequiredSkyrimVersion { get; }
	/// <summary>
	/// Registry key under which the consumer's installer writes the launchers root and reads the launcher's data
	/// directories, e.g. <c>HKEY_CURRENT_USER\Software\Company\Product</c>.
	/// </summary>
	public string RegistryKey { get; }
	/// <summary>The running launcher's build version, e.g. <c>1.25.0</c> or <c>1.25.0-beta.42</c>.</summary>
	public string Version { get; }
	/// <summary>The build edition compiled into the launcher; <see cref="LauncherEdition.Standard"/> unless selected at build time.</summary>
	public LauncherEdition Edition { get; }

	private static string Require(string value, string name) =>
		!string.IsNullOrWhiteSpace(value)
			? value
			: throw new ArgumentException($"Consumer product identity requires {name}.", name);

	private static LauncherEdition RequireEdition(LauncherEdition edition) =>
		edition is LauncherEdition.Standard or LauncherEdition.Community
			? edition
			: throw new ArgumentException($"Consumer product identity requires a defined Edition, not '{edition}'.", nameof(Edition));

	/// <summary>Supplies every required identity string and builds the validated options.</summary>
	public sealed class Builder
	{
		public required string SkyrimDataDirectoryName { get; init; }
		public required string LocalDatabaseFileName { get; init; }
		public required string OAuthTokenEntropy { get; init; }
		public required string EnvironmentVariablePrefix { get; init; }
		public required string AppExecutableName { get; init; }
		public required string DisplayName { get; init; }
		public required string UserAgentProduct { get; init; }
		public required string ModOrganizerDirectoryName { get; init; }
		public required string ModpackProfileName { get; init; }
		public required string ModpackVersionFile { get; init; }
		public required string UserModsSeparator { get; init; }
		public required string RequiredSkyrimVersion { get; init; }
		public required string RegistryKey { get; init; }
		public required string Version { get; init; }
		/// <summary>The build edition; defaults to <see cref="LauncherEdition.Standard"/>.</summary>
		public LauncherEdition Edition { get; init; } = LauncherEdition.Standard;

		/// <summary>Rejects an incomplete identity before configuration or installation state is accessed.</summary>
		public LauncherProductOptions Build() => new(
			SkyrimDataDirectoryName,
			LocalDatabaseFileName,
			OAuthTokenEntropy,
			EnvironmentVariablePrefix,
			AppExecutableName,
			DisplayName,
			UserAgentProduct,
			ModOrganizerDirectoryName,
			ModpackProfileName,
			ModpackVersionFile,
			UserModsSeparator,
			RequiredSkyrimVersion,
			RegistryKey,
			Version,
			Edition);
	}
}
