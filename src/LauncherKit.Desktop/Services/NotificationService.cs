using Avalonia.Controls.Notifications;

namespace LauncherKit.Desktop.Services;

internal sealed class NotificationService : INotificationService, IDisposable
{
	private readonly IUiDispatcher _dispatcher;
	private readonly Func<WindowNotificationManager>? _getManager;
	private readonly List<AppNotification> _pending = [];
	private readonly CancellationTokenRegistration _mainWindowOpenedRegistration;
	private WindowNotificationManager? _manager;
	private bool _opened;
	private volatile bool _disposed;

	/// <param name="dispatcher">Marshals all operations and the main window opened transition onto the UI thread.</param>
	/// <param name="applicationLifetime">Signals when the main window opens; toasts submitted before then wait.</param>
	/// <param name="getManager">
	/// The manager to show toasts in, resolved only when a toast is delivered after the main window opened;
	/// <see langword="null"/> when the consumer registered no <see cref="INotificationManagerProvider"/>.
	/// </param>
	public NotificationService(
		IUiDispatcher dispatcher,
		IAvaloniaApplicationLifetime applicationLifetime,
		Func<WindowNotificationManager>? getManager = null)
	{
		_dispatcher = dispatcher;
		_getManager = getManager;
		// Post the transition through the same dispatcher as Show and Close, so it is serialized with them even when
		// the main window opened before this service was created.
		_mainWindowOpenedRegistration = applicationLifetime.MainWindowOpened.Register(
			() => dispatcher.Post(OnMainWindowOpened));
	}

	public void Show(AppNotification notification)
	{
		if (_disposed) return;
		_dispatcher.Post(() => OnShow(notification));
	}

	public void Close(AppNotification notification)
	{
		if (_disposed) return;
		_dispatcher.Post(() => OnClose(notification));
	}

	public void Dispose()
	{
		if (_disposed) return;
		_disposed = true;
		_mainWindowOpenedRegistration.Dispose();
		_pending.Clear();
		_manager = null;
	}

	private void OnShow(AppNotification notification)
	{
		if (_disposed) return;
		if (!_opened)
		{
			_pending.Add(notification);
			return;
		}

		Deliver(notification);
	}

	private void OnClose(AppNotification notification)
	{
		if (_disposed) return;
		// Match by reference: equal texts still identify separate notifications.
		if (_pending.RemoveAll(pending => ReferenceEquals(pending, notification)) > 0) return;
		if (!_opened) return;
		// Avalonia owns visible cards; a manager that has not received a delivery has nothing to close.
		_manager?.Close(notification);
	}

	private void OnMainWindowOpened()
	{
		if (_disposed || _opened) return;
		_opened = true;
		var pending = _pending.ToArray();
		_pending.Clear();
		foreach (var notification in pending)
		{
			if (_disposed) return;
			Deliver(notification);
		}
	}

	private void Deliver(AppNotification notification)
	{
		if (_disposed || _getManager is null) return;
		// Resolve the manager once, on the first actual delivery; visible toasts stay in the manager, not in a history.
		var manager = _manager ??= _getManager();
		// The consumer's data template renders the notification; a zero expiration keeps it until it is closed.
		manager.Show(notification, notification.Type, TimeSpan.Zero);
	}
}
