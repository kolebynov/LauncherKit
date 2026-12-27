using Avalonia.Controls.Notifications;
using LauncherKit.Core.Feed;
using LauncherKit.Core.Feed.Mods;
using LauncherKit.Core.Models;
using LauncherKit.Core.Services.Abstractions;
using LauncherKit.Desktop.Localization;
using LauncherKit.Desktop.Services;
using LauncherKit.Infrastructure;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NuGet.Versioning;

namespace LauncherKit.Desktop.Tests.Services;

[TestFixture]
public sealed class ModUpdateNotificationsTests
{
	private const string Title = "Mod updates";

	[Test]
	public async Task Start_InstalledModsWithUpdates_ShowsOneNotificationWithDisplayNamesInFeedOrder()
	{
		var mocker = CreateMocker();
		var graphics = CreateMod("Graphics", new LocalizedText { ["ru"] = "Графика" });
		var current = CreateMod("Current");
		var notInstalled = CreateMod("NotInstalled");
		var voices = CreateMod("Voices");
		SetupFeed(mocker, graphics, current, notInstalled, voices);
		SetupState(mocker, graphics, ModInstallState.Installed(isUpdateAvailable: true, isUninstallSupported: false));
		SetupState(mocker, current, ModInstallState.Installed(isUpdateAvailable: false, isUninstallSupported: true));
		SetupState(mocker, notInstalled, ModInstallState.NotInstalled);
		SetupState(mocker, voices, ModInstallState.Installed(isUpdateAvailable: true, isUninstallSupported: true));
		var capture = Capture(mocker);
		using var sut = mocker.CreateInstance<ModUpdateNotifications>();

		await sut.Start();

		Assert.That(capture.Shown, Has.Count.EqualTo(1));
		Assert.Multiple(() =>
		{
			Assert.That(capture.Shown[0].Type, Is.EqualTo(NotificationType.Information));
			Assert.That(capture.Shown[0].Title, Is.EqualTo(Title));
			Assert.That(capture.Shown[0].Message, Is.EqualTo("Графика\nVoices"));
			Assert.That(capture.Shown[0].IsInProgress, Is.False);
		});
	}

	[Test]
	public async Task Start_NoUpdates_ShowsNothing()
	{
		var mocker = CreateMocker();
		var current = CreateMod("Current");
		var notInstalled = CreateMod("NotInstalled");
		SetupFeed(mocker, current, notInstalled);
		SetupState(mocker, current, ModInstallState.Installed(isUpdateAvailable: false, isUninstallSupported: false));
		SetupState(mocker, notInstalled, ModInstallState.NotInstalled);
		using var sut = mocker.CreateInstance<ModUpdateNotifications>();

		await sut.Start();

		mocker.GetMock<INotificationService>().Verify(x => x.Show(It.IsAny<AppNotification>()), Times.Never);
	}

	[Test]
	public async Task Start_ModpackNotInstalled_DoesNotLoadFeed()
	{
		var mocker = CreateMocker(modpackInstalled: false);
		using var sut = mocker.CreateInstance<ModUpdateNotifications>();

		await sut.Start();

		mocker.GetMock<IFeedProvider>().Verify(x => x.GetModFeedDatas(It.IsAny<CancellationToken>()), Times.Never);
	}

	[Test]
	public async Task Start_CalledAgain_ChecksAndNotifiesOnce()
	{
		var mocker = CreateMocker();
		var mod = CreateMod("Mod");
		SetupFeed(mocker, mod);
		SetupState(mocker, mod, ModInstallState.Installed(isUpdateAvailable: true, isUninstallSupported: false));
		var capture = Capture(mocker);
		using var sut = mocker.CreateInstance<ModUpdateNotifications>();

		await sut.Start();
		await sut.Start();

		Assert.That(capture.Shown, Has.Count.EqualTo(1));
		mocker.GetMock<IFeedProvider>().Verify(x => x.GetModFeedDatas(It.IsAny<CancellationToken>()), Times.Once);
	}

	[Test]
	public async Task Start_AfterDispose_DoesNotCheck()
	{
		var mocker = CreateMocker();
		var sut = mocker.CreateInstance<ModUpdateNotifications>();
		sut.Dispose();

		await sut.Start();

		mocker.GetMock<IModpackVersionProvider>().VerifyGet(x => x.InstalledModpackVersion, Times.Never);
		mocker.GetMock<IFeedProvider>().Verify(x => x.GetModFeedDatas(It.IsAny<CancellationToken>()), Times.Never);
	}

	[Test]
	public async Task Dispose_WhileFeedLoads_CancelsWithoutNotification()
	{
		var mocker = CreateMocker();
		var loadStarted = new TaskCompletionSource();
		mocker.GetMock<IFeedProvider>().Setup(x => x.GetModFeedDatas(It.IsAny<CancellationToken>()))
			.Returns(async (CancellationToken cancellationToken) =>
			{
				loadStarted.SetResult();
				await Task.Delay(Timeout.Infinite, cancellationToken);
				return (IReadOnlyList<ModFeedData>)[];
			});
		var sut = mocker.CreateInstance<ModUpdateNotifications>();
		var check = sut.Start();
		await loadStarted.Task;

		sut.Dispose();
		await check;

		mocker.GetMock<INotificationService>().Verify(x => x.Show(It.IsAny<AppNotification>()), Times.Never);
		mocker.GetMock<INotificationService>().Verify(x => x.Close(It.IsAny<AppNotification>()), Times.Never);
	}

	[Test]
	public async Task Dispose_FeedCompletesAfterDispose_DoesNotSubmitNotification()
	{
		var mocker = CreateMocker();
		var loadStarted = new TaskCompletionSource();
		var finish = new TaskCompletionSource<IReadOnlyList<ModFeedData>>();
		mocker.GetMock<IFeedProvider>().Setup(x => x.GetModFeedDatas(It.IsAny<CancellationToken>()))
			.Returns(async () =>
			{
				loadStarted.SetResult();
				return await finish.Task;
			});
		var mod = CreateMod("Mod");
		SetupState(mocker, mod, ModInstallState.Installed(isUpdateAvailable: true, isUninstallSupported: false));
		var capture = Capture(mocker);
		var sut = mocker.CreateInstance<ModUpdateNotifications>();
		var check = sut.Start();
		await loadStarted.Task;

		sut.Dispose();
		finish.SetResult([mod]);
		await check;

		Assert.That(capture.Shown, Is.Empty);
		Assert.That(capture.Closed, Is.Empty);
	}

	[Test]
	public async Task Dispose_AfterNotificationSubmitted_ClosesSameInstanceAfterShow()
	{
		var mocker = CreateMocker();
		var mod = CreateMod("Mod");
		SetupFeed(mocker, mod);
		SetupState(mocker, mod, ModInstallState.Installed(isUpdateAvailable: true, isUninstallSupported: false));
		var capture = Capture(mocker);
		var sut = mocker.CreateInstance<ModUpdateNotifications>();
		await sut.Start();

		sut.Dispose();

		Assert.Multiple(() =>
		{
			Assert.That(capture.Order, Is.EqualTo(new[] { "show", "close" }));
			Assert.That(capture.Shown, Has.Count.EqualTo(1));
			Assert.That(capture.Closed, Has.Count.EqualTo(1));
			Assert.That(capture.Closed[0], Is.SameAs(capture.Shown[0]));
		});
	}

	[Test]
	public async Task Dispose_BeforeDispatcherDrains_ClosesPendingNotification()
	{
		var mocker = CreateMocker();
		var dispatcher = new QueuedUiDispatcher();
		using var opened = new CancellationTokenSource();
		mocker.GetMock<IAvaloniaApplicationLifetime>().SetupGet(x => x.MainWindowOpened).Returns(opened.Token);
		var managerResolved = false;
		var notificationService = new NotificationService(dispatcher,
			mocker.GetMock<IAvaloniaApplicationLifetime>().Object, () =>
			{
				managerResolved = true;
				return null!;
			});
		mocker.Use<INotificationService>(notificationService);
		var mod = CreateMod("Mod");
		SetupFeed(mocker, mod);
		SetupState(mocker, mod, ModInstallState.Installed(isUpdateAvailable: true, isUninstallSupported: false));
		try
		{
			var sut = mocker.CreateInstance<ModUpdateNotifications>();
			await sut.Start();

			// The scope is disposed before the UI drains the submitted show; the window opens afterwards.
			sut.Dispose();
			opened.Cancel();
			dispatcher.Drain();

			Assert.That(managerResolved, Is.False);
		}
		finally
		{
			notificationService.Dispose();
		}
	}

	[Test]
	public async Task Start_FeedFails_ShowsNothingAndCompletes()
	{
		var mocker = CreateMocker();
		mocker.GetMock<IFeedProvider>().Setup(x => x.GetModFeedDatas(It.IsAny<CancellationToken>()))
			.ThrowsAsync(new InvalidOperationException("feed"));
		using var sut = mocker.CreateInstance<ModUpdateNotifications>();

		await sut.Start();

		mocker.GetMock<INotificationService>().Verify(x => x.Show(It.IsAny<AppNotification>()), Times.Never);
	}

	private static AutoMocker CreateMocker(bool modpackInstalled = true)
	{
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.Use<ILogger<ModUpdateNotifications>>(NullLogger<ModUpdateNotifications>.Instance);
		mocker.GetMock<IModpackVersionProvider>().SetupGet(x => x.InstalledModpackVersion)
			.Returns(modpackInstalled ? new NuGetVersion(3, 3, 0) : null);
		mocker.GetMock<IStringLocalizer<DesktopStrings>>().Setup(x => x[DesktopStrings.ModUpdatesAvailable])
			.Returns(new LocalizedString(DesktopStrings.ModUpdatesAvailable, Title));
		return mocker;
	}

	private static ModFeedData CreateMod(string name, LocalizedText? displayName = null) => new()
	{
		Name = name,
		CategoryId = "mods",
		DisplayName = displayName,
		LogoPath = "",
		DescriptionPath = new LocalizedText { ["ru"] = "" },
		Items = [],
	};

	private static void SetupFeed(AutoMocker mocker, params ModFeedData[] mods) =>
		mocker.GetMock<IFeedProvider>().Setup(x => x.GetModFeedDatas(It.IsAny<CancellationToken>()))
			.ReturnsAsync(mods);

	private static void SetupState(AutoMocker mocker, ModFeedData mod, ModInstallState state) =>
		mocker.GetMock<IInstallationService>().Setup(x => x.GetModInstallState(mod)).Returns(state);

	private static NotificationCapture Capture(AutoMocker mocker)
	{
		var capture = new NotificationCapture();
		var notifications = mocker.GetMock<INotificationService>();
		notifications.Setup(x => x.Show(It.IsAny<AppNotification>()))
			.Callback<AppNotification>(notification =>
			{
				capture.Order.Add("show");
				capture.Shown.Add(notification);
			});
		notifications.Setup(x => x.Close(It.IsAny<AppNotification>()))
			.Callback<AppNotification>(notification =>
			{
				capture.Order.Add("close");
				capture.Closed.Add(notification);
			});
		return capture;
	}

	private sealed class NotificationCapture
	{
		public List<string> Order { get; } = [];
		public List<AppNotification> Shown { get; } = [];
		public List<AppNotification> Closed { get; } = [];
	}
}
