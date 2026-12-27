using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using LauncherKit.Desktop.Services;

namespace LauncherKit.Desktop.Tests.Services;

[NonParallelizable]
[TestFixture]
public sealed class NotificationServiceTests
{
	[AvaloniaTest]
	public async Task Show_BeforeOpen_BackgroundCall_QueuesUntilOpenThenDeliversInCallOrder()
	{
		// Arrange
		using var harness = new Harness();
		var first = CreateNotification(NotificationType.Information, "First");
		var second = CreateNotification(NotificationType.Error, "Second");

		// Act: submissions before opening only queue, even when drained on the UI
		await Task.Run(() => harness.Service.Show(first));
		harness.Service.Show(second);
		harness.Dispatcher.Drain();

		// Assert: nothing delivered until the window opens
		Assert.That(harness.ManagerResolves, Is.Zero);

		harness.Open();
		harness.Dispatcher.Drain();

		Assert.Multiple(() =>
		{
			Assert.That(harness.ManagerResolves, Is.EqualTo(1));
			var cards = Cards(harness.Manager!);
			Assert.That(cards.Select(card => card.Content), Is.EqualTo(new object[] { first, second }));
			Assert.That(cards.Select(card => card.NotificationType),
				Is.EqualTo(new[] { NotificationType.Information, NotificationType.Error }));
			Assert.That(cards.All(card => !card.IsClosing), Is.True);
		});
	}

	[AvaloniaTest]
	public void Show_AfterAlreadyOpenWindow_DeliversWithoutWaitingForAnotherTransition()
	{
		// Arrange: the token is already cancelled when the service is created
		using var harness = new Harness(opened: true);
		harness.Dispatcher.Drain();
		Assert.That(harness.ManagerResolves, Is.Zero);

		// Act
		var notification = CreateNotification(NotificationType.Warning, "Already open");
		harness.Service.Show(notification);
		harness.Dispatcher.Drain();

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(harness.ManagerResolves, Is.EqualTo(1));
			var card = Cards(harness.Manager!).Single();
			Assert.That(card.Content, Is.SameAs(notification));
			Assert.That(card.NotificationType, Is.EqualTo(NotificationType.Warning));
			Assert.That(card.IsClosing, Is.False);
		});
	}

	[AvaloniaTest]
	public void Open_NoPendingNotifications_DoesNotResolveProviderUntilADelivery()
	{
		// Arrange
		using var harness = new Harness();

		// Act
		harness.Open();
		harness.Dispatcher.Drain();

		// Assert
		Assert.That(harness.ManagerResolves, Is.Zero);

		harness.Service.Show(CreateNotification(NotificationType.Information, "Delivered"));
		harness.Dispatcher.Drain();

		Assert.That(harness.ManagerResolves, Is.EqualTo(1));
	}

	[AvaloniaTest]
	public void Close_BeforeOpen_RemovesOnlyMatchingPendingInstance_EvenWhenUiDrainsAfterOpening()
	{
		// Arrange: posted Show and Close both precede the opened transition; the UI drains afterwards
		using var harness = new Harness();
		var closed = CreateNotification(NotificationType.Information, "Same text", "Same message");
		var equalContent = CreateNotification(NotificationType.Information, "Same text", "Same message");
		Assert.That(equalContent, Is.Not.SameAs(closed));
		harness.Service.Show(closed);
		harness.Service.Show(equalContent);
		harness.Service.Close(closed);

		// Act
		harness.Open();
		harness.Dispatcher.Drain();

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(harness.ManagerResolves, Is.EqualTo(1));
			var cards = Cards(harness.Manager!);
			Assert.That(cards, Has.Count.EqualTo(1));
			Assert.That(cards[0].Content, Is.SameAs(equalContent));
		});
	}

	[AvaloniaTest]
	public void Close_PendingWithDifferentInstanceOfEqualContent_DoesNotCancelPendingNotification()
	{
		// Arrange
		using var harness = new Harness();
		var shown = CreateNotification(NotificationType.Information, "Same text", "Same message");
		var other = CreateNotification(NotificationType.Information, "Same text", "Same message");
		harness.Service.Show(shown);
		harness.Service.Close(other);

		// Act
		harness.Open();
		harness.Dispatcher.Drain();

		// Assert
		Assert.Multiple(() =>
		{
			var cards = Cards(harness.Manager!);
			Assert.That(cards, Has.Count.EqualTo(1));
			Assert.That(cards[0].Content, Is.SameAs(shown));
		});
	}

	[AvaloniaTest]
	public void Close_BeforeOpenWithNothingPending_DoesNotResolveProvider()
	{
		// Arrange
		using var harness = new Harness();

		// Act
		harness.Service.Close(CreateNotification(NotificationType.Information, "Unknown"));
		harness.Open();
		harness.Dispatcher.Drain();

		// Assert
		Assert.That(harness.ManagerResolves, Is.Zero);
	}

	[AvaloniaTest]
	public void Close_AfterOpenWithNotificationNeverShown_DoesNotResolveProvider()
	{
		// Arrange
		using var harness = new Harness(opened: true);
		harness.Dispatcher.Drain();

		// Act
		harness.Service.Close(CreateNotification(NotificationType.Information, "Unknown"));
		harness.Dispatcher.Drain();

		// Assert
		Assert.That(harness.ManagerResolves, Is.Zero);
	}

	[AvaloniaTest]
	public void Show_PreOpenPending_FlushesRemainingNotificationsInFifoOrder()
	{
		// Arrange
		using var harness = new Harness();
		var first = CreateNotification(NotificationType.Information, "First");
		var removed = CreateNotification(NotificationType.Information, "Removed");
		var second = CreateNotification(NotificationType.Information, "Second");
		harness.Service.Show(first);
		harness.Service.Show(removed);
		harness.Service.Close(removed);
		harness.Service.Show(second);
		harness.Dispatcher.Drain();

		// Act
		harness.Open();
		harness.Dispatcher.Drain();

		// Assert
		Assert.That(Cards(harness.Manager!).Select(card => card.Content), Is.EqualTo(new object[] { first, second }));
	}

	[AvaloniaTest]
	public void Close_AfterOpen_ClosesOnlyTheVisibleInstanceMatchingByReference()
	{
		// Arrange
		using var harness = new Harness(opened: true);
		harness.Dispatcher.Drain();
		var first = CreateNotification(NotificationType.Information, "Same text", "Same message");
		var second = CreateNotification(NotificationType.Information, "Same text", "Same message");
		harness.Service.Show(first);
		harness.Service.Show(second);
		harness.Dispatcher.Drain();
		Assert.That(Cards(harness.Manager!), Has.Count.EqualTo(2));

		// Act
		harness.Service.Close(first);
		harness.Dispatcher.Drain();

		// Assert
		var cards = Cards(harness.Manager!);
		Assert.Multiple(() =>
		{
			Assert.That(harness.ManagerResolves, Is.EqualTo(1));
			Assert.That(cards.Single(card => ReferenceEquals(card.Content, first)).IsClosing, Is.True);
			Assert.That(cards.Single(card => ReferenceEquals(card.Content, second)).IsClosing, Is.False);
		});
	}

	[AvaloniaTest]
	public void Close_AfterUserDismissedToast_IsHarmlessAndDoesNotCloseOtherToast()
	{
		// Arrange: the user dismisses the first toast inside Avalonia, which the service no longer tracks
		using var harness = new Harness(opened: true);
		harness.Dispatcher.Drain();
		var dismissed = CreateNotification(NotificationType.Information, "Same text", "Same message");
		var visible = CreateNotification(NotificationType.Information, "Same text", "Same message");
		harness.Service.Show(dismissed);
		harness.Service.Show(visible);
		harness.Dispatcher.Drain();
		harness.Manager!.Close(dismissed);

		// Act
		harness.Service.Close(dismissed);
		harness.Dispatcher.Drain();

		// Assert
		var cards = Cards(harness.Manager);
		Assert.Multiple(() =>
		{
			Assert.That(harness.ManagerResolves, Is.EqualTo(1));
			Assert.That(cards.Single(card => ReferenceEquals(card.Content, visible)).IsClosing, Is.False);
			Assert.That(cards.Any(card => ReferenceEquals(card.Content, dismissed) && !card.IsClosing), Is.False);
		});
	}

	[AvaloniaTest]
	public void Close_AfterManagerEvictsOldestToast_IsHarmlessAndKeepsNewerToast()
	{
		// Arrange: MaxItems eviction closes the oldest toast inside the manager
		using var harness = new Harness(opened: true, maxItems: 1);
		harness.Dispatcher.Drain();
		var evicted = CreateNotification(NotificationType.Information, "Evicted");
		var kept = CreateNotification(NotificationType.Information, "Kept");
		harness.Service.Show(evicted);
		harness.Dispatcher.Drain();
		harness.Service.Show(kept);
		harness.Dispatcher.Drain();

		// Act
		harness.Service.Close(evicted);
		harness.Dispatcher.Drain();

		// Assert
		var cards = Cards(harness.Manager!);
		Assert.Multiple(() =>
		{
			Assert.That(harness.ManagerResolves, Is.EqualTo(1));
			Assert.That(cards.Single(card => ReferenceEquals(card.Content, kept)).IsClosing, Is.False);
			Assert.That(cards.Any(card => ReferenceEquals(card.Content, evicted) && !card.IsClosing), Is.False);
		});
	}

	[AvaloniaTest]
	public void ShowAndClose_NoProvider_DoNothing()
	{
		// Arrange
		using var harness = new Harness(withManager: false);
		var notification = CreateNotification(NotificationType.Information, "No provider");

		// Act & Assert
		Assert.DoesNotThrow(() =>
		{
			harness.Service.Show(notification);
			harness.Service.Close(notification);
			harness.Open();
			harness.Dispatcher.Drain();
		});
		Assert.That(harness.ManagerResolves, Is.Zero);
	}

	[AvaloniaTest]
	public void Dispose_DiscardsPendingAndPostedCallbacks()
	{
		// Arrange
		var harness = new Harness();
		try
		{
			harness.Service.Show(CreateNotification(NotificationType.Information, "Pending"));
			harness.Dispatcher.Drain();
			harness.Service.Show(CreateNotification(NotificationType.Information, "Posted"));

			// Act
			harness.Service.Dispose();
			harness.Open();
			harness.Dispatcher.Drain();

			// Assert
			Assert.That(harness.ManagerResolves, Is.Zero);
		}
		finally
		{
			harness.Dispose();
		}
	}

	[AvaloniaTest]
	public void Dispose_DiscardsPostedDeliveryAfterWindowOpened()
	{
		// Arrange
		var harness = new Harness(opened: true);
		try
		{
			harness.Dispatcher.Drain();
			harness.Service.Show(CreateNotification(NotificationType.Information, "Posted"));

			// Act
			harness.Service.Dispose();
			harness.Dispatcher.Drain();

			// Assert
			Assert.That(harness.ManagerResolves, Is.Zero);
		}
		finally
		{
			harness.Dispose();
		}
	}

	[AvaloniaTest]
	public void ShowAndClose_HeadlessWindowManager_ShowsTypeAndClosesToast()
	{
		// Arrange: real platform window notification manager
		var window = new Window();
		var manager = new WindowNotificationManager(window);
		window.Show();
		Dispatcher.UIThread.RunJobs();
		using var opened = new CancellationTokenSource();
		opened.Cancel();
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.GetMock<IAvaloniaApplicationLifetime>().SetupGet(x => x.MainWindowOpened).Returns(opened.Token);
		using var service = new NotificationService(new ImmediateUiDispatcher(),
			mocker.GetMock<IAvaloniaApplicationLifetime>().Object, () => manager);
		var notification = CreateNotification(NotificationType.Error, "Headless", "Message");

		// Act
		service.Show(notification);
		Dispatcher.UIThread.RunJobs();
		var card = Cards(manager).Single();

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(card.Content, Is.SameAs(notification));
			Assert.That(card.NotificationType, Is.EqualTo(NotificationType.Error));
			Assert.That(card.IsClosing, Is.False);
		});

		service.Close(notification);
		Dispatcher.UIThread.RunJobs();

		Assert.Multiple(() =>
		{
			Assert.That(card.IsClosing || Cards(manager).All(c => !ReferenceEquals(c.Content, notification)), Is.True);
		});
		window.Close();
		Dispatcher.UIThread.RunJobs();
	}

	private static AppNotification CreateNotification(NotificationType type, string title, string? message = null) => new()
	{
		Type = type,
		Title = title,
		Message = message,
	};

	private static IReadOnlyList<NotificationCard> Cards(WindowNotificationManager manager)
	{
		var notifications = (IEnumerable<NotificationCard>)typeof(WindowNotificationManager)
			.GetProperty("Notifications", BindingFlags.Instance | BindingFlags.NonPublic)!
			.GetValue(manager)!;
		return notifications.ToList();
	}

	private sealed class Harness : IDisposable
	{
		public AutoMocker Mocker { get; } = new(MockBehavior.Strict);
		public QueuedUiDispatcher Dispatcher { get; } = new();
		public CancellationTokenSource Opened { get; } = new();
		public NotificationService Service { get; }
		public WindowNotificationManager? Manager { get; private set; }
		public int ManagerResolves { get; private set; }

		public Harness(bool opened = false, bool withManager = true, int? maxItems = null)
		{
			if (opened) Opened.Cancel();
			Mocker.GetMock<IAvaloniaApplicationLifetime>().SetupGet(x => x.MainWindowOpened).Returns(Opened.Token);
			Service = new NotificationService(Dispatcher,
				Mocker.GetMock<IAvaloniaApplicationLifetime>().Object,
				withManager ? () => GetManager(maxItems) : null);
		}

		public void Open() => Opened.Cancel();

		public void Dispose()
		{
			Service.Dispose();
			Opened.Dispose();
		}

		private WindowNotificationManager GetManager(int? maxItems)
		{
			ManagerResolves++;
			if (Manager is null)
			{
				Manager = new WindowNotificationManager();
				if (maxItems is { } value) Manager.MaxItems = value;
			}
			return Manager;
		}
	}
}
