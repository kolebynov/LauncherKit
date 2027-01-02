using Microsoft.Extensions.Logging.Abstractions;
using R3;
using LauncherKit.Core.AppTasks;
using LauncherKit.Core.AppTasks.CompleteVerifiers;
using LauncherKit.Core.AppTasks.MicroTasks;
using LauncherKit.Infrastructure;
using LauncherKit.TestSupport;

namespace LauncherKit.Core.Tests.AppTasks;

[TestFixture]
public sealed class AppTaskQueueTests
{
	[Test]
	public async Task EnqueueAndWaitForCompletion_TaskWithDependency_RunsDependencyBeforeTask()
	{
		// Arrange
		var executionOrder = new List<string>();
		var dependency = CreateTask("dependency", executionOrder);
		var root = CreateTask("root", executionOrder, [dependency]);
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.Use<Microsoft.Extensions.Logging.ILogger<AppTaskQueue>>(NullLogger<AppTaskQueue>.Instance);
		mocker.Use(TimeProvider.System);
		var microTasksFactory = mocker.GetMock<IMicroTasksFactory>().Object;
		ServiceScopeFactoryStub.ScopeFactoryFor(mocker, microTasksFactory);
		using var sut = mocker.CreateInstance<AppTaskQueue>();

		// Act
		await TaskAssert.WithinTimeout(sut.EnqueueAndWaitForCompletion(root, CancellationToken.None));

		// Assert
		Assert.That(executionOrder, Is.EqualTo(new[] { "dependency", "root" }));
	}

	[Test]
	public async Task EnqueueAndWaitForCompletion_SeveralDependencies_RunsThemDepthFirstInListedOrder()
	{
		// Arrange
		var executionOrder = new List<string>();
		var shared = CreateTask("shared", executionOrder);
		var first = CreateTask("first", executionOrder);
		var second = CreateTask("second", executionOrder, [CreateTask("deep", executionOrder, [shared]), shared]);
		var root = CreateTask("root", executionOrder, [first, second, shared]);
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.Use<Microsoft.Extensions.Logging.ILogger<AppTaskQueue>>(NullLogger<AppTaskQueue>.Instance);
		mocker.Use(TimeProvider.System);
		var microTasksFactory = mocker.GetMock<IMicroTasksFactory>().Object;
		ServiceScopeFactoryStub.ScopeFactoryFor(mocker, microTasksFactory);
		using var sut = mocker.CreateInstance<AppTaskQueue>();

		// Act
		await TaskAssert.WithinTimeout(sut.EnqueueAndWaitForCompletion(root, CancellationToken.None));

		// Assert
		Assert.That(executionOrder, Is.EqualTo(new[] { "first", "shared", "deep", "second", "root" }));
	}

	[Test]
	public async Task CancelAppTask_QueuedTask_RemovesDependentsAndDependenciesNoLongerNeeded()
	{
		// Arrange
		var executionOrder = new List<string>();
		var gate = new TaskCompletionSource();
		var blocker = new AppTask("blocker", new AppTaskDescription.Custom("blocker"), _ => [], [], null)
		{
			OnComplete = async _ =>
			{
				await gate.Task;
				executionOrder.Add("blocker");
			},
		};
		var sevenZip = CreateTask("sevenZip", executionOrder);
		var skyrim = CreateTask("skyrim", executionOrder, [sevenZip]);
		var select = CreateTask("select", executionOrder);
		var install = CreateTask("install", executionOrder, [select, skyrim]);
		var mod = CreateTask("mod", executionOrder, [sevenZip]);
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.Use<Microsoft.Extensions.Logging.ILogger<AppTaskQueue>>(NullLogger<AppTaskQueue>.Instance);
		mocker.Use(TimeProvider.System);
		var microTasksFactory = mocker.GetMock<IMicroTasksFactory>().Object;
		ServiceScopeFactoryStub.ScopeFactoryFor(mocker, microTasksFactory);
		using var sut = mocker.CreateInstance<AppTaskQueue>();
		await sut.Enqueue(blocker, CancellationToken.None);
		await sut.Enqueue(install, CancellationToken.None);
		var modCompletion = (await sut.Enqueue(mod, CancellationToken.None)) switch
		{
			AppTaskEnqueueResult.NotEnqueued => Task.CompletedTask,
			AppTaskEnqueueResult.Enqueued(var t) => t,
		};

		// Act
		await sut.CancelAppTask("select", CancellationToken.None);
		gate.SetResult();
		await TaskAssert.WithinTimeout(modCompletion);

		// Assert
		Assert.That(executionOrder, Is.EqualTo(new[] { "blocker", "sevenZip", "mod" }));
	}

	[Test]
	public async Task EnqueueAndWaitForCompletion_TaskBecomesUnneeded_HidesItAtOnceButCompletesItAfterItsDependencies()
	{
		// Arrange
		var executionOrder = new List<string>();
		var removedTasks = new List<string>();
		var optionalRemoved = new TaskCompletionSource();
		var gate = new TaskCompletionSource();
		var isDecided = false;
		var select = new AppTask("select", new AppTaskDescription.Custom("select"), _ => [], [], null)
		{
			OnComplete = _ =>
			{
				isDecided = true;
				executionOrder.Add("select");
				return ValueTask.CompletedTask;
			},
		};
		var install = new AppTask("install", new AppTaskDescription.Custom("install"), _ => [], [select], null)
		{
			OnComplete = async _ =>
			{
				await gate.Task;
				executionOrder.Add("install");
			},
		};
		var optional = CreateTask("optional", executionOrder, [install], () => isDecided);
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.Use<Microsoft.Extensions.Logging.ILogger<AppTaskQueue>>(NullLogger<AppTaskQueue>.Instance);
		mocker.Use(TimeProvider.System);
		var microTasksFactory = mocker.GetMock<IMicroTasksFactory>().Object;
		ServiceScopeFactoryStub.ScopeFactoryFor(mocker, microTasksFactory);
		using var sut = mocker.CreateInstance<AppTaskQueue>();
		using var subscription = SubscribeToRemovedTasks(sut, removedTasks, optionalRemoved);

		// Act
		var optionalCompletion = sut.EnqueueAndWaitForCompletion(optional, CancellationToken.None);
		await TaskAssert.WithinTimeout(optionalRemoved.Task);
		var isCompletedBeforeDependencies = optionalCompletion.IsCompleted;
		gate.SetResult();
		await TaskAssert.WithinTimeout(optionalCompletion);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(isCompletedBeforeDependencies, Is.False);
			Assert.That(removedTasks, Is.EqualTo(new[] { "optional" }));
			Assert.That(executionOrder, Is.EqualTo(new[] { "select", "install" }));
		});
	}

	[Test]
	public async Task CancelAppTask_DependencyOfUnneededTask_RemovesTasksDependingOnUnneededTask()
	{
		// Arrange
		var executionOrder = new List<string>();
		var removedTasks = new List<string>();
		var optionalRemoved = new TaskCompletionSource();
		var blockerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var gate = new TaskCompletionSource();
		var isDecided = false;
		var select = new AppTask("select", new AppTaskDescription.Custom("select"), _ => [], [], null)
		{
			OnComplete = _ =>
			{
				isDecided = true;
				executionOrder.Add("select");
				return ValueTask.CompletedTask;
			},
		};
		var blocker = new AppTask("blocker", new AppTaskDescription.Custom("blocker"), _ => [], [], null)
		{
			OnComplete = async _ =>
			{
				blockerStarted.SetResult();
				await gate.Task;
				executionOrder.Add("blocker");
			},
		};
		var voices = CreateTask("voices", executionOrder);
		var optional = CreateTask("optional", executionOrder, [select, blocker, voices], () => isDecided);
		var game = CreateTask("game", executionOrder, [optional]);
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.Use<Microsoft.Extensions.Logging.ILogger<AppTaskQueue>>(NullLogger<AppTaskQueue>.Instance);
		mocker.Use(TimeProvider.System);
		var microTasksFactory = mocker.GetMock<IMicroTasksFactory>().Object;
		ServiceScopeFactoryStub.ScopeFactoryFor(mocker, microTasksFactory);
		using var sut = mocker.CreateInstance<AppTaskQueue>();
		using var subscription = SubscribeToRemovedTasks(sut, removedTasks, optionalRemoved);
		await sut.Enqueue(game, CancellationToken.None);
		await TaskAssert.WithinTimeout(optionalRemoved.Task);
		await TaskAssert.WithinTimeout(blockerStarted.Task);

		// Act
		await sut.CancelAppTask("voices", CancellationToken.None);
		var lastCompletion = sut.EnqueueAndWaitForCompletion(CreateTask("last", executionOrder), CancellationToken.None);
		gate.SetResult();
		await TaskAssert.WithinTimeout(lastCompletion);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(removedTasks, Is.EqualTo(new[] { "optional", "voices", "game" }));
			Assert.That(executionOrder, Is.EqualTo(new[] { "select", "blocker", "last" }));
		});
	}

	[Test]
	public async Task CancelAppTask_SkippedTask_DoesNothingAndLeavesPrerequisitesAndDependentsQueued()
	{
		// Arrange
		var executionOrder = new List<string>();
		var removedTasks = new List<string>();
		var optionalRemoved = new TaskCompletionSource();
		var gate = new TaskCompletionSource();
		var isDecided = false;
		var select = new AppTask("select", new AppTaskDescription.Custom("select"), _ => [], [], null)
		{
			OnComplete = _ =>
			{
				isDecided = true;
				executionOrder.Add("select");
				return ValueTask.CompletedTask;
			},
		};
		var blocker = new AppTask("blocker", new AppTaskDescription.Custom("blocker"), _ => [], [], null)
		{
			OnComplete = async _ =>
			{
				await gate.Task;
				executionOrder.Add("blocker");
			},
		};
		var voices = CreateTask("voices", executionOrder);
		var optional = CreateTask("optional", executionOrder, [select, blocker, voices], () => isDecided);
		var game = CreateTask("game", executionOrder, [optional]);
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.Use<Microsoft.Extensions.Logging.ILogger<AppTaskQueue>>(NullLogger<AppTaskQueue>.Instance);
		mocker.Use(TimeProvider.System);
		var microTasksFactory = mocker.GetMock<IMicroTasksFactory>().Object;
		ServiceScopeFactoryStub.ScopeFactoryFor(mocker, microTasksFactory);
		using var sut = mocker.CreateInstance<AppTaskQueue>();
		using var subscription = SubscribeToRemovedTasks(sut, removedTasks, optionalRemoved);
		var gameCompletion = sut.EnqueueAndWaitForCompletion(game, CancellationToken.None);
		await TaskAssert.WithinTimeout(optionalRemoved.Task);

		// Act
		await sut.CancelAppTask("optional", CancellationToken.None);
		gate.SetResult();
		await TaskAssert.WithinTimeout(gameCompletion);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(removedTasks, Is.EqualTo(new[] { "optional" }));
			Assert.That(executionOrder, Is.EqualTo(new[] { "select", "blocker", "voices", "game" }));
		});
	}

	[Test]
	public async Task CancelAppTask_CompletedTask_DoesNothingAndLeavesWaitingDependentsQueued()
	{
		// Arrange
		var executionOrder = new List<string>();
		var blockerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var prerequisite = CreateTask("prerequisite", executionOrder);
		var blocker = new AppTask("blocker", new AppTaskDescription.Custom("blocker"), _ => [], [], null)
		{
			OnComplete = async _ =>
			{
				await gate.Task;
				executionOrder.Add("blocker");
			},
		};
		var dependent = CreateTask("dependent", executionOrder, [prerequisite, blocker]);
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.Use<Microsoft.Extensions.Logging.ILogger<AppTaskQueue>>(NullLogger<AppTaskQueue>.Instance);
		mocker.Use(TimeProvider.System);
		var microTasksFactory = mocker.GetMock<IMicroTasksFactory>().Object;
		ServiceScopeFactoryStub.ScopeFactoryFor(mocker, microTasksFactory);
		using var sut = mocker.CreateInstance<AppTaskQueue>();
		using var subscription = sut.Events.Subscribe(evt =>
		{
			if (evt is AppTaskQueue.Event.TaskStarted(var task) && task.Id == "blocker")
			{
				blockerStarted.TrySetResult();
			}
		});

		// Act
		var dependentCompletion = sut.EnqueueAndWaitForCompletion(dependent, CancellationToken.None);
		await TaskAssert.WithinTimeout(blockerStarted.Task);
		await TaskAssert.WithinTimeout(sut.CancelAppTask("prerequisite", CancellationToken.None));
		gate.SetResult();
		await TaskAssert.WithinTimeout(dependentCompletion);

		// Assert
		Assert.That(executionOrder, Is.EqualTo(new[] { "prerequisite", "blocker", "dependent" }));
	}

	[Test]
	public async Task TaskCount_TasksCompleteOrBecomeUnneeded_NotifiesVisibleTaskCountUntilQueueIsEmpty()
	{
		// Arrange
		var executionOrder = new List<string>();
		var isDecided = false;
		var select = new AppTask("select", new AppTaskDescription.Custom("select"), _ => [], [], null)
		{
			OnComplete = _ =>
			{
				isDecided = true;
				return ValueTask.CompletedTask;
			},
		};
		var install = CreateTask("install", executionOrder, [select]);
		var optional = CreateTask("optional", executionOrder, [install], () => isDecided);
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.Use<Microsoft.Extensions.Logging.ILogger<AppTaskQueue>>(NullLogger<AppTaskQueue>.Instance);
		mocker.Use(TimeProvider.System);
		var microTasksFactory = mocker.GetMock<IMicroTasksFactory>().Object;
		ServiceScopeFactoryStub.ScopeFactoryFor(mocker, microTasksFactory);
		using var sut = mocker.CreateInstance<AppTaskQueue>();
		var taskCounts = new List<int>();
		sut.PropertyChanged += (_, args) =>
		{
			if (args.PropertyName == nameof(AppTaskQueue.TaskCount))
			{
				taskCounts.Add(sut.TaskCount);
			}
		};

		// Act
		await TaskAssert.WithinTimeout(sut.EnqueueAndWaitForCompletion(optional, CancellationToken.None));

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(taskCounts, Is.EqualTo(new[] { 3, 1, 0 }));
			Assert.That(sut.TaskCount, Is.Zero);
		});
	}

	[Test]
	public async Task EnqueueAndWaitForCompletion_StepObservableSubscribedAfterMicroTaskEnds_CompletesSubscriberWithoutError()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.Use<Microsoft.Extensions.Logging.ILogger<AppTaskQueue>>(NullLogger<AppTaskQueue>.Instance);
		mocker.Use(TimeProvider.System);
		var microTasksFactory = mocker.GetMock<IMicroTasksFactory>().Object;
		ServiceScopeFactoryStub.ScopeFactoryFor(mocker, microTasksFactory);
		var microTask = mocker.GetMock<IAppMicroTask>();
		microTask.SetupGet(x => x.Description).Returns(MicroTaskDescription.Preparing.Instance);
		microTask.Setup(x => x.Execute(It.IsAny<ISubject<MicroTaskStep>>(), It.IsAny<CancellationToken>()))
			.Returns(ValueTask.CompletedTask);
		var task = new AppTask("task", new AppTaskDescription.Custom("task"), _ => [microTask.Object], [], null);
		using var sut = mocker.CreateInstance<AppTaskQueue>();
		Observable<MicroTaskStep>? stepObservable = null;
		using var subscription = sut.Events.Subscribe(evt =>
		{
			if (evt is AppTaskQueue.Event.MicroTaskStarted(_, _, var steps))
			{
				stepObservable = steps;
			}
		});
		await TaskAssert.WithinTimeout(sut.EnqueueAndWaitForCompletion(task, CancellationToken.None));

		// Act
		using var recorder = new ObservableRecorder<MicroTaskStep>(stepObservable!);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(recorder.IsCompleted, Is.True);
			Assert.That(recorder.Error, Is.Null);
		});
	}

	[Test]
	public async Task EnqueueAndWaitForCompletion_CompleteDependency_SkipsDependencyAndRunsDependent()
	{
		// Arrange
		var executionOrder = new List<string>();
		var dependencyRan = false;
		var dependency = new AppTask("dependency", new AppTaskDescription.Custom("dependency"), _ =>
		{
			dependencyRan = true;
			return [];
		}, [], new DelegateCompleteVerifier(_ => ValueTask.FromResult(true)));
		var root = CreateTask("root", executionOrder, [dependency]);
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.Use<Microsoft.Extensions.Logging.ILogger<AppTaskQueue>>(NullLogger<AppTaskQueue>.Instance);
		mocker.Use(TimeProvider.System);
		var microTasksFactory = mocker.GetMock<IMicroTasksFactory>().Object;
		ServiceScopeFactoryStub.ScopeFactoryFor(mocker, microTasksFactory);
		using var sut = mocker.CreateInstance<AppTaskQueue>();

		// Act
		await TaskAssert.WithinTimeout(sut.EnqueueAndWaitForCompletion(root, CancellationToken.None));

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(dependencyRan, Is.False);
			Assert.That(executionOrder, Is.EqualTo(new[] { "root" }));
		});
	}

	[Test]
	public async Task Resume_AfterTaskFails_RerunsOnlyFailedTaskNotCompletedDependencies()
	{
		// Arrange
		var dependencyCompletions = 0;
		var dependency = new AppTask("dependency", new AppTaskDescription.Custom("dependency"), _ => [], [], null)
		{
			OnComplete = _ =>
			{
				dependencyCompletions++;
				return ValueTask.CompletedTask;
			},
		};
		var rootAttempts = 0;
		var root = new AppTask("root", new AppTaskDescription.Custom("root"), _ =>
		{
			rootAttempts++;
			if (rootAttempts == 1)
			{
				throw new InvalidOperationException("first attempt fails");
			}

			return [];
		}, [dependency], null);
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.Use<Microsoft.Extensions.Logging.ILogger<AppTaskQueue>>(NullLogger<AppTaskQueue>.Instance);
		mocker.Use(TimeProvider.System);
		var microTasksFactory = mocker.GetMock<IMicroTasksFactory>().Object;
		ServiceScopeFactoryStub.ScopeFactoryFor(mocker, microTasksFactory);
		using var sut = mocker.CreateInstance<AppTaskQueue>();
		var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		using var subscription = sut.Events.Subscribe(evt =>
		{
			if (evt is AppTaskQueue.Event.TaskFailed(var task, _) && task == root)
			{
				failed.TrySetResult();
			}
		});

		// Act
		var enqueueResult = await sut.Enqueue(root, CancellationToken.None);
		await TaskAssert.WithinTimeout(failed.Task);
		sut.Resume();
		var completionTask = enqueueResult switch
		{
			AppTaskEnqueueResult.Enqueued(var task) => task,
			AppTaskEnqueueResult.NotEnqueued => throw new AssertionException("Expected the task to be enqueued"),
		};
		await TaskAssert.WithinTimeout(completionTask);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(dependencyCompletions, Is.EqualTo(1));
			Assert.That(rootAttempts, Is.EqualTo(2));
		});
	}

	private static IDisposable SubscribeToRemovedTasks(AppTaskQueue sut, List<string> removedTasks,
		TaskCompletionSource firstRemoved) =>
		sut.Events.Subscribe(evt =>
		{
			if (evt is AppTaskQueue.Event.TaskRemoved(var task, _))
			{
				removedTasks.Add(task.Id);
				firstRemoved.TrySetResult();
			}
		});

	private static AppTask CreateTask(string id, List<string> executionOrder, IReadOnlyList<AppTask>? dependencies = null,
		Func<bool>? isUnneeded = null) =>
		new(id, new AppTaskDescription.Custom(id), _ => [], dependencies ?? [], null)
		{
			IsUnneeded = isUnneeded,
			OnComplete = _ =>
			{
				executionOrder.Add(id);
				return ValueTask.CompletedTask;
			},
		};
}
