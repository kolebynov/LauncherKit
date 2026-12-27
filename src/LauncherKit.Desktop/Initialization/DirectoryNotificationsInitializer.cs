using Avalonia.Controls.Notifications;
using LauncherKit.Core.Initialization;
using LauncherKit.Core.Services.Abstractions;
using LauncherKit.Desktop.Localization;
using LauncherKit.Desktop.Services;
using LauncherKit.Infrastructure;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using R3;

namespace LauncherKit.Desktop.Initialization;

/// <summary>
/// Submits one warning when startup directories could not be prepared, and a warning for each rejected directory choice
/// in the first setup or settings. Startup failures are captured once from the options monitor, not re-read for every
/// scope; the notification service holds warnings until the main window opens. Submitted warnings are not retained:
/// they belong to the notification service and the consumer's manager until dismissed.
/// </summary>
public sealed class DirectoryNotificationsInitializer(
	IDirectoryPreparationService directoryPreparation,
	IOptionsMonitor<AppSettings> settingsMonitor,
	INotificationService notifications,
	IStringLocalizer<DesktopStrings> strings) : IGlobalInitializer, IDisposable
{
	private readonly Lock _lock = new();
	private IDisposable? _rejectionsSubscription;
	private bool _disposed;

	public void Initialize()
	{
		// Resolving the monitor runs the configured directory preparation; capture its outcome once for the warning.
		_ = settingsMonitor.CurrentValue;
		var startupFailures = directoryPreparation.StartupFailures;
		_rejectionsSubscription = directoryPreparation.ChosenDirectoriesRejected.Subscribe(Submit);
		if (startupFailures.Count > 0)
		{
			Submit(startupFailures);
		}
	}

	public void Dispose()
	{
		IDisposable? subscription;
		lock (_lock)
		{
			if (_disposed) return;
			_disposed = true;
			subscription = _rejectionsSubscription;
			_rejectionsSubscription = null;
		}

		// Submitted warnings stay with the notification service and the manager; shutdown only stops listening.
		subscription?.Dispose();
	}

	private void Submit(IReadOnlyList<DirectoryFailure> failures)
	{
		if (failures.Count == 0) return;
		var paths = string.Join('\n', failures.Select(failure => failure.Path).Distinct());
		var notification = new AppNotification
		{
			Type = NotificationType.Warning,
			Title = strings[DesktopStrings.DirectoryUnavailableTitle],
			Message = strings[DesktopStrings.DirectoryUnavailableMessage, paths],
		};
		lock (_lock)
		{
			if (_disposed) return;
			notifications.Show(notification);
		}
	}
}
