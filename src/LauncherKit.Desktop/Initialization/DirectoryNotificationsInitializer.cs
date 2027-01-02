using Avalonia.Controls.Notifications;
using LauncherKit.Core.Initialization;
using LauncherKit.Core.Services.Abstractions;
using LauncherKit.Core.Utils;
using LauncherKit.Desktop.Localization;
using LauncherKit.Desktop.Services;
using LauncherKit.Infrastructure;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using R3;

namespace LauncherKit.Desktop.Initialization;

/// <summary>
/// Submits one warning when startup directories could not be prepared or the saved Skyrim installation fails the
/// startup check (a wrong version in either edition, and a missing executable in Community; Standard never warns for a
/// missing game), and a warning for each rejected directory choice in the first setup or settings. The saved Skyrim
/// directory keeps its setting and the launcher opens Home. Startup failures and the saved Skyrim check are captured
/// once from the options monitor and not re-read for every scope; the notification service holds warnings until the
/// main window opens.
/// Submitted warnings are not retained: they belong to the notification service and the consumer's manager until
/// dismissed.
/// </summary>
public sealed class DirectoryNotificationsInitializer(
	IDirectoryPreparationService directoryPreparation,
	IOptionsMonitor<AppSettings> settingsMonitor,
	ISkyrimInstallationChecker skyrimInstallationChecker,
	IOptions<LauncherProductOptions> product,
	INotificationService notifications,
	IStringLocalizer<DesktopStrings> strings) : IGlobalInitializer, IDisposable
{
	private readonly Lock _lock = new();
	private IDisposable? _rejectionsSubscription;
	private bool _disposed;

	public void Initialize()
	{
		// Resolving the monitor runs the configured directory preparation; capture its outcome once for the warning.
		var settings = settingsMonitor.CurrentValue;
		var startupFailures = new List<DirectoryFailure>(directoryPreparation.StartupFailures);
		AddStartupSkyrimFailure(settings.SkyrimDirectory, startupFailures);
		_rejectionsSubscription = directoryPreparation.ChosenDirectoriesRejected.Subscribe(Submit);
		if (startupFailures.Count > 0)
		{
			Submit(startupFailures);
		}
	}

	private void AddStartupSkyrimFailure(string? skyrimDirectory, List<DirectoryFailure> failures)
	{
		if (string.IsNullOrEmpty(skyrimDirectory))
		{
			return;
		}

		switch (skyrimInstallationChecker.CheckSkyrimInstallation(skyrimDirectory))
		{
			case SkyrimInstallationCheckResult.Installed:
				break;
			case SkyrimInstallationCheckResult.Missing(var requiredVersion)
				when product.Value.Edition == LauncherEdition.Community:
				failures.Add(new DirectoryFailure(DirectorySetting.SkyrimDirectory, skyrimDirectory,
					new DirectoryFailureReason.SkyrimMissing(requiredVersion)));
				break;
			case SkyrimInstallationCheckResult.Missing:
				// Standard can install Skyrim into an empty target, so a missing game never warns at startup.
				break;
			case SkyrimInstallationCheckResult.VersionMismatch(var detectedVersion, var requiredVersion):
				failures.Add(new DirectoryFailure(DirectorySetting.SkyrimDirectory, skyrimDirectory,
					new DirectoryFailureReason.SkyrimVersionMismatch(detectedVersion, requiredVersion)));
				break;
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
		var skyrimFailures = failures.Where(failure => failure.Reason is not DirectoryFailureReason.Unavailable).ToArray();
		var unavailableFailures = failures.Where(failure => failure.Reason is DirectoryFailureReason.Unavailable).ToArray();
		if (skyrimFailures.Length > 0)
		{
			Show(DesktopStrings.DirectorySkyrimTitle,
				string.Join('\n', skyrimFailures.Select(DescribeSkyrimFailure)));
		}

		if (unavailableFailures.Length > 0)
		{
			var paths = string.Join('\n', unavailableFailures.Select(failure => failure.Path).Distinct());
			Show(DesktopStrings.DirectoryUnavailableTitle,
				strings[DesktopStrings.DirectoryUnavailableMessage, paths].Value);
		}
	}

	private string DescribeSkyrimFailure(DirectoryFailure failure) => failure.Reason switch
	{
		DirectoryFailureReason.SkyrimMissing(var requiredVersion) =>
			strings[DesktopStrings.DirectorySkyrimNotFound, requiredVersion, failure.Path].Value,
		DirectoryFailureReason.SkyrimVersionMismatch(var detectedVersion, var requiredVersion) =>
			strings[DesktopStrings.DirectorySkyrimVersionMismatch, detectedVersion, failure.Path, requiredVersion].Value,
		DirectoryFailureReason.Unavailable => throw new ArgumentOutOfRangeException(nameof(failure), failure.Reason,
			"Expected a Skyrim installation failure"),
	};

	private void Show(string titleKey, string message)
	{
		var notification = new AppNotification
		{
			Type = NotificationType.Warning,
			Title = strings[titleKey].Value,
			Message = message,
		};
		lock (_lock)
		{
			if (_disposed) return;
			notifications.Show(notification);
		}
	}
}
