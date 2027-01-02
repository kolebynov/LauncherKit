using LauncherKit.Infrastructure;

namespace LauncherKit.TestSupport;

public static class ProductTestSupport
{
	public static LauncherProductOptions CreateProduct(
		string skyrimDataDirectoryName = ".ExampleLauncher",
		string localDatabaseFileName = "example-local.db",
		string oauthTokenEntropy = "ExampleLauncher.OAuthToken",
		string environmentVariablePrefix = "EXAMPLE_LAUNCHER_",
		string modOrganizerDirectoryName = "Example MO",
		LauncherEdition edition = LauncherEdition.Standard) =>
		CreateBuilder(skyrimDataDirectoryName, localDatabaseFileName, oauthTokenEntropy, environmentVariablePrefix,
			modOrganizerDirectoryName,
			modpackVersionFile: Path.Combine("Example MO", "mods", "Example", "version.txt"), edition: edition).Build();

	public static LauncherProductOptions.Builder CreateBuilder(
		string skyrimDataDirectoryName = ".ExampleLauncher",
		string localDatabaseFileName = "example-local.db",
		string oauthTokenEntropy = "ExampleLauncher.OAuthToken",
		string environmentVariablePrefix = "EXAMPLE_LAUNCHER_",
		string modOrganizerDirectoryName = "Example MO",
		string appExecutableName = "ExampleLauncher.exe",
		string displayName = "Example Modpack",
		string userAgentProduct = "ExampleLauncher",
		string modpackProfileName = "Example",
		string modpackVersionFile = "Example MO/mods/Example/version.txt",
		string userModsSeparator = "USER MODS",
		string requiredSkyrimVersion = "1.5.97.0",
		string registryKey = @"HKEY_CURRENT_USER\Software\Example\Example Launcher",
		string version = "1.0.0",
		LauncherEdition edition = LauncherEdition.Standard) => new()
	{
		SkyrimDataDirectoryName = skyrimDataDirectoryName,
		LocalDatabaseFileName = localDatabaseFileName,
		OAuthTokenEntropy = oauthTokenEntropy,
		EnvironmentVariablePrefix = environmentVariablePrefix,
		AppExecutableName = appExecutableName,
		DisplayName = displayName,
		UserAgentProduct = userAgentProduct,
		ModOrganizerDirectoryName = modOrganizerDirectoryName,
		ModpackProfileName = modpackProfileName,
		ModpackVersionFile = modpackVersionFile,
		UserModsSeparator = userModsSeparator,
		RequiredSkyrimVersion = requiredSkyrimVersion,
		RegistryKey = registryKey,
		Version = version,
		Edition = edition,
	};

	public static AutoMocker CreateMocker(MockBehavior behavior = MockBehavior.Strict)
	{
		var mocker = new AutoMocker(behavior);
		var product = CreateProduct();
		OptionsStubs.Options(mocker, product);
		mocker.Use(product);
		return mocker;
	}
}
