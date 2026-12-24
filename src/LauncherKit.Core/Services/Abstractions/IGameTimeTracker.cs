using R3;

namespace LauncherKit.Core.Services.Abstractions;

/// <summary>
/// Records the cumulative time the configured Skyrim game runs from launches started by Play. Scoped with the
/// application scope, which owns the tracker and disposes it.
/// </summary>
public interface IGameTimeTracker
{
	/// <summary>
	/// The cumulative recorded game time. A late subscriber receives the current saved total; checkpoints and game exit
	/// publish updated totals.
	/// </summary>
	Observable<TimeSpan> GameTime { get; }

	/// <summary>
	/// Counts the time <paramref name="launch"/> stays pending, checkpointing every minute, until it finishes or the
	/// tracker is disposed. An already-completed task is not timed. Await the returned task to observe the launch's
	/// result or cancellation.
	/// </summary>
	Task Track(Task launch);
}
