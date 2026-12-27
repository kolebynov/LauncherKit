using LauncherKit.Core.Services.Abstractions;

namespace LauncherKit.ConsoleHelper.Tests;

[TestFixture]
public sealed class TestDownloadStorageTests
{
	[Test]
	public void GetUnavailablePaths_AppDataFailures_ReturnsDistinctFailedPathsOnly()
	{
		// Arrange
		var failures = new[]
		{
			new DirectoryFailure(DirectorySetting.SkyrimDirectory, @"C:\Game\Skyrim"),
			new DirectoryFailure(DirectorySetting.AppDataDirectory, @"C:\Data\Temp"),
			new DirectoryFailure(DirectorySetting.AppDataDirectory, @"C:\Data\Temp"),
			new DirectoryFailure(DirectorySetting.AppDataDirectory, @"C:\Data\Downloads"),
		};
		var mocker = new AutoMocker(MockBehavior.Strict);
		var directoryPreparation = mocker.GetMock<IDirectoryPreparationService>();
		directoryPreparation.SetupGet(x => x.StartupFailures).Returns(failures);

		// Act
		var result = TestDownloadStorage.GetUnavailablePaths(directoryPreparation.Object);

		// Assert
		Assert.That(result, Is.EqualTo(new[]
		{
			@"C:\Data\Temp",
			@"C:\Data\Downloads",
		}));
	}

	[Test]
	public void GetUnavailablePaths_OnlySkyrimFailure_ReturnsEmpty()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		var directoryPreparation = mocker.GetMock<IDirectoryPreparationService>();
		directoryPreparation.SetupGet(x => x.StartupFailures).Returns(
		[
			new DirectoryFailure(DirectorySetting.SkyrimDirectory, @"C:\Game\Skyrim"),
		]);

		// Act
		var result = TestDownloadStorage.GetUnavailablePaths(directoryPreparation.Object);

		// Assert
		Assert.That(result, Is.Empty);
	}
}
