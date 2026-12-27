using Avalonia.Controls.Notifications;
using LauncherKit.Core.Services.Abstractions;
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

	private static DirectoryFailure CreateFailure(string path) =>
		new(DirectorySetting.AppDataDirectory, path);

	private static (List<AppNotification> Shown, List<AppNotification> Closed, List<string?> Formats) Setup(
		AutoMocker mocker, IReadOnlyList<DirectoryFailure> startupFailures,
		Subject<IReadOnlyList<DirectoryFailure>> rejected)
	{
		var shown = new List<AppNotification>();
		var closed = new List<AppNotification>();
		var notifications = mocker.GetMock<INotificationService>();
		notifications.Setup(x => x.Show(It.IsAny<AppNotification>())).Callback<AppNotification>(shown.Add);
		notifications.Setup(x => x.Close(It.IsAny<AppNotification>())).Callback<AppNotification>(closed.Add);
		var formats = new List<string?>();
		SetupLocalizationAndDirectories(mocker, startupFailures, rejected, formats);
		return (shown, closed, formats);
	}

	private static void SetupLocalizationAndDirectories(
		AutoMocker mocker, IReadOnlyList<DirectoryFailure> startupFailures,
		Subject<IReadOnlyList<DirectoryFailure>> rejected, List<string?>? formats = null)
	{
		var strings = mocker.GetMock<IStringLocalizer<DesktopStrings>>();
		strings.Setup(x => x[DesktopStrings.DirectoryUnavailableTitle])
			.Returns(new LocalizedString(DesktopStrings.DirectoryUnavailableTitle, Title));
		strings.Setup(x => x[DesktopStrings.DirectoryUnavailableMessage, It.IsAny<object[]>()])
			.Callback<string, object[]>((_, arguments) => formats?.Add(arguments[0] as string))
			.Returns(new LocalizedString(DesktopStrings.DirectoryUnavailableMessage, Message));
		OptionsStubs.Monitor(mocker, new AppSettings());
		var directoryPreparation = mocker.GetMock<IDirectoryPreparationService>();
		directoryPreparation.SetupGet(x => x.StartupFailures).Returns(startupFailures);
		directoryPreparation.SetupGet(x => x.ChosenDirectoriesRejected).Returns(rejected);
	}
}
