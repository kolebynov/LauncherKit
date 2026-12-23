using CommunityToolkit.Mvvm.ComponentModel;
using LauncherKit.Desktop.Extensions;
using LauncherKit.Desktop.Services;
using CommunityToolkit.Mvvm.Input;
using NuGet.Versioning;
using R3;
using LauncherKit.Core;
using LauncherKit.Core.AppTasks;
using LauncherKit.Core.Feed;
using LauncherKit.Core.Feed.Modpacks;
using LauncherKit.Core.Models;
using LauncherKit.Core.Services.Abstractions;
using LauncherKit.Core.Update;

namespace LauncherKit.Desktop.ViewModels;

public enum ModpackInstallUnavailableReason { NoAvailableVersions }

public partial class HomeViewModel : BaseActivatableViewModel, IDisposable
{
	private readonly IAppTaskProvider _appTaskProvider;
	private readonly IAppTaskQueue _appTaskQueue;
	private readonly IInstallationService _installations;
	private readonly IModpackVersionProvider _modpackVersionProvider;
	private readonly IFeedProvider _feedProvider;
	private readonly IAppVersionProvider _appVersionProvider;
	private readonly IGlobalKeyValueStorage _globalKeyValueStorage;
	private readonly IUpdateProvider _updateProvider;
	private readonly IUiDispatcher _dispatcher;
	private readonly IDisposable _appTaskQueueSubscription;
	private readonly IDisposable _installationsSubscription;
	private readonly Subject<DeletedSavesInfo> _oldSavesDeleted = new();

	[ObservableProperty]
	public partial LauncherUpdateInfo? LauncherUpdateInfo { get; private set; }
	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(ModpackPatchRequiresNewGame))]
	public partial ModpackUpdateInfo? ModpackUpdateInfo { get; private set; }
	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(CanInstallOtherModpackVersion))]
	public partial IReadOnlyList<AvailableModpackVersion> AvailableModpackVersions { get; private set; } = [];
	[ObservableProperty]
	public partial ModpackInstallUnavailableReason? ModpackInstallUnavailableReason { get; private set; }
	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(CanInstallOtherModpackVersion))]
	public partial NuGetVersion? InstalledModpackVersion { get; private set; }
	[ObservableProperty]
	public partial IReadOnlyList<ModpackChangelogFeedItem> PendingModpackChangelog { get; private set; } = [];
	[ObservableProperty]
	public partial LauncherFeedItem? LauncherChangelogToShow { get; private set; }
	[ObservableProperty]
	public partial AppTaskViewModel? AppTaskViewModel { get; private set; }
	/// <summary>Recorded game time, or <see langword="null"/> when none has been recorded yet.</summary>
	[ObservableProperty]
	public partial TimeSpan? GameTime { get; private set; }
	/// <summary>
	/// Whether a modpack removal is queued (waiting, running, or failed until resumed or cancelled); launching the game
	/// or its tools is pointless meanwhile.
	/// </summary>
	[ObservableProperty]
	public partial bool IsModpackRemovalQueued { get; private set; }

	public Observable<DeletedSavesInfo> OldSavesDeleted => _oldSavesDeleted;
	public ModCategoriesViewModel ModCategoriesViewModel { get; }

	/// <summary>Whether the offered modpack update is a patch that requires starting a new game.</summary>
	public bool ModpackPatchRequiresNewGame => ModpackUpdateInfo?.UpdateType is UpdateType.PatchUpdate(true);

	/// <summary>Whether a modpack is installed and the feed offers another version than the installed one.</summary>
	public bool CanInstallOtherModpackVersion =>
		InstalledModpackVersion != null && AvailableModpackVersions.Any(x => !x.IsInstalled);

	public HomeViewModel(IAppTaskProvider appTaskProvider, IAppTaskQueue appTaskQueue, IInstallationService installations,
		IModpackVersionProvider modpackVersionProvider, IUpdateProvider updateProvider,
		ModCategoriesViewModel modCategoriesViewModel, IFeedProvider feedProvider,
		IAppLogsCollector appLogsCollector,
		IAppVersionProvider appVersionProvider, IGlobalKeyValueStorage globalKeyValueStorage, IGameTimeTracker gameTimeTracker,
		IUiDispatcher dispatcher)
	{
		_appTaskProvider = appTaskProvider;
		_installations = installations;
		_appTaskQueue = appTaskQueue;
		_modpackVersionProvider = modpackVersionProvider;
		_feedProvider = feedProvider;
		_appVersionProvider = appVersionProvider;
		_globalKeyValueStorage = globalKeyValueStorage;
		_updateProvider = updateProvider;
		_dispatcher = dispatcher;
		ModCategoriesViewModel = modCategoriesViewModel;
		InstalledModpackVersion = modpackVersionProvider.InstalledModpackVersion;

		_appTaskQueueSubscription = appTaskQueue.Events.ObserveOnUi(dispatcher).Subscribe(evt =>
		{
			Action handle = evt switch
			{
				AppTaskQueue.Event.TaskQueued => static () => { },
				AppTaskQueue.Event.TaskStarted(var t) => () => AppTaskViewModel = new AppTaskViewModel(t, appLogsCollector, dispatcher),
				AppTaskQueue.Event.MicroTaskStarted(_, var mt, var c) => () => AppTaskViewModel?.SetRunningMicroTask(mt.Description, c),
				AppTaskQueue.Event.TaskFailed(_, var e) => () => AppTaskViewModel?.SetError(e),
				AppTaskQueue.Event.TaskCompleted => ClearActiveTask,
				AppTaskQueue.Event.TaskRemoved(var t, _) => () => { if (AppTaskViewModel?.AppTask == t) ClearActiveTask(); },
			};
			handle();
		});

		void ClearActiveTask()
		{
			AppTaskViewModel?.Complete();
			AppTaskViewModel = null;
		}

		_installationsSubscription = installations.Changes.ObserveOnUi(dispatcher).Subscribe(_ => RefreshModpackRemovalQueued());
		RefreshModpackRemovalQueued();

		void RefreshModpackRemovalQueued() =>
			IsModpackRemovalQueued = installations.QueuedInstallations.Any(x => x is QueuedInstallation.ModpackUninstall);

		this.WhenActivated(async (d, ct) =>
		{
			gameTimeTracker.GameTime.ObserveOnUi(dispatcher)
				.Subscribe(total => GameTime = total > TimeSpan.Zero ? total : null).AddTo(d);
			modpackVersionProvider.ObservePropertyChanged(x => x.InstalledModpackVersion)
				.ObserveOnUi(dispatcher)
				.SubscribeAwait(async (version, token) =>
				{
					var previous = InstalledModpackVersion;
					InstalledModpackVersion = version;
					await LoadPendingModpackChangelog(previous, version, token);
					await LoadUpdateInfo(token);
				}).AddTo(d);
			Observable.Interval(TimeSpan.FromMinutes(1), ct).Merge(feedProvider.BetaAccessChanged)
				.ObserveOnUi(dispatcher).SubscribeAwait((_, token) => LoadUpdateInfo(token)).AddTo(d);
			await LoadUpdateInfo(ct);
			await LoadLauncherChangelog(ct);
		});
	}

	public void Dispose()
	{
		Dispose(true);
		GC.SuppressFinalize(this);
	}

	protected virtual void Dispose(bool disposing)
	{
		if (!disposing)
			return;
		_appTaskQueueSubscription.Dispose();
		_installationsSubscription.Dispose();
		_oldSavesDeleted.Dispose();
	}

	[RelayCommand]
	private void TryFailedTaskAgain() => _appTaskQueue.Resume();

	[RelayCommand]
	private Task UpdateModpack(CancellationToken cancellationToken) =>
		ModpackUpdateInfo != null ? UpdateModpack(ModpackUpdateInfo, cancellationToken) : Task.CompletedTask;

	[RelayCommand]
	private Task InstallModpackPatch(CancellationToken cancellationToken) =>
		ModpackUpdateInfo?.UpdateType is UpdateType.PatchUpdate ? UpdateModpack(ModpackUpdateInfo, cancellationToken) : Task.CompletedTask;

	[RelayCommand]
	private async Task InstallModpackVersion(AvailableModpackVersion version, CancellationToken cancellationToken) =>
		await UpdateModpack(await _updateProvider.GetModpackInstallInfo(version.FeedItem, cancellationToken), cancellationToken);

	[RelayCommand]
	private Task StartGame(GameLaunch launch, CancellationToken cancellationToken) =>
		_installations.RunGame(launch, cancellationToken);

	[RelayCommand]
	private async Task UpdateLauncher(CancellationToken cancellationToken)
	{
		if (LauncherUpdateInfo != null)
			await _appTaskQueue.EnqueueAndWaitForCompletion(_appTaskProvider.CreateUpdateLauncherTask(
				LauncherUpdateInfo.NewestLauncher.DownloadInfo, LauncherUpdateInfo.NewestLauncher.Version), cancellationToken);
	}

	[RelayCommand]
	private async Task DeleteOldSaves(int keepCount, CancellationToken cancellationToken) =>
		await _appTaskQueue.EnqueueAndWaitForCompletion(_appTaskProvider.CreateDeleteOldSavesTask(keepCount,
			deleted => _dispatcher.Post(() => _oldSavesDeleted.OnNext(deleted))), cancellationToken);

	[RelayCommand]
	private async Task UninstallModpack(CancellationToken cancellationToken)
	{
		try
		{
			await _installations.UninstallModpack(cancellationToken);
		}
		finally
		{
			InstalledModpackVersion = _modpackVersionProvider.InstalledModpackVersion;
		}
	}

	private async ValueTask LoadUpdateInfo(CancellationToken cancellationToken)
	{
		LauncherUpdateInfo = await _updateProvider.GetLauncherUpdateInfo(cancellationToken);
		ModpackUpdateInfo = await _updateProvider.GetModpackUpdateInfo(cancellationToken);
		AvailableModpackVersions = await _updateProvider.GetAvailableModpackVersions(cancellationToken);
		ModpackInstallUnavailableReason = ModpackUpdateInfo == null && InstalledModpackVersion == null
			? global::LauncherKit.Desktop.ViewModels.ModpackInstallUnavailableReason.NoAvailableVersions : null;
	}

	private async Task LoadLauncherChangelog(CancellationToken cancellationToken)
	{
		var launchers = await _feedProvider.GetLauncherFeedItems(cancellationToken);
		var latest = launchers.Where(x => x.Version <= _appVersionProvider.Version && x.ChangelogPath != null).MaxBy(x => x.Version);
		LauncherChangelogToShow = latest != null && !_globalKeyValueStorage.HasKey($"AppChangelogWasShown_{latest.Version}") ? latest : null;
	}

	public void MarkLauncherChangelogShown()
	{
		if (LauncherChangelogToShow is not { } changelog) return;
		_globalKeyValueStorage.Set($"AppChangelogWasShown_{changelog.Version}", "1");
		LauncherChangelogToShow = null;
	}

	public void MarkModpackChangelogShown() => PendingModpackChangelog = [];

	private async ValueTask LoadPendingModpackChangelog(NuGetVersion? previous, NuGetVersion? current, CancellationToken cancellationToken)
	{
		if (current == null || previous != null && previous >= current) return;
		var range = new VersionRange(previous ?? new NuGetVersion(current.Major, 0, 0), previous == null, current, true);
		var changelogs = await _feedProvider.GetModpackChangelogs(cancellationToken);
		PendingModpackChangelog = changelogs.Where(x => range.Satisfies(x.Version)).OrderByDescending(x => x.Version).ToArray();
	}

	private Task UpdateModpack(ModpackUpdateInfo info, CancellationToken cancellationToken) =>
		_installations.InstallModpack(info, cancellationToken);
}
