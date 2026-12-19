using CommunityToolkit.Mvvm.ComponentModel;
using LauncherKit.Desktop.Extensions;
using CommunityToolkit.Mvvm.Input;
using R3;
using LauncherKit.Core.Services.Abstractions;

namespace LauncherKit.Desktop.ViewModels;

/// <summary>
/// Checks that a download server works: the main server is tried first and the proxy only when it fails, and the
/// server that works becomes the preferred one. The setup can continue once the check finishes, even when no server
/// works: the user is then warned that nothing can be downloaded or updated. A proxy success is still finishable but
/// tells the consumer the main server is unavailable.
/// </summary>
public partial class CheckAvailabilityViewModel : BaseActivatableViewModel
{
	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(IsAvailable), nameof(IsUnavailable), nameof(IsProxySuccess), nameof(CanRetry))]
	public partial CheckAvailabilityStatus CheckStatus { get; private set; }

	/// <summary>Whether a server works, on the main server or only on the proxy.</summary>
	public bool IsAvailable => CheckStatus is CheckAvailabilityStatus.Success or CheckAvailabilityStatus.ProxySuccess;

	public bool IsUnavailable => CheckStatus == CheckAvailabilityStatus.Failed;

	/// <summary>Whether only the proxy works: downloads work but may be slow.</summary>
	public bool IsProxySuccess => CheckStatus == CheckAvailabilityStatus.ProxySuccess;

	/// <summary>Whether the check may be retried: after a proxy success or a failure.</summary>
	public bool CanRetry => CheckStatus is CheckAvailabilityStatus.ProxySuccess or CheckAvailabilityStatus.Failed;

	public AsyncRelayCommand CheckAvailabilityCommand { get; }

	public AsyncRelayCommand FinishCommand { get; }

	public CheckAvailabilityViewModel(IFeedAvailabilityChecker availabilityChecker,
		Func<CancellationToken, Task> onFinishAction)
	{
		CheckAvailabilityCommand = new AsyncRelayCommand(async cancellationToken =>
		{
			CheckStatus = CheckAvailabilityStatus.InProgress;
			try
			{
				var result = await availabilityChecker.CheckFeed(cancellationToken);
				cancellationToken.ThrowIfCancellationRequested();
				CheckStatus = result switch
				{
					FeedAvailabilityCheckResult.Main => CheckAvailabilityStatus.Success,
					FeedAvailabilityCheckResult.Proxy => CheckAvailabilityStatus.ProxySuccess,
					FeedAvailabilityCheckResult.Unavailable => CheckAvailabilityStatus.Failed,
				};
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				// Deactivation canceled the check; it leaves no stale result behind.
			}
		});

		FinishCommand = new AsyncRelayCommand(
			onFinishAction,
			() => CheckStatus is CheckAvailabilityStatus.Success or CheckAvailabilityStatus.ProxySuccess
				or CheckAvailabilityStatus.Failed);

		this.WhenActivated(d =>
		{
			Disposable.Create(() => CheckAvailabilityCommand.Cancel()).AddTo(d);
			CheckAvailabilityCommand.Execute(null);
		});
	}

	partial void OnCheckStatusChanged(CheckAvailabilityStatus value) => FinishCommand.NotifyCanExecuteChanged();
}
