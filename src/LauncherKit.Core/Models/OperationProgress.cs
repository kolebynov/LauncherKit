using R3;
using LauncherKit.Core.AppTasks.MicroTasks;

namespace LauncherKit.Core.Models;

public sealed class OperationProgress : IOperationProgress, IDisposable
{
#pragma warning disable CA2213 // Completed, never disposed (see Dispose).
	private readonly Subject<Unit> _progressSubject = new();
#pragma warning restore CA2213

	public MicroTaskDescription Operation { get; }

	public Observable<Unit> ProgressObservable => _progressSubject;

	public double Progress { get; private set; }

	public OperationProgress(MicroTaskDescription operation)
	{
		Operation = operation;
	}

	public void ReportProgress(double progress)
	{
		Progress = progress;
		_progressSubject.OnNext(Unit.Default);
	}

	/// <summary>
	/// Ends the progress. The subject is completed rather than disposed: subscribers marshalled to the UI thread may
	/// subscribe after the operation ends, and R3 throws <see cref="ObjectDisposedException"/> on subscribing to a
	/// disposed subject but completes a late subscriber of a completed one. Completion releases the subscriptions.
	/// </summary>
	public void Dispose()
	{
		_progressSubject.OnCompleted();
	}
}