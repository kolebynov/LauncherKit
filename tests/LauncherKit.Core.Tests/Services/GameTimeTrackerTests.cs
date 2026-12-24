using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using R3;
using LauncherKit.Core.Services;
using LauncherKit.Core.Services.Abstractions;
using LauncherKit.TestSupport;

namespace LauncherKit.Core.Tests.Services;

[TestFixture]
public sealed class GameTimeTrackerTests
{
	private const string GameTimeTicksKey = "GameTimeTicks";
	private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

	[Test]
	public void Constructor_StoredTotal_ReplaysLoadedValueWithoutWriting()
	{
		// Arrange
		var stored = TimeSpan.FromMinutes(12) + TimeSpan.FromSeconds(3);
		var context = CreateTracker(Ticks(stored));

		// Act
		using var first = new ObservableRecorder<TimeSpan>(context.Tracker.GameTime);
		using var late = new ObservableRecorder<TimeSpan>(context.Tracker.GameTime);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(first.Values, Is.EqualTo(new[] { stored }));
			Assert.That(late.Values, Is.EqualTo(new[] { stored }));
			Assert.That(context.Writes, Is.Empty);
		});
	}

	[Test]
	public void Constructor_MissingValue_StartsWithZeroWithoutWriting()
	{
		// Arrange
		var context = CreateTracker();

		// Act
		using var recorder = new ObservableRecorder<TimeSpan>(context.Tracker.GameTime);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(recorder.Values, Is.EqualTo(new[] { TimeSpan.Zero }));
			Assert.That(context.Writes, Is.Empty);
		});
	}

	[TestCase("not-a-number")]
	[TestCase("-1")]
	[TestCase("")]
	public void Constructor_MalformedValue_LogsWarningTreatsAsZeroAndDoesNotOverwrite(string stored)
	{
		// Arrange
		var logger = new RecordingLogger<GameTimeTracker>();
		var context = CreateTracker(stored, logger);

		// Act
		using var recorder = new ObservableRecorder<TimeSpan>(context.Tracker.GameTime);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(recorder.Values, Is.EqualTo(new[] { TimeSpan.Zero }));
			Assert.That(context.Writes, Is.Empty);
			Assert.That(logger.Entries.Any(x => x.Level == LogLevel.Warning && x.Message.Contains("malformed", StringComparison.OrdinalIgnoreCase)),
				Is.True);
		});
	}

	[Test]
	public void Constructor_StorageReadFails_LogsWarningAndStartsWithZero()
	{
		// Arrange
		var logger = new RecordingLogger<GameTimeTracker>();
		var readError = new IOException("database locked");
		var context = CreateTracker(logger: logger, readError: readError);

		// Act
		using var recorder = new ObservableRecorder<TimeSpan>(context.Tracker.GameTime);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(recorder.Values, Is.EqualTo(new[] { TimeSpan.Zero }));
			Assert.That(context.Writes, Is.Empty);
			Assert.That(logger.Entries.Any(x => x.Level == LogLevel.Warning && ReferenceEquals(x.Exception, readError)), Is.True);
		});
	}

	[Test]
	public async Task Track_CompletedTask_SkipsTimingWithoutWriting()
	{
		// Arrange
		var context = CreateTracker();
		using var recorder = new ObservableRecorder<TimeSpan>(context.Tracker.GameTime);
		context.Time.Advance(TimeSpan.FromSeconds(30));

		// Act
		await context.Tracker.Track(Task.CompletedTask);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(context.Writes, Is.Empty);
			Assert.That(recorder.Values, Is.EqualTo(new[] { TimeSpan.Zero }));
		});
	}

	[Test]
	public async Task Track_CompletedFaultedTask_SkipsTimingAndPropagatesFailure()
	{
		// Arrange
		var context = CreateTracker();
		using var recorder = new ObservableRecorder<TimeSpan>(context.Tracker.GameTime);
		var failure = new InvalidOperationException("launch already failed");

		// Act
		// Assert
		Assert.That(async () => await context.Tracker.Track(Task.FromException(failure)),
			Throws.Exception.SameAs(failure));
		Assert.Multiple(() =>
		{
			Assert.That(context.Writes, Is.Empty);
			Assert.That(recorder.Values, Is.EqualTo(new[] { TimeSpan.Zero }));
		});
	}

	[Test]
	public async Task Track_LaunchSucceeds_SavesElapsedTimeAndPublishesUpdate()
	{
		// Arrange
		var context = CreateTracker();
		using var recorder = new ObservableRecorder<TimeSpan>(context.Tracker.GameTime);
		var launch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var tracked = context.Tracker.Track(launch.Task);
		context.Time.Advance(TimeSpan.FromSeconds(5));
		Assert.That(context.Writes, Is.Empty);

		// Act
		launch.TrySetResult();
		await TaskAssert.WithinTimeout(tracked);

		// Assert
		var expected = TimeSpan.FromSeconds(5);
		Assert.Multiple(() =>
		{
			Assert.That(context.Writes.ToArray(), Is.EqualTo(new[] { Ticks(expected) }));
			Assert.That(recorder.Values, Is.EqualTo(new[] { TimeSpan.Zero, expected }));
		});
		context.Time.Advance(TimeSpan.FromMinutes(2));
		Assert.Multiple(() =>
		{
			Assert.That(context.Writes.ToArray(), Is.EqualTo(new[] { Ticks(expected) }));
			Assert.That(recorder.Values, Is.EqualTo(new[] { TimeSpan.Zero, expected }));
		});
	}

	[Test]
	public async Task Track_CheckpointsEveryMinuteAndSavesRemainderAtCompletion()
	{
		// Arrange
		var context = CreateTracker();
		using var recorder = new ObservableRecorder<TimeSpan>(context.Tracker.GameTime);
		var launch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var tracked = context.Tracker.Track(launch.Task);
		var oneMinute = TimeSpan.FromMinutes(1);

		// Act
		context.Time.Advance(TimeSpan.FromSeconds(59));
		Assert.That(context.Writes, Is.Empty);
		context.Time.Advance(TimeSpan.FromSeconds(1));
		Assert.Multiple(() =>
		{
			Assert.That(context.Writes.ToArray(), Is.EqualTo(new[] { Ticks(oneMinute) }));
			Assert.That(recorder.Values, Is.EqualTo(new[] { TimeSpan.Zero, oneMinute }));
		});
		context.Time.Advance(TimeSpan.FromSeconds(30));
		launch.TrySetResult();
		await TaskAssert.WithinTimeout(tracked);

		// Assert
		var oneMinuteThirtySeconds = oneMinute + TimeSpan.FromSeconds(30);
		Assert.Multiple(() =>
		{
			Assert.That(context.Writes.ToArray(), Is.EqualTo(new[]
			{
				Ticks(oneMinute),
				Ticks(oneMinuteThirtySeconds),
			}));
			Assert.That(recorder.Values, Is.EqualTo(new[] { TimeSpan.Zero, oneMinute, oneMinuteThirtySeconds }));
		});
	}

	[Test]
	public async Task Track_LaunchFails_SavesElapsedTimeAndPropagatesFailure()
	{
		// Arrange
		var context = CreateTracker();
		using var recorder = new ObservableRecorder<TimeSpan>(context.Tracker.GameTime);
		var launch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var tracked = context.Tracker.Track(launch.Task);
		context.Time.Advance(TimeSpan.FromSeconds(12));
		var failure = new InvalidOperationException("launch failed");

		// Act
		launch.TrySetException(failure);

		// Assert
		Assert.That(async () => await TaskAssert.WithinTimeout(tracked), Throws.Exception.SameAs(failure));
		var expected = TimeSpan.FromSeconds(12);
		Assert.Multiple(() =>
		{
			Assert.That(context.Writes.ToArray(), Is.EqualTo(new[] { Ticks(expected) }));
			Assert.That(recorder.Values, Is.EqualTo(new[] { TimeSpan.Zero, expected }));
		});
	}

	[Test]
	public async Task Track_LaunchCancelled_SavesElapsedTimeAndPropagatesCancellation()
	{
		// Arrange
		var context = CreateTracker();
		using var recorder = new ObservableRecorder<TimeSpan>(context.Tracker.GameTime);
		var launch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		using var cancellation = new CancellationTokenSource();
		var tracked = context.Tracker.Track(launch.Task);
		context.Time.Advance(TimeSpan.FromSeconds(8));

		// Act
		cancellation.Cancel();
		launch.TrySetCanceled(cancellation.Token);

		// Assert
		Assert.That(async () => await TaskAssert.WithinTimeout(tracked), Throws.InstanceOf<OperationCanceledException>());
		var expected = TimeSpan.FromSeconds(8);
		Assert.Multiple(() =>
		{
			Assert.That(context.Writes.ToArray(), Is.EqualTo(new[] { Ticks(expected) }));
			Assert.That(recorder.Values, Is.EqualTo(new[] { TimeSpan.Zero, expected }));
		});
	}

	[Test]
	public async Task Track_FailedAttemptThenRetry_ExcludesPauseBetweenAttempts()
	{
		// Arrange
		var context = CreateTracker();
		using var recorder = new ObservableRecorder<TimeSpan>(context.Tracker.GameTime);
		var firstLaunch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var firstTracked = context.Tracker.Track(firstLaunch.Task);
		context.Time.Advance(TimeSpan.FromSeconds(10));
		var failure = new InvalidOperationException("launch failed");

		// Act
		firstLaunch.TrySetException(failure);
		Assert.That(async () => await TaskAssert.WithinTimeout(firstTracked), Throws.Exception.SameAs(failure));
		context.Time.Advance(TimeSpan.FromMinutes(5));
		var secondLaunch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var secondTracked = context.Tracker.Track(secondLaunch.Task);
		context.Time.Advance(TimeSpan.FromSeconds(20));
		secondLaunch.TrySetResult();
		await TaskAssert.WithinTimeout(secondTracked);

		// Assert
		var afterFirst = TimeSpan.FromSeconds(10);
		var afterSecond = TimeSpan.FromSeconds(30);
		Assert.Multiple(() =>
		{
			Assert.That(context.Writes.ToArray(), Is.EqualTo(new[] { Ticks(afterFirst), Ticks(afterSecond) }));
			Assert.That(recorder.Values, Is.EqualTo(new[] { TimeSpan.Zero, afterFirst, afterSecond }));
		});
	}

	[Test]
	public async Task ScopeDisposal_FlushesRemainingTimeWithoutWaitingAndIgnoresLateCompletion()
	{
		// Arrange
		var context = CreateTracker();
		using var recorder = new ObservableRecorder<TimeSpan>(context.Tracker.GameTime);
		var launch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var tracked = context.Tracker.Track(launch.Task);
		context.Time.Advance(TimeSpan.FromMinutes(1));
		context.Time.Advance(TimeSpan.FromSeconds(2));
		var oneMinute = TimeSpan.FromMinutes(1);
		var expected = oneMinute + TimeSpan.FromSeconds(2);

		// Act
		context.Tracker.Dispose();

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(launch.Task.IsCompleted, Is.False);
			Assert.That(tracked.IsCompleted, Is.False);
			Assert.That(context.Writes.ToArray(), Is.EqualTo(new[] { Ticks(oneMinute), Ticks(expected) }));
			Assert.That(recorder.Values, Is.EqualTo(new[] { TimeSpan.Zero, oneMinute, expected }));
		});
		context.Time.Advance(TimeSpan.FromMinutes(5));
		launch.TrySetResult();
		await TaskAssert.WithinTimeout(tracked);
		Assert.Multiple(() =>
		{
			Assert.That(context.Writes.ToArray(), Is.EqualTo(new[] { Ticks(oneMinute), Ticks(expected) }));
			Assert.That(recorder.Values, Is.EqualTo(new[] { TimeSpan.Zero, oneMinute, expected }));
		});
	}

	[Test]
	public async Task Track_AfterDisposal_DoesNotTimeOrWrite()
	{
		// Arrange
		var context = CreateTracker();
		using var recorder = new ObservableRecorder<TimeSpan>(context.Tracker.GameTime);
		context.Tracker.Dispose();
		var launch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

		// Act
		var tracked = context.Tracker.Track(launch.Task);
		context.Time.Advance(TimeSpan.FromMinutes(2));
		launch.TrySetResult();
		await TaskAssert.WithinTimeout(tracked);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(context.Writes, Is.Empty);
			Assert.That(recorder.Values, Is.EqualTo(new[] { TimeSpan.Zero }));
		});
	}

	[Test]
	public async Task StorageWriteFailure_RetainsUnsavedTimeForNextSave()
	{
		// Arrange
		var logger = new RecordingLogger<GameTimeTracker>();
		var context = CreateTracker(logger: logger);
		var firstFailureLogged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var failNextWrite = true;
		var writeFailure = new IOException("disk full");
		context.Storage.Setup(x => x.Set(GameTimeTicksKey, It.IsAny<string>()))
			.Callback<string, string>((_, value) =>
			{
				context.Writes.Enqueue(value);
				if (failNextWrite)
				{
					failNextWrite = false;
					firstFailureLogged.TrySetResult();
					throw writeFailure;
				}
			});
		using var recorder = new ObservableRecorder<TimeSpan>(context.Tracker.GameTime);
		var launch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var tracked = context.Tracker.Track(launch.Task);

		// Act
		context.Time.Advance(TimeSpan.FromMinutes(1));
		await TaskAssert.WithinTimeout(firstFailureLogged.Task);
		await TaskAssert.Eventually(() => logger.Entries.Any(x => ReferenceEquals(x.Exception, writeFailure)),
			"the storage failure was not logged");
		context.Time.Advance(TimeSpan.FromSeconds(30));
		launch.TrySetResult();
		await TaskAssert.WithinTimeout(tracked);

		// Assert
		var oneMinute = TimeSpan.FromMinutes(1);
		var oneMinuteThirtySeconds = TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(30);
		Assert.Multiple(() =>
		{
			Assert.That(context.Writes.ToArray(), Is.EqualTo(new[]
			{
				Ticks(oneMinute),
				Ticks(oneMinuteThirtySeconds),
			}));
			Assert.That(recorder.Values, Is.EqualTo(new[] { TimeSpan.Zero, oneMinuteThirtySeconds }));
		});
	}

	[Test]
	public async Task TwoSessions_AccumulateCumulativeTotal()
	{
		// Arrange
		var initial = TimeSpan.FromMinutes(1);
		var context = CreateTracker(Ticks(initial));
		using var recorder = new ObservableRecorder<TimeSpan>(context.Tracker.GameTime);
		var firstLaunch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var firstTracked = context.Tracker.Track(firstLaunch.Task);
		context.Time.Advance(TimeSpan.FromSeconds(10));
		firstLaunch.TrySetResult();
		await TaskAssert.WithinTimeout(firstTracked);
		var afterFirst = initial + TimeSpan.FromSeconds(10);
		context.Time.Advance(TimeSpan.FromSeconds(1));
		var secondLaunch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var secondTracked = context.Tracker.Track(secondLaunch.Task);

		// Act
		context.Time.Advance(TimeSpan.FromSeconds(20));
		secondLaunch.TrySetResult();
		await TaskAssert.WithinTimeout(secondTracked);

		// Assert
		var afterSecond = initial + TimeSpan.FromSeconds(30);
		Assert.Multiple(() =>
		{
			Assert.That(context.Writes.ToArray(), Is.EqualTo(new[] { Ticks(afterFirst), Ticks(afterSecond) }));
			Assert.That(recorder.Values, Is.EqualTo(new[] { initial, afterFirst, afterSecond }));
		});
	}

	[Test]
	public async Task MalformedStoredValue_NextOrdinarySave_ReplacesItWithValidTotal()
	{
		// Arrange
		var logger = new RecordingLogger<GameTimeTracker>();
		var context = CreateTracker("broken", logger);
		using var recorder = new ObservableRecorder<TimeSpan>(context.Tracker.GameTime);
		var launch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var tracked = context.Tracker.Track(launch.Task);

		// Act
		context.Time.Advance(TimeSpan.FromSeconds(3));
		launch.TrySetResult();
		await TaskAssert.WithinTimeout(tracked);

		// Assert
		var expected = TimeSpan.FromSeconds(3);
		Assert.Multiple(() =>
		{
			Assert.That(context.Writes.ToArray(), Is.EqualTo(new[] { Ticks(expected) }));
			Assert.That(recorder.Values, Is.EqualTo(new[] { TimeSpan.Zero, expected }));
			Assert.That(logger.Entries.Count(x => x.Level == LogLevel.Warning), Is.EqualTo(1));
		});
	}

	[Test]
	public async Task StoredTotalNearMaximum_SaturatesAndPublishesOnce()
	{
		// Arrange
		var storedTicks = long.MaxValue - 1;
		var context = CreateTracker(storedTicks.ToString(CultureInfo.InvariantCulture));
		using var recorder = new ObservableRecorder<TimeSpan>(context.Tracker.GameTime);
		var launch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var tracked = context.Tracker.Track(launch.Task);

		// Act
		context.Time.Advance(TimeSpan.FromMinutes(1));
		context.Time.Advance(TimeSpan.FromSeconds(10));
		launch.TrySetResult();
		await TaskAssert.WithinTimeout(tracked);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(context.Writes.ToArray(), Is.EqualTo(new[] { long.MaxValue.ToString(CultureInfo.InvariantCulture) }));
			Assert.That(recorder.Values, Is.EqualTo(new[] { TimeSpan.FromTicks(storedTicks), TimeSpan.MaxValue }));
		});
	}

	private static string Ticks(TimeSpan value) => value.Ticks.ToString(CultureInfo.InvariantCulture);

	private static TrackerContext CreateTracker(string? stored = null, ILogger<GameTimeTracker>? logger = null, Exception? readError = null)
	{
		var mocker = new AutoMocker(MockBehavior.Strict);
		var time = new FakeTimeProvider(Start);
		mocker.Use<TimeProvider>(time);
		mocker.Use<ILogger<GameTimeTracker>>(logger ?? NullLogger<GameTimeTracker>.Instance);
		var storage = mocker.GetMock<IGlobalKeyValueStorage>();
		if (readError is not null)
		{
			storage.Setup(x => x.Get(GameTimeTicksKey)).Throws(readError);
		}
		else
		{
			storage.Setup(x => x.Get(GameTimeTicksKey)).Returns(stored);
		}

		var writes = new ConcurrentQueue<string>();
		storage.Setup(x => x.Set(GameTimeTicksKey, It.IsAny<string>()))
			.Callback<string, string>((_, value) => writes.Enqueue(value));
		var tracker = mocker.CreateInstance<GameTimeTracker>();
		return new TrackerContext(mocker, time, storage, tracker, writes);
	}

	private sealed record TrackerContext(AutoMocker Mocker, FakeTimeProvider Time, Mock<IGlobalKeyValueStorage> Storage,
		GameTimeTracker Tracker, ConcurrentQueue<string> Writes);

	private sealed class RecordingLogger<T> : ILogger<T>
	{
		public ConcurrentQueue<LogEntry> Entries { get; } = new();

		public IDisposable? BeginScope<TState>(TState state)
			where TState : notnull => null;

		public bool IsEnabled(LogLevel logLevel) => true;

		public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
			Func<TState, Exception?, string> formatter) =>
			Entries.Enqueue(new LogEntry(logLevel, formatter(state, exception), exception));
	}

	private sealed record LogEntry(LogLevel Level, string Message, Exception? Exception);
}
