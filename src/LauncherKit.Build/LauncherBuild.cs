using System.Xml.Linq;
using Nuke.Common;
using Nuke.Common.IO;
using Nuke.Common.ProjectModel;
using Nuke.Common.Tools.DotNet;
using static Nuke.Common.Tools.DotNet.DotNetTasks;

namespace LauncherKit.Build;

/// <summary>
/// Reusable NUKE publish, test, installer and editor components. Consumers provide their project names and product
/// props (<see cref="ProductPropsFile"/>); the version and installer output name are read from those props, and the
/// installer is built from them by the kit's WiX projects (kit/installer). No fallback product identity is supplied.
/// The build edition is selected with <c>--launcher-edition</c> (Standard by default, or Community) and forwarded to
/// the launcher publish; each edition has its own default artifact root so <see cref="Clean"/> deletes only its own
/// output.
/// </summary>
public abstract class LauncherBuild : NukeBuild
{
	private const string StandardEdition = "Standard";
	private const string CommunityEdition = "Community";

	[Parameter("Configuration to build - Default is Release")]
	protected readonly string Configuration = "Release";

	[Parameter("Artifacts root directory - Default is out for Standard and out-community for Community")]
	protected readonly AbsolutePath? ArtifactsDirectory;

	[Parameter("Launcher edition: Standard or Community - Default is Standard")]
	protected readonly string LauncherEdition = StandardEdition;

	[Parameter("Version suffix appended to the launcher version, e.g. 'beta.42' - Default is none (stable)")]
	protected readonly string? VersionSuffix;

	[Solution]
	protected readonly Solution Solution = null!;

	protected abstract string LauncherProjectName { get; }
	protected abstract string CollectorProjectName { get; }
	protected abstract string CollectorExecutableName { get; }
	protected abstract string FeedEditorProjectName { get; }

	/// <summary>
	/// The consumer's product props (kit/msbuild/LauncherKit.Product.props), with literal <c>VersionPrefix</c> and
	/// <c>LauncherInstallerOutputName</c> values.
	/// </summary>
	protected abstract AbsolutePath ProductPropsFile { get; }

	/// <summary>The LauncherKit checkout.</summary>
	protected virtual AbsolutePath KitDirectory => RootDirectory / "kit";

	protected string VersionPrefix => ProductProperty("VersionPrefix");

	protected static string Runtime => OperatingSystem.IsWindows() ? "win-x64" : "linux-x64";
	protected string Version => string.IsNullOrWhiteSpace(VersionSuffix)
		? VersionPrefix
		: $"{VersionPrefix}-{VersionSuffix}";
	protected string Edition => ParseEdition(LauncherEdition);
	protected AbsolutePath ArtifactsRoot => ArtifactsDirectory ?? RootDirectory / GetDefaultArtifactsDirectoryName(Edition);
	protected AbsolutePath PublishDirectory => ArtifactsRoot / "publish";
	protected AbsolutePath LauncherPublishDirectory => PublishDirectory / "Launcher";

	public Target Clean => _ => _
		.Executes(() => ArtifactsRoot.DeleteDirectory());

	public Target Test => _ => _
		.Executes(() =>
		{
			DotNetTest(settings => settings
				.SetProjectFile(Solution.Path)
				.SetConfiguration(Configuration)
				.EnableNoLogo()
				.SetLoggers("trx")
				.SetResultsDirectory(ArtifactsRoot / "test-results")
				.SetDataCollector("XPlat Code Coverage"));
		});

	public Target PublishLauncher => _ => _
		.DependsOn(Clean)
		.Executes(() =>
		{
			DotNetPublish(settings => settings
				.SetProject(GetProjectPath(LauncherProjectName))
				.SetConfiguration(Configuration)
				.SetRuntime(Runtime)
				.SetOutput(LauncherPublishDirectory)
				.SetVersionSuffix(VersionSuffix)
				.SetSelfContained(true)
				.SetProperty("LauncherEdition", Edition)
				.SetProperty("PublishAot", true)
				// A global property prevents environment variables from enabling the development API in releases.
				.SetProperty("EnableDevAutomation", false));
		});

	public Target CleanLauncherSymbols => _ => _
		.DependsOn(PublishLauncher)
		.Executes(() =>
		{
			// Neither native symbols nor the project-reference and graphics-library symbols ship with the launcher.
			foreach (var symbolFilePath in LauncherPublishDirectory.GlobFiles("*.pdb"))
			{
				symbolFilePath.DeleteFile();
			}
		});

	/// <summary>
	/// Builds the launcher's per-user MSI (the consumer's LauncherInstallerProject or the kit's default) and the Burn
	/// bundle chaining it from the launcher publish output, and copies them to the edition's artifacts root as
	/// <c>{name}_{version}.msi</c>/<c>{name}_{version}.exe</c> for Standard and
	/// <c>{name}-Community_{version}.msi</c>/<c>{name}-Community_{version}.exe</c> for Community (the setup the feed and
	/// the releases distribute), where {name} is the product's literal <c>LauncherInstallerOutputName</c>. Standard
	/// copies to <c>out/</c> and Community to <c>out-community/</c> unless <c>--artifacts-directory</c> is supplied.
	/// </summary>
	public Target PublishInstaller => _ => _
		.DependsOn(CleanLauncherSymbols)
		.Executes(() =>
		{
			var outputName = ProductProperty("LauncherInstallerOutputName");
			var installerOutputDirectory = PublishDirectory / "Installer";
			DotNetBuild(settings => settings
				.SetProjectFile(KitDirectory / "installer" / "Bundle" / "LauncherKit.Installer.Bundle.wixproj")
				.SetConfiguration(Configuration)
				// WiX's up-to-date check does not see a changed publish output, so a stale package could be reused.
				.EnableNoIncremental()
				.SetVersionSuffix(VersionSuffix)
				.SetProperty("LauncherProductProps", ProductPropsFile)
				.SetProperty("LauncherPublishDirectory", LauncherPublishDirectory)
				.SetProperty("OutDir", installerOutputDirectory + Path.DirectorySeparatorChar));
			(installerOutputDirectory / $"{outputName}.msi").Copy(
				ArtifactsRoot / GetInstallerArtifactFileName(outputName, Edition, Version, "msi"), ExistsPolicy.FileOverwrite);
			(installerOutputDirectory / $"{outputName}.exe").Copy(
				ArtifactsRoot / GetInstallerArtifactFileName(outputName, Edition, Version, "exe"), ExistsPolicy.FileOverwrite);
		});

	public Target PublishConsoleCollector => _ => _
		.DependsOn(Clean)
		.Executes(() =>
		{
			var collectorPublishDirectory = PublishDirectory / "LogsCollector";
			DotNetPublish(settings => settings
				.SetProject(GetProjectPath(CollectorProjectName))
				.SetConfiguration(Configuration)
				.SetRuntime(Runtime)
				.SetOutput(collectorPublishDirectory)
				.SetVersionSuffix(VersionSuffix));
			(collectorPublishDirectory / GetExecutableName(CollectorExecutableName)).CopyToDirectory(ArtifactsRoot);
		});

	public Target PublishConsoleHelper => _ => _
		.Executes(() =>
		{
			DotNetPublish(settings => settings
				.SetProject(GetProjectPath("LauncherKit.ConsoleHelper"))
				.SetConfiguration(Configuration)
				.SetRuntime(Runtime)
				.SetOutput(PublishDirectory / "ConsoleHelper"));
		});

	/// <summary>
	/// Publishes a self-contained editor to the edition's artifacts root as <c>FeedEditor-{runtime}</c>. Blazor and
	/// MudBlazor require reflection; the editor is not trimmed and remains separate from the consumer's default release
	/// targets.
	/// </summary>
	public Target PublishFeedEditor => _ => _
		.DependsOn(Clean)
		.Executes(() =>
		{
			DotNetPublish(settings => settings
				.SetProject(GetProjectPath(FeedEditorProjectName))
				.SetConfiguration(Configuration)
				.SetRuntime(Runtime)
				.SetOutput(ArtifactsRoot / $"FeedEditor-{Runtime}")
				.SetVersionSuffix(VersionSuffix)
				.SetSelfContained(true)
				.SetProperty("LauncherProductProps", ProductPropsFile));
		});

	protected AbsolutePath GetProjectPath(string projectName) =>
		Solution.AllProjects.First(project => project.Name == projectName).Path;

	protected string ProductProperty(string name) =>
		XDocument.Load(ProductPropsFile).Descendants(name).Single().Value.Trim();

	private static string ParseEdition(string? value) => value switch
	{
		StandardEdition => StandardEdition,
		CommunityEdition => CommunityEdition,
		_ => throw new ArgumentException(
			$"Unknown launcher edition '{value}'. Valid values are {StandardEdition} and {CommunityEdition}.", nameof(value)),
	};

	private static string GetDefaultArtifactsDirectoryName(string edition) =>
		ParseEdition(edition) == CommunityEdition ? "out-community" : "out";

	private static string GetInstallerArtifactFileName(string installerOutputName, string edition, string version, string extension)
	{
		var baseName = ParseEdition(edition) == CommunityEdition ? $"{installerOutputName}-Community" : installerOutputName;
		return $"{baseName}_{version}.{extension}";
	}

	private static string GetExecutableName(string name) => OperatingSystem.IsWindows() ? $"{name}.exe" : name;
}
