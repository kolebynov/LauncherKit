using Microsoft.Win32.SafeHandles;
using LauncherKit.Core.Services.Abstractions;

namespace LauncherKit.Core.Services;

internal sealed class SkyrimGameProcess : ISkyrimGameProcess
{
	private readonly Lock _lock = new();
	private readonly SafeKernelHandle _handle;
	private bool _disposed;

	public ProcessIdentity Identity { get; }

	public SkyrimGameProcess(ProcessIdentity identity, SafeKernelHandle handle)
	{
		Identity = identity;
		_handle = handle;
	}

	public async Task WaitForExitAsync(CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		var exit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var addedReference = false;
		try
		{
			try
			{
				_handle.DangerousAddRef(ref addedReference);
			}
			catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested)
			{
				throw new OperationCanceledException(cancellationToken);
			}

			using var waitHandle = new ProcessExitWaitHandle(_handle);
			using var cancellation = cancellationToken.Register(
				static (state, token) => ((TaskCompletionSource)state!).TrySetCanceled(token), exit);
			var registration = ThreadPool.RegisterWaitForSingleObject(
				waitHandle, static (state, _) => ((TaskCompletionSource)state!).TrySetResult(), exit, Timeout.Infinite,
				executeOnlyOnce: true);
			try
			{
				await exit.Task.ConfigureAwait(false);
			}
			finally
			{
				registration.Unregister(null);
			}
		}
		finally
		{
			if (addedReference)
			{
				_handle.DangerousRelease();
			}
		}
	}

	public void Dispose()
	{
		lock (_lock)
		{
			if (_disposed)
			{
				return;
			}

			_disposed = true;
			_handle.Dispose();
		}
	}

	private sealed class ProcessExitWaitHandle : WaitHandle
	{
		public ProcessExitWaitHandle(SafeKernelHandle processHandle)
		{
			// Shares the handle owned by SkyrimGameProcess, which stays alive while the wait is registered.
			SafeWaitHandle = new SafeWaitHandle(processHandle.DangerousGetHandle(), ownsHandle: false);
		}
	}
}
