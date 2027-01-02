using LauncherKit.Desktop.Services;
using LauncherKit.Desktop.ViewModels;
using LauncherKit.Core.Services.Abstractions;
using LauncherKit.Core.UserSettings;
using LauncherKit.Infrastructure;
using LauncherKit.TestSupport;

namespace LauncherKit.Desktop.Tests.ViewModels;

[TestFixture]
public sealed class SettingsViewModelTests
{
	[TestCase("en")]
	[TestCase("ru")]
	public async Task SaveSettings_ValidChangedValues_PersistsAndClearsDirtyState(string language)
	{
		// Arrange
		using var skyrim = new TempDirectory();
		using var appData = new TempDirectory();
		var settings = new AllSettings
		{
			App = new AppSettings { SkyrimDirectory = skyrim.Path, AppDataDirectory = appData.Path },
			Download = new DownloadSettings { FileStoragePeriod = FileStoragePeriod.Week },
			Window = new WindowSettings(),
		};
		var mocker = CreateMocker();
		mocker.GetMock<ISettingsService>().Setup(x => x.GetSettings()).Returns(settings);
		mocker.GetMock<ISettingsService>()
			.Setup(x => x.ModifySettings(It.IsAny<Func<AllSettings, ValueTask>>()))
			.Returns(async (Func<AllSettings, ValueTask> modify) => await modify(settings));
		var sut = CreateSettings(mocker);
		using var activation = await sut.Activator.Activate(CancellationToken.None);
		sut.FileStoragePeriod = FileStoragePeriod.Month;
		sut.MaxDownloadSpeedMegabytesPerSecond = 1.5;
		sut.Language = language;

		// Act
		await sut.SaveSettingsCommand.ExecuteAsync(null);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(settings.Download.FileStoragePeriod, Is.EqualTo(FileStoragePeriod.Month));
			Assert.That(settings.Download.MaxDownloadSpeedBytesPerSecond, Is.EqualTo(1536 * 1024));
			Assert.That(settings.App.Language, Is.EqualTo(language));
			Assert.That(sut.HaveUnsavedChanges, Is.False);
		});
		mocker.GetMock<ISettingsService>()
			.Verify(x => x.ModifySettings(It.IsAny<Func<AllSettings, ValueTask>>()), Times.Once);
		mocker.GetMock<IDirectoryPreparationService>()
			.Verify(x => x.PrepareChosenDirectories(skyrim.Path, appData.Path), Times.Once);
	}

	[Test]
	public async Task SaveSettings_UnusableDirectory_RejectsSaveAndKeepsUnsavedEditsAndPreviousSettings()
	{
		// Arrange
		using var skyrim = new TempDirectory();
		using var appData = new TempDirectory();
		using var unusable = new TempDirectory();
		var settings = new AllSettings
		{
			App = new AppSettings { SkyrimDirectory = skyrim.Path, AppDataDirectory = appData.Path, Language = "ru" },
			Download = new DownloadSettings { FileStoragePeriod = FileStoragePeriod.Week },
			Window = new WindowSettings(),
		};
		var mocker = CreateMocker();
		mocker.GetMock<ISettingsService>().Setup(x => x.GetSettings()).Returns(settings);
		mocker.GetMock<IDirectoryPreparationService>()
			.Setup(x => x.PrepareChosenDirectories(skyrim.Path, unusable.Path))
			.Returns(new DirectoryPreparationResult.Failed(
				[new DirectoryFailure(DirectorySetting.AppDataDirectory, unusable.Path)]));
		var sut = CreateSettings(mocker);
		using var activation = await sut.Activator.Activate(CancellationToken.None);
		sut.AppDataDirectoryBrowserViewModel.SelectedDirectory = unusable.Path;
		sut.FileStoragePeriod = FileStoragePeriod.Month;

		// Act
		await sut.SaveSettingsCommand.ExecuteAsync(null);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(settings.App.AppDataDirectory, Is.EqualTo(appData.Path));
			Assert.That(settings.Download.FileStoragePeriod, Is.EqualTo(FileStoragePeriod.Week));
			Assert.That(sut.AppDataDirectoryBrowserViewModel.SelectedDirectory, Is.EqualTo(unusable.Path));
			Assert.That(sut.HaveUnsavedChanges, Is.True);
		});
		mocker.GetMock<ISettingsService>()
			.Verify(x => x.ModifySettings(It.IsAny<Func<AllSettings, ValueTask>>()), Times.Never);
	}

	[Test]
	public async Task SaveSettings_SkyrimInstallationRejected_KeepsEditsAndPreviousSettings()
	{
		// Arrange
		using var skyrim = new TempDirectory();
		using var appData = new TempDirectory();
		var settings = new AllSettings
		{
			App = new AppSettings { SkyrimDirectory = skyrim.Path, AppDataDirectory = appData.Path, Language = "ru" },
			Download = new DownloadSettings { FileStoragePeriod = FileStoragePeriod.Week },
			Window = new WindowSettings(),
		};
		var selectedSkyrim = skyrim.Combine("Skyrim");
		var mocker = CreateMocker();
		mocker.GetMock<ISettingsService>().Setup(x => x.GetSettings()).Returns(settings);
		mocker.GetMock<IDirectoryPreparationService>()
			.Setup(x => x.PrepareChosenDirectories(selectedSkyrim, appData.Path))
			.Returns(new DirectoryPreparationResult.Failed(
			[
				new DirectoryFailure(DirectorySetting.SkyrimDirectory, selectedSkyrim,
					new DirectoryFailureReason.SkyrimVersionMismatch(new Version(1, 6, 1170, 0),
						new Version(1, 5, 97, 0))),
			]));
		var sut = CreateSettings(mocker);
		using var activation = await sut.Activator.Activate(CancellationToken.None);
		sut.SkyrimDirectoryBrowserViewModel.SelectedDirectory = selectedSkyrim;
		sut.Language = "en";
		sut.FileStoragePeriod = FileStoragePeriod.Month;

		// Act
		await sut.SaveSettingsCommand.ExecuteAsync(null);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(settings.App.SkyrimDirectory, Is.EqualTo(skyrim.Path));
			Assert.That(settings.App.Language, Is.EqualTo("ru"));
			Assert.That(settings.Download.FileStoragePeriod, Is.EqualTo(FileStoragePeriod.Week));
			Assert.That(sut.SkyrimDirectoryBrowserViewModel.SelectedDirectory, Is.EqualTo(selectedSkyrim));
			Assert.That(sut.Language, Is.EqualTo("en"));
			Assert.That(sut.HaveUnsavedChanges, Is.True);
		});
		mocker.GetMock<ISettingsService>()
			.Verify(x => x.ModifySettings(It.IsAny<Func<AllSettings, ValueTask>>()), Times.Never);
	}

	[Test]
	public async Task HaveUnsavedChanges_EditRevertAndSave_NotifiesDirtyThenClean()
	{
		// Arrange
		using var skyrim = new TempDirectory();
		using var appData = new TempDirectory();
		var settings = new AllSettings
		{
			App = new AppSettings { SkyrimDirectory = skyrim.Path, AppDataDirectory = appData.Path, Language = "ru" },
			Download = new DownloadSettings { FileStoragePeriod = FileStoragePeriod.Week },
			Window = new WindowSettings(),
		};
		var mocker = CreateMocker();
		mocker.GetMock<ISettingsService>().Setup(x => x.GetSettings()).Returns(settings);
		mocker.GetMock<ISettingsService>()
			.Setup(x => x.ModifySettings(It.IsAny<Func<AllSettings, ValueTask>>()))
			.Returns(async (Func<AllSettings, ValueTask> modify) => await modify(settings));
		var sut = CreateSettings(mocker);
		using var activation = await sut.Activator.Activate(CancellationToken.None);
		var notified = new List<bool>();
		sut.PropertyChanged += (_, args) =>
		{
			if (args.PropertyName == nameof(SettingsViewModel.HaveUnsavedChanges)) notified.Add(sut.HaveUnsavedChanges);
		};

		// Act
		sut.FileStoragePeriod = FileStoragePeriod.Month;
		var afterEdit = notified.ToArray();
		sut.FileStoragePeriod = FileStoragePeriod.Week;
		var afterRevert = notified.ToArray();
		await sut.SaveSettingsCommand.ExecuteAsync(null);

		// Assert: a revert is still an edit; saving clears the state without the notification re-dirtying it.
		Assert.Multiple(() =>
		{
			Assert.That(afterEdit, Is.EqualTo(new[] { true }));
			Assert.That(afterRevert, Is.EqualTo(new[] { true }));
			Assert.That(notified, Is.EqualTo(new[] { true, false }));
			Assert.That(sut.HaveUnsavedChanges, Is.False);
		});
	}

	[Test]
	public async Task Activate_StoredSpeedLimitInBytes_IsShownInMegabytesPerSecond()
	{
		// Arrange
		using var skyrim = new TempDirectory();
		using var appData = new TempDirectory();
		var settings = new AllSettings
		{
			App = new AppSettings { SkyrimDirectory = skyrim.Path, AppDataDirectory = appData.Path },
			Download = new DownloadSettings { MaxDownloadSpeedBytesPerSecond = 3 * 1024 * 1024 },
			Window = new WindowSettings(),
		};
		var mocker = CreateMocker();
		mocker.GetMock<ISettingsService>().Setup(x => x.GetSettings()).Returns(settings);
		var sut = CreateSettings(mocker);

		// Act
		using var activation = await sut.Activator.Activate(CancellationToken.None);

		// Assert
		Assert.That(sut.MaxDownloadSpeedMegabytesPerSecond, Is.EqualTo(3d));
	}

	[TestCase("en")]
	[TestCase("ru")]
	public async Task Activate_StoredLanguage_RestoresSelection(string language)
	{
		var settings = new AllSettings
		{
			App = new AppSettings { Language = language },
			Download = new DownloadSettings(),
			Window = new WindowSettings(),
		};
		var mocker = CreateMocker();
		mocker.GetMock<ISettingsService>().Setup(x => x.GetSettings()).Returns(settings);
		var sut = CreateSettings(mocker);

		using var activation = await sut.Activator.Activate(CancellationToken.None);

		Assert.That(sut.Language, Is.EqualTo(language));
		Assert.That(sut.HaveUnsavedChanges, Is.False);
	}

	[TestCase(null)]
	[TestCase("")]
	[TestCase("de")]
	public async Task SaveSettingsCommand_LanguageNotChosen_CannotExecuteUntilSupportedLanguageSelected(string? language)
	{
		// Arrange
		using var skyrim = new TempDirectory();
		using var appData = new TempDirectory();
		var settings = new AllSettings
		{
			App = new AppSettings { SkyrimDirectory = skyrim.Path, AppDataDirectory = appData.Path, Language = language },
			Download = new DownloadSettings(),
			Window = new WindowSettings(),
		};
		var mocker = CreateMocker();
		mocker.GetMock<ISettingsService>().Setup(x => x.GetSettings()).Returns(settings);
		var sut = CreateSettings(mocker);
		using var activation = await sut.Activator.Activate(CancellationToken.None);
		Assert.That(sut.SaveSettingsCommand.CanExecute(null), Is.False);

		// Act
		sut.Language = "en";

		// Assert
		Assert.That(sut.SaveSettingsCommand.CanExecute(null), Is.True);
	}

	[Test]
	public async Task SaveSettingsCommand_AppDataDirectoryNestedIntoSkyrimDirectory_CannotExecuteAndReportsFieldMessage()
	{
		// Arrange
		using var skyrim = new TempDirectory();
		using var appData = new TempDirectory();
		var settings = new AllSettings
		{
			App = new AppSettings { SkyrimDirectory = skyrim.Path, AppDataDirectory = appData.Path, Language = "ru" },
			Download = new DownloadSettings(),
			Window = new WindowSettings(),
		};
		var mocker = CreateMocker();
		mocker.GetMock<ISettingsService>().Setup(x => x.GetSettings()).Returns(settings);
		var sut = CreateSettings(mocker);
		using var activation = await sut.Activator.Activate(CancellationToken.None);

		// Act
		sut.AppDataDirectoryBrowserViewModel.SelectedDirectory = skyrim.Combine("LauncherData");

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(
				sut.AppDataDirectoryBrowserViewModel
					.GetErrors(nameof(DirectoryBrowserViewModel.SelectedDirectory)),
				Is.EqualTo(new[] { DirectoryConflictErrors.AppDataDirectory }));
			Assert.That(
				sut.SkyrimDirectoryBrowserViewModel
					.GetErrors(nameof(DirectoryBrowserViewModel.SelectedDirectory)),
				Is.EqualTo(new[] { DirectoryConflictErrors.SkyrimDirectory }));
			Assert.That(sut.SaveSettingsCommand.CanExecute(null), Is.False);
		});
	}

	[Test]
	public async Task SkyrimDirectoryChanged_MovedOutOfAppDataDirectory_ClearsConflictError()
	{
		// Arrange
		using var appData = new TempDirectory();
		using var other = new TempDirectory();
		var settings = new AllSettings
		{
			App = new AppSettings { SkyrimDirectory = appData.Combine("Skyrim"), AppDataDirectory = appData.Path, Language = "ru" },
			Download = new DownloadSettings(),
			Window = new WindowSettings(),
		};
		var mocker = CreateMocker();
		mocker.GetMock<ISettingsService>().Setup(x => x.GetSettings()).Returns(settings);
		var sut = CreateSettings(mocker);
		using var activation = await sut.Activator.Activate(CancellationToken.None);
		Assert.That(sut.SaveSettingsCommand.CanExecute(null), Is.False);

		// Act
		sut.SkyrimDirectoryBrowserViewModel.SelectedDirectory = other.Combine("Skyrim");

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(sut.SkyrimDirectoryBrowserViewModel.HasErrors, Is.False);
			Assert.That(sut.AppDataDirectoryBrowserViewModel.HasErrors, Is.False);
			Assert.That(sut.SaveSettingsCommand.CanExecute(null), Is.True);
		});
	}

	[Test]
	public void Constructor_DiscordNotConfigured_AllowsMissingIntegration()
	{
		var mocker = CreateMocker();
		var sut = new SettingsViewModel(mocker.Get<ISettingsService>(), mocker.Get<IUiDispatcher>(),
			mocker.Get<IDirectoryPreparationService>());
		Assert.That(sut.DiscordIntegration, Is.Null);
	}

	private static SettingsViewModel CreateSettings(AutoMocker mocker) =>
		new(mocker.Get<ISettingsService>(), mocker.Get<IUiDispatcher>(),
			mocker.Get<IDirectoryPreparationService>());

	private static AutoMocker CreateMocker()
	{
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.GetMock<IUiDispatcher>().Setup(x => x.Post(It.IsAny<Action>())).Callback<Action>(action => action());
		mocker.GetMock<IDirectoryPreparationService>()
			.Setup(x => x.PrepareChosenDirectories(It.IsAny<string?>(), It.IsAny<string?>()))
			.Returns(DirectoryPreparationResult.Success.Instance);
		return mocker;
	}
}
