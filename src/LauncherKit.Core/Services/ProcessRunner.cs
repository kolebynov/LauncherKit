﻿using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Microsoft.Extensions.Logging;
using LauncherKit.Core.Services.Abstractions;

namespace LauncherKit.Core.Services;

public sealed class ProcessRunner : IProcessRunner
{
	private readonly ILogger<ProcessRunner> _logger;

	public ProcessRunner(ILogger<ProcessRunner> logger)
	{
		_logger = logger;
	}

	public async Task StartProcessAndAssertSuccess(ProcessStartInfo startInfo, bool assert, CancellationToken cancellationToken,
		Action<string?>? outputProcessor = null, Action<ProcessIdentity>? processStarted = null)
	{
		var exitCode = await StartProcess(startInfo, cancellationToken, outputProcessor, processStarted);
		if (assert && exitCode != 0)
		{
			throw new InvalidOperationException($"Process {startInfo.FileName} exited with code {exitCode}");
		}
	}

	public async Task<int> StartProcess(ProcessStartInfo startInfo, CancellationToken cancellationToken,
		Action<string?>? outputProcessor = null, Action<ProcessIdentity>? processStarted = null)
	{
		_logger.LogInformation("Starting process: {ProcessName} {Arguments}", startInfo.FileName, startInfo.Arguments);

		using var process = new Process();
		process.StartInfo = startInfo;
		ExceptionDispatchInfo? outputProcessorFailure = null;
		var outputGate = new OutputCallbackGate();

		if (!startInfo.UseShellExecute)
		{
			startInfo.RedirectStandardError = startInfo.RedirectStandardOutput = true;
			startInfo.StandardOutputEncoding = startInfo.StandardErrorEncoding = Encoding.UTF8;

			var processName = Path.GetFileName(startInfo.FileName);
			process.OutputDataReceived += (_, args) =>
			{
				if (outputProcessor == null)
				{
					if (args.Data != null)
					{
						_logger.LogInformation("[Process: {ProcessName}] {Output}", processName, args.Data);
					}

					return;
				}

				if (outputProcessorFailure != null || outputGate.TryBegin() is not { } callbackDone)
				{
					return;
				}

				// Invoked outside the gate's lock so a callback dispatching synchronously to the thread awaiting the
				// cancellation cannot deadlock with it.
				try
				{
					// An exception escaping this handler would crash the launcher on a thread-pool thread, so the first one
					// is kept, the rest of the output is drained, and the awaited call rethrows it.
					outputProcessor.Invoke(args.Data);
				}
				catch (Exception e)
				{
					outputProcessorFailure = ExceptionDispatchInfo.Capture(e);
				}
				finally
				{
					outputGate.End(callbackDone);
				}
			};
			process.ErrorDataReceived += (_, args) =>
			{
				if (args.Data != null)
				{
					_logger.LogError("[Process: {ProcessName}] {Output}", processName, args.Data);
				}
			};
		}

		if (!process.Start())
		{
			throw new InvalidOperationException("Failed to start process");
		}

		if (processStarted is not null)
		{
			try
			{
				if (WindowsProcessNative.TryGetCreationTime(process.Id, out var creationTimeUtc))
				{
					processStarted(new ProcessIdentity(process.Id, creationTimeUtc));
				}
				else
				{
					_logger.LogWarning("Could not read the start time of process {ProcessName}; process-start callback skipped",
						startInfo.FileName);
				}
			}
			catch (Exception e)
			{
				// Tracking must not fail a launch whose process is already running.
				_logger.LogWarning(e, "Process started callback failed for {ProcessName}", startInfo.FileName);
			}
		}

		if (!startInfo.UseShellExecute)
		{
			process.BeginOutputReadLine();
			process.BeginErrorReadLine();
		}

		try
		{
			await process.WaitForExitAsync(cancellationToken);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			// Cancellation completes only after the killed process has exited and an output callback in flight has
			// finished, so neither the process nor a callback outlives the call. Only the process itself is awaited, not
			// the end of its redirected output: a surviving grandchild holding the pipe must not block the cancellation.
			var callbackInFlight = outputGate.Stop();
			if (TryKill(process))
			{
				await WaitForProcessExit(process);
			}

			_logger.LogInformation("Process {ProcessName} cancelled", startInfo.FileName);
			await callbackInFlight;

			throw;
		}

		_logger.LogInformation("Process {ProcessName} exited with code {ExitCode}", startInfo.FileName, process.ExitCode);
		// Written on the output reader thread, which has finished once the exit wait completed.
		Volatile.Read(ref outputProcessorFailure)?.Throw();

		return process.ExitCode;
	}

	/// <summary>
	/// Waits for the process itself to exit. Unlike <see cref="Process.WaitForExitAsync"/> and <see cref="Process.Exited"/>,
	/// this does not wait for the end of its redirected output, which a blocked output callback or a surviving process
	/// inheriting the pipe can delay indefinitely.
	/// </summary>
	private static async Task WaitForProcessExit(Process process)
	{
		using var exitHandle = new ProcessExitWaitHandle(process.SafeHandle);
		var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var registration = ThreadPool.RegisterWaitForSingleObject(
			exitHandle, static (state, _) => ((TaskCompletionSource)state!).TrySetResult(), exited, Timeout.Infinite, true);
		try
		{
			await exited.Task;
		}
		finally
		{
			registration.Unregister(null);
		}
	}

	/// <summary>
	/// Kills the process tree; returns <see langword="false"/> when the process is still running and cannot be killed.
	/// </summary>
	private bool TryKill(Process process)
	{
		try
		{
			process.Kill(entireProcessTree: true);
			return true;
		}
		catch (InvalidOperationException)
		{
			// The process exited before the kill attempt.
			return true;
		}
		catch (Exception e) when (e is Win32Exception or AggregateException)
		{
			// E.g. an elevated process the launcher may not terminate (Windows reports a refused tree kill as an
			// AggregateException): waiting for it could last indefinitely, so only an exited process is awaited.
			_logger.LogWarning(e, "Failed to kill cancelled process {ProcessName}", process.StartInfo.FileName);
			return process.HasExited;
		}
	}

	private sealed class ProcessExitWaitHandle : WaitHandle
	{
		public ProcessExitWaitHandle(SafeProcessHandle processHandle)
		{
			// Shares the handle owned by the Process, which outlives this wait.
			SafeWaitHandle = new SafeWaitHandle(processHandle.DangerousGetHandle(), ownsHandle: false);
		}
	}

	/// <summary>
	/// Tracks the output callback in flight; once stopped, no callback starts any more. The reader raises output events
	/// one at a time, so callbacks never overlap.
	/// </summary>
	private sealed class OutputCallbackGate
	{
		private readonly Lock _lock = new();
		private bool _stopped;
		private TaskCompletionSource? _active;

		/// <summary>Returns the completion of the callback about to run, or <see langword="null"/> once stopped.</summary>
		public TaskCompletionSource? TryBegin()
		{
			lock (_lock)
			{
				return _stopped ? null : _active = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			}
		}

		public void End(TaskCompletionSource callback)
		{
			lock (_lock)
			{
				_active = null;
			}

			callback.SetResult();
		}

		/// <summary>Stops new callbacks and returns a task completing once the callback in flight has returned.</summary>
		public Task Stop()
		{
			lock (_lock)
			{
				_stopped = true;
				return _active?.Task ?? Task.CompletedTask;
			}
		}
	}
}
