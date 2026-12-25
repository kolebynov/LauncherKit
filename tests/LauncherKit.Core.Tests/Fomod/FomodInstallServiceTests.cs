using Microsoft.Extensions.Logging.Abstractions;
using LauncherKit.Core.Fomod;
using LauncherKit.Core.Services;
using LauncherKit.Core.Services.Abstractions;
using LauncherKit.Infrastructure;
using LauncherKit.TestSupport;

namespace LauncherKit.Core.Tests.Fomod;

[TestFixture]
public sealed class FomodInstallServiceTests
{
	[Test]
	public async Task CreateInstaller_ModuleConfiguration_ParsesTitleAndSteps()
	{
		// Arrange
		using var temp = new TempDirectory();
		var extractionDirectory = temp.CreateDirectory("extract");
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = temp.Path });
		mocker.Use<Microsoft.Extensions.Logging.ILogger<LauncherKit.Core.Fomod.FomodInstaller>>(
			NullLogger<LauncherKit.Core.Fomod.FomodInstaller>.Instance);
		var fileSystem = mocker.GetMock<IFileSystemUtils>();
		fileSystem.Setup(x => x.ReadAllText(Path.Combine(extractionDirectory, "ModuleConfig.xml"), CancellationToken.None))
			.ReturnsAsync(File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "ModuleConfig.xml")));
		fileSystem.Setup(x => x.GetDirectories(extractionDirectory)).Returns(Array.Empty<string>());
		fileSystem.Setup(x => x.SafeDeleteDirectory(extractionDirectory))
			.Returns(FileSystemUtils.SafeDeleteResult.Success.Instance);
		var modDirectory = Path.Combine(temp.Path, ProductTestSupport.CreateProduct().ModOrganizerDirectoryName, "mods", "Example Mod");
		fileSystem.Setup(x => x.DirectoryExists(modDirectory)).Returns(false);
		fileSystem.Setup(x => x.SafeDeleteDirectory(modDirectory))
			.Returns(FileSystemUtils.SafeDeleteResult.NotExist.Instance);
		fileSystem.Setup(x => x.MoveContents(
			It.Is<IEnumerable<string>>(directories => !directories.Any()), modDirectory));
		mocker.GetMock<ITempStorageService>()
			.Setup(x => x.CreateTempDirectory())
			.Returns(new TempStorageService.TempDirectoryHandle(extractionDirectory, fileSystem.Object));
		mocker.GetMock<ISevenZipService>()
			.Setup(x => x.ExtractEntriesFromArchive(
				It.Is<IEnumerable<string>>(paths => paths.SequenceEqual(new[] { "FOMOD/ModuleConfig.xml" })),
				"archive.7z", extractionDirectory, false, null, CancellationToken.None))
			.Returns(Task.CompletedTask);
		mocker.Use<IComparer<string>>(StringComparer.OrdinalIgnoreCase);
		var sut = mocker.CreateInstance<FomodInstallService>();
		mocker.GetMock<ISevenZipService>()
			.Setup(x => x.ExtractEntriesFromArchive(
				It.Is<IEnumerable<string>>(paths => paths.SequenceEqual(new[] { "1. MD's Graphics Lite - Part 1" })),
				"archive.7z", extractionDirectory, true, null, CancellationToken.None))
			.Returns(Task.CompletedTask);

		// Act
		var installer = await sut.CreateInstaller("archive.7z", "Example Mod", CancellationToken.None);
		await installer.Install([], null, null, CancellationToken.None);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(installer.Title, Is.EqualTo("Установка MD's Graphics Lite"));
			Assert.That(installer.InstallSteps, Is.Not.Empty);
		});
	}

	[Test]
	public async Task CreateInstaller_CancellationToken_PropagatesToExtractionAndConfigurationRead()
	{
		// Arrange
		using var temp = new TempDirectory();
		var extractionDirectory = temp.CreateDirectory("extract");
		using var cancellation = new CancellationTokenSource();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = temp.Path });
		mocker.Use<Microsoft.Extensions.Logging.ILogger<LauncherKit.Core.Fomod.FomodInstaller>>(
			NullLogger<LauncherKit.Core.Fomod.FomodInstaller>.Instance);
		var fileSystem = mocker.GetMock<IFileSystemUtils>();
		var configPath = Path.Combine(extractionDirectory, "ModuleConfig.xml");
		fileSystem.Setup(x => x.ReadAllText(configPath, cancellation.Token))
			.ReturnsAsync(File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "ModuleConfig.xml")));
		fileSystem.Setup(x => x.SafeDeleteDirectory(extractionDirectory))
			.Returns(FileSystemUtils.SafeDeleteResult.Success.Instance);
		mocker.GetMock<ITempStorageService>()
			.Setup(x => x.CreateTempDirectory())
			.Returns(new TempStorageService.TempDirectoryHandle(extractionDirectory, fileSystem.Object));
		var sevenZip = mocker.GetMock<ISevenZipService>();
		sevenZip.Setup(x => x.ExtractEntriesFromArchive(
				It.Is<IEnumerable<string>>(paths => paths.SequenceEqual(new[] { "FOMOD/ModuleConfig.xml" })),
				"archive.7z", extractionDirectory, false, null, cancellation.Token))
			.Returns(Task.CompletedTask);
		mocker.Use<IComparer<string>>(StringComparer.OrdinalIgnoreCase);
		var sut = mocker.CreateInstance<FomodInstallService>();

		// Act
		var installer = await sut.CreateInstaller("archive.7z", "Example Mod", cancellation.Token);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(installer.Title, Is.EqualTo("Установка MD's Graphics Lite"));
			sevenZip.Verify(x => x.ExtractEntriesFromArchive(
				It.IsAny<IEnumerable<string>>(), "archive.7z", extractionDirectory, false, null, cancellation.Token), Times.Once);
			fileSystem.Verify(x => x.ReadAllText(configPath, cancellation.Token), Times.Once);
		});
	}

	[Test]
	public async Task CreateInstaller_CancelledAfterExtraction_PropagatesCancellationWithoutParsingConfiguration()
	{
		// Arrange
		using var temp = new TempDirectory();
		var extractionDirectory = temp.CreateDirectory("extract");
		using var cancellation = new CancellationTokenSource();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = temp.Path });
		mocker.Use<Microsoft.Extensions.Logging.ILogger<LauncherKit.Core.Fomod.FomodInstaller>>(
			NullLogger<LauncherKit.Core.Fomod.FomodInstaller>.Instance);
		var fileSystem = mocker.GetMock<IFileSystemUtils>();
		var configPath = Path.Combine(extractionDirectory, "ModuleConfig.xml");
		fileSystem.Setup(x => x.ReadAllText(configPath, cancellation.Token))
			.Returns(() => Task.FromCanceled<string>(cancellation.Token));
		fileSystem.Setup(x => x.SafeDeleteDirectory(extractionDirectory))
			.Returns(FileSystemUtils.SafeDeleteResult.Success.Instance);
		mocker.GetMock<ITempStorageService>()
			.Setup(x => x.CreateTempDirectory())
			.Returns(new TempStorageService.TempDirectoryHandle(extractionDirectory, fileSystem.Object));
		mocker.GetMock<ISevenZipService>()
			.Setup(x => x.ExtractEntriesFromArchive(
				It.Is<IEnumerable<string>>(paths => paths.SequenceEqual(new[] { "FOMOD/ModuleConfig.xml" })),
				"archive.7z", extractionDirectory, false, null, cancellation.Token))
			.Callback(() => cancellation.Cancel())
			.Returns(Task.CompletedTask);
		mocker.Use<IComparer<string>>(StringComparer.OrdinalIgnoreCase);
		var sut = mocker.CreateInstance<FomodInstallService>();

		// Act
		var exception = await Assert.CatchAsync<OperationCanceledException>(
			() => sut.CreateInstaller("archive.7z", "Example Mod", cancellation.Token));

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(exception.CancellationToken, Is.EqualTo(cancellation.Token));
			fileSystem.Verify(x => x.ReadAllText(configPath, cancellation.Token), Times.Once);
		});
	}

	[TestCase("Library.")]
	[TestCase("Library ")]
	[TestCase("Library. ")]
	public void CreateInstaller_AliasedModName_RejectsBeforeExtraction(string modName)
	{
		// Arrange
		using var temp = new TempDirectory();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = temp.Path });
		mocker.Use<Microsoft.Extensions.Logging.ILogger<LauncherKit.Core.Fomod.FomodInstaller>>(
			NullLogger<LauncherKit.Core.Fomod.FomodInstaller>.Instance);
		var sut = mocker.CreateInstance<FomodInstallService>();

		// Act
		// Assert
		Assert.That(async () => await sut.CreateInstaller("archive.7z", modName, CancellationToken.None),
			Throws.ArgumentException.With.Property(nameof(ArgumentException.ParamName)).EqualTo("modName"));
		mocker.GetMock<ISevenZipService>().VerifyNoOtherCalls();
		mocker.GetMock<ITempStorageService>().VerifyNoOtherCalls();
		mocker.GetMock<IFileSystemUtils>().VerifyNoOtherCalls();
	}
}
