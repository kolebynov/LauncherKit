namespace LauncherKit.Desktop.Services;

/// <summary>
/// Toasts of the consumer's <see cref="INotificationManagerProvider"/>. A toast stays until the user clicks it or its
/// owner closes it. Without a registered provider notifications are not shown. Operations may be called from any
/// thread and before the main window opens: <see cref="Show"/> queues pending notifications in call order and
/// delivers them once the main window has opened.
/// </summary>
public interface INotificationService
{
	/// <summary>
	/// Shows <paramref name="notification"/> once the main window has opened; before then it waits in the pending
	/// queue. Delivery and closing are marshalled to the UI thread.
	/// </summary>
	void Show(AppNotification notification);

	/// <summary>
	/// Closes <paramref name="notification"/> by instance; removes it from the pending queue when it was not
	/// delivered yet and otherwise forwards the close to the consumer's manager when a matching toast is visible.
	/// </summary>
	void Close(AppNotification notification);
}
