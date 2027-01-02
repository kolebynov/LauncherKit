using LauncherKit.TestSupport;

namespace LauncherKit.Infrastructure.Tests;

[TestFixture]
public sealed class LauncherProductOptionsTests
{
	private static IEnumerable<TestCaseData> BlankableBuilderFields()
	{
		yield return Field(nameof(LauncherProductOptions.SkyrimDataDirectoryName),
			value => ProductTestSupport.CreateBuilder(skyrimDataDirectoryName: value!));
		yield return Field(nameof(LauncherProductOptions.LocalDatabaseFileName),
			value => ProductTestSupport.CreateBuilder(localDatabaseFileName: value!));
		yield return Field(nameof(LauncherProductOptions.OAuthTokenEntropy),
			value => ProductTestSupport.CreateBuilder(oauthTokenEntropy: value!));
		yield return Field(nameof(LauncherProductOptions.EnvironmentVariablePrefix),
			value => ProductTestSupport.CreateBuilder(environmentVariablePrefix: value!));
		yield return Field(nameof(LauncherProductOptions.AppExecutableName),
			value => ProductTestSupport.CreateBuilder(appExecutableName: value!));
		yield return Field(nameof(LauncherProductOptions.DisplayName),
			value => ProductTestSupport.CreateBuilder(displayName: value!));
		yield return Field(nameof(LauncherProductOptions.UserAgentProduct),
			value => ProductTestSupport.CreateBuilder(userAgentProduct: value!));
		yield return Field(nameof(LauncherProductOptions.ModOrganizerDirectoryName),
			value => ProductTestSupport.CreateBuilder(modOrganizerDirectoryName: value!));
		yield return Field(nameof(LauncherProductOptions.ModpackProfileName),
			value => ProductTestSupport.CreateBuilder(modpackProfileName: value!));
		yield return Field(nameof(LauncherProductOptions.ModpackVersionFile),
			value => ProductTestSupport.CreateBuilder(modpackVersionFile: value!));
		yield return Field(nameof(LauncherProductOptions.UserModsSeparator),
			value => ProductTestSupport.CreateBuilder(userModsSeparator: value!));
		yield return Field(nameof(LauncherProductOptions.RequiredSkyrimVersion),
			value => ProductTestSupport.CreateBuilder(requiredSkyrimVersion: value!));
		yield return Field(nameof(LauncherProductOptions.RegistryKey),
			value => ProductTestSupport.CreateBuilder(registryKey: value!));
		yield return Field(nameof(LauncherProductOptions.Version),
			value => ProductTestSupport.CreateBuilder(version: value!));
	}

	[TestCaseSource(nameof(BlankableBuilderFields))]
	public void Builder_Build_BlankRequiredIdentity_ThrowsArgumentExceptionNamingField(string field,
		Func<string?, LauncherProductOptions.Builder> createBuilder)
	{
		foreach (var value in new string?[] { null, string.Empty, " \t" })
		{
			var exception = Assert.Throws<ArgumentException>(() => createBuilder(value).Build());
			Assert.Multiple(() =>
			{
				Assert.That(exception?.ParamName, Is.EqualTo(field), $"{field} = {value ?? "null"}");
				Assert.That(exception?.Message, Does.Contain(field), $"{field} = {value ?? "null"}");
			});
		}
	}

	[Test]
	public void Builder_Build_WithoutEditionSet_DefaultsToStandard()
	{
		var product = new LauncherProductOptions.Builder
		{
			SkyrimDataDirectoryName = ".ExampleLauncher",
			LocalDatabaseFileName = "example-local.db",
			OAuthTokenEntropy = "ExampleLauncher.OAuthToken",
			EnvironmentVariablePrefix = "EXAMPLE_LAUNCHER_",
			AppExecutableName = "ExampleLauncher.exe",
			DisplayName = "Example Modpack",
			UserAgentProduct = "ExampleLauncher",
			ModOrganizerDirectoryName = "Example MO",
			ModpackProfileName = "Example",
			ModpackVersionFile = "Example MO/mods/Example/version.txt",
			UserModsSeparator = "USER MODS",
			RequiredSkyrimVersion = "1.5.97.0",
			RegistryKey = @"HKEY_CURRENT_USER\Software\Example\Example Launcher",
			Version = "1.0.0",
		}.Build();

		Assert.That(product.Edition, Is.EqualTo(LauncherEdition.Standard));
	}

	[Test]
	public void Builder_Build_CommunityEdition_PreservesEdition()
	{
		var product = ProductTestSupport.CreateProduct(edition: LauncherEdition.Community);
		Assert.That(product.Edition, Is.EqualTo(LauncherEdition.Community));
	}

	[Test]
	public void Builder_Build_UndefinedEdition_ThrowsArgumentExceptionNamingEdition()
	{
		var exception = Assert.Throws<ArgumentException>(() =>
			ProductTestSupport.CreateBuilder(edition: (LauncherEdition)999).Build());
		Assert.Multiple(() =>
		{
			Assert.That(exception?.ParamName, Is.EqualTo(nameof(LauncherProductOptions.Edition)));
			Assert.That(exception?.Message, Does.Contain(nameof(LauncherProductOptions.Edition)));
		});
	}

	[Test]
	public void InstallationPaths_UseIndependentIdentities_WithoutChangingGenericStoragePaths()
	{
		var settings = new AppSettings { AppDataDirectory = @"C:\DownloadsRoot", SkyrimDirectory = @"C:\Game" };
		var first = ProductTestSupport.CreateProduct();
		var second = ProductTestSupport.CreateProduct(
			skyrimDataDirectoryName: ".OtherLauncher", modOrganizerDirectoryName: "Other MO");
		Assert.Multiple(() =>
		{
			Assert.That(settings.GetSkyrimAppDataDirectory(first), Is.EqualTo(Path.Combine(settings.SkyrimDirectory, ".ExampleLauncher")));
			Assert.That(settings.GetSkyrimAppDataDirectory(second), Is.EqualTo(Path.Combine(settings.SkyrimDirectory, ".OtherLauncher")));
			Assert.That(settings.GetModOrganizerDirectory(first), Is.EqualTo(Path.Combine(settings.SkyrimDirectory, "Example MO")));
			Assert.That(settings.GetModOrganizerDirectory(second), Is.EqualTo(Path.Combine(settings.SkyrimDirectory, "Other MO")));
			Assert.That(settings.GetDownloadsDirectory(), Is.EqualTo(Path.Combine(settings.AppDataDirectory, "Downloads")));
			Assert.That(settings.GetTempDataDirectory(), Is.EqualTo(Path.Combine(settings.AppDataDirectory, "Temp")));
		});
	}

	[Test]
	public void InstallationPaths_NullIdentity_ThrowsBeforeReturningStatePath()
	{
		var settings = new AppSettings { SkyrimDirectory = @"C:\Game" };
		Assert.Multiple(() =>
		{
			Assert.That(() => settings.GetSkyrimAppDataDirectory(null!), Throws.ArgumentNullException);
			Assert.That(() => settings.GetModOrganizerDirectory(null!), Throws.ArgumentNullException);
		});
	}

	private static TestCaseData Field(string field, Func<string?, LauncherProductOptions.Builder> createBuilder) =>
		new TestCaseData(field, createBuilder).SetName("{m}(" + field + ")");
}
