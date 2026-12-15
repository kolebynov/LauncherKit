using R3;
using LauncherKit.Desktop.Initialization;
using LauncherKit.Desktop.Interop;
using LauncherKit.Desktop.Services;
using LauncherKit.Core.AppTasks;
using LauncherKit.Core.AppTasks.MicroTasks;
using LauncherKit.Core.Models;
using LauncherKit.Infrastructure;

namespace LauncherKit.Desktop.Tests.Initialization;

[TestFixture]
public sealed class TaskbarProgressInitializerTests
{
	[Test]
	public async Task Initialize_TaskFailure_SetsErrorThenDisposeClearsState()
	{
		// Arrange
		using var events = new Subject<AppTaskQueue.Event>();
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.GetMock<IAppTaskQueue>().SetupGet(x => x.Events).Returns(events);
		var sink = mocker.GetMock<ITaskbarProgressSink>();
		sink.Setup(x => x.SetProgress(TaskbarProgressBarState.Error, 1000, 1000));
		sink.Setup(x => x.SetProgress(TaskbarProgressBarState.NoProgress, 0, 1000));
		var sut = mocker.CreateInstance<TaskbarProgressInitializer>();
		var task = new AppTask("failed", new AppTaskDescription.Custom("failed"), _ => [], [], null);

		// Act
		sut.Initialize();
		events.OnNext(new AppTaskQueue.Event.TaskFailed(task, new InvalidOperationException("failed")));
		sut.Dispose();

		// Assert
		sink.Verify(x => x.SetProgress(TaskbarProgressBarState.Error, 1000, 1000), Times.Once);
		sink.Verify(x => x.SetProgress(TaskbarProgressBarState.NoProgress, 0, 1000), Times.Once);
	}

	[Test]
	public void Initialize_OperationFollowsProgress_SwitchesToIndeterminateAndIgnoresEndedProgress()
	{
		// Arrange
		using var events = new Subject<AppTaskQueue.Event>();
		using var steps = new Subject<MicroTaskStep>();
		using var extraction = new OperationProgress(new MicroTaskDescription.ExtractArchive("mod.7z"));
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.GetMock<IAppTaskQueue>().SetupGet(x => x.Events).Returns(events);
		var states = new List<(TaskbarProgressBarState State, ulong Current)>();
		mocker.GetMock<ITaskbarProgressSink>()
			.Setup(x => x.SetProgress(It.IsAny<TaskbarProgressBarState>(), It.IsAny<ulong>(), 1000))
			.Callback<TaskbarProgressBarState, ulong, ulong>((state, current, _) => states.Add((state, current)));
		using var sut = mocker.CreateInstance<TaskbarProgressInitializer>();
		var task = new AppTask("install", new AppTaskDescription.Custom("install"), _ => [], [], null);
		sut.Initialize();
		events.OnNext(new AppTaskQueue.Event.MicroTaskStarted(task, mocker.GetMock<IAppMicroTask>().Object, steps));
		steps.OnNext(new MicroTaskStep.Progress(extraction));
		extraction.ReportProgress(0.5);

		// Act
		steps.OnNext(new MicroTaskStep.MicroOperation(MicroTaskDescription.Installing.Instance));
		extraction.ReportProgress(1);

		// Assert
		Assert.That(states, Is.EqualTo(new (TaskbarProgressBarState, ulong)[]
		{
			(TaskbarProgressBarState.Indeterminate, 0),
			(TaskbarProgressBarState.Indeterminate, 0),
			(TaskbarProgressBarState.Normal, 500),
			(TaskbarProgressBarState.Indeterminate, 0),
		}));
	}
}
