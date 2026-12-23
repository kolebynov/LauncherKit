using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using R3;
using LauncherKit.Core.Models;
using LauncherKit.Core.Services;
using LauncherKit.Core.Services.Abstractions;
using LauncherKit.TestSupport;

namespace LauncherKit.Core.Tests.Services;

[TestFixture]
public sealed class GameTimeTrackerTests
{
	private const string GameTimeTicksKey = "GameTimeTicks";
	private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
	private static readonly ProcessIdentity RootIdentity = new(1234, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
	private static readonly TimeSpan DiscoveryInterval = TimeSpan.FromSeconds(1);
	private static readonly SkyrimRelativePath LoaderPath = new("skse64_loader.exe");

	[Test]
	public void Constructor_StoredTotal_ReplaysLoadedValueWithoutWriting()
	{
		// Arrange
		var stored = TimeSpan.FromMinutes(12) + TimeSpan.FromSeconds(3);
		var context = CreateTracker(stored.Ticks.ToString(CultureInfo.InvariantCulture));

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
	public async Task SessionExit_SavesElapsedTimeAndPublishesUpdate()
	{
		// Arrange
		var context = CreateTracker();
		var harness = new GameHarness(context.Mocker);
		var control = harness.NextSession();
		context.Probe.Setup(x => x.FindGame(It.IsAny<ProcessIdentity>(), LoaderPath))
			.Returns(harness.Mock.Object);
		using var recorder = new ObservableRecorder<TimeSpan>(context.Tracker.GameTime);
		using var attempt = context.Tracker.StartAttempt(LoaderPath, CancellationToken.None);
		attempt.ProcessStarted(RootIdentity);
		await TaskAssert.WithinTimeout(control.WaitStarted.Task);

		// Act
		context.Time.Advance(TimeSpan.FromSeconds(5));
		control.Exit.TrySetResult();

		// Assert
		var expected = TimeSpan.FromSeconds(5);
		await TaskAssert.Eventually(() => context.Writes.Count == 1 && recorder.Values.Count == 2 && harness.DisposeCount == 1,
			"the session exit was not saved");
		Assert.Multiple(() =>
		{
			Assert.That(context.Writes.ToArray(), Is.EqualTo(new[] { expected.Ticks.ToString(CultureInfo.InvariantCulture) }));
			Assert.That(recorder.Values, Is.EqualTo(new[] { TimeSpan.Zero, expected }));
			context.Probe.Verify(x => x.FindGame(RootIdentity, LoaderPath), Times.Once);
		});
	}

	[Test]
	public async Task SessionCheckpointsAndExit_SaveExactElapsedTimeOnceEach()
	{
		// Arrange
		var context = CreateTracker();
		var harness = new GameHarness(context.Mocker);
		var control = harness.NextSession();
		context.Probe.Setup(x => x.FindGame(It.IsAny<ProcessIdentity>(), LoaderPath))
			.Returns(harness.Mock.Object);
		using var recorder = new ObservableRecorder<TimeSpan>(context.Tracker.GameTime);
		using var attempt = context.Tracker.StartAttempt(LoaderPath, CancellationToken.None);
		attempt.ProcessStarted(RootIdentity);
		await TaskAssert.WithinTimeout(control.WaitStarted.Task);

		// Act
		context.Time.Advance(TimeSpan.FromMinutes(1));
		var oneMinute = TimeSpan.FromMinutes(1);
		await TaskAssert.Eventually(() => context.Writes.Count == 1 && recorder.Values.Count == 2,
			"the one-minute checkpoint was not saved");
		context.Time.Advance(TimeSpan.FromSeconds(30));
		control.Exit.TrySetResult();

		// Assert
		var oneMinuteThirtySeconds = TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(30);
		await TaskAssert.Eventually(() => context.Writes.Count == 2 && recorder.Values.Count == 3,
			"the final remainder was not saved");
		Assert.Multiple(() =>
		{
			Assert.That(context.Writes.ToArray(), Is.EqualTo(new[]
			{
				oneMinute.Ticks.ToString(CultureInfo.InvariantCulture),
				oneMinuteThirtySeconds.Ticks.ToString(CultureInfo.InvariantCulture),
			}));
			Assert.That(recorder.Values, Is.EqualTo(new[] { TimeSpan.Zero, oneMinute, oneMinuteThirtySeconds }));
		});
	}

	[Test]
	public async Task Discovery_PollsWhileRootPending_ThenClaimsGame()
	{
		// Arrange
		var context = CreateTracker();
		var harness = new GameHarness(context.Mocker);
		var control = harness.NextSession();
		var calls = 0;
		context.Probe.Setup(x => x.FindGame(It.IsAny<ProcessIdentity>(), LoaderPath))
			.Returns<ProcessIdentity, SkyrimRelativePath>((_, _) =>
				Interlocked.Increment(ref calls) == 1 ? null : harness.Mock.Object);
		using var attempt = context.Tracker.StartAttempt(LoaderPath, CancellationToken.None);
		attempt.ProcessStarted(RootIdentity);

		// Act
		await WaitForProbeCallsAsync(context.Time, () => Volatile.Read(ref calls), 2);
		await TaskAssert.WithinTimeout(control.WaitStarted.Task);
		context.Time.Advance(TimeSpan.FromSeconds(4));
		control.Exit.TrySetResult();

		// Assert
		var expected = TimeSpan.FromSeconds(4);
		await TaskAssert.Eventually(() => context.Writes.Count == 1, "the game was not saved after polling");
		Assert.Multiple(() =>
		{
			Assert.That(context.Writes.ToArray(), Is.EqualTo(new[] { expected.Ticks.ToString(CultureInfo.InvariantCulture) }));
			context.Probe.Verify(x => x.FindGame(RootIdentity, LoaderPath), Times.Exactly(2));
		});
	}

	[Test]
	public async Task AttemptCompletedWhileProbeInFlight_RejectsResultAndDisposesGame()
	{
		// Arrange
		var context = CreateTracker();
		var game = context.Mocker.GetMock<ISkyrimGameProcess>();
		var gameDisposed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		game.Setup(x => x.Dispose()).Callback(() => gameDisposed.TrySetResult());
		var probeEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		using var releaseProbe = new ManualResetEventSlim();
		context.Probe.Setup(x => x.FindGame(RootIdentity, LoaderPath))
			.Returns<ProcessIdentity, SkyrimRelativePath>((_, _) =>
			{
				probeEntered.TrySetResult();
				if (!releaseProbe.Wait(TimeSpan.FromSeconds(5)))
				{
					throw new TimeoutException("the probe result was not released");
				}

				return game.Object;
			});
		var attempt = context.Tracker.StartAttempt(LoaderPath, CancellationToken.None);
		try
		{
			attempt.ProcessStarted(RootIdentity);
			await TaskAssert.WithinTimeout(probeEntered.Task);

			// Act
			attempt.Dispose();
			releaseProbe.Set();

			// Assert
			await TaskAssert.WithinTimeout(gameDisposed.Task);
			Assert.Multiple(() =>
			{
				Assert.That(context.Writes, Is.Empty);
				game.Verify(x => x.WaitForExitAsync(It.IsAny<CancellationToken>()), Times.Never);
				context.Probe.Verify(x => x.FindGame(RootIdentity, LoaderPath), Times.Once);
			});
		}
		finally
		{
			releaseProbe.Set();
			attempt.Dispose();
		}
	}

	[Test]
	public async Task LaunchCancellationDuringProbe_RejectsMatchingGameWithoutSaving()
	{
		// Arrange
		var context = CreateTracker();
		var game = context.Mocker.GetMock<ISkyrimGameProcess>();
		var gameDisposed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		game.Setup(x => x.Dispose()).Callback(() => gameDisposed.TrySetResult());
		var probeEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		using var releaseProbe = new ManualResetEventSlim();
		context.Probe.Setup(x => x.FindGame(RootIdentity, LoaderPath))
			.Returns<ProcessIdentity, SkyrimRelativePath>((_, _) =>
			{
				probeEntered.TrySetResult();
				if (!releaseProbe.Wait(TimeSpan.FromSeconds(5)))
				{
					throw new TimeoutException("the probe result was not released");
				}

				return game.Object;
			});
		using var launchCancellation = new CancellationTokenSource();
		using var recorder = new ObservableRecorder<TimeSpan>(context.Tracker.GameTime);
		var attempt = context.Tracker.StartAttempt(LoaderPath, launchCancellation.Token);
		try
		{
			attempt.ProcessStarted(RootIdentity);
			await TaskAssert.WithinTimeout(probeEntered.Task);

			// Act
			await launchCancellation.CancelAsync();
			releaseProbe.Set();

			// Assert
			await TaskAssert.WithinTimeout(gameDisposed.Task);
			context.Time.Advance(DiscoveryInterval);
			Assert.Multiple(() =>
			{
				Assert.That(context.Writes, Is.Empty);
				Assert.That(recorder.Values, Is.EqualTo(new[] { TimeSpan.Zero }));
				game.Verify(x => x.WaitForExitAsync(It.IsAny<CancellationToken>()), Times.Never);
				context.Probe.Verify(x => x.FindGame(RootIdentity, LoaderPath), Times.Once);
			});
		}
		finally
		{
			releaseProbe.Set();
			attempt.Dispose();
		}
	}

	[Test]
	public async Task LaunchCancellationAfterClaim_KeepsTrackingClaimedGame()
	{
		// Arrange
		var context = CreateTracker();
		var harness = new GameHarness(context.Mocker);
		var control = harness.NextSession();
		context.Probe.Setup(x => x.FindGame(It.IsAny<ProcessIdentity>(), LoaderPath))
			.Returns(harness.Mock.Object);
		using var launchCancellation = new CancellationTokenSource();
		using var recorder = new ObservableRecorder<TimeSpan>(context.Tracker.GameTime);
		using var attempt = context.Tracker.StartAttempt(LoaderPath, launchCancellation.Token);
		attempt.ProcessStarted(RootIdentity);
		await TaskAssert.WithinTimeout(control.WaitStarted.Task);

		// Act
		await launchCancellation.CancelAsync();
		context.Time.Advance(TimeSpan.FromSeconds(7));
		control.Exit.TrySetResult();

		// Assert
		var expected = TimeSpan.FromSeconds(7);
		await TaskAssert.Eventually(() => context.Writes.Count == 1 && harness.DisposeCount == 1 &&
			recorder.Values.Count == 2, "the claimed game was not followed after launch cancellation");
		Assert.Multiple(() =>
		{
			Assert.That(context.Writes.ToArray(), Is.EqualTo(new[] { expected.Ticks.ToString(CultureInfo.InvariantCulture) }));
			Assert.That(recorder.Values, Is.EqualTo(new[] { TimeSpan.Zero, expected }));
		});
	}

	[Test]
	public async Task WrapperCompletedBeforeGameExit_KeepsTrackingClaimedGame()
	{
		// Arrange
		var context = CreateTracker();
		var harness = new GameHarness(context.Mocker);
		var control = harness.NextSession();
		context.Probe.Setup(x => x.FindGame(It.IsAny<ProcessIdentity>(), LoaderPath))
			.Returns(harness.Mock.Object);
		var attempt = context.Tracker.StartAttempt(LoaderPath, CancellationToken.None);
		attempt.ProcessStarted(RootIdentity);
		await TaskAssert.WithinTimeout(control.WaitStarted.Task);

		// Act
		attempt.Dispose();
		context.Time.Advance(TimeSpan.FromSeconds(7));
		control.Exit.TrySetResult();

		// Assert
		var expected = TimeSpan.FromSeconds(7);
		await TaskAssert.Eventually(() => context.Writes.Count == 1 && harness.DisposeCount == 1,
			"the claimed game was not followed after the wrapper completed");
		Assert.That(context.Writes.ToArray(), Is.EqualTo(new[] { expected.Ticks.ToString(CultureInfo.InvariantCulture) }));
	}

	[Test]
	public async Task ScopeDisposal_FlushesClaimedGameWithoutWaitingForExitAndDisposesHandle()
	{
		// Arrange
		var context = CreateTracker();
		var harness = new GameHarness(context.Mocker);
		var control = harness.NextSession();
		context.Probe.Setup(x => x.FindGame(It.IsAny<ProcessIdentity>(), LoaderPath))
			.Returns(harness.Mock.Object);
		using var recorder = new ObservableRecorder<TimeSpan>(context.Tracker.GameTime);
		var attempt = context.Tracker.StartAttempt(LoaderPath, CancellationToken.None);
		attempt.ProcessStarted(RootIdentity);
		await TaskAssert.WithinTimeout(control.WaitStarted.Task);
		context.Time.Advance(TimeSpan.FromSeconds(2));

		// Act
		context.Tracker.Dispose();

		// Assert
		var expected = TimeSpan.FromSeconds(2);
		Assert.Multiple(() =>
		{
			Assert.That(control.Exit.Task.IsCompleted, Is.False);
			Assert.That(context.Writes.ToArray(), Is.EqualTo(new[] { expected.Ticks.ToString(CultureInfo.InvariantCulture) }));
			Assert.That(recorder.Values, Is.EqualTo(new[] { TimeSpan.Zero, expected }));
		});
		await TaskAssert.WithinTimeout(control.Disposed.Task);
		Assert.That(harness.DisposeCount, Is.EqualTo(1));
		attempt.Dispose();
	}

	[Test]
	public void Dispose_LateProcessStarted_IsIgnored()
	{
		// Arrange
		var context = CreateTracker();
		context.Tracker.Dispose();

		// Act
		var attempt = context.Tracker.StartAttempt(LoaderPath, CancellationToken.None);
		attempt.ProcessStarted(RootIdentity);
		attempt.Dispose();

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(context.Writes, Is.Empty);
			context.Probe.VerifyNoOtherCalls();
		});
	}

	[Test]
	public async Task ProbeFailure_LogsWarningAndEndsAttemptWithoutSaving()
	{
		// Arrange
		var logger = new RecordingLogger<GameTimeTracker>();
		var context = CreateTracker(logger: logger);
		var failure = new IOException("process snapshot failed");
		var called = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		context.Probe.Setup(x => x.FindGame(It.IsAny<ProcessIdentity>(), LoaderPath))
			.Callback<ProcessIdentity, SkyrimRelativePath>((_, _) => called.TrySetResult())
			.Throws(failure);
		var attempt = context.Tracker.StartAttempt(LoaderPath, CancellationToken.None);

		// Act
		attempt.ProcessStarted(RootIdentity);
		await TaskAssert.WithinTimeout(called.Task);
		await TaskAssert.Eventually(() => logger.Entries.Any(x => ReferenceEquals(x.Exception, failure)),
			"the probe failure was not logged");
		attempt.Dispose();

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(context.Writes, Is.Empty);
			context.Probe.Verify(x => x.FindGame(RootIdentity, LoaderPath), Times.Once);
		});
	}

	[Test]
	public async Task StorageWriteFailure_RetainsUnsavedTimeForNextSave()
	{
		// Arrange
		var logger = new RecordingLogger<GameTimeTracker>();
		var context = CreateTracker(logger: logger);
		var harness = new GameHarness(context.Mocker);
		var control = harness.NextSession();
		context.Probe.Setup(x => x.FindGame(It.IsAny<ProcessIdentity>(), LoaderPath))
			.Returns(harness.Mock.Object);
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
		using var attempt = context.Tracker.StartAttempt(LoaderPath, CancellationToken.None);
		attempt.ProcessStarted(RootIdentity);
		await TaskAssert.WithinTimeout(control.WaitStarted.Task);

		// Act
		context.Time.Advance(TimeSpan.FromMinutes(1));
		await TaskAssert.WithinTimeout(firstFailureLogged.Task);
		await TaskAssert.Eventually(() => logger.Entries.Any(x => ReferenceEquals(x.Exception, writeFailure)),
			"the storage failure was not logged");
		context.Time.Advance(TimeSpan.FromSeconds(30));
		control.Exit.TrySetResult();

		// Assert
		var oneMinute = TimeSpan.FromMinutes(1);
		var oneMinuteThirtySeconds = TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(30);
		await TaskAssert.Eventually(() => context.Writes.Count == 2 && recorder.Values.Count == 2,
			"the unsaved amount was not included in the next save");
		Assert.Multiple(() =>
		{
			Assert.That(context.Writes.ToArray(), Is.EqualTo(new[]
			{
				oneMinute.Ticks.ToString(CultureInfo.InvariantCulture),
				oneMinuteThirtySeconds.Ticks.ToString(CultureInfo.InvariantCulture),
			}));
			Assert.That(recorder.Values, Is.EqualTo(new[] { TimeSpan.Zero, oneMinuteThirtySeconds }));
		});
	}

	[Test]
	public async Task TwoSessions_AccumulateCumulativeTotal()
	{
		// Arrange
		var initial = TimeSpan.FromMinutes(1);
		var context = CreateTracker(initial.Ticks.ToString(CultureInfo.InvariantCulture));
		var harness = new GameHarness(context.Mocker);
		context.Probe.Setup(x => x.FindGame(It.IsAny<ProcessIdentity>(), LoaderPath))
			.Returns(harness.Mock.Object);
		using var recorder = new ObservableRecorder<TimeSpan>(context.Tracker.GameTime);

		var firstControl = harness.NextSession();
		var firstAttempt = context.Tracker.StartAttempt(LoaderPath, CancellationToken.None);
		firstAttempt.ProcessStarted(RootIdentity);
		await TaskAssert.WithinTimeout(firstControl.WaitStarted.Task);
		context.Time.Advance(TimeSpan.FromSeconds(10));
		firstControl.Exit.TrySetResult();
		var afterFirst = initial + TimeSpan.FromSeconds(10);
		await TaskAssert.Eventually(() => context.Writes.Count == 1 && harness.DisposeCount == 1,
			"the first game session was not saved");
		firstAttempt.Dispose();

		var secondControl = harness.NextSession();
		var secondAttempt = context.Tracker.StartAttempt(LoaderPath, CancellationToken.None);
		secondAttempt.ProcessStarted(RootIdentity);
		await TaskAssert.WithinTimeout(secondControl.WaitStarted.Task);

		// Act
		context.Time.Advance(TimeSpan.FromSeconds(20));
		secondControl.Exit.TrySetResult();

		// Assert
		var afterSecond = initial + TimeSpan.FromSeconds(30);
		await TaskAssert.Eventually(() => context.Writes.Count == 2 && harness.DisposeCount == 2,
			"the second game session was not saved");
		Assert.Multiple(() =>
		{
			Assert.That(context.Writes.ToArray(), Is.EqualTo(new[]
			{
				afterFirst.Ticks.ToString(CultureInfo.InvariantCulture),
				afterSecond.Ticks.ToString(CultureInfo.InvariantCulture),
			}));
			Assert.That(recorder.Values, Is.EqualTo(new[] { initial, afterFirst, afterSecond }));
			context.Probe.Verify(x => x.FindGame(RootIdentity, LoaderPath), Times.Exactly(2));
		});
		secondAttempt.Dispose();
	}

	[Test]
	public async Task OneClaimPerAttempt_DoesNotAdoptReplacementGameAfterExit()
	{
		// Arrange
		var context = CreateTracker();
		var harness = new GameHarness(context.Mocker);
		var control = harness.NextSession();
		context.Probe.Setup(x => x.FindGame(It.IsAny<ProcessIdentity>(), LoaderPath))
			.Returns(harness.Mock.Object);
		using var recorder = new ObservableRecorder<TimeSpan>(context.Tracker.GameTime);
		var attempt = context.Tracker.StartAttempt(LoaderPath, CancellationToken.None);
		attempt.ProcessStarted(RootIdentity);
		await TaskAssert.WithinTimeout(control.WaitStarted.Task);
		context.Time.Advance(TimeSpan.FromSeconds(3));
		control.Exit.TrySetResult();
		await TaskAssert.Eventually(() => context.Writes.Count == 1 && harness.DisposeCount == 1,
			"the first game was not saved");

		// Act
		context.Time.Advance(TimeSpan.FromMinutes(2));
		await Task.Yield();
		attempt.Dispose();

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(context.Writes.Count, Is.EqualTo(1));
			Assert.That(recorder.Values, Is.EqualTo(new[] { TimeSpan.Zero, TimeSpan.FromSeconds(3) }));
			context.Probe.Verify(x => x.FindGame(RootIdentity, LoaderPath), Times.Once);
		});
	}

	[Test]
	public async Task MalformedStoredValue_NextOrdinarySave_ReplacesItWithValidTotal()
	{
		// Arrange
		var logger = new RecordingLogger<GameTimeTracker>();
		var context = CreateTracker("broken", logger);
		var harness = new GameHarness(context.Mocker);
		var control = harness.NextSession();
		context.Probe.Setup(x => x.FindGame(It.IsAny<ProcessIdentity>(), LoaderPath))
			.Returns(harness.Mock.Object);
		using var recorder = new ObservableRecorder<TimeSpan>(context.Tracker.GameTime);
		using var attempt = context.Tracker.StartAttempt(LoaderPath, CancellationToken.None);
		attempt.ProcessStarted(RootIdentity);
		await TaskAssert.WithinTimeout(control.WaitStarted.Task);

		// Act
		context.Time.Advance(TimeSpan.FromSeconds(3));
		control.Exit.TrySetResult();

		// Assert
		var expected = TimeSpan.FromSeconds(3);
		await TaskAssert.Eventually(() => context.Writes.Count == 1 && recorder.Values.Count == 2,
			"the replacement total was not saved and published");
		Assert.Multiple(() =>
		{
			Assert.That(context.Writes.ToArray(), Is.EqualTo(new[] { expected.Ticks.ToString(CultureInfo.InvariantCulture) }));
			Assert.That(recorder.Values, Is.EqualTo(new[] { TimeSpan.Zero, expected }));
			Assert.That(logger.Entries.Count(x => x.Level == LogLevel.Warning), Is.EqualTo(1));
		});
	}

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
		var probe = mocker.GetMock<ISkyrimProcessProbe>();
		var tracker = mocker.CreateInstance<GameTimeTracker>();
		return new TrackerContext(mocker, time, storage, probe, tracker, writes);
	}

	private static async Task WaitForProbeCallsAsync(FakeTimeProvider time, Func<int> calls, int expected)
	{
		await TaskAssert.Eventually(() =>
		{
			if (calls() >= expected)
			{
				return true;
			}

			time.Advance(DiscoveryInterval);
			return calls() >= expected;
		}, $"the process probe was not called {expected} times");
	}

	private sealed record TrackerContext(AutoMocker Mocker, FakeTimeProvider Time, Mock<IGlobalKeyValueStorage> Storage,
		Mock<ISkyrimProcessProbe> Probe, GameTimeTracker Tracker, ConcurrentQueue<string> Writes);

	private sealed class GameHarness
	{
		private int _disposeCount;

		public GameHarness(AutoMocker mocker)
		{
			Mock = mocker.GetMock<ISkyrimGameProcess>();
			Mock.Setup(x => x.WaitForExitAsync(It.IsAny<CancellationToken>()))
				.Returns((CancellationToken cancellationToken) =>
				{
					var session = Current ?? throw new InvalidOperationException("No game session was expected");
					session.WaitStarted.TrySetResult();
					return session.Exit.Task.WaitAsync(cancellationToken);
				});
			Mock.Setup(x => x.Dispose()).Callback(() =>
			{
				Interlocked.Increment(ref _disposeCount);
				Current?.Disposed.TrySetResult();
			});
		}

		public Mock<ISkyrimGameProcess> Mock { get; }

		public GameControl? Current { get; private set; }

		public int DisposeCount => Volatile.Read(ref _disposeCount);

		public GameControl NextSession() => Current = new GameControl();
	}

	private sealed class GameControl
	{
		public TaskCompletionSource Exit { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public TaskCompletionSource WaitStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public TaskCompletionSource Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
	}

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
