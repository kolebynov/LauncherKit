using System.Diagnostics;
using NuGet.Versioning;
using LauncherKit.Core.AppTasks;
using LauncherKit.Core.AppTasks.InstallSteps;
using LauncherKit.Core.AppTasks.MicroTasks;
using LauncherKit.Core.AppTasks.ModpackComponents;
using LauncherKit.Core.Backups;
using LauncherKit.Core.Choices;
using LauncherKit.Core.Exceptions;
using LauncherKit.Core.Feed;
using LauncherKit.Core.Feed.Install;
using LauncherKit.Core.Feed.Mods;
using LauncherKit.Core.Feed.Modpacks;
using LauncherKit.Core.FileStorage;
using LauncherKit.Core.Models;
using LauncherKit.Core.Services.Abstractions;
using LauncherKit.Core.Utils;
using LauncherKit.Infrastructure;
using LauncherKit.TestSupport;

namespace LauncherKit.Core.Tests.AppTasks;

[TestFixture]
public sealed class AppTaskProviderTests
{
	[Test]
	public void CreateUpdateLauncherTask_DownloadInfo_ReturnsStandaloneUpdateTask()
	{
		// Arrange
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = @"C:\Skyrim" });
		var sut = mocker.CreateInstance<AppTaskProvider>();
		var download = new DownloadInfo { S3Path = "launcher.zip" };

		// Act
		var task = sut.CreateUpdateLauncherTask(download, NuGetVersion.Parse("1.2.3"));

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(task.Id, Is.EqualTo("UpdateLauncher"));
			Assert.That(task.Description.Value, Is.EqualTo(new AppTaskDescription.UpdateLauncher(NuGetVersion.Parse("1.2.3"))));
			Assert.That(task.Dependencies, Is.Empty);
			Assert.That(task.CompleteVerifier, Is.Null);
		});
	}

	[TestCase("RunGame")]
	[TestCase("UpdateLauncher")]
	[TestCase("InstallSkyrim")]
	[TestCase("InstallSevenZip")]
	[TestCase("Install_Lite")]
	[TestCase("Uninstall_Lite")]
	public void IsModpackInstallationTask_TaskOutsideModpackChain_ReturnsFalse(string taskId)
	{
		// Act
		var result = AppTaskProvider.IsModpackInstallationTask(taskId);

		// Assert
		Assert.That(result, Is.False);
	}

	[TestCase("SelectModpackComponents")]
	[TestCase("InstallModpack")]
	[TestCase("UninstallModpack")]
	[TestCase("InstallModpackPatch_3.3.1")]
	[TestCase("InstallModpackComponent_EnglishVoices")]
	[TestCase("InstallModpackComponent_ArbitraryFeedId")]
	public void IsModpackInstallationTask_ComponentOrModpackTask_ReturnsTrue(string taskId)
	{
		Assert.That(AppTaskProvider.IsModpackInstallationTask(taskId), Is.True);
	}

	[Test]
	public void CreateUninstallModpackTask_Always_ReturnsStandaloneTaskThatLocksModpackInstallation()
	{
		// Arrange
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = @"C:\Skyrim" });
		var sut = mocker.CreateInstance<AppTaskProvider>();

		// Act
		var task = sut.CreateUninstallModpackTask();

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(task.Dependencies, Is.Empty);
			Assert.That(task.CompleteVerifier, Is.Null);
			Assert.That(AppTaskProvider.IsModpackInstallationTask(task.Id), Is.True);
		});
	}

	[Test]
	public async Task CreateUninstallModpackTask_Run_DeletesModOrganizerThenAllBackups()
	{
		// Arrange
		var calls = new List<string>();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = @"C:\Skyrim" });
		var factory = mocker.GetMock<IMicroTasksFactory>();
		MicroTaskDescription deleteModOrganizer = MicroTaskDescription.DeleteModOrganizer.Instance;
		factory.Setup(x => x.CreateDeleteFileSystemItemsMicroTask(
				It.Is<IReadOnlyCollection<SkyrimRelativePath>>(paths => paths.Single().Path == "Example MO"), true,
				deleteModOrganizer))
			.Returns(new DelegateMicroTask(new MicroTaskDescription.Custom("delete"), (_, _) =>
			{
				calls.Add("delete Mod Organizer");
				return ValueTask.CompletedTask;
			}));
		factory.Setup(x => x.CreateDelegateMicroTask(
				It.IsAny<Func<R3.ISubject<MicroTaskStep>, CancellationToken, ValueTask>>(), It.IsAny<MicroTaskDescription>()))
			.Returns<Func<R3.ISubject<MicroTaskStep>, CancellationToken, ValueTask>, MicroTaskDescription>(
				(func, description) => new DelegateMicroTask(description, func));
		var backups = mocker.GetMock<IInstallBackupService>();
		backups.Setup(x => x.DeleteAll()).Callback(() => calls.Add("delete backups"));
		mocker.GetMock<IServiceProvider>()
			.Setup(x => x.GetService(typeof(IInstallBackupService)))
			.Returns(backups.Object);
		var sut = mocker.CreateInstance<AppTaskProvider>();
		var task = sut.CreateUninstallModpackTask();
		using var subject = new R3.Subject<MicroTaskStep>();

		// Act
		foreach (var microTask in task.MicroTasksProvider(CreateMicroTasksProviderContext(mocker)))
		{
			await microTask.Execute(subject, CancellationToken.None);
		}

		// Assert
		Assert.That(calls, Is.EqualTo(new[] { "delete Mod Organizer", "delete backups" }));
	}

	[TestCase(true)]
	[TestCase(false)]
	public async Task CreateInstallPatchTask_WithOrWithoutInstallSteps_RunsStepsBeforeUpdatingModpackVersion(bool hasSteps)
	{
		// Arrange
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = @"C:\Skyrim" });
		SetupInstallPatchDependencies(mocker);
		SetupSkyrimInstalled(mocker);
		IReadOnlyList<InstallStep> steps = hasSteps
			? [new InstallStep { Actions = [new InstallAction.RemoveFileSystemItem(["old.esp"])] }]
			: [];
		var patch = new ModpackPatchFeedItem
		{
			Version = NuGetVersion.Parse("3.2.1"),
			DownloadInfo = new DownloadInfo { S3Path = "patch.7z" },
			InstallSteps = hasSteps ? steps : null,
		};
		var factory = mocker.GetMock<IMicroTasksFactory>();
		factory.Setup(x => x.CreateDownloadFileMicroTask(It.Is<DownloadFileSource>(source => ReferenceEquals(source.Value, patch.DownloadInfo))))
			.Returns(Marker("download"));
		MicroTaskDescription extractPatch = MicroTaskDescription.ExtractModpackPatch.Instance;
		var versionFile = new SkyrimRelativePath(ProductTestSupport.CreateProduct().ModpackVersionFile);
		factory.Setup(x => x.CreateExtractSevenZipExceptMicroTask("patch.7z", SkyrimRelativePath.Root,
				versionFile.Path, extractPatch))
			.Returns(Marker("extract without version"));
		factory.Setup(x => x.CreateUpdateModpackVersionMicroTask("patch.7z", versionFile, patch.Version))
			.Returns(Marker("update version"));
		var installSteps = mocker.GetMock<IInstallStepsMicroTasksFactory>();
		IReadOnlyList<IAppMicroTask> stepMicroTasks = hasSteps ? [Marker("steps")] : [];
		installSteps.Setup(x => x.CreateInstallMicroTasks(
				It.Is<IReadOnlyList<InstallStep>>(actual => actual.SequenceEqual(steps)), null,
				It.Is<IDictionary<string, NuGetVersion>>(kept => kept.Count == 0)))
			.Returns(stepMicroTasks);
		mocker.GetMock<IServiceProvider>()
			.Setup(x => x.GetService(typeof(IInstallStepsMicroTasksFactory)))
			.Returns(installSteps.Object);
		var sut = mocker.CreateInstance<AppTaskProvider>();
		var task = await sut.CreateInstallPatchTask(patch, false, CancellationToken.None);
		var expectedDescriptions = new List<object>
		{
			new MicroTaskDescription.Custom("download"),
			new MicroTaskDescription.Custom("extract without version"),
		};
		if (hasSteps)
		{
			expectedDescriptions.Add(new MicroTaskDescription.Custom("steps"));
		}

		expectedDescriptions.Add(new MicroTaskDescription.Custom("update version"));

		// Act
		var microTasks = task.MicroTasksProvider(CreateMicroTasksProviderContext(mocker));

		// Assert
		Assert.That(microTasks.Select(x => x.Description.Value), Is.EqualTo(expectedDescriptions));
	}

	[Test]
	public async Task CreateInstallPatchTask_TwoPatchesSecondStepFails_PublishesOnlyFirstPatchVersion()
	{
		// Arrange
		var versionFile = new SkyrimRelativePath(ProductTestSupport.CreateProduct().ModpackVersionFile);
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = @"C:\Skyrim" });
		SetupInstallPatchDependencies(mocker);
		SetupSkyrimInstalled(mocker);
		var firstPatch = new ModpackPatchFeedItem
		{
			Version = NuGetVersion.Parse("3.0.1"),
			DownloadInfo = new DownloadInfo { S3Path = "patch-3.0.1.7z" },
		};
		var secondPatch = new ModpackPatchFeedItem
		{
			Version = NuGetVersion.Parse("3.0.2"),
			DownloadInfo = new DownloadInfo { S3Path = "patch-3.0.2.7z" },
			InstallSteps = [new InstallStep { Actions = [new InstallAction.RemoveFileSystemItem(["old.esp"])] }],
		};
		var executed = new List<string>();
		var factory = mocker.GetMock<IMicroTasksFactory>();
		factory.Setup(x => x.CreateDownloadFileMicroTask(
				It.Is<DownloadFileSource>(source => ReferenceEquals(source.Value, firstPatch.DownloadInfo))))
			.Returns(Marker("download first", executed));
		factory.Setup(x => x.CreateDownloadFileMicroTask(
				It.Is<DownloadFileSource>(source => ReferenceEquals(source.Value, secondPatch.DownloadInfo))))
			.Returns(Marker("download second", executed));
		MicroTaskDescription extractPatch = MicroTaskDescription.ExtractModpackPatch.Instance;
		factory.Setup(x => x.CreateExtractSevenZipExceptMicroTask(
				firstPatch.DownloadInfo.FileName, SkyrimRelativePath.Root, versionFile.Path, extractPatch))
			.Returns(Marker("extract first", executed));
		factory.Setup(x => x.CreateExtractSevenZipExceptMicroTask(
				secondPatch.DownloadInfo.FileName, SkyrimRelativePath.Root, versionFile.Path, extractPatch))
			.Returns(Marker("extract second", executed));
		factory.Setup(x => x.CreateUpdateModpackVersionMicroTask(
				firstPatch.DownloadInfo.FileName, versionFile, firstPatch.Version))
			.Returns(Marker("publish first", executed));
		factory.Setup(x => x.CreateUpdateModpackVersionMicroTask(
				secondPatch.DownloadInfo.FileName, versionFile, secondPatch.Version))
			.Returns(Marker("publish second", executed));
		var installSteps = mocker.GetMock<IInstallStepsMicroTasksFactory>();
		installSteps.Setup(x => x.CreateInstallMicroTasks(
				It.Is<IReadOnlyList<InstallStep>>(steps => steps.Count == 0), null,
				It.Is<IDictionary<string, NuGetVersion>>(kept => kept.Count == 0)))
			.Returns([]);
		installSteps.Setup(x => x.CreateInstallMicroTasks(
				It.Is<IReadOnlyList<InstallStep>>(steps => steps.Count == 1), null,
				It.Is<IDictionary<string, NuGetVersion>>(kept => kept.Count == 0)))
			.Returns([Marker("failing second step", executed, () => throw new InvalidOperationException("second patch install step failed"))]);
		mocker.GetMock<IServiceProvider>()
			.Setup(x => x.GetService(typeof(IInstallStepsMicroTasksFactory)))
			.Returns(installSteps.Object);
		var sut = mocker.CreateInstance<AppTaskProvider>();
		var first = await sut.CreateInstallPatchTask(firstPatch, false, CancellationToken.None);
		var second = await sut.CreateInstallPatchTask(secondPatch, false, CancellationToken.None);
		var context = CreateMicroTasksProviderContext(mocker);
		using var subject = new R3.Subject<MicroTaskStep>();

		// Act
		await Execute(first);
		Assert.That(async () => await Execute(second),
			Throws.InvalidOperationException.With.Message.EqualTo("second patch install step failed"));

		// Assert
		Assert.That(executed, Is.EqualTo(new[]
		{
			"download first", "extract first", "publish first",
			"download second", "extract second", "failing second step",
		}));

		async Task Execute(AppTask task)
		{
			foreach (var microTask in task.MicroTasksProvider(context))
			{
				await microTask.Execute(subject, CancellationToken.None);
			}
		}
	}

	[TestCase("skse64_loader.exe")]
	[TestCase("SKSE64_LOADER.EXE")]
	public async Task RunGame_RootLoader_StartsModOrganizerWithoutArgumentsAndTracksPendingLaunch(string loaderName)
	{
		// Arrange
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = @"C:\Skyrim" });
		var loaderPath = new SkyrimRelativePath(loaderName);
		var launch = new GameLaunch("Skyrim", loaderPath);
		using var cancellation = new CancellationTokenSource();
		var launchCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var trackedCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		mocker.GetMock<IModOrganizerService>()
			.Setup(x => x.StartModOrganizer(launch.ProgramPath, null, It.IsAny<IReadOnlyDictionary<string, string>?>(), false,
				cancellation.Token))
			.Returns(launchCompletion.Task);
		mocker.GetMock<IGameTimeTracker>()
			.Setup(x => x.Track(launchCompletion.Task))
			.Returns(trackedCompletion.Task);
		var (_, task) = await CreateRunGameSutAsync(mocker, launch);
		using var subject = new R3.Subject<MicroTaskStep>();
		var microTask = task.MicroTasksProvider(CreateMicroTasksProviderContext(mocker)).Single();

		// Act
		var execution = microTask.Execute(subject, cancellation.Token).AsTask();
		var trackedPending = !execution.IsCompleted;
		trackedCompletion.TrySetResult();

		// Assert
		await TaskAssert.WithinTimeout(execution);
		launchCompletion.TrySetResult();
		Assert.Multiple(() =>
		{
			Assert.That(trackedPending, Is.True);
			mocker.GetMock<IModOrganizerService>().Verify(
				x => x.StartModOrganizer(launch.ProgramPath, null, It.IsAny<IReadOnlyDictionary<string, string>?>(), false,
					cancellation.Token), Times.Once);
			mocker.GetMock<IGameTimeTracker>().Verify(x => x.Track(launchCompletion.Task), Times.Once);
		});
	}

	[Test]
	public async Task RunGame_GameTimeTrackingDisabled_AwaitsLaunchWithoutTracking()
	{
		// Arrange
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = @"C:\Skyrim", DisableGameTimeTracking = true });
		var launch = new GameLaunch("Skyrim", new SkyrimRelativePath("skse64_loader.exe"));
		using var cancellation = new CancellationTokenSource();
		var launchCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		mocker.GetMock<IModOrganizerService>()
			.Setup(x => x.StartModOrganizer(launch.ProgramPath, null, It.IsAny<IReadOnlyDictionary<string, string>?>(), false,
				cancellation.Token))
			.Returns(launchCompletion.Task);
		var (_, task) = await CreateRunGameSutAsync(mocker, launch);
		using var subject = new R3.Subject<MicroTaskStep>();
		var microTask = task.MicroTasksProvider(CreateMicroTasksProviderContext(mocker)).Single();

		// Act
		var execution = microTask.Execute(subject, cancellation.Token).AsTask();
		var waitingForLaunch = !execution.IsCompleted;
		launchCompletion.TrySetResult();
		await TaskAssert.WithinTimeout(execution);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(waitingForLaunch, Is.True);
			mocker.GetMock<IModOrganizerService>().Verify(
				x => x.StartModOrganizer(launch.ProgramPath, null, It.IsAny<IReadOnlyDictionary<string, string>?>(), false,
					cancellation.Token), Times.Once);
			mocker.GetMock<IGameTimeTracker>().Verify(x => x.Track(It.IsAny<Task>()), Times.Never);
		});
	}

	[TestCase(null)]
	[TestCase("BethINI Standalone/BethINI.exe")]
	[TestCase("nested/skse64_loader.exe")]
	public async Task RunGame_NonRootProgram_AwaitsLaunchWithoutTracking(string? relativePath)
	{
		// Arrange
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = @"C:\Skyrim" });
		SkyrimRelativePath? programPath = relativePath is null ? null : new SkyrimRelativePath(relativePath);
		var launch = new GameLaunch("Program", programPath);
		using var cancellation = new CancellationTokenSource();
		var launchCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		mocker.GetMock<IModOrganizerService>()
			.Setup(x => x.StartModOrganizer(programPath, null, It.IsAny<IReadOnlyDictionary<string, string>?>(), false,
				cancellation.Token))
			.Returns(launchCompletion.Task);
		var (_, task) = await CreateRunGameSutAsync(mocker, launch);
		using var subject = new R3.Subject<MicroTaskStep>();
		var microTask = task.MicroTasksProvider(CreateMicroTasksProviderContext(mocker)).Single();

		// Act
		var execution = microTask.Execute(subject, cancellation.Token).AsTask();
		var waitingForLaunch = !execution.IsCompleted;
		launchCompletion.TrySetResult();
		await TaskAssert.WithinTimeout(execution);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(waitingForLaunch, Is.True);
			mocker.GetMock<IModOrganizerService>().Verify(
				x => x.StartModOrganizer(programPath, null, It.IsAny<IReadOnlyDictionary<string, string>?>(), false,
					cancellation.Token), Times.Once);
			mocker.GetMock<IGameTimeTracker>().Verify(x => x.Track(It.IsAny<Task>()), Times.Never);
		});
	}

	[Test]
	public async Task RunGame_LaunchFails_PropagatesFailureThroughTracking()
	{
		// Arrange
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = @"C:\Skyrim" });
		var loaderPath = new SkyrimRelativePath("skse64_loader.exe");
		var launch = new GameLaunch("Skyrim", loaderPath);
		var failure = new InvalidOperationException("launch failed");
		var launchCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		launchCompletion.SetException(failure);
		mocker.GetMock<IModOrganizerService>()
			.Setup(x => x.StartModOrganizer(launch.ProgramPath, null, It.IsAny<IReadOnlyDictionary<string, string>?>(), false,
				CancellationToken.None))
			.Returns(launchCompletion.Task);
		mocker.GetMock<IGameTimeTracker>()
			.Setup(x => x.Track(launchCompletion.Task))
			.Returns(launchCompletion.Task);
		var (_, task) = await CreateRunGameSutAsync(mocker, launch);
		using var subject = new R3.Subject<MicroTaskStep>();
		var microTask = task.MicroTasksProvider(CreateMicroTasksProviderContext(mocker)).Single();

		// Act
		// Assert
		Assert.That(async () => await microTask.Execute(subject, CancellationToken.None),
			Throws.Exception.SameAs(failure));
		mocker.GetMock<IGameTimeTracker>().Verify(x => x.Track(launchCompletion.Task), Times.Once);
	}

	[Test]
	public async Task RunGame_StartModOrganizerThrows_PropagatesWithoutTracking()
	{
		// Arrange
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = @"C:\Skyrim" });
		var loaderPath = new SkyrimRelativePath("skse64_loader.exe");
		var launch = new GameLaunch("Skyrim", loaderPath);
		var failure = new InvalidOperationException("Mod Organizer executable is missing");
		mocker.GetMock<IModOrganizerService>()
			.Setup(x => x.StartModOrganizer(launch.ProgramPath, null, It.IsAny<IReadOnlyDictionary<string, string>?>(), false,
				CancellationToken.None))
			.Throws(failure);
		var (_, task) = await CreateRunGameSutAsync(mocker, launch);
		using var subject = new R3.Subject<MicroTaskStep>();
		var microTask = task.MicroTasksProvider(CreateMicroTasksProviderContext(mocker)).Single();

		// Act
		// Assert
		Assert.That(async () => await microTask.Execute(subject, CancellationToken.None),
			Throws.Exception.SameAs(failure));
		mocker.GetMock<IGameTimeTracker>().Verify(x => x.Track(It.IsAny<Task>()), Times.Never);
	}

	[Test]
	public async Task CreateRunGameTask_FeedOffersNoModpack_ReturnsRunTaskWithoutInstallDependency()
	{
		// Arrange
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = @"C:\Skyrim" });
		mocker.GetMock<IFeedProvider>()
			.Setup(x => x.GetModpackFeedItems(CancellationToken.None))
			.ReturnsAsync([]);
		var sut = mocker.CreateInstance<AppTaskProvider>();

		// Act
		var task = await sut.CreateRunGameTask(new GameLaunch("Mod Organizer", null), CancellationToken.None);

		// Assert
		Assert.That(task.Dependencies, Is.Empty);
	}

	[Test]
	public async Task CreateInstallModpackTask_WithPatch_AsksFirstAndInstallsComponentsAfterPatchForPatchedVersion()
	{
		// Arrange
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = @"C:\Skyrim" });
		SetupComponentFeed(mocker);
		var prerequisites = mocker.GetMock<IPrerequisitesAppTaskProvider>();
		prerequisites.SetupGet(x => x.InstallVcRedistTasks).Returns([]);
		prerequisites.Setup(x => x.CreateInstallSevenZipTask(CancellationToken.None))
			.ReturnsAsync(new AppTask("InstallSevenZip", new AppTaskDescription.Custom("7-Zip"), _ => [], [], null));
		var feedProvider = mocker.GetMock<IFeedProvider>();
		feedProvider.Setup(x => x.GetSkyrimDownloadInfo(CancellationToken.None))
			.ReturnsAsync(new DownloadInfo { S3Path = "skyrim.7z" });
		var lite2 = new DownloadInfo { S3Path = "lite2.7z" };
		var liteItem = new ModFeedItem
		{
			Version = NuGetVersion.Parse("1.0.0"),
			ArchiveDownloadInfo = new DownloadInfo { S3Path = "lite1.7z" },
			InstallSteps = [new InstallStep { Actions = [new InstallAction.ExtractArchive(lite2, string.Empty)] }],
			SupportedModpackVersion = VersionRange.Parse("[3.2.1, 3.3.0)"),
		};
		var soloItem = new ModFeedItem
		{
			Version = NuGetVersion.Parse("2.0.0"),
			ArchiveDownloadInfo = new DownloadInfo { S3Path = "solo.7z" },
			SupportedModpackVersion = VersionRange.Parse("[3.2.0, 3.3.0)"),
		};
		var oldItem = new ModFeedItem
		{
			Version = NuGetVersion.Parse("1.0.0"),
			ArchiveDownloadInfo = new DownloadInfo { S3Path = "old.7z" },
			SupportedModpackVersion = VersionRange.Parse("[2.0.0, 3.0.0)"),
		};
		AddMods(mocker,
			CreateGraphPack("Lite", liteItem),
			CreateGraphPack("Solo", soloItem),
			CreateGraphPack("Full", oldItem));
		var installAppTaskProvider = mocker.GetMock<IInstallAppTaskProvider>();
		installAppTaskProvider
			.Setup(x => x.CreateModInstallAppTask(It.Is<ModFeedData>(mod => mod.Name == "Lite"), liteItem.Version, CancellationToken.None))
			.ReturnsAsync(new AppTask("Install_Lite", new AppTaskDescription.Custom("Lite"), _ => [], [], null));
		installAppTaskProvider
			.Setup(x => x.CreateModInstallAppTask(It.Is<ModFeedData>(mod => mod.Name == "Solo"), soloItem.Version, CancellationToken.None))
			.ReturnsAsync(new AppTask("Install_Solo", new AppTaskDescription.Custom("Solo"), _ => [], [], null));
		var voicesExtraDownload = new DownloadInfo { S3Path = "voices-extra.7z" };
		var oldVoicesItem = CreateEnglishVoicesItem("1.0.0", "[3.2.0, 3.2.1)");
		var voicesItem = new ModFeedItem
		{
			Version = NuGetVersion.Parse("2.0.0"),
			ArchiveDownloadInfo = new DownloadInfo { S3Path = "voices-2.0.0.7z" },
			InstallSteps =
			[
				new InstallStep
				{
					Actions =
					[
						new InstallAction.ActivateMods(true, ["Other"]),
						new InstallAction.ExtractArchive(voicesExtraDownload, "Extra"),
					],
				},
			],
			SupportedModpackVersion = VersionRange.Parse("[3.2.1, )"),
		};
		var voicesMod = CreateEnglishVoicesMod(oldVoicesItem, voicesItem);
		var otherMod = new ModFeedData
		{
			Name = "Other", CategoryId = "mods", LogoPath = "", DescriptionPath = new LocalizedText { ["ru"] = "" },
			Items = [voicesItem],
		};
		AddMods(mocker, otherMod, voicesMod);
		var voicesInstallTask = new AppTask("Install_Voices", new AppTaskDescription.Custom("Voices"), _ => [], [], null);
		installAppTaskProvider.Setup(x => x.CreateModInstallAppTask(voicesMod, voicesItem.Version, CancellationToken.None))
			.ReturnsAsync(voicesInstallTask);
		var sut = mocker.CreateInstance<AppTaskProvider>();
		var modpackItem = new ModpackFeedItem
		{
			InitialVersion = NuGetVersion.Parse("3.2.0"),
			Version = NuGetVersion.Parse("3.2.0"),
			DownloadInfo = new DownloadInfo { S3Path = "modpack.7z" },
		};
		var patch = new ModpackPatchFeedItem { Version = NuGetVersion.Parse("3.2.1"), DownloadInfo = new DownloadInfo { S3Path = "patch.7z" } };

		// Act
		var task = await sut.CreateInstallModpackTask(modpackItem, [patch], CancellationToken.None);

		// Assert
		var englishVoicesTask = task.Dependencies.Single();
		var patchTask = englishVoicesTask.Dependencies.Single();
		var modpackTask = patchTask.Dependencies[0];
		var selectComponentsTask = modpackTask.Dependencies[0];
		ModpackComponentsOffer? offer = null;
		mocker.GetMock<IMicroTasksFactory>()
			.Setup(x => x.CreateSelectModpackComponentsMicroTask(It.IsAny<ModpackComponentsOffer>()))
			.Callback<ModpackComponentsOffer>(x => offer = x)
			.Returns(mocker.GetMock<IAppMicroTask>().Object);
		selectComponentsTask.MicroTasksProvider(CreateMicroTasksProviderContext(mocker));
		Assert.Multiple(() =>
		{
			Assert.That(task.Id, Is.EqualTo("InstallModpackComponent_GraphPack"));
			Assert.That(englishVoicesTask.Id, Is.EqualTo("InstallModpackComponent_EnglishVoices"));
			Assert.That(patchTask.Id, Is.EqualTo("InstallModpackPatch_3.2.1"));
			Assert.That(modpackTask.Id, Is.EqualTo(AppTaskProvider.InstallModpackTaskId));
			Assert.That(selectComponentsTask.Id, Is.EqualTo("SelectModpackComponents"));
			Assert.That(
				new[] { task, englishVoicesTask, patchTask, modpackTask, selectComponentsTask }
					.Select(x => AppTaskProvider.IsModpackInstallationTask(x.Id)),
				Is.All.True);
			Assert.That(offer!.Components.Select(x => x.Definition.Id), Is.EqualTo(new[] { "EnglishVoices", "GraphPack" }));
			Assert.That(GraphPackOptions(offer!).Select(x => x.Name), Is.EqualTo(new[] { "Lite", "Solo", "Full" }));
			Assert.That(GraphPackOptions(offer!).Select(x => x.OptionDescription), Is.EqualTo(new[] { "4 GB", "6 GB", "8 GB" }));
			Assert.That(GraphPackOptions(offer!).Select(x => x.FeedMarkdownPath), Is.EqualTo(new[] { "Lite.md", "Solo.md", "Full.md" }));
			Assert.That(GraphPackOptions(offer!).Select(x => x.InstallTask?.Id), Is.EqualTo(new[] { "Install_Lite", "Install_Solo", null }));
			Assert.That(GraphPackOptions(offer!).Select(x => x.IsDefault), Is.EqualTo(new[] { true, false, false }));
			Assert.That(GraphPackOptions(offer!).Select(x => x.Downloads), Is.EqualTo(new[]
			{
				new[] { liteItem.ArchiveDownloadInfo, lite2 },
				new[] { soloItem.ArchiveDownloadInfo },
				Array.Empty<DownloadInfo>(),
			}));
			Assert.That(VoicesOption(offer!).InstallTask, Is.SameAs(voicesInstallTask));
			Assert.That(VoicesOption(offer!).Downloads, Is.EqualTo(new[] { voicesItem.ArchiveDownloadInfo, voicesExtraDownload }));
			Assert.That(VoicesOption(offer!).FeedMarkdownPath, Is.Null);
		});
	}

	[Test]
	[SetUICulture("en-US")]
	public async Task CreateInstallModpackTask_ModChoiceOptions_ResolveEachModsLocalizedMarkdownPath()
	{
		// Arrange
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = @"C:\Skyrim" });
		SetupComponentFeed(mocker);
		SetupInstallPatchDependencies(mocker);
		var activeItem = new ModFeedItem
		{
			Version = NuGetVersion.Parse("2.0.0"),
			ArchiveDownloadInfo = new DownloadInfo { S3Path = "active.7z" },
			SupportedModpackVersion = VersionRange.Parse("[3.2.0, )"),
		};
		var disabledItem = new ModFeedItem
		{
			Version = NuGetVersion.Parse("1.0.0"),
			ArchiveDownloadInfo = new DownloadInfo { S3Path = "disabled.7z" },
			SupportedModpackVersion = VersionRange.Parse("[1.0.0, 2.0.0)"),
		};
		var displayName = new LocalizedText { ["ru"] = "Shared name", ["en"] = "Shared name" };
		var active = new ModFeedData
		{
			Name = "Active", DisplayName = displayName, CategoryId = "graph-packs", LogoPath = "active.jpg",
			DescriptionPath = new LocalizedText { ["ru"] = "Active.md", ["en"] = "Active.en.md" },
			Items = [activeItem],
		};
		var disabled = new ModFeedData
		{
			Name = "Disabled", DisplayName = displayName, CategoryId = "graph-packs", LogoPath = "disabled.jpg",
			DescriptionPath = new LocalizedText { ["ru"] = "Disabled.md" },
			Items = [disabledItem],
		};
		AddMods(mocker, active, disabled);
		mocker.GetMock<IFeedProvider>().Setup(x => x.GetInstallComponents(CancellationToken.None)).ReturnsAsync(
		[
			new InstallComponent
			{
				Id = "GraphPack", Kind = InstallComponentKind.ModChoice,
				Options =
				[
					new ModChoiceOption { ModName = "Disabled", IsDefault = true, Description = new LocalizedText { ["ru"] = "Disabled hint" } },
					new ModChoiceOption { ModName = "Active", Description = new LocalizedText { ["ru"] = "Active hint" } },
				],
				Title = new LocalizedText { ["ru"] = "Графпак" },
				Description = new LocalizedText { ["ru"] = "Установить графпак?" },
				SupportedModpackVersion = VersionRange.All, Order = 0,
			},
		]);
		var activeTask = new AppTask("Install_Active", new AppTaskDescription.Custom("Active"), _ => [], [], null);
		var installAppTaskProvider = mocker.GetMock<IInstallAppTaskProvider>();
		installAppTaskProvider.Setup(x => x.CreateModInstallAppTask(active, activeItem.Version, CancellationToken.None))
			.ReturnsAsync(activeTask);
		ModpackComponentsOffer? offer = null;
		mocker.GetMock<IMicroTasksFactory>()
			.Setup(x => x.CreateSelectModpackComponentsMicroTask(It.IsAny<ModpackComponentsOffer>()))
			.Callback<ModpackComponentsOffer>(x => offer = x)
			.Returns(mocker.GetMock<IAppMicroTask>().Object);
		var sut = mocker.CreateInstance<AppTaskProvider>();

		// Act
		var task = await sut.CreateInstallModpackTask(new ModpackFeedItem
		{
			InitialVersion = NuGetVersion.Parse("3.2.0"),
			Version = NuGetVersion.Parse("3.2.0"),
			DownloadInfo = new DownloadInfo { S3Path = "modpack.7z" },
		}, [], CancellationToken.None);
		var selectComponentsTask = task.Dependencies.Single().Dependencies.Single(x => x.Id == "SelectModpackComponents");
		selectComponentsTask.MicroTasksProvider(CreateMicroTasksProviderContext(mocker));

		// Assert
		var options = GraphPackOptions(offer!);
		Assert.Multiple(() =>
		{
			Assert.That(options.Select(x => x.Name), Is.EqualTo(new[] { "Shared name", "Shared name" }));
			Assert.That(options.Select(x => x.OptionDescription), Is.EqualTo(new[] { "Disabled hint", "Active hint" }));
			Assert.That(options.Select(x => x.InstallTask?.Id), Is.EqualTo(new object?[] { null, "Install_Active" }));
			Assert.That(options.Select(x => x.FeedMarkdownPath), Is.EqualTo(new[] { "Disabled.md", "Active.en.md" }));
		});
	}

	[Test]
	public async Task CreateInstallModpackTask_ComponentAnswers_MarksDeclinedComponentsUnneededOnlyOnceAnswered()
	{
		// Arrange
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = @"C:\Skyrim" });
		SetupComponentFeed(mocker);
		var prerequisites = mocker.GetMock<IPrerequisitesAppTaskProvider>();
		prerequisites.SetupGet(x => x.InstallVcRedistTasks).Returns([]);
		prerequisites.Setup(x => x.CreateInstallSevenZipTask(CancellationToken.None))
			.ReturnsAsync(new AppTask("InstallSevenZip", new AppTaskDescription.Custom("7-Zip"), _ => [], [], null));
		var feedProvider = mocker.GetMock<IFeedProvider>();
		feedProvider.Setup(x => x.GetSkyrimDownloadInfo(CancellationToken.None))
			.ReturnsAsync(new DownloadInfo { S3Path = "skyrim.7z" });
		AddMods(mocker, CreateUnavailableGraphPack());
		ModpackComponentsOffer? offer = null;
		mocker.GetMock<IMicroTasksFactory>()
			.Setup(x => x.CreateSelectModpackComponentsMicroTask(It.IsAny<ModpackComponentsOffer>()))
			.Callback<ModpackComponentsOffer>(x => offer = x)
			.Returns(mocker.GetMock<IAppMicroTask>().Object);
		SetupEnglishVoicesMod(mocker, "[3.0.0, )");
		var sut = mocker.CreateInstance<AppTaskProvider>();
		var modpackItem = new ModpackFeedItem
		{
			InitialVersion = NuGetVersion.Parse("3.2.0"),
			Version = NuGetVersion.Parse("3.2.0"),
			DownloadInfo = new DownloadInfo { S3Path = "modpack.7z" },
		};
		var graphPackTask = await sut.CreateInstallModpackTask(modpackItem, [], CancellationToken.None);
		var englishVoicesTask = graphPackTask.Dependencies.Single();
		var selectComponentsTask = englishVoicesTask.Dependencies.Single().Dependencies[0];
		selectComponentsTask.MicroTasksProvider(CreateMicroTasksProviderContext(mocker));
		var unneededBeforeAnswer = new[] { graphPackTask.IsUnneeded!(), englishVoicesTask.IsUnneeded!() };
		var choices = new ModpackComponentChoices(offer!, _ => 0);

		// Act
		choices.Apply(
		[
			new ChoiceStepSelection { Step = choices.Steps[0], SelectedOptions = [choices.Steps[0].Options[0]] },
			new ChoiceStepSelection { Step = choices.Steps[1], SelectedOptions = [choices.Steps[1].Options[^1]] },
		]);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(unneededBeforeAnswer, Is.EqualTo(new[] { false, false }));
			Assert.That(graphPackTask.IsUnneeded!(), Is.True);
			Assert.That(englishVoicesTask.IsUnneeded!(), Is.False);
		});
	}

	[Test]
	public async Task CreateInstallModpackTask_NoEnglishVoices_ChainsGraphPackDirectlyAfterModpack()
	{
		// Arrange
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = @"C:\Skyrim" });
		SetupComponentFeed(mocker);
		var prerequisites = mocker.GetMock<IPrerequisitesAppTaskProvider>();
		prerequisites.SetupGet(x => x.InstallVcRedistTasks).Returns([]);
		prerequisites.Setup(x => x.CreateInstallSevenZipTask(CancellationToken.None))
			.ReturnsAsync(new AppTask("InstallSevenZip", new AppTaskDescription.Custom("7-Zip"), _ => [], [], null));
		var feedProvider = mocker.GetMock<IFeedProvider>();
		feedProvider.Setup(x => x.GetSkyrimDownloadInfo(CancellationToken.None))
			.ReturnsAsync(new DownloadInfo { S3Path = "skyrim.7z" });
		AddMods(mocker, CreateUnavailableGraphPack());
		ModpackComponentsOffer? offer = null;
		mocker.GetMock<IMicroTasksFactory>()
			.Setup(x => x.CreateSelectModpackComponentsMicroTask(It.IsAny<ModpackComponentsOffer>()))
			.Callback<ModpackComponentsOffer>(x => offer = x)
			.Returns(mocker.GetMock<IAppMicroTask>().Object);
		var sut = mocker.CreateInstance<AppTaskProvider>();
		var modpackItem = new ModpackFeedItem
		{
			InitialVersion = NuGetVersion.Parse("3.2.0"),
			Version = NuGetVersion.Parse("3.2.0"),
			DownloadInfo = new DownloadInfo { S3Path = "modpack.7z" },
		};

		// Act
		var graphPackTask = await sut.CreateInstallModpackTask(modpackItem, [], CancellationToken.None);

		// Assert
		var modpackTask = graphPackTask.Dependencies.Single();
		modpackTask.Dependencies[0].MicroTasksProvider(CreateMicroTasksProviderContext(mocker));
		Assert.Multiple(() =>
		{
			Assert.That(modpackTask.Id, Is.EqualTo(AppTaskProvider.InstallModpackTaskId));
			Assert.That(offer!.Components.Select(x => x.Definition.Kind), Does.Not.Contain(InstallComponentKind.Mod));
		});
	}

	[TestCase("3.1.9", "InstallModpackComponent_EnglishVoices")]
	[TestCase("3.1.10", "InstallModpackComponent_GraphPack")]
	public async Task CreateInstallModpackTask_ModpackVersion_OffersGraphPacksOnlyAfter319(string modpackVersion, string expectedLastTaskId)
	{
		// Arrange
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = @"C:\Skyrim" });
		SetupComponentFeed(mocker);
		var prerequisites = mocker.GetMock<IPrerequisitesAppTaskProvider>();
		prerequisites.SetupGet(x => x.InstallVcRedistTasks).Returns([]);
		prerequisites.Setup(x => x.CreateInstallSevenZipTask(CancellationToken.None))
			.ReturnsAsync(new AppTask("InstallSevenZip", new AppTaskDescription.Custom("7-Zip"), _ => [], [], null));
		var feedProvider = mocker.GetMock<IFeedProvider>();
		feedProvider.Setup(x => x.GetSkyrimDownloadInfo(CancellationToken.None))
			.ReturnsAsync(new DownloadInfo { S3Path = "skyrim.7z" });
		AddMods(mocker, CreateUnavailableGraphPack());
		ModpackComponentsOffer? offer = null;
		mocker.GetMock<IMicroTasksFactory>()
			.Setup(x => x.CreateSelectModpackComponentsMicroTask(It.IsAny<ModpackComponentsOffer>()))
			.Callback<ModpackComponentsOffer>(x => offer = x)
			.Returns(mocker.GetMock<IAppMicroTask>().Object);
		SetupEnglishVoicesMod(mocker, "[3.0.0, )");
		var sut = mocker.CreateInstance<AppTaskProvider>();
		var modpackItem = new ModpackFeedItem
		{
			InitialVersion = NuGetVersion.Parse(modpackVersion),
			Version = NuGetVersion.Parse(modpackVersion),
			DownloadInfo = new DownloadInfo { S3Path = "modpack.7z" },
		};

		// Act
		var task = await sut.CreateInstallModpackTask(modpackItem, [], CancellationToken.None);

		// Assert
		var modpackTask = task.Id == "InstallModpackComponent_GraphPack" ? task.Dependencies.Single().Dependencies.Single() : task.Dependencies.Single();
		modpackTask.Dependencies[0].MicroTasksProvider(CreateMicroTasksProviderContext(mocker));
		Assert.Multiple(() =>
		{
			Assert.That(task.Id, Is.EqualTo(expectedLastTaskId));
			Assert.That(GraphPackOptions(offer!).Count > 0, Is.EqualTo(expectedLastTaskId == "InstallModpackComponent_GraphPack"));
		});
	}

	[Test]
	public async Task CreateInstallModpackTask_Modpack319AndVoicesOnlyForNewerModpack_InstallsModpackWithoutAsking()
	{
		// Arrange
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = @"C:\Skyrim" });
		SetupComponentFeed(mocker);
		var prerequisites = mocker.GetMock<IPrerequisitesAppTaskProvider>();
		prerequisites.SetupGet(x => x.InstallVcRedistTasks).Returns([]);
		prerequisites.Setup(x => x.CreateInstallSevenZipTask(CancellationToken.None))
			.ReturnsAsync(new AppTask("InstallSevenZip", new AppTaskDescription.Custom("7-Zip"), _ => [], [], null));
		mocker.GetMock<IFeedProvider>().Setup(x => x.GetSkyrimDownloadInfo(CancellationToken.None))
			.ReturnsAsync(new DownloadInfo { S3Path = "skyrim.7z" });
		SetupEnglishVoicesMod(mocker, "[3.2.0, )");
		var sut = mocker.CreateInstance<AppTaskProvider>();
		var modpackItem = new ModpackFeedItem
		{
			InitialVersion = NuGetVersion.Parse("3.1.9"),
			Version = NuGetVersion.Parse("3.1.9"),
			DownloadInfo = new DownloadInfo { S3Path = "modpack.7z" },
		};

		// Act
		var task = await sut.CreateInstallModpackTask(modpackItem, [], CancellationToken.None);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(task.Id, Is.EqualTo(AppTaskProvider.InstallModpackTaskId));
			Assert.That(task.Dependencies.Select(x => x.Id), Does.Not.Contain("SelectModpackComponents"));
		});
	}

	[Test]
	public async Task CreateInstallModpackTask_NoGraphPacksInFeed_AsksOnlyAboutVoicesAndEndsWithVoices()
	{
		// Arrange
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = @"C:\Skyrim" });
		SetupComponentFeed(mocker);
		var prerequisites = mocker.GetMock<IPrerequisitesAppTaskProvider>();
		prerequisites.SetupGet(x => x.InstallVcRedistTasks).Returns([]);
		prerequisites.Setup(x => x.CreateInstallSevenZipTask(CancellationToken.None))
			.ReturnsAsync(new AppTask("InstallSevenZip", new AppTaskDescription.Custom("7-Zip"), _ => [], [], null));
		var feedProvider = mocker.GetMock<IFeedProvider>();
		feedProvider.Setup(x => x.GetSkyrimDownloadInfo(CancellationToken.None))
			.ReturnsAsync(new DownloadInfo { S3Path = "skyrim.7z" });
		ModpackComponentsOffer? offer = null;
		mocker.GetMock<IMicroTasksFactory>()
			.Setup(x => x.CreateSelectModpackComponentsMicroTask(It.IsAny<ModpackComponentsOffer>()))
			.Callback<ModpackComponentsOffer>(x => offer = x)
			.Returns(mocker.GetMock<IAppMicroTask>().Object);
		SetupEnglishVoicesMod(mocker, "[3.0.0, )");
		var sut = mocker.CreateInstance<AppTaskProvider>();
		var modpackItem = new ModpackFeedItem
		{
			InitialVersion = NuGetVersion.Parse("3.2.0"),
			Version = NuGetVersion.Parse("3.2.0"),
			DownloadInfo = new DownloadInfo { S3Path = "modpack.7z" },
		};

		// Act
		var task = await sut.CreateInstallModpackTask(modpackItem, [], CancellationToken.None);

		// Assert
		task.Dependencies.Single().Dependencies[0].MicroTasksProvider(CreateMicroTasksProviderContext(mocker));
		var choices = new ModpackComponentChoices(offer!, _ => 0);
		Assert.Multiple(() =>
		{
			Assert.That(task.Id, Is.EqualTo("InstallModpackComponent_EnglishVoices"));
			Assert.That(GraphPackOptions(offer!), Is.Empty);
			Assert.That(choices.Steps.Select(x => x.Title?.Value), Is.EqualTo(new[] { new LauncherKit.Core.Choices.ChoiceText.Content("Английская озвучка") }));
		});
	}

	[Test]
	public async Task CreateInstallModpackTask_NoGraphPacksInFeedAndNoVoices_InstallsModpackWithoutAsking()
	{
		// Arrange
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = @"C:\Skyrim" });
		SetupComponentFeed(mocker);
		var prerequisites = mocker.GetMock<IPrerequisitesAppTaskProvider>();
		prerequisites.SetupGet(x => x.InstallVcRedistTasks).Returns([]);
		prerequisites.Setup(x => x.CreateInstallSevenZipTask(CancellationToken.None))
			.ReturnsAsync(new AppTask("InstallSevenZip", new AppTaskDescription.Custom("7-Zip"), _ => [], [], null));
		var feedProvider = mocker.GetMock<IFeedProvider>();
		feedProvider.Setup(x => x.GetSkyrimDownloadInfo(CancellationToken.None))
			.ReturnsAsync(new DownloadInfo { S3Path = "skyrim.7z" });
		var sut = mocker.CreateInstance<AppTaskProvider>();
		var modpackItem = new ModpackFeedItem
		{
			InitialVersion = NuGetVersion.Parse("3.2.0"),
			Version = NuGetVersion.Parse("3.2.0"),
			DownloadInfo = new DownloadInfo { S3Path = "modpack.7z" },
		};

		// Act
		var task = await sut.CreateInstallModpackTask(modpackItem, [], CancellationToken.None);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(task.Id, Is.EqualTo(AppTaskProvider.InstallModpackTaskId));
			Assert.That(task.Dependencies.Select(x => x.Id), Does.Not.Contain("SelectModpackComponents"));
		});
	}

	[Test]
	public async Task CreateInstallModpackTask_DiscontinuedGraphPackWithoutSupportingVersion_OffersOnlyGraphPacksBeingUpdated()
	{
		// Arrange
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = @"C:\Skyrim" });
		SetupComponentFeed(mocker);
		var prerequisites = mocker.GetMock<IPrerequisitesAppTaskProvider>();
		prerequisites.SetupGet(x => x.InstallVcRedistTasks).Returns([]);
		prerequisites.Setup(x => x.CreateInstallSevenZipTask(CancellationToken.None))
			.ReturnsAsync(new AppTask("InstallSevenZip", new AppTaskDescription.Custom("7-Zip"), _ => [], [], null));
		var feedProvider = mocker.GetMock<IFeedProvider>();
		feedProvider.Setup(x => x.GetSkyrimDownloadInfo(CancellationToken.None))
			.ReturnsAsync(new DownloadInfo { S3Path = "skyrim.7z" });
		AddMods(mocker, CreateUnavailableGraphPack("Discontinued", isDiscontinued: true), CreateUnavailableGraphPack("Updating", isDiscontinued: false));
		ModpackComponentsOffer? offer = null;
		mocker.GetMock<IMicroTasksFactory>()
			.Setup(x => x.CreateSelectModpackComponentsMicroTask(It.IsAny<ModpackComponentsOffer>()))
			.Callback<ModpackComponentsOffer>(x => offer = x)
			.Returns(mocker.GetMock<IAppMicroTask>().Object);
		var sut = mocker.CreateInstance<AppTaskProvider>();
		var modpackItem = new ModpackFeedItem
		{
			InitialVersion = NuGetVersion.Parse("3.2.0"),
			Version = NuGetVersion.Parse("3.2.0"),
			DownloadInfo = new DownloadInfo { S3Path = "modpack.7z" },
		};

		// Act
		var task = await sut.CreateInstallModpackTask(modpackItem, [], CancellationToken.None);

		// Assert
		task.Dependencies.Single().Dependencies[0].MicroTasksProvider(CreateMicroTasksProviderContext(mocker));
		Assert.Multiple(() =>
		{
			Assert.That(task.Id, Is.EqualTo("InstallModpackComponent_GraphPack"));
			Assert.That(GraphPackOptions(offer!).Select(x => x.Name), Is.EqualTo(new[] { "Updating" }));
		});
	}

	[Test]
	public async Task CreateInstallModpackTask_OnlyDiscontinuedGraphPackWithoutSupportingVersionAndNoVoices_InstallsModpackWithoutAsking()
	{
		// Arrange
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = @"C:\Skyrim" });
		SetupComponentFeed(mocker);
		var prerequisites = mocker.GetMock<IPrerequisitesAppTaskProvider>();
		prerequisites.SetupGet(x => x.InstallVcRedistTasks).Returns([]);
		prerequisites.Setup(x => x.CreateInstallSevenZipTask(CancellationToken.None))
			.ReturnsAsync(new AppTask("InstallSevenZip", new AppTaskDescription.Custom("7-Zip"), _ => [], [], null));
		var feedProvider = mocker.GetMock<IFeedProvider>();
		feedProvider.Setup(x => x.GetSkyrimDownloadInfo(CancellationToken.None))
			.ReturnsAsync(new DownloadInfo { S3Path = "skyrim.7z" });
		AddMods(mocker, CreateUnavailableGraphPack("Discontinued", isDiscontinued: true));
		var sut = mocker.CreateInstance<AppTaskProvider>();
		var modpackItem = new ModpackFeedItem
		{
			InitialVersion = NuGetVersion.Parse("3.2.0"),
			Version = NuGetVersion.Parse("3.2.0"),
			DownloadInfo = new DownloadInfo { S3Path = "modpack.7z" },
		};

		// Act
		var task = await sut.CreateInstallModpackTask(modpackItem, [], CancellationToken.None);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(task.Id, Is.EqualTo(AppTaskProvider.InstallModpackTaskId));
			Assert.That(task.Dependencies.Select(x => x.Id), Does.Not.Contain("SelectModpackComponents"));
		});
	}

	[Test]
	public async Task CreateInstallModpackTask_FeedPrerequisite_DownloadsAndRunsStoredExecutableWithDeclaredArguments()
	{
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = @"C:\Skyrim" });
		SetupComponentFeed(mocker);
		SetupSkyrimInstalled(mocker);
		var feed = mocker.GetMock<IFeedProvider>();
		feed.Setup(x => x.GetInstallComponents(CancellationToken.None)).ReturnsAsync([]);
		feed.Setup(x => x.GetSkyrimDownloadInfo(CancellationToken.None))
			.ReturnsAsync(new DownloadInfo { S3Path = "skyrim.7z" });
		var prerequisite = new Prerequisite
		{
			Id = "CustomRuntime",
			DownloadInfo = new DownloadInfo { S3Path = "Prerequisites/runtime.exe" },
			Arguments = "/quiet /custom",
		};
		feed.Setup(x => x.GetPrerequisites(CancellationToken.None)).ReturnsAsync([prerequisite]);
		var prerequisites = mocker.GetMock<IPrerequisitesAppTaskProvider>();
		prerequisites.SetupGet(x => x.InstallVcRedistTasks).Returns([]);
		prerequisites.Setup(x => x.CreateInstallSevenZipTask(CancellationToken.None))
			.ReturnsAsync(new AppTask("InstallSevenZip", new AppTaskDescription.Custom("7-Zip"), _ => [], [], null));
		mocker.GetMock<IFileStorageService>().Setup(x => x.GetFilePath("runtime.exe"))
			.Returns(@"C:\Downloads\runtime.exe");
		var factory = mocker.GetMock<IMicroTasksFactory>();
		factory.Setup(x => x.CreateDownloadFileMicroTask(It.Is<DownloadFileSource>(source =>
				ReferenceEquals(source.Value, prerequisite.DownloadInfo))))
			.Returns(Marker("download prerequisite"));
		factory.Setup(x => x.CreateDownloadFileMicroTask(It.Is<DownloadFileSource>(source =>
				((DownloadInfo)source.Value!).S3Path == "modpack.7z")))
			.Returns(Marker("download modpack"));
		MicroTaskDescription deletePreviousVersion = MicroTaskDescription.DeletePreviousVersion.Instance;
		MicroTaskDescription deleteBackups = MicroTaskDescription.DeleteBackups.Instance;
		MicroTaskDescription? extractModpack = MicroTaskDescription.ExtractModpack.Instance;
		MicroTaskDescription installPrerequisite = new MicroTaskDescription.InstallPrerequisite("CustomRuntime");
		factory.Setup(x => x.CreateDeleteFileSystemItemsMicroTask(
				It.IsAny<IReadOnlyCollection<SkyrimRelativePath>>(), true, deletePreviousVersion))
			.Returns(Marker("delete old"));
		factory.Setup(x => x.CreateDelegateMicroTask(
				It.IsAny<Func<R3.ISubject<MicroTaskStep>, CancellationToken, ValueTask>>(), deleteBackups))
			.Returns(Marker("delete backups"));
		mocker.GetMock<IServiceProvider>().Setup(x => x.GetService(typeof(IInstallBackupService)))
			.Returns(mocker.GetMock<IInstallBackupService>().Object);
		factory.Setup(x => x.CreateExtractSevenZipMicroTask("modpack.7z", SkyrimRelativePath.Root, extractModpack))
			.Returns(Marker("extract modpack"));
		Func<ProcessStartInfo>? process = null;
		factory.Setup(x => x.CreateRunProcessMicroTask(It.IsAny<Func<ProcessStartInfo>>(), false, installPrerequisite))
			.Callback<Func<ProcessStartInfo>, bool, MicroTaskDescription>((provider, _, _) => process = provider)
			.Returns(Marker("run prerequisite"));
		var sut = mocker.CreateInstance<AppTaskProvider>();
		var task = await sut.CreateInstallModpackTask(new ModpackFeedItem
		{
			InitialVersion = NuGetVersion.Parse("2.0.0"),
			Version = NuGetVersion.Parse("2.0.0"),
			DownloadInfo = new DownloadInfo { S3Path = "modpack.7z" },
		}, [], CancellationToken.None);

		var microTasks = task.MicroTasksProvider(CreateMicroTasksProviderContext(mocker));
		var startInfo = process!();

		Assert.Multiple(() =>
		{
			Assert.That(microTasks.Select(x => x.Description.Value), Is.EqualTo(new object[]
			{
				new MicroTaskDescription.Custom("download modpack"), new MicroTaskDescription.Custom("delete old"), new MicroTaskDescription.Custom("delete backups"), new MicroTaskDescription.Custom("extract modpack"),
				new MicroTaskDescription.Custom("download prerequisite"), new MicroTaskDescription.Custom("run prerequisite"),
			}));
			Assert.That(startInfo.FileName, Is.EqualTo(@"C:\Downloads\runtime.exe"));
			Assert.That(startInfo.Arguments, Is.EqualTo("/quiet /custom"));
			Assert.That(startInfo.UseShellExecute, Is.True);
		});
	}

	[Test]
	[SetUICulture("en-US")]
	public async Task CreateInstallModpackTask_ModChoiceScreenshotPaths_InheritForSupportedAndDisabledRows()
	{
		// Arrange
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = @"C:\Skyrim" });
		SetupComponentFeed(mocker);
		SetupInstallPatchDependencies(mocker);
		var activeItem = new ModFeedItem
		{
			Version = NuGetVersion.Parse("2.0.0"),
			ArchiveDownloadInfo = new DownloadInfo { S3Path = "active.7z" },
			SupportedModpackVersion = VersionRange.Parse("[3.2.0, )"),
		};
		var disabledItem = new ModFeedItem
		{
			Version = NuGetVersion.Parse("1.0.0"),
			ArchiveDownloadInfo = new DownloadInfo { S3Path = "disabled.7z" },
			SupportedModpackVersion = VersionRange.Parse("[1.0.0, 2.0.0)"),
		};
		var disabledScreenshots = new[] { "Shots/Disabled1.png", "Shots/Disabled2.jpg" };
		var activeScreenshots = new[] { "Shots/Active.png" };
		var active = new ModFeedData
		{
			Name = "Active", CategoryId = "graph-packs", LogoPath = "active.jpg",
			DescriptionPath = new LocalizedText { ["ru"] = "Active.md" }, ScreenshotPaths = activeScreenshots,
			Items = [activeItem],
		};
		var disabled = new ModFeedData
		{
			Name = "Disabled", CategoryId = "graph-packs", LogoPath = "disabled.jpg",
			DescriptionPath = new LocalizedText { ["ru"] = "Disabled.md" }, ScreenshotPaths = disabledScreenshots,
			Items = [disabledItem],
		};
		AddMods(mocker, active, disabled);
		mocker.GetMock<IFeedProvider>().Setup(x => x.GetInstallComponents(CancellationToken.None)).ReturnsAsync(
		[
			new InstallComponent
			{
				Id = "GraphPack", Kind = InstallComponentKind.ModChoice,
				Options =
				[
					new ModChoiceOption { ModName = "Disabled", IsDefault = true },
					new ModChoiceOption { ModName = "Active" },
				],
				Title = new LocalizedText { ["ru"] = "Графпак" },
				Description = new LocalizedText { ["ru"] = "Установить графпак?" },
				SupportedModpackVersion = VersionRange.All, Order = 0,
			},
		]);
		var installAppTaskProvider = mocker.GetMock<IInstallAppTaskProvider>();
		installAppTaskProvider.Setup(x => x.CreateModInstallAppTask(active, activeItem.Version, CancellationToken.None))
			.ReturnsAsync(new AppTask("Install_Active", new AppTaskDescription.Custom("Active"), _ => [], [], null));
		ModpackComponentsOffer? offer = null;
		mocker.GetMock<IMicroTasksFactory>()
			.Setup(x => x.CreateSelectModpackComponentsMicroTask(It.IsAny<ModpackComponentsOffer>()))
			.Callback<ModpackComponentsOffer>(x => offer = x)
			.Returns(mocker.GetMock<IAppMicroTask>().Object);
		var sut = mocker.CreateInstance<AppTaskProvider>();

		// Act
		var task = await sut.CreateInstallModpackTask(new ModpackFeedItem
		{
			InitialVersion = NuGetVersion.Parse("3.2.0"),
			Version = NuGetVersion.Parse("3.2.0"),
			DownloadInfo = new DownloadInfo { S3Path = "modpack.7z" },
		}, [], CancellationToken.None);
		task.Dependencies.Single().Dependencies.Single(x => x.Id == "SelectModpackComponents")
			.MicroTasksProvider(CreateMicroTasksProviderContext(mocker));

		// Assert
		var options = GraphPackOptions(offer!);
		Assert.Multiple(() =>
		{
			Assert.That(options.Select(x => x.Name), Is.EqualTo(new[] { "Disabled", "Active" }));
			Assert.That(options[0].ScreenshotPaths, Is.SameAs(disabledScreenshots));
			Assert.That(options[1].ScreenshotPaths, Is.SameAs(activeScreenshots));
			Assert.That(options[0].InstallTask, Is.Null);
			Assert.That(options[1].InstallTask, Is.Not.Null);
		});
	}

	[Test]
	[SetUICulture("en-US")]
	public async Task CreateInstallModpackTask_SingleModComponent_DoesNotInheritModScreenshotPaths()
	{
		// Arrange
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = @"C:\Skyrim" });
		SetupComponentFeed(mocker);
		SetupInstallPatchDependencies(mocker);
		var screenshots = new[] { "Shots/Voices.png" };
		var item = CreateEnglishVoicesItem("1.0.0", "[3.0.0, )");
		var voices = new ModFeedData
		{
			Name = "Voices", CategoryId = "mods", LogoPath = "voices.jpg",
			DescriptionPath = new LocalizedText { ["ru"] = "voices.md" }, ScreenshotPaths = screenshots,
			Items = [item],
		};
		AddMods(mocker, voices);
		mocker.GetMock<IInstallAppTaskProvider>()
			.Setup(x => x.CreateModInstallAppTask(voices, item.Version, CancellationToken.None))
			.ReturnsAsync(new AppTask("Install_Voices", new AppTaskDescription.Custom("Voices"), _ => [], [], null));
		ModpackComponentsOffer? offer = null;
		mocker.GetMock<IMicroTasksFactory>()
			.Setup(x => x.CreateSelectModpackComponentsMicroTask(It.IsAny<ModpackComponentsOffer>()))
			.Callback<ModpackComponentsOffer>(x => offer = x)
			.Returns(mocker.GetMock<IAppMicroTask>().Object);
		var sut = mocker.CreateInstance<AppTaskProvider>();

		// Act
		var task = await sut.CreateInstallModpackTask(new ModpackFeedItem
		{
			InitialVersion = NuGetVersion.Parse("3.2.0"),
			Version = NuGetVersion.Parse("3.2.0"),
			DownloadInfo = new DownloadInfo { S3Path = "modpack.7z" },
		}, [], CancellationToken.None);
		task.Dependencies.Single().Dependencies.Single(x => x.Id == "SelectModpackComponents")
			.MicroTasksProvider(CreateMicroTasksProviderContext(mocker));

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(VoicesOption(offer!).Name, Is.EqualTo("Английская озвучка"));
			Assert.That(VoicesOption(offer!).ScreenshotPaths, Is.Null);
		});
	}

	[Test]
	public async Task CreateInstallModpackTask_Community_OmitsInstallSkyrimTaskFromModpackAndPatchDependencies()
	{
		// Arrange
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		UseEdition(mocker, LauncherEdition.Community);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = @"C:\Skyrim" });
		SetupComponentFeed(mocker);
		SetupSevenZipPrerequisite(mocker);
		var sut = mocker.CreateInstance<AppTaskProvider>();
		var modpack = CreateModpackFeedItem("3.2.0");
		var patch = new ModpackPatchFeedItem
		{
			Version = NuGetVersion.Parse("3.2.1"),
			DownloadInfo = new DownloadInfo { S3Path = "patch.7z" },
		};

		// Act
		var task = await sut.CreateInstallModpackTask(modpack, [patch], CancellationToken.None);

		// Assert
		var tasks = Flatten(task).ToArray();
		Assert.Multiple(() =>
		{
			Assert.That(tasks.Any(x => x.Id == "InstallSkyrim"), Is.False);
			Assert.That(tasks.Any(x => x.Id == $"{AppTaskProvider.InstallModpackPatchTaskIdPrefix}3.2.1"), Is.True);
			Assert.That(task.Dependencies.Single(x => x.Id == AppTaskProvider.InstallModpackTaskId).Dependencies
				.Any(x => x.Id == "InstallSkyrim"), Is.False);
		});
		mocker.GetMock<IFeedProvider>().Verify(x => x.GetSkyrimDownloadInfo(It.IsAny<CancellationToken>()), Times.Never);
	}

	[Test]
	public async Task CreateInstallPatchTask_Community_OmitsInstallSkyrimDependencyAndMetadata()
	{
		// Arrange
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		UseEdition(mocker, LauncherEdition.Community);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = @"C:\Skyrim" });
		var sevenZip = SetupSevenZipPrerequisite(mocker);
		var sut = mocker.CreateInstance<AppTaskProvider>();
		var patch = new ModpackPatchFeedItem
		{
			Version = NuGetVersion.Parse("3.2.1"),
			DownloadInfo = new DownloadInfo { S3Path = "patch.7z" },
		};

		// Act
		var task = await sut.CreateInstallPatchTask(patch, false, CancellationToken.None);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(task.Dependencies, Has.Count.EqualTo(1));
			Assert.That(task.Dependencies[0], Is.SameAs(sevenZip));
			Assert.That(task.Dependencies.Any(x => x.Id == "InstallSkyrim"), Is.False);
		});
		mocker.GetMock<IFeedProvider>().Verify(x => x.GetSkyrimDownloadInfo(It.IsAny<CancellationToken>()), Times.Never);
	}

	[Test]
	public async Task CreateInstallPatchTask_StandardMissingSkyrim_IncludesInstallSkyrimTaskThatDownloadsAndExtracts()
	{
		// Arrange
		var requiredVersion = new Version(1, 5, 97, 0);
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = @"C:\Skyrim" });
		var sevenZip = SetupSevenZipPrerequisite(mocker);
		var skyrimDownload = new DownloadInfo { S3Path = "skyrim.7z" };
		mocker.GetMock<IFeedProvider>()
			.Setup(x => x.GetSkyrimDownloadInfo(CancellationToken.None))
			.ReturnsAsync(skyrimDownload);
		mocker.GetMock<ISkyrimInstallationChecker>()
			.Setup(x => x.CheckSkyrimInstallation(@"C:\Skyrim"))
			.Returns(new SkyrimInstallationCheckResult.Missing(requiredVersion));
		var factory = mocker.GetMock<IMicroTasksFactory>();
		MicroTaskDescription? installSkyrim = MicroTaskDescription.InstallSkyrim.Instance;
		factory.Setup(x => x.CreateDownloadFileMicroTask(It.Is<DownloadFileSource>(source =>
				ReferenceEquals(source.Value, skyrimDownload))))
			.Returns(Marker("download skyrim"));
		factory.Setup(x => x.CreateExtractSevenZipMicroTask("skyrim.7z", SkyrimRelativePath.Root,
				installSkyrim))
			.Returns(Marker("extract skyrim"));
		var sut = mocker.CreateInstance<AppTaskProvider>();
		var patch = new ModpackPatchFeedItem
		{
			Version = NuGetVersion.Parse("3.2.1"),
			DownloadInfo = new DownloadInfo { S3Path = "patch.7z" },
		};

		// Act
		var task = await sut.CreateInstallPatchTask(patch, false, CancellationToken.None);
		var skyrimTask = task.Dependencies.Single(x => x.Id == "InstallSkyrim");
		var microTasks = skyrimTask.MicroTasksProvider(CreateMicroTasksProviderContext(mocker)).ToArray();

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(task.Dependencies.Select(x => x.Id), Is.EqualTo(new[] { "InstallSkyrim", "InstallSevenZip" }));
			Assert.That(task.Dependencies[1], Is.SameAs(sevenZip));
			Assert.That(microTasks.Select(x => x.Description.Value), Is.EqualTo(new object[]
			{
				new MicroTaskDescription.Custom("download skyrim"),
				new MicroTaskDescription.Custom("extract skyrim"),
			}));
		});
	}

	[Test]
	public async Task InstallSkyrimTask_StandardIncompatibleSkyrimAtRun_FailsWithoutOverwriting()
	{
		// Arrange
		var requiredVersion = new Version(1, 5, 97, 0);
		var detectedVersion = new Version(1, 6, 1170, 0);
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = @"C:\Skyrim" });
		SetupSevenZipPrerequisite(mocker);
		SetupSkyrimDownloadInfo(mocker);
		mocker.GetMock<ISkyrimInstallationChecker>()
			.Setup(x => x.CheckSkyrimInstallation(@"C:\Skyrim"))
			.Returns(new SkyrimInstallationCheckResult.VersionMismatch(detectedVersion, requiredVersion));
		var sut = mocker.CreateInstance<AppTaskProvider>();
		var task = await sut.CreateInstallPatchTask(new ModpackPatchFeedItem
		{
			Version = NuGetVersion.Parse("3.2.1"),
			DownloadInfo = new DownloadInfo { S3Path = "patch.7z" },
		}, false, CancellationToken.None);
		var skyrimTask = task.Dependencies.Single(x => x.Id == "InstallSkyrim");

		// Act
		var exception = Assert.Throws<SkyrimVersionMismatchException>(() =>
			skyrimTask.MicroTasksProvider(CreateMicroTasksProviderContext(mocker)));

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(exception!.DetectedVersion, Is.EqualTo(detectedVersion));
			Assert.That(exception.RequiredVersion, Is.EqualTo(requiredVersion));
		});
		mocker.GetMock<IMicroTasksFactory>().VerifyNoOtherCalls();
	}

	[Test]
	public async Task InstallSkyrimTask_StandardIncompatibleSkyrimAppearsDuringDownload_DoesNotExtract()
	{
		// Arrange
		var requiredVersion = new Version(1, 5, 97, 0);
		var detectedVersion = new Version(1, 6, 1170, 0);
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = @"C:\Skyrim" });
		SetupSevenZipPrerequisite(mocker);
		var skyrimDownload = new DownloadInfo { S3Path = "skyrim.7z" };
		mocker.GetMock<IFeedProvider>()
			.Setup(x => x.GetSkyrimDownloadInfo(CancellationToken.None))
			.ReturnsAsync(skyrimDownload);
		mocker.GetMock<ISkyrimInstallationChecker>()
			.SetupSequence(x => x.CheckSkyrimInstallation(@"C:\Skyrim"))
			.Returns(new SkyrimInstallationCheckResult.Missing(requiredVersion))
			.Returns(new SkyrimInstallationCheckResult.VersionMismatch(detectedVersion, requiredVersion));
		var factory = mocker.GetMock<IMicroTasksFactory>();
		factory.Setup(x => x.CreateDownloadFileMicroTask(It.Is<DownloadFileSource>(source =>
				ReferenceEquals(source.Value, skyrimDownload))))
			.Returns(Marker("download skyrim"));
		var sut = mocker.CreateInstance<AppTaskProvider>();
		var task = await sut.CreateInstallPatchTask(new ModpackPatchFeedItem
		{
			Version = NuGetVersion.Parse("3.2.1"),
			DownloadInfo = new DownloadInfo { S3Path = "patch.7z" },
		}, false, CancellationToken.None);
		var skyrimTask = task.Dependencies.Single(x => x.Id == "InstallSkyrim");

		// Act
		using var enumerator = skyrimTask.MicroTasksProvider(CreateMicroTasksProviderContext(mocker)).GetEnumerator();
		Assert.That(enumerator.MoveNext(), Is.True);
		var firstMicroTask = enumerator.Current;
		var exception = Assert.Throws<SkyrimVersionMismatchException>(() => enumerator.MoveNext());

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(firstMicroTask.Description.Value,
				Is.EqualTo(new MicroTaskDescription.Custom("download skyrim")));
			Assert.That(exception!.DetectedVersion, Is.EqualTo(detectedVersion));
			Assert.That(exception.RequiredVersion, Is.EqualTo(requiredVersion));
		});
		factory.Verify(x => x.CreateExtractSevenZipMicroTask(It.IsAny<string>(), It.IsAny<SkyrimRelativePath>(),
			It.IsAny<MicroTaskDescription>()), Times.Never);
	}

	[Test]
	public async Task InstallSkyrimTask_StandardIncompatibleSkyrimBeforeRetry_DoesNotOverwrite()
	{
		// Arrange
		var requiredVersion = new Version(1, 5, 97, 0);
		var detectedVersion = new Version(1, 6, 1170, 0);
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = @"C:\Skyrim" });
		SetupSevenZipPrerequisite(mocker);
		var skyrimDownload = new DownloadInfo { S3Path = "skyrim.7z" };
		mocker.GetMock<IFeedProvider>()
			.Setup(x => x.GetSkyrimDownloadInfo(CancellationToken.None))
			.ReturnsAsync(skyrimDownload);
		mocker.GetMock<ISkyrimInstallationChecker>()
			.SetupSequence(x => x.CheckSkyrimInstallation(@"C:\Skyrim"))
			.Returns(new SkyrimInstallationCheckResult.Missing(requiredVersion))
			.Returns(new SkyrimInstallationCheckResult.Missing(requiredVersion))
			.Returns(new SkyrimInstallationCheckResult.VersionMismatch(detectedVersion, requiredVersion));
		var factory = mocker.GetMock<IMicroTasksFactory>();
		MicroTaskDescription? installSkyrim = MicroTaskDescription.InstallSkyrim.Instance;
		factory.Setup(x => x.CreateDownloadFileMicroTask(It.Is<DownloadFileSource>(source =>
				ReferenceEquals(source.Value, skyrimDownload))))
			.Returns(Marker("download skyrim"));
		factory.Setup(x => x.CreateExtractSevenZipMicroTask("skyrim.7z", SkyrimRelativePath.Root,
				installSkyrim))
			.Returns(Marker("extract skyrim"));
		var sut = mocker.CreateInstance<AppTaskProvider>();
		var task = await sut.CreateInstallPatchTask(new ModpackPatchFeedItem
		{
			Version = NuGetVersion.Parse("3.2.1"),
			DownloadInfo = new DownloadInfo { S3Path = "patch.7z" },
		}, false, CancellationToken.None);
		var skyrimTask = task.Dependencies.Single(x => x.Id == "InstallSkyrim");
		var context = CreateMicroTasksProviderContext(mocker);

		// Act
		var firstAttempt = skyrimTask.MicroTasksProvider(context).ToArray();
		var retryException = Assert.Throws<SkyrimVersionMismatchException>(() =>
			skyrimTask.MicroTasksProvider(context));

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(firstAttempt.Select(x => x.Description.Value), Is.EqualTo(new object[]
			{
				new MicroTaskDescription.Custom("download skyrim"),
				new MicroTaskDescription.Custom("extract skyrim"),
			}));
			Assert.That(retryException!.DetectedVersion, Is.EqualTo(detectedVersion));
			Assert.That(retryException.RequiredVersion, Is.EqualTo(requiredVersion));
		});
		factory.Verify(x => x.CreateDownloadFileMicroTask(It.Is<DownloadFileSource>(source =>
			ReferenceEquals(source.Value, skyrimDownload))), Times.Once);
		factory.Verify(x => x.CreateExtractSevenZipMicroTask("skyrim.7z", SkyrimRelativePath.Root,
			installSkyrim), Times.Once);
	}

	[TestCase(LauncherEdition.Standard, true)]
	[TestCase(LauncherEdition.Standard, false)]
	[TestCase(LauncherEdition.Community, true)]
	[TestCase(LauncherEdition.Community, false)]
	public async Task CreateInstallModpackTask_InvalidSkyrim_FailsBeforeModpackMicroTasks(LauncherEdition edition, bool missing)
	{
		// Arrange
		var requiredVersion = new Version(1, 5, 97, 0);
		var detectedVersion = new Version(1, 6, 1170, 0);
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		UseEdition(mocker, edition);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = @"C:\Skyrim" });
		SetupComponentFeed(mocker);
		SetupSevenZipPrerequisite(mocker);
		SetupSkyrimDownloadInfo(mocker);
		SetupSkyrimCheck(mocker, missing, requiredVersion, detectedVersion);
		var sut = mocker.CreateInstance<AppTaskProvider>();
		var task = await sut.CreateInstallModpackTask(CreateModpackFeedItem("3.2.0"), [], CancellationToken.None);
		var context = CreateMicroTasksProviderContext(mocker);

		// Act + Assert
		AssertSkyrimCheckException(() => task.MicroTasksProvider(context), missing, requiredVersion, detectedVersion);
		mocker.GetMock<IMicroTasksFactory>().VerifyNoOtherCalls();
	}

	[TestCase(LauncherEdition.Standard, true)]
	[TestCase(LauncherEdition.Standard, false)]
	[TestCase(LauncherEdition.Community, true)]
	[TestCase(LauncherEdition.Community, false)]
	public async Task CreateInstallPatchTask_InvalidSkyrim_FailsBeforePatchMicroTasks(LauncherEdition edition, bool missing)
	{
		// Arrange
		var requiredVersion = new Version(1, 5, 97, 0);
		var detectedVersion = new Version(1, 6, 1170, 0);
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		UseEdition(mocker, edition);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = @"C:\Skyrim" });
		SetupSevenZipPrerequisite(mocker);
		SetupSkyrimDownloadInfo(mocker);
		SetupSkyrimCheck(mocker, missing, requiredVersion, detectedVersion);
		var sut = mocker.CreateInstance<AppTaskProvider>();
		var patch = new ModpackPatchFeedItem
		{
			Version = NuGetVersion.Parse("3.2.1"),
			DownloadInfo = new DownloadInfo { S3Path = "patch.7z" },
		};
		var task = await sut.CreateInstallPatchTask(patch, false, CancellationToken.None);
		var context = CreateMicroTasksProviderContext(mocker);

		// Act + Assert
		AssertSkyrimCheckException(() => task.MicroTasksProvider(context), missing, requiredVersion, detectedVersion);
		mocker.GetMock<IMicroTasksFactory>().VerifyNoOtherCalls();
	}

	[TestCase(LauncherEdition.Standard, true)]
	[TestCase(LauncherEdition.Standard, false)]
	[TestCase(LauncherEdition.Community, true)]
	[TestCase(LauncherEdition.Community, false)]
	public async Task CreateInstallModpackTask_InvalidSkyrim_FailsBeforeComponentMicroTasks(LauncherEdition edition, bool missing)
	{
		// Arrange
		var requiredVersion = new Version(1, 5, 97, 0);
		var detectedVersion = new Version(1, 6, 1170, 0);
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		UseEdition(mocker, edition);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = @"C:\Skyrim" });
		var innerTaskExecuted = false;
		var voicesMod = CreateEnglishVoicesMod(CreateEnglishVoicesItem("1.0.0", "[3.0.0, )"));
		var feed = mocker.GetMock<IFeedProvider>();
		feed.Setup(x => x.GetInstallComponents(CancellationToken.None)).ReturnsAsync(
		[
			new InstallComponent
			{
				Id = "EnglishVoices", Kind = InstallComponentKind.Mod, ModName = "Voices",
				Title = new LocalizedText { ["ru"] = "Английская озвучка" },
				Description = new LocalizedText { ["ru"] = "Установить английскую озвучку?" },
				SupportedModpackVersion = VersionRange.Parse("[3.0.0, )"), Order = 0,
			},
		]);
		feed.Setup(x => x.GetModFeedDatas(CancellationToken.None)).ReturnsAsync([voicesMod]);
		feed.Setup(x => x.GetPrerequisites(CancellationToken.None)).ReturnsAsync([]);
		SetupSkyrimDownloadInfo(mocker);
		mocker.GetMock<IInstallAppTaskProvider>()
			.Setup(x => x.CreateModInstallAppTask(voicesMod, voicesMod.Items[0].Version, CancellationToken.None))
			.ReturnsAsync(new AppTask("Install_Voices", new AppTaskDescription.Custom("Voices"), _ =>
			{
				innerTaskExecuted = true;
				return [];
			}, [], null));
		SetupSevenZipPrerequisite(mocker);
		SetupSkyrimCheck(mocker, missing, requiredVersion, detectedVersion);
		var sut = mocker.CreateInstance<AppTaskProvider>();
		var task = await sut.CreateInstallModpackTask(CreateModpackFeedItem("3.2.0"), [], CancellationToken.None);
		var componentTask = Flatten(task)
			.Single(x => x.Id == $"{AppTaskProvider.InstallModpackComponentTaskIdPrefix}EnglishVoices");
		var context = CreateMicroTasksProviderContext(mocker);

		// Act + Assert
		AssertSkyrimCheckException(() => componentTask.MicroTasksProvider(context), missing, requiredVersion, detectedVersion);
		Assert.That(innerTaskExecuted, Is.False);
	}

	[TestCase(LauncherEdition.Standard, true, "Skyrim", "skse64_loader.exe")]
	[TestCase(LauncherEdition.Standard, false, "Mod Organizer", null)]
	[TestCase(LauncherEdition.Standard, false, "BethINI", "BethINI Standalone/BethINI.exe")]
	[TestCase(LauncherEdition.Community, true, "Skyrim", "skse64_loader.exe")]
	[TestCase(LauncherEdition.Community, false, "Mod Organizer", null)]
	[TestCase(LauncherEdition.Community, false, "BethINI", "BethINI Standalone/BethINI.exe")]
	public async Task RunGame_InvalidSkyrim_FailsBeforeLaunching(LauncherEdition edition, bool missing, string name,
		string? programPath)
	{
		// Arrange
		var requiredVersion = new Version(1, 5, 97, 0);
		var detectedVersion = new Version(1, 6, 1170, 0);
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		UseEdition(mocker, edition);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = @"C:\Skyrim" });
		SetupSkyrimCheck(mocker, missing, requiredVersion, detectedVersion);
		mocker.GetMock<IFeedProvider>().Setup(x => x.GetModpackFeedItems(CancellationToken.None)).ReturnsAsync([]);
		mocker.Use<IEnumerable<IGameEnvironmentProvider>>([]);
		var sut = mocker.CreateInstance<AppTaskProvider>();
		var launch = new GameLaunch(name, programPath is null ? null : new SkyrimRelativePath(programPath));
		var task = await sut.CreateRunGameTask(launch, CancellationToken.None);
		var context = CreateMicroTasksProviderContext(mocker);

		// Act + Assert
		Assert.That(task.Dependencies, Is.Empty);
		AssertSkyrimCheckException(() => task.MicroTasksProvider(context), missing, requiredVersion, detectedVersion);
		Assert.Multiple(() =>
		{
			mocker.GetMock<IModOrganizerService>().Verify(
				x => x.StartModOrganizer(It.IsAny<SkyrimRelativePath?>(), It.IsAny<string?>(),
					It.IsAny<IReadOnlyDictionary<string, string>?>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()),
				Times.Never);
			mocker.GetMock<IGameTimeTracker>().Verify(x => x.Track(It.IsAny<Task>()), Times.Never);
			mocker.GetMock<IFeedProvider>().Verify(
				x => x.GetSkyrimDownloadInfo(It.IsAny<CancellationToken>()), Times.Never);
		});
	}

	[TestCase(LauncherEdition.Standard)]
	[TestCase(LauncherEdition.Community)]
	public async Task RunGame_SkyrimFixedBetweenAttempts_RetryRunsTheLaunch(LauncherEdition edition)
	{
		// Arrange
		var requiredVersion = new Version(1, 5, 97, 0);
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		UseEdition(mocker, edition);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = @"C:\Skyrim" });
		mocker.GetMock<ISkyrimInstallationChecker>()
			.SetupSequence(x => x.CheckSkyrimInstallation(@"C:\Skyrim"))
			.Returns(new SkyrimInstallationCheckResult.Missing(requiredVersion))
			.Returns(SkyrimInstallationCheckResult.Installed.Instance);
		mocker.GetMock<IFeedProvider>().Setup(x => x.GetModpackFeedItems(CancellationToken.None)).ReturnsAsync([]);
		mocker.Use<IEnumerable<IGameEnvironmentProvider>>([]);
		var launchCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		mocker.GetMock<IModOrganizerService>()
			.Setup(x => x.StartModOrganizer(null, null, It.IsAny<IReadOnlyDictionary<string, string>?>(), false,
				CancellationToken.None))
			.Returns(launchCompletion.Task);
		var factory = mocker.GetMock<IMicroTasksFactory>();
		factory.Setup(x => x.CreateDelegateMicroTask(
				It.IsAny<Func<R3.ISubject<MicroTaskStep>, CancellationToken, ValueTask>>(), It.IsAny<MicroTaskDescription>()))
			.Returns<Func<R3.ISubject<MicroTaskStep>, CancellationToken, ValueTask>, MicroTaskDescription>(
				(func, description) => new DelegateMicroTask(description, func));
		var sut = mocker.CreateInstance<AppTaskProvider>();
		var task = await sut.CreateRunGameTask(new GameLaunch("Mod Organizer", null), CancellationToken.None);
		var context = CreateMicroTasksProviderContext(mocker);
		Assert.Throws<SkyrimNotInstalledException>(() => task.MicroTasksProvider(context));

		// Act
		var microTasks = task.MicroTasksProvider(context).ToArray();
		using var subject = new R3.Subject<MicroTaskStep>();
		var execution = microTasks.Single().Execute(subject, CancellationToken.None).AsTask();
		launchCompletion.SetResult();
		await TaskAssert.WithinTimeout(execution);

		// Assert
		mocker.GetMock<IModOrganizerService>().Verify(
			x => x.StartModOrganizer(null, null, It.IsAny<IReadOnlyDictionary<string, string>?>(), false,
				CancellationToken.None), Times.Once);
	}

	private static ModpackFeedItem CreateModpackFeedItem(string version) => new()
	{
		InitialVersion = NuGetVersion.Parse(version),
		Version = NuGetVersion.Parse(version),
		DownloadInfo = new DownloadInfo { S3Path = "modpack.7z" },
	};

	private static void UseEdition(AutoMocker mocker, LauncherEdition edition) =>
		OptionsStubs.Options(mocker, ProductTestSupport.CreateProduct(edition: edition));

	private static void SetupSkyrimInstalled(AutoMocker mocker) =>
		mocker.GetMock<ISkyrimInstallationChecker>()
			.Setup(x => x.CheckSkyrimInstallation(@"C:\Skyrim"))
			.Returns(SkyrimInstallationCheckResult.Installed.Instance);

	private static void SetupSkyrimDownloadInfo(AutoMocker mocker) =>
		mocker.GetMock<IFeedProvider>()
			.Setup(x => x.GetSkyrimDownloadInfo(CancellationToken.None))
			.ReturnsAsync(new DownloadInfo { S3Path = "skyrim.7z" });

	private static AppTask SetupSevenZipPrerequisite(AutoMocker mocker)
	{
		var sevenZip = new AppTask("InstallSevenZip", new AppTaskDescription.Custom("7-Zip"), _ => [], [], null);
		var prerequisites = mocker.GetMock<IPrerequisitesAppTaskProvider>();
		prerequisites.SetupGet(x => x.InstallVcRedistTasks).Returns([]);
		prerequisites.Setup(x => x.CreateInstallSevenZipTask(CancellationToken.None)).ReturnsAsync(sevenZip);
		return sevenZip;
	}

	private static void SetupSkyrimCheck(AutoMocker mocker, bool missing, Version requiredVersion,
		Version detectedVersion)
	{
		var checker = mocker.GetMock<ISkyrimInstallationChecker>();
		if (missing)
		{
			checker.Setup(x => x.CheckSkyrimInstallation(@"C:\Skyrim"))
				.Returns(new SkyrimInstallationCheckResult.Missing(requiredVersion));
		}
		else
		{
			checker.Setup(x => x.CheckSkyrimInstallation(@"C:\Skyrim"))
				.Returns(new SkyrimInstallationCheckResult.VersionMismatch(detectedVersion, requiredVersion));
		}
	}

	private static void AssertSkyrimCheckException(Func<IEnumerable<IAppMicroTask>> act, bool missing,
		Version requiredVersion, Version detectedVersion)
	{
		if (missing)
		{
			var exception = Assert.Throws<SkyrimNotInstalledException>(() => act())!;
			Assert.That(exception.RequiredVersion, Is.EqualTo(requiredVersion));
		}
		else
		{
			var exception = Assert.Throws<SkyrimVersionMismatchException>(() => act())!;
			Assert.Multiple(() =>
			{
				Assert.That(exception.DetectedVersion, Is.EqualTo(detectedVersion));
				Assert.That(exception.RequiredVersion, Is.EqualTo(requiredVersion));
			});
		}
	}

	private static IEnumerable<AppTask> Flatten(AppTask task) =>
		task.Dependencies.SelectMany(Flatten).Prepend(task);

	private static IReadOnlyList<ModComponentOption> GraphPackOptions(ModpackComponentsOffer offer) =>
		offer.Components.SingleOrDefault(x => x.Definition.Kind == InstallComponentKind.ModChoice)?.Options ?? [];

	private static ModComponentOption VoicesOption(ModpackComponentsOffer offer) =>
		offer.Components.Single(x => x.Definition.Id == "EnglishVoices").Options.Single();

	private static void SetupComponentFeed(AutoMocker mocker)
	{
		SetupDeclarations(mocker, "0.0.0");
		var feed = mocker.GetMock<IFeedProvider>();
		feed.Setup(x => x.GetPrerequisites(CancellationToken.None)).ReturnsAsync([]);
		feed.Setup(x => x.GetModFeedDatas(CancellationToken.None)).ReturnsAsync([]);
	}

	/// <summary>Appends <paramref name="mods"/> to the mods the feed lists.</summary>
	private static void AddMods(AutoMocker mocker, params ModFeedData[] mods)
	{
		var feed = mocker.GetMock<IFeedProvider>();
		var current = feed.Object.GetModFeedDatas(CancellationToken.None).AsTask().GetAwaiter().GetResult();
		feed.Setup(x => x.GetModFeedDatas(CancellationToken.None)).ReturnsAsync([.. current, .. mods]);
	}

	private static void SetupDeclarations(AutoMocker mocker, string voicesRange)
	{
		// Deliberately list graph first: runtime must follow Order, not JSON list order.
		mocker.GetMock<IFeedProvider>().Setup(x => x.GetInstallComponents(CancellationToken.None)).ReturnsAsync(
		[
			new InstallComponent
			{
				Id = "GraphPack", Kind = InstallComponentKind.ModChoice,
				// Offered in this order whatever the feed's mod order; names missing from the feed are skipped.
				Options =
				[
					new ModChoiceOption { ModName = "Lite", IsDefault = true, Description = new LocalizedText { ["ru"] = "4 GB" } },
					new ModChoiceOption { ModName = "Solo", Description = new LocalizedText { ["ru"] = "6 GB" } },
					new ModChoiceOption { ModName = "Full", Description = new LocalizedText { ["ru"] = "8 GB" } },
					new ModChoiceOption { ModName = "Old" }, new ModChoiceOption { ModName = "Discontinued" },
					new ModChoiceOption { ModName = "Updating" },
				],
				Title = new LocalizedText { ["ru"] = "Графпак" },
				Description = new LocalizedText { ["ru"] = "Установить графпак вместе со сборкой?" },
				SupportedModpackVersion = VersionRange.Parse("(3.1.9,)"), Order = 1,
			},
			new InstallComponent
			{
				Id = "EnglishVoices", Kind = InstallComponentKind.Mod, ModName = "Voices",
				DefaultChoice = ModComponentDefaultChoice.Nothing.Instance,
				Title = new LocalizedText { ["ru"] = "Английская озвучка" },
				Description = new LocalizedText { ["ru"] = "Установить английскую озвучку вместе со сборкой?" },
				SupportedModpackVersion = VersionRange.Parse(voicesRange), Order = 0,
			},
		]);
	}

	private static ModFeedData CreateGraphPack(string name, ModFeedItem item,
		bool isDiscontinued = false) => new()
	{
		Name = name,
		CategoryId = "graph-packs",
		LogoPath = $"{name}.jpg",
		DescriptionPath = new LocalizedText { ["ru"] = $"{name}.md" },
		IsDiscontinued = isDiscontinued,
		Items = [item],
	};

	private static ModFeedData CreateUnavailableGraphPack(string name = "Old", bool isDiscontinued = false) =>
		CreateGraphPack(name, new ModFeedItem
		{
			Version = NuGetVersion.Parse("1.0.0"),
			ArchiveDownloadInfo = new DownloadInfo { S3Path = "old.7z" },
			SupportedModpackVersion = VersionRange.Parse("[2.0.0, 3.0.0)"),
		}, isDiscontinued);

	private static async Task<(AppTaskProvider Sut, AppTask Task)> CreateRunGameSutAsync(AutoMocker mocker, GameLaunch launch)
	{
		mocker.Use<IEnumerable<IGameEnvironmentProvider>>([]);
		SetupSkyrimInstalled(mocker);
		mocker.GetMock<IFeedProvider>().Setup(x => x.GetModpackFeedItems(CancellationToken.None)).ReturnsAsync([]);
		var factory = mocker.GetMock<IMicroTasksFactory>();
		factory.Setup(x => x.CreateDelegateMicroTask(
				It.IsAny<Func<R3.ISubject<MicroTaskStep>, CancellationToken, ValueTask>>(), It.IsAny<MicroTaskDescription>()))
			.Returns<Func<R3.ISubject<MicroTaskStep>, CancellationToken, ValueTask>, MicroTaskDescription>(
				(func, description) => new DelegateMicroTask(description, func));
		var sut = mocker.CreateInstance<AppTaskProvider>();
		var task = await sut.CreateRunGameTask(launch, CancellationToken.None);
		return (sut, task);
	}

	private static MicroTasksProviderContext CreateMicroTasksProviderContext(AutoMocker mocker) =>
		new(mocker.GetMock<IMicroTasksFactory>().Object, mocker.GetMock<IServiceProvider>().Object);

	private static void SetupInstallPatchDependencies(AutoMocker mocker)
	{
		var prerequisites = mocker.GetMock<IPrerequisitesAppTaskProvider>();
		prerequisites.SetupGet(x => x.InstallVcRedistTasks).Returns([]);
		prerequisites.Setup(x => x.CreateInstallSevenZipTask(CancellationToken.None))
			.ReturnsAsync(new AppTask("InstallSevenZip", new AppTaskDescription.Custom("7-Zip"), _ => [], [], null));
		mocker.GetMock<IFeedProvider>().Setup(x => x.GetSkyrimDownloadInfo(CancellationToken.None))
			.ReturnsAsync(new DownloadInfo { S3Path = "skyrim.7z" });
	}

	/// <summary>A microtask that records <paramref name="name"/> and optionally throws, told apart by its name.</summary>
	private static IAppMicroTask Marker(string name, List<string>? executed = null, Action? onExecute = null) =>
		new DelegateMicroTask(new MicroTaskDescription.Custom(name), (_, _) =>
		{
			executed?.Add(name);
			onExecute?.Invoke();
			return ValueTask.CompletedTask;
		});

	/// <summary>Makes the feed list the English voices mod with one version supporting <paramref name="supportedModpackVersion"/>.</summary>
	private static void SetupEnglishVoicesMod(AutoMocker mocker, string supportedModpackVersion)
	{
		SetupDeclarations(mocker, supportedModpackVersion);
		var voicesMod = CreateEnglishVoicesMod(CreateEnglishVoicesItem("1.0.0", supportedModpackVersion));
		AddMods(mocker, voicesMod);
		mocker.GetMock<IInstallAppTaskProvider>()
			.Setup(x => x.CreateModInstallAppTask(voicesMod, voicesMod.Items[0].Version, CancellationToken.None))
			.ReturnsAsync(new AppTask("Install_Voices", new AppTaskDescription.Custom("Voices"), _ => [], [], null));
	}

	private static ModFeedData CreateEnglishVoicesMod(params ModFeedItem[] items) => new()
	{
		Name = "Voices",
		CategoryId = "mods",
		LogoPath = "voices.jpg",
		DescriptionPath = new LocalizedText { ["ru"] = "voices.md" },
		Items = items,
	};

	private static ModFeedItem CreateEnglishVoicesItem(string version, string supportedModpackVersion) => new()
	{
		Version = NuGetVersion.Parse(version),
		ArchiveDownloadInfo = new DownloadInfo { S3Path = $"voices-{version}.7z" },
		SupportedModpackVersion = VersionRange.Parse(supportedModpackVersion),
	};
}
