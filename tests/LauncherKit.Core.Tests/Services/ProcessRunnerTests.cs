using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using LauncherKit.Core.Services;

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

	private static ProcessStartInfo CreateStartInfo(string command) => new("cmd.exe", $"/d /c {command}")
	{
		UseShellExecute = false,
		CreateNoWindow = true,
	};

	private sealed class RecordingLogger<T> : ILogger<T>
	{
		public ConcurrentQueue<(LogLevel Level, string Message)> Entries { get; } = new();

		public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

		public bool IsEnabled(LogLevel logLevel) => true;

		public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
			Func<TState, Exception?, string> formatter) =>
			Entries.Enqueue((logLevel, formatter(state, exception)));
	}
}
