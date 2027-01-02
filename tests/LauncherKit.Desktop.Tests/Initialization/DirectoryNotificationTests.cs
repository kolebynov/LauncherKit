using Avalonia.Controls.Notifications;
using LauncherKit.Core.Services.Abstractions;
using LauncherKit.Core.Utils;
using LauncherKit.Desktop.Initialization;
using LauncherKit.Desktop.Localization;
using LauncherKit.Desktop.Services;
using LauncherKit.Infrastructure;
using LauncherKit.TestSupport;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using R3;

namespace LauncherKit.Desktop.Tests.Initialization;

[TestFixture]
public sealed class DirectoryNotificationTests
{
	private const string Title = "Folders are not writable";
	private const string Message = "The following folders could not be created or accessed";

	[Test]
	public void Initialize_StartupFailures_SubmitsOneLocalizedWarningImmediately()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		using var rejected = new Subject<IReadOnlyList<DirectoryFailure>>();
		var failures = new[]
		{
			new DirectoryFailure(DirectorySetting.SkyrimDirectory, @"C:\Program Files\Game\Skyrim"),
			new DirectoryFailure(DirectorySetting.AppDataDirectory, @"C:\Program Files\Game\Data\Downloads"),
		};
		var (shown, _, formats) = Setup(mocker, failures, rejected);
		using var sut = mocker.CreateInstance<DirectoryNotificationsInitializer>();

		// Act
		sut.Initialize();

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(shown, Has.Count.EqualTo(1));
			Assert.That(shown[0].Type, Is.EqualTo(NotificationType.Warning));
			Assert.That(shown[0].Title, Is.EqualTo(Title));
			Assert.That(shown[0].Message, Is.EqualTo(Message));
			Assert.That(formats, Is.EqualTo(new[]
			{
				@"C:\Program Files\Game\Skyrim" + "\n" + @"C:\Program Files\Game\Data\Downloads",
			}));
		});
	}

	[Test]
	public void Initialize_NoStartupFailures_SubmitsNoWarning()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		using var rejected = new Subject<IReadOnlyList<DirectoryFailure>>();
		var (shown, _, _) = Setup(mocker, [], rejected);
		using var sut = mocker.CreateInstance<DirectoryNotificationsInitializer>();

		// Act
		sut.Initialize();

		// Assert
		Assert.That(shown, Is.Empty);
	}

	[Test]
	public void Initialize_StartupFailures_DoesNotRepeatOnOptionsReload()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		using var rejected = new Subject<IReadOnlyList<DirectoryFailure>>();
		var (shown, _, _) = Setup(mocker, [CreateFailure(@"C:\Program Files\Game\Skyrim")], rejected);
		using var sut = mocker.CreateInstance<DirectoryNotificationsInitializer>();
		sut.Initialize();

		// Act: options reloads do not repeat the startup warning
		var settingsMonitor = (OptionsMonitorStub<AppSettings>)mocker.Get<IOptionsMonitor<AppSettings>>();
		settingsMonitor.Change(new AppSettings());

		// Assert
		Assert.That(shown, Has.Count.EqualTo(1));
	}

	[Test]
	public void Initialize_UserChoiceRejected_ShowsWarningAgainForEveryAttempt()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		using var rejected = new Subject<IReadOnlyList<DirectoryFailure>>();
		var (shown, _, formats) = Setup(mocker, [], rejected);
		using var sut = mocker.CreateInstance<DirectoryNotificationsInitializer>();
		sut.Initialize();

		// Act: the same rejected path warns again for each attempt
		var failure = CreateFailure(@"C:\Blocked\Data");
		rejected.OnNext([failure]);
		rejected.OnNext([failure]);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(shown, Has.Count.EqualTo(2));
			Assert.That(shown.Select(x => x.Type), Is.EqualTo(new[] { NotificationType.Warning, NotificationType.Warning }));
			Assert.That(shown.Select(x => x.Title), Is.EqualTo(new[] { Title, Title }));
			Assert.That(shown.Select(x => x.Message), Is.EqualTo(new[] { Message, Message }));
			Assert.That(formats, Is.EqualTo(new[] { @"C:\Blocked\Data", @"C:\Blocked\Data" }));
		});
	}

	[Test]
	public void Initialize_DuplicateFailedPaths_ListsEachPathOnce()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		using var rejected = new Subject<IReadOnlyList<DirectoryFailure>>();
		var failures = new[]
		{
			CreateFailure(@"C:\Blocked\Data\Downloads"),
			CreateFailure(@"C:\Blocked\Data\Downloads"),
		};
		var (shown, _, formats) = Setup(mocker, failures, rejected);
		using var sut = mocker.CreateInstance<DirectoryNotificationsInitializer>();

		// Act
		sut.Initialize();

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(shown, Has.Count.EqualTo(1));
			Assert.That(formats, Is.EqualTo(new[] { @"C:\Blocked\Data\Downloads" }));
		});
	}

	[Test]
	public void Initialize_RepeatedRejectedChoices_DoesNotRetainSubmittedWarnings()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		using var rejected = new Subject<IReadOnlyList<DirectoryFailure>>();
		WeakReference? submitted = null;
		var notifications = mocker.GetMock<INotificationService>();
		notifications.Setup(x => x.Show(It.IsAny<AppNotification>()))
			.Callback<AppNotification>(notification => submitted = new WeakReference(notification));
		SetupLocalizationAndDirectories(mocker, [], rejected);
		using var sut = mocker.CreateInstance<DirectoryNotificationsInitializer>();
		sut.Initialize();

		// Act: clearing recorded invocations drops the mock's references, so only the initializer could retain them
		var failure = CreateFailure(@"C:\Blocked\Data");
		rejected.OnNext([failure]);
		rejected.OnNext([failure]);
		notifications.Invocations.Clear();
		GC.Collect();
		GC.WaitForPendingFinalizers();
		GC.Collect();

		// Assert
		Assert.That(submitted, Is.Not.Null);
		Assert.That(submitted.IsAlive, Is.False);
	}

	[Test]
	public void Dispose_UnsubscribesWithoutClosingOrRetainingSubmittedWarnings()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		using var rejected = new Subject<IReadOnlyList<DirectoryFailure>>();
		var (shown, closed, _) = Setup(mocker, [CreateFailure(@"C:\Startup\Skyrim")], rejected);
		var sut = mocker.CreateInstance<DirectoryNotificationsInitializer>();
		sut.Initialize();
		rejected.OnNext([CreateFailure(@"C:\Blocked\Data")]);
		Assert.That(shown, Has.Count.EqualTo(2));

		// Act: shutdown stops listening but leaves shown warnings with the user and manager
		sut.Dispose();
		rejected.OnNext([CreateFailure(@"C:\Blocked\Later")]);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(closed, Is.Empty);
			Assert.That(shown, Has.Count.EqualTo(2));
		});
	}

	[Test]
	public void Initialize_RejectedSkyrimMissing_WarnsWithRequiredVersionAndPathOnly()
	{
		// Arrange
		var requiredVersion = new Version(1, 5, 97, 0);
		var path = @"C:\Games\Skyrim";
		var mocker = new AutoMocker(MockBehavior.Strict);
		using var rejected = new Subject<IReadOnlyList<DirectoryFailure>>();
		var (shown, _, formats) = Setup(mocker, [], rejected);
		SetupSkyrimStrings(mocker);
		using var sut = mocker.CreateInstance<DirectoryNotificationsInitializer>();
		sut.Initialize();

		// Act
		rejected.OnNext(
		[
			new DirectoryFailure(DirectorySetting.SkyrimDirectory, path,
				new DirectoryFailureReason.SkyrimMissing(requiredVersion)),
		]);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(shown, Has.Count.EqualTo(1));
			Assert.That(shown[0].Type, Is.EqualTo(NotificationType.Warning));
			Assert.That(shown[0].Title, Is.EqualTo("Skyrim installation problem"));
			Assert.That(shown[0].Message, Is.EqualTo("Skyrim 1.5.97.0 was not found in C:\\Games\\Skyrim."));
			Assert.That(formats, Is.Empty);
		});
	}

	[Test]
	public void Initialize_RejectedSkyrimVersionMismatch_WarnsWithDetectedRequiredAndPath()
	{
		// Arrange
		var detectedVersion = new Version(1, 6, 1170, 0);
		var requiredVersion = new Version(1, 5, 97, 0);
		var path = @"C:\Games\Skyrim";
		var mocker = new AutoMocker(MockBehavior.Strict);
		using var rejected = new Subject<IReadOnlyList<DirectoryFailure>>();
		var (shown, _, formats) = Setup(mocker, [], rejected);
		SetupSkyrimStrings(mocker);
		using var sut = mocker.CreateInstance<DirectoryNotificationsInitializer>();
		sut.Initialize();

		// Act
		rejected.OnNext(
		[
			new DirectoryFailure(DirectorySetting.SkyrimDirectory, path,
				new DirectoryFailureReason.SkyrimVersionMismatch(detectedVersion, requiredVersion)),
		]);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(shown, Has.Count.EqualTo(1));
			Assert.That(shown[0].Title, Is.EqualTo("Skyrim installation problem"));
			Assert.That(shown[0].Message, Is.EqualTo("Skyrim 1.6.1170.0 was found in C:\\Games\\Skyrim, but version 1.5.97.0 is required."));
			Assert.That(formats, Is.Empty);
		});
	}

	[Test]
	public void Initialize_MixedSkyrimAndUnavailableFailures_SubmitsBothWarnings()
	{
		// Arrange
		var requiredVersion = new Version(1, 5, 97, 0);
		var skyrimPath = @"C:\Games\Skyrim";
		var dataPath = @"C:\Blocked\Data";
		var mocker = new AutoMocker(MockBehavior.Strict);
		using var rejected = new Subject<IReadOnlyList<DirectoryFailure>>();
		var (shown, _, formats) = Setup(mocker, [], rejected);
		SetupSkyrimStrings(mocker);
		using var sut = mocker.CreateInstance<DirectoryNotificationsInitializer>();
		sut.Initialize();

		// Act
		rejected.OnNext(
		[
			new DirectoryFailure(DirectorySetting.SkyrimDirectory, skyrimPath,
				new DirectoryFailureReason.SkyrimMissing(requiredVersion)),
			new DirectoryFailure(DirectorySetting.AppDataDirectory, dataPath),
		]);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(shown, Has.Count.EqualTo(2));
			Assert.That(shown[0].Title, Is.EqualTo("Skyrim installation problem"));
			Assert.That(shown[0].Message, Is.EqualTo("Skyrim 1.5.97.0 was not found in C:\\Games\\Skyrim."));
			Assert.That(shown[1].Title, Is.EqualTo(Title));
			Assert.That(shown[1].Message, Is.EqualTo(Message));
			Assert.That(formats, Is.EqualTo(new[] { dataPath }));
		});
	}

	[TestCase(LauncherEdition.Standard)]
	[TestCase(LauncherEdition.Community)]
	public void Initialize_SavedSkyrimVersionMismatch_WarnsOnceAndKeepsPath(LauncherEdition edition)
	{
		// Arrange
		var detectedVersion = new Version(1, 6, 1170, 0);
		var requiredVersion = new Version(1, 5, 97, 0);
		var path = @"C:\Games\Skyrim";
		var settings = new AppSettings { SkyrimDirectory = path };
		var mocker = new AutoMocker(MockBehavior.Strict);
		using var rejected = new Subject<IReadOnlyList<DirectoryFailure>>();
		var (shown, _, formats) = Setup(mocker, [], rejected, settings, edition);
		SetupSkyrimStrings(mocker);
		mocker.GetMock<ISkyrimInstallationChecker>()
			.Setup(x => x.CheckSkyrimInstallation(path))
			.Returns(new SkyrimInstallationCheckResult.VersionMismatch(detectedVersion, requiredVersion));
		using var sut = mocker.CreateInstance<DirectoryNotificationsInitializer>();

		// Act: options reloads do not repeat the startup warning
		sut.Initialize();
		var settingsMonitor = (OptionsMonitorStub<AppSettings>)mocker.Get<IOptionsMonitor<AppSettings>>();
		settingsMonitor.Change(new AppSettings { SkyrimDirectory = path });

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(shown, Has.Count.EqualTo(1));
			Assert.That(shown[0].Type, Is.EqualTo(NotificationType.Warning));
			Assert.That(shown[0].Title, Is.EqualTo("Skyrim installation problem"));
			Assert.That(shown[0].Message,
				Is.EqualTo("Skyrim 1.6.1170.0 was found in C:\\Games\\Skyrim, but version 1.5.97.0 is required."));
			Assert.That(formats, Is.Empty);
			Assert.That(settings.SkyrimDirectory, Is.EqualTo(path));
		});
		mocker.GetMock<ISkyrimInstallationChecker>()
			.Verify(x => x.CheckSkyrimInstallation(path), Times.Once);
	}

	[TestCase(LauncherEdition.Standard)]
	[TestCase(LauncherEdition.Community)]
	public void Initialize_SavedSkyrimInstalled_SubmitsNoWarning(LauncherEdition edition)
	{
		// Arrange
		var path = @"C:\Games\Skyrim";
		var settings = new AppSettings { SkyrimDirectory = path };
		var mocker = new AutoMocker(MockBehavior.Strict);
		using var rejected = new Subject<IReadOnlyList<DirectoryFailure>>();
		var (shown, _, _) = Setup(mocker, [], rejected, settings, edition);
		SetupSkyrimStrings(mocker);
		mocker.GetMock<ISkyrimInstallationChecker>()
			.Setup(x => x.CheckSkyrimInstallation(path))
			.Returns(SkyrimInstallationCheckResult.Installed.Instance);
		using var sut = mocker.CreateInstance<DirectoryNotificationsInitializer>();

		// Act
		sut.Initialize();

		// Assert
		Assert.That(shown, Is.Empty);
	}

	[Test]
	public void Initialize_SavedSkyrimMissingCommunity_WarnsWithRequiredVersionAndPath()
	{
		// Arrange
		var requiredVersion = new Version(1, 5, 97, 0);
		var path = @"C:\Games\Skyrim";
		var settings = new AppSettings { SkyrimDirectory = path };
		var mocker = new AutoMocker(MockBehavior.Strict);
		using var rejected = new Subject<IReadOnlyList<DirectoryFailure>>();
		var (shown, _, formats) = Setup(mocker, [], rejected, settings, LauncherEdition.Community);
		SetupSkyrimStrings(mocker);
		mocker.GetMock<ISkyrimInstallationChecker>()
			.Setup(x => x.CheckSkyrimInstallation(path))
			.Returns(new SkyrimInstallationCheckResult.Missing(requiredVersion));
		using var sut = mocker.CreateInstance<DirectoryNotificationsInitializer>();

		// Act
		sut.Initialize();

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(shown, Has.Count.EqualTo(1));
			Assert.That(shown[0].Type, Is.EqualTo(NotificationType.Warning));
			Assert.That(shown[0].Title, Is.EqualTo("Skyrim installation problem"));
			Assert.That(shown[0].Message, Is.EqualTo("Skyrim 1.5.97.0 was not found in C:\\Games\\Skyrim."));
			Assert.That(formats, Is.Empty);
			Assert.That(settings.SkyrimDirectory, Is.EqualTo(path));
		});
	}

	[Test]
	public void Initialize_SavedSkyrimMissingStandard_DoesNotWarn()
	{
		// Arrange
		var requiredVersion = new Version(1, 5, 97, 0);
		var path = @"C:\Games\Skyrim";
		var settings = new AppSettings { SkyrimDirectory = path };
		var mocker = new AutoMocker(MockBehavior.Strict);
		using var rejected = new Subject<IReadOnlyList<DirectoryFailure>>();
		var (shown, _, _) = Setup(mocker, [], rejected, settings, LauncherEdition.Standard);
		SetupSkyrimStrings(mocker);
		mocker.GetMock<ISkyrimInstallationChecker>()
			.Setup(x => x.CheckSkyrimInstallation(path))
			.Returns(new SkyrimInstallationCheckResult.Missing(requiredVersion));
		using var sut = mocker.CreateInstance<DirectoryNotificationsInitializer>();

		// Act
		sut.Initialize();

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(shown, Is.Empty);
			Assert.That(settings.SkyrimDirectory, Is.EqualTo(path));
		});
	}

	[Test]
	public void Initialize_SavedSkyrimVersionMismatchWithUnavailableData_SubmitsBothWarnings()
	{
		// Arrange
		var detectedVersion = new Version(1, 6, 1170, 0);
		var requiredVersion = new Version(1, 5, 97, 0);
		var skyrimPath = @"C:\Games\Skyrim";
		var dataPath = @"C:\Blocked\Data";
		var settings = new AppSettings { SkyrimDirectory = skyrimPath };
		var mocker = new AutoMocker(MockBehavior.Strict);
		using var rejected = new Subject<IReadOnlyList<DirectoryFailure>>();
		var (shown, _, formats) = Setup(mocker,
			[new DirectoryFailure(DirectorySetting.AppDataDirectory, dataPath)], rejected, settings);
		SetupSkyrimStrings(mocker);
		mocker.GetMock<ISkyrimInstallationChecker>()
			.Setup(x => x.CheckSkyrimInstallation(skyrimPath))
			.Returns(new SkyrimInstallationCheckResult.VersionMismatch(detectedVersion, requiredVersion));
		using var sut = mocker.CreateInstance<DirectoryNotificationsInitializer>();

		// Act
		sut.Initialize();

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(shown, Has.Count.EqualTo(2));
			Assert.That(shown[0].Title, Is.EqualTo("Skyrim installation problem"));
			Assert.That(shown[0].Message,
				Is.EqualTo("Skyrim 1.6.1170.0 was found in C:\\Games\\Skyrim, but version 1.5.97.0 is required."));
			Assert.That(shown[1].Title, Is.EqualTo(Title));
			Assert.That(shown[1].Message, Is.EqualTo(Message));
			Assert.That(formats, Is.EqualTo(new[] { dataPath }));
		});
	}

	private static void SetupSkyrimStrings(AutoMocker mocker)
	{
		var strings = mocker.GetMock<IStringLocalizer<DesktopStrings>>();
		strings.Setup(x => x[DesktopStrings.DirectorySkyrimTitle])
			.Returns(new LocalizedString(DesktopStrings.DirectorySkyrimTitle, "Skyrim installation problem"));
		strings.Setup(x => x[DesktopStrings.DirectorySkyrimNotFound, It.IsAny<object[]>()])
			.Returns<string, object[]>((_, arguments) => new LocalizedString(DesktopStrings.DirectorySkyrimNotFound,
				$"Skyrim {arguments[0]} was not found in {arguments[1]}."));
		strings.Setup(x => x[DesktopStrings.DirectorySkyrimVersionMismatch, It.IsAny<object[]>()])
			.Returns<string, object[]>((_, arguments) => new LocalizedString(DesktopStrings.DirectorySkyrimVersionMismatch,
				$"Skyrim {arguments[0]} was found in {arguments[1]}, but version {arguments[2]} is required."));
	}

	private static DirectoryFailure CreateFailure(string path) =>
		new(DirectorySetting.AppDataDirectory, path);

	private static (List<AppNotification> Shown, List<AppNotification> Closed, List<string?> Formats) Setup(
		AutoMocker mocker, IReadOnlyList<DirectoryFailure> startupFailures,
		Subject<IReadOnlyList<DirectoryFailure>> rejected, AppSettings? settings = null,
		LauncherEdition edition = LauncherEdition.Standard)
	{
		var shown = new List<AppNotification>();
		var closed = new List<AppNotification>();
		var notifications = mocker.GetMock<INotificationService>();
		notifications.Setup(x => x.Show(It.IsAny<AppNotification>())).Callback<AppNotification>(shown.Add);
		notifications.Setup(x => x.Close(It.IsAny<AppNotification>())).Callback<AppNotification>(closed.Add);
		var formats = new List<string?>();
		SetupLocalizationAndDirectories(mocker, startupFailures, rejected, formats, settings, edition);
		return (shown, closed, formats);
	}

	private static void SetupLocalizationAndDirectories(
		AutoMocker mocker, IReadOnlyList<DirectoryFailure> startupFailures,
		Subject<IReadOnlyList<DirectoryFailure>> rejected, List<string?>? formats = null,
		AppSettings? settings = null, LauncherEdition edition = LauncherEdition.Standard)
	{
		var strings = mocker.GetMock<IStringLocalizer<DesktopStrings>>();
		strings.Setup(x => x[DesktopStrings.DirectoryUnavailableTitle])
			.Returns(new LocalizedString(DesktopStrings.DirectoryUnavailableTitle, Title));
		strings.Setup(x => x[DesktopStrings.DirectoryUnavailableMessage, It.IsAny<object[]>()])
			.Callback<string, object[]>((_, arguments) => formats?.Add(arguments[0] as string))
			.Returns(new LocalizedString(DesktopStrings.DirectoryUnavailableMessage, Message));
		OptionsStubs.Options(mocker, ProductTestSupport.CreateProduct(edition: edition));
		OptionsStubs.Monitor(mocker, settings ?? new AppSettings());
		var directoryPreparation = mocker.GetMock<IDirectoryPreparationService>();
		directoryPreparation.SetupGet(x => x.StartupFailures).Returns(startupFailures);
		directoryPreparation.SetupGet(x => x.ChosenDirectoriesRejected).Returns(rejected);
	}
}
