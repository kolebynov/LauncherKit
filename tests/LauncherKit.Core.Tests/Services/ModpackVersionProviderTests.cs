using NuGet.Versioning;
using LauncherKit.Core.Services;
using LauncherKit.Infrastructure;
using LauncherKit.TestSupport;

namespace LauncherKit.Core.Tests.Services;

[TestFixture]
public sealed class ModpackVersionProviderTests
{
	private const string FirstSkyrimDirectory = @"C:\Games\Skyrim";
	private const string SecondSkyrimDirectory = @"D:\Games\Skyrim";

	private static string VersionFilePath(string skyrimDirectory) =>
		Path.Combine(skyrimDirectory, ProductTestSupport.CreateProduct().ModpackVersionFile);

	[Test]
	public void Constructor_MissingVersionFile_ReportsNoInstalledVersion()
	{
		// Arrange
		var versionFile = VersionFilePath(FirstSkyrimDirectory);
		var mocker = ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Monitor(mocker, new AppSettings { SkyrimDirectory = FirstSkyrimDirectory });
		var fileSystem = mocker.GetMock<IFileSystemUtils>();
		fileSystem.Setup(x => x.FileExists(versionFile)).Returns(false);

		// Act
		var sut = mocker.CreateInstance<ModpackVersionProvider>(enablePrivate: true);

		// Assert
		Assert.That(sut.InstalledModpackVersion, Is.Null);
		fileSystem.Verify(x => x.FileExists(versionFile), Times.Once);
		fileSystem.VerifyNoOtherCalls();
	}

	[TestCase(null)]
	[TestCase("")]
	public void Constructor_EmptySkyrimDirectory_DoesNotCheckFileSystem(string? skyrimDirectory)
	{
		// Arrange
		var mocker = ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Monitor(mocker, new AppSettings { SkyrimDirectory = skyrimDirectory });

		// Act
		var sut = mocker.CreateInstance<ModpackVersionProvider>(enablePrivate: true);

		// Assert
		Assert.That(sut.InstalledModpackVersion, Is.Null);
		mocker.GetMock<IFileSystemUtils>().VerifyNoOtherCalls();
	}

	[Test]
	public void RefreshInstalledModpackVersion_UnchangedVersion_DoesNotRaiseDuplicateChange()
	{
		// Arrange
		var versionFile = VersionFilePath(FirstSkyrimDirectory);
		var mocker = ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Monitor(mocker, new AppSettings { SkyrimDirectory = FirstSkyrimDirectory });
		var fileSystem = mocker.GetMock<IFileSystemUtils>();
		fileSystem.Setup(x => x.FileExists(versionFile)).Returns(true);
		fileSystem.Setup(x => x.ReadAllText(versionFile)).Returns("4.2.1-beta.3");
		var sut = mocker.CreateInstance<ModpackVersionProvider>(enablePrivate: true);
		var changes = 0;
		sut.PropertyChanged += (_, args) =>
		{
			if (args.PropertyName == nameof(sut.InstalledModpackVersion))
			{
				changes++;
			}
		};

		// Act
		sut.RefreshInstalledModpackVersion();

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(sut.InstalledModpackVersion, Is.EqualTo(NuGetVersion.Parse("4.2.1-beta.3")));
			Assert.That(changes, Is.Zero);
		});
		fileSystem.Verify(x => x.FileExists(versionFile), Times.Exactly(2));
		fileSystem.Verify(x => x.ReadAllText(versionFile), Times.Exactly(2));
		fileSystem.VerifyNoOtherCalls();
	}

	[Test]
	public void SettingsChange_NewInstallationDirectory_RefreshesVersionAndRaisesPropertyChanged()
	{
		// Arrange
		var firstVersionFile = VersionFilePath(FirstSkyrimDirectory);
		var secondVersionFile = VersionFilePath(SecondSkyrimDirectory);
		var mocker = ProductTestSupport.CreateMocker(MockBehavior.Strict);
		var monitor = OptionsStubs.Monitor(mocker, new AppSettings { SkyrimDirectory = FirstSkyrimDirectory });
		var fileSystem = mocker.GetMock<IFileSystemUtils>();
		fileSystem.Setup(x => x.FileExists(firstVersionFile)).Returns(false);
		fileSystem.Setup(x => x.FileExists(secondVersionFile)).Returns(true);
		fileSystem.Setup(x => x.ReadAllText(secondVersionFile)).Returns("5.0.0");
		var sut = mocker.CreateInstance<ModpackVersionProvider>(enablePrivate: true);
		var changes = 0;
		sut.PropertyChanged += (_, _) => changes++;

		// Act
		monitor.Change(new AppSettings { SkyrimDirectory = SecondSkyrimDirectory });

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(sut.InstalledModpackVersion, Is.EqualTo(NuGetVersion.Parse("5.0.0")));
			Assert.That(changes, Is.EqualTo(1));
		});
		fileSystem.Verify(x => x.FileExists(firstVersionFile), Times.Once);
		fileSystem.Verify(x => x.FileExists(secondVersionFile), Times.Once);
		fileSystem.Verify(x => x.ReadAllText(secondVersionFile), Times.Once);
		fileSystem.VerifyNoOtherCalls();
	}
}
