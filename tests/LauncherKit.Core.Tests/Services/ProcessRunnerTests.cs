using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using LauncherKit.Core.Services;
using LauncherKit.Core.Services.Abstractions;

namespace LauncherKit.Core.Tests.Services;

[TestFixture]
public sealed class ProcessRunnerTests
{
	[Test]
	public async Task StartProcess_ProcessExitsWithThree_ReturnsThree()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.Use<ILogger<ProcessRunner>>(NullLogger<ProcessRunner>.Instance);
		var sut = mocker.CreateInstance<ProcessRunner>();
		var startInfo = CreateStartInfo("exit 3");

		// Act
		var result = await sut.StartProcess(startInfo, CancellationToken.None);

		// Assert
		Assert.That(result, Is.EqualTo(3));
	}

	[Test]
	public void StartProcessAndAssertSuccess_NonZeroAndAssertEnabled_ThrowsWithExitCode()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.Use<ILogger<ProcessRunner>>(NullLogger<ProcessRunner>.Instance);
		var sut = mocker.CreateInstance<ProcessRunner>();
		var startInfo = CreateStartInfo("exit 3");

		// Act
		// Assert
		Assert.That(async () => await sut.StartProcessAndAssertSuccess(startInfo, true, CancellationToken.None),
			Throws.InvalidOperationException.With.Message.Contains("code 3"));
	}

	[Test]
	public void StartProcessAndAssertSuccess_NonZeroAndAssertDisabled_CompletesNormally()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.Use<ILogger<ProcessRunner>>(NullLogger<ProcessRunner>.Instance);
		var sut = mocker.CreateInstance<ProcessRunner>();
		var startInfo = CreateStartInfo("exit 3");

		// Act
		// Assert
		Assert.That(async () => await sut.StartProcessAndAssertSuccess(startInfo, false, CancellationToken.None), Throws.Nothing);
	}

	[Test]
	public void StartProcess_CancellationRequested_KillsProcessAndThrowsOperationCanceledException()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.Use<ILogger<ProcessRunner>>(NullLogger<ProcessRunner>.Instance);
		var sut = mocker.CreateInstance<ProcessRunner>();
		var startInfo = CreateStartInfo("ping 127.0.0.1 -t");
		using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

		// Act
		// Assert
		Assert.That(async () => await sut.StartProcess(startInfo, cancellation.Token), Throws.InstanceOf<OperationCanceledException>());
	}

	[Test]
	public async Task StartProcess_CancelledWhileOutputCallbackRuns_CompletesCancellationOnlyAfterCallbackReturns()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		var logger = new RecordingLogger<ProcessRunner>();
		mocker.Use<ILogger<ProcessRunner>>(logger);
		var sut = mocker.CreateInstance<ProcessRunner>();
		var startInfo = CreateStartInfo("echo ready& ping 127.0.0.1 -t");
		using var cancellation = new CancellationTokenSource();
		var callbackEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		using var releaseCallback = new ManualResetEventSlim();
		var events = new ConcurrentQueue<string>();
		// The runner's continuations run on a context pumped by this test, so the step that logs the cancellation runs to
		// its next await before the test looks at the run again.
		var context = new ManualSynchronizationContext();
		var previousContext = SynchronizationContext.Current;
		SynchronizationContext.SetSynchronizationContext(context);
		Task<int> task;
		try
		{
			task = sut.StartProcess(startInfo, cancellation.Token, line =>
			{
				if (line != "ready")
				{
					events.Enqueue($"output after cancellation: {line}");
					return;
				}

				callbackEntered.TrySetResult();
				if (!releaseCallback.Wait(TimeSpan.FromSeconds(30)))
				{
					events.Enqueue("callback release timed out");
					return;
				}

				events.Enqueue("callback returned");
			});
		}
		finally
		{
			SynchronizationContext.SetSynchronizationContext(previousContext);
		}

		var completion = task.ContinueWith(_ => events.Enqueue("call completed"), TaskScheduler.Default);
		bool cancelledLogged;
		bool completedBeforeRelease;
		try
		{
			await callbackEntered.Task.WaitAsync(TimeSpan.FromSeconds(30));

			// Act
			await cancellation.CancelAsync();
			// The log is written once the killed process has exited; the work item writing it then runs on until the
			// runner awaits the callback in flight.
			cancelledLogged = context.PumpUntil(() => logger.Entries.Any(x => x.Message.Contains("cancelled", StringComparison.Ordinal)),
				TimeSpan.FromSeconds(30));
			completedBeforeRelease = task.IsCompleted;
		}
		finally
		{
			releaseCallback.Set();
			await cancellation.CancelAsync();
			context.PumpUntil(() => task.IsCompleted, TimeSpan.FromSeconds(30));
		}

		// Assert
		Assert.That(async () => await task.WaitAsync(TimeSpan.FromSeconds(30)), Throws.InstanceOf<OperationCanceledException>());
		await completion;
		Assert.Multiple(() =>
		{
			Assert.That(cancelledLogged, Is.True);
			Assert.That(completedBeforeRelease, Is.False);
			Assert.That(events, Is.EqualTo(new[] { "callback returned", "call completed" }));
		});
	}

	[Test]
	public void StartProcess_OutputCallbackThrows_DrainsOutputAndRethrowsFromAwaitedCall()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.Use<ILogger<ProcessRunner>>(NullLogger<ProcessRunner>.Instance);
		var sut = mocker.CreateInstance<ProcessRunner>();
		var startInfo = CreateStartInfo("echo first& echo second");
		var lines = new List<string?>();
		var failure = new InvalidOperationException("callback failed");

		// Act
		// Assert
		Assert.That(async () => await sut.StartProcess(startInfo, CancellationToken.None, line =>
		{
			lines.Add(line);
			throw failure;
		}), Throws.Exception.SameAs(failure));
		Assert.That(lines, Is.EqualTo(new[] { "first" }));
	}

	[Test]
	public async Task StartProcess_OutputAndErrorStreamsReachEof_LogsOnlyNonNullLines()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		var logger = new RecordingLogger<ProcessRunner>();
		mocker.Use<ILogger<ProcessRunner>>(logger);
		var sut = mocker.CreateInstance<ProcessRunner>();
		var startInfo = CreateStartInfo("echo hello-stdout & echo hello-stderr 1>&2");

		// Act
		var exitCode = await sut.StartProcess(startInfo, CancellationToken.None);

		// Assert
		var entries = logger.Entries.ToArray();
		Assert.Multiple(() =>
		{
			Assert.That(exitCode, Is.EqualTo(0));
			Assert.That(entries.Any(x => x.Level == LogLevel.Information && x.Message.Contains("hello-stdout", StringComparison.Ordinal)), Is.True);
			Assert.That(entries.Any(x => x.Level == LogLevel.Error && x.Message.Contains("hello-stderr", StringComparison.Ordinal)), Is.True);
			Assert.That(entries.Any(x => x.Message.Contains("[Process: cmd.exe] (null)", StringComparison.Ordinal) ||
				x.Message.EndsWith("[Process: cmd.exe] ", StringComparison.Ordinal)), Is.False);
			Assert.That(entries.Count(x => x.Level == LogLevel.Error), Is.EqualTo(1));
		});
	}

	[Test]
	public async Task StartProcess_ProcessStartedCallback_ReceivesActualIdentityBeforeExitWait()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.Use<ILogger<ProcessRunner>>(NullLogger<ProcessRunner>.Instance);
		var sut = mocker.CreateInstance<ProcessRunner>();
		using var cancellation = new CancellationTokenSource();
		ProcessIdentity? captured = null;
		var called = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

		// Act
		var task = sut.StartProcess(CreateStartInfo("ping 127.0.0.1 -t"), cancellation.Token, null, identity =>
		{
			captured = identity;
			called.TrySetResult();
		});
		try
		{
			await called.Task.WaitAsync(TimeSpan.FromSeconds(5));
			var stillRunning = !task.IsCompleted;

			// Assert
			Assert.Multiple(() =>
			{
				Assert.That(captured, Is.Not.Null);
				Assert.That(captured!.Value.ProcessId, Is.GreaterThan(0));
				Assert.That(captured.Value.CreationTimeUtc.Kind, Is.EqualTo(DateTimeKind.Utc));
				Assert.That(captured.Value.CreationTimeUtc, Is.LessThanOrEqualTo(DateTime.UtcNow.AddSeconds(1)));
				Assert.That(stillRunning, Is.True);
			});
		}
		finally
		{
			await cancellation.CancelAsync();
			try
			{
				await task.WaitAsync(TimeSpan.FromSeconds(5));
			}
			catch (OperationCanceledException)
			{
			}
		}

		Assert.That(async () => await task, Throws.InstanceOf<OperationCanceledException>());
	}

	[Test]
	public void StartProcess_ProcessStartFails_CallbackIsNotInvoked()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.Use<ILogger<ProcessRunner>>(NullLogger<ProcessRunner>.Instance);
		var sut = mocker.CreateInstance<ProcessRunner>();
		var missingExecutable = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.exe");
		var startInfo = new ProcessStartInfo(missingExecutable) { UseShellExecute = false };
		var invoked = false;

		// Act
		// Assert
		Assert.That(async () => await sut.StartProcess(startInfo, CancellationToken.None, null, _ => invoked = true),
			Throws.InstanceOf<System.ComponentModel.Win32Exception>());
		Assert.That(invoked, Is.False);
	}

	[Test]
	public async Task StartProcess_ProcessStartedCallbackThrows_LaunchStillCompletes()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		var logger = new RecordingLogger<ProcessRunner>();
		mocker.Use<ILogger<ProcessRunner>>(logger);
		var sut = mocker.CreateInstance<ProcessRunner>();

		// Act
		var exitCode = await sut.StartProcess(CreateStartInfo("exit 0"), CancellationToken.None, null,
			_ => throw new InvalidOperationException("tracking failed"));

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(exitCode, Is.EqualTo(0));
			Assert.That(logger.Entries.Any(x => x.Level == LogLevel.Warning &&
				x.Message.Contains("Process started callback failed", StringComparison.Ordinal)), Is.True);
		});
	}

	[Test]
	public async Task StartProcessAndAssertSuccess_ProcessStartedCallback_IsForwarded()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.Use<ILogger<ProcessRunner>>(NullLogger<ProcessRunner>.Instance);
		var sut = mocker.CreateInstance<ProcessRunner>();
		ProcessIdentity? captured = null;

		// Act
		await sut.StartProcessAndAssertSuccess(CreateStartInfo("exit 0"), false, CancellationToken.None, null,
			identity => captured = identity);

		// Assert
		Assert.That(captured, Is.Not.Null);
	}

	private static ProcessStartInfo CreateStartInfo(string command) => new("cmd.exe", $"/d /c {command}")
	{
		UseShellExecute = false,
		CreateNoWindow = true,
	};

	private sealed class ManualSynchronizationContext : SynchronizationContext
	{
		private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _workItems = new();

		public override void Post(SendOrPostCallback d, object? state) => _workItems.Add((d, state));

		public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException();

		/// <summary>Runs posted work items one at a time on the calling thread until the condition holds after one.</summary>
		public bool PumpUntil(Func<bool> condition, TimeSpan timeout)
		{
			var deadline = DateTime.UtcNow + timeout;
			var previous = Current;
			SetSynchronizationContext(this);
			try
			{
				while (!condition())
				{
					var remaining = deadline - DateTime.UtcNow;
					if (remaining <= TimeSpan.Zero || !_workItems.TryTake(out var item, remaining))
					{
						return false;
					}

					item.Callback(item.State);
				}

				return true;
			}
			finally
			{
				SetSynchronizationContext(previous);
			}
		}
	}

	private sealed class RecordingLogger<T> : ILogger<T>
	{
		public ConcurrentQueue<(LogLevel Level, string Message)> Entries { get; } = new();

		public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

		public bool IsEnabled(LogLevel logLevel) => true;

		public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
			Func<TState, Exception?, string> formatter) => Entries.Enqueue((logLevel, formatter(state, exception)));
	}
}
