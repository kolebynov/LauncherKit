using Avalonia.Controls.Notifications;
using LauncherKit.Infrastructure;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Time.Testing;
using LauncherKit.Core.Feed;
using LauncherKit.Desktop.Initialization;
using LauncherKit.Desktop.Localization;
using LauncherKit.Desktop.Services;
using LauncherKit.Desktop.ViewModels;
using R3;

namespace LauncherKit.Desktop.Tests.Initialization;

[TestFixture]
public sealed class FeedLoadNotificationsInitializerTests
{
	[Test]
	public void Initialize_LoadFailure_ReplacesLoadingToastThenClosesErrorOnIdle()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		using var events = new Subject<FeedLoadEvent>();
		var clock = new FakeTimeProvider();
		mocker.GetMock<IFeedProvider>().SetupGet(x => x.LoadEvents).Returns(events);
		using var status = new FeedLoadStatusViewModel(
			mocker.GetMock<IFeedProvider>().Object, clock, new ImmediateUiDispatcher());
		mocker.Use(status);
		var order = new List<string>();
		var shown = new List<AppNotification>();
		var closed = new List<AppNotification>();
		var notifications = mocker.GetMock<INotificationService>();
		notifications.Setup(x => x.Show(It.IsAny<AppNotification>()))
			.Callback<AppNotification>(notification =>
			{
				order.Add("show");
				shown.Add(notification);
			});
		notifications.Setup(x => x.Close(It.IsAny<AppNotification>()))
			.Callback<AppNotification>(notification =>
			{
				order.Add("close");
				closed.Add(notification);
			});
		var strings = mocker.GetMock<IStringLocalizer<DesktopStrings>>();
		strings.Setup(x => x[DesktopStrings.FeedLoading])
			.Returns(new LocalizedString(DesktopStrings.FeedLoading, "Loading"));
		strings.Setup(x => x[DesktopStrings.FeedLoadFailed])
			.Returns(new LocalizedString(DesktopStrings.FeedLoadFailed, "Failed"));
		strings.Setup(x => x[DesktopStrings.FeedUnavailableFeatures])
			.Returns(new LocalizedString(DesktopStrings.FeedUnavailableFeatures, "Unavailable"));
		strings.Setup(x => x[DesktopStrings.ExceptionUnknown, It.IsAny<object[]>()])
			.Returns(new LocalizedString(DesktopStrings.ExceptionUnknown, "Error"));
		mocker.Use(new ExceptionTexts(strings.Object));
		using var sut = mocker.CreateInstance<FeedLoadNotificationsInitializer>();
		sut.Initialize();

		// Act
		events.OnNext(FeedLoadEvent.Started.Instance);
		clock.Advance(FeedLoadStatusViewModel.ProgressDelay);
		events.OnNext(new FeedLoadEvent.Failed(new InvalidOperationException("feed down")));
		events.OnNext(FeedLoadEvent.Succeeded.Instance);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(order, Is.EqualTo(new[] { "show", "close", "show", "close" }));
			Assert.That(shown, Has.Count.EqualTo(2));
			Assert.That(closed, Has.Count.EqualTo(2));
			Assert.That(closed[0], Is.SameAs(shown[0]));
			Assert.That(closed[1], Is.SameAs(shown[1]));
			Assert.That(shown[0].Type, Is.EqualTo(NotificationType.Information));
			Assert.That(shown[0].Title, Is.EqualTo("Loading"));
			Assert.That(shown[0].IsInProgress, Is.True);
			Assert.That(shown[1].Type, Is.EqualTo(NotificationType.Error));
			Assert.That(shown[1].Title, Is.EqualTo("Failed"));
			Assert.That(shown[1].Message, Is.EqualTo("Error\nUnavailable"));
			Assert.That(shown[1].IsInProgress, Is.False);
		});
	}
}

[TestFixture]
public sealed class FeedLoadStatusViewModelTests
{
	[Test]
	public void FastLoad_DoesNotExposeLoadingState()
	{
		using var events = new Subject<FeedLoadEvent>();
		var clock = new FakeTimeProvider();
		using var sut = Create(events, clock);
		events.OnNext(FeedLoadEvent.Started.Instance);
		clock.Advance(FeedLoadStatusViewModel.ProgressDelay - TimeSpan.FromMilliseconds(1));
		Assert.That(sut.Status, Is.TypeOf<FeedLoadStatus.Idle>());
		events.OnNext(FeedLoadEvent.Succeeded.Instance);
		clock.Advance(FeedLoadStatusViewModel.ProgressDelay);
		Assert.That(sut.Status, Is.TypeOf<FeedLoadStatus.Idle>());
	}

	[Test]
	public void SlowLoad_ExposesLoadingThenIdle()
	{
		using var events = new Subject<FeedLoadEvent>();
		var clock = new FakeTimeProvider();
		using var sut = Create(events, clock);
		events.OnNext(FeedLoadEvent.Started.Instance);
		clock.Advance(FeedLoadStatusViewModel.ProgressDelay);
		Assert.That(sut.Status, Is.TypeOf<FeedLoadStatus.Loading>());
		events.OnNext(FeedLoadEvent.Succeeded.Instance);
		Assert.That(sut.Status, Is.TypeOf<FeedLoadStatus.Idle>());
	}

	[Test]
	public void Failure_PreservesExceptionAndCancelsDelayedLoading()
	{
		using var events = new Subject<FeedLoadEvent>();
		var clock = new FakeTimeProvider();
		using var sut = Create(events, clock);
		var error = new InvalidOperationException("feed unavailable");
		events.OnNext(FeedLoadEvent.Started.Instance);
		events.OnNext(new FeedLoadEvent.Failed(error));
		clock.Advance(FeedLoadStatusViewModel.ProgressDelay);
		Assert.That(sut.Status, Is.EqualTo(new FeedLoadStatus.Failed(error)));
		events.OnNext(FeedLoadEvent.Started.Instance);
		events.OnNext(FeedLoadEvent.Succeeded.Instance);
		Assert.That(sut.Status, Is.TypeOf<FeedLoadStatus.Idle>());
	}

	private static FeedLoadStatusViewModel Create(Observable<FeedLoadEvent> events, TimeProvider clock)
	{
		var feed = new Mock<IFeedProvider>(MockBehavior.Strict);
		feed.SetupGet(x => x.LoadEvents).Returns(events);
		return new FeedLoadStatusViewModel(feed.Object, clock, ImmediateUiDispatcher.Instance);
	}
}
