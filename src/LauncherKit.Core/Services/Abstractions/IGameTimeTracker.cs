using LauncherKit.Core.Models;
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
	/// Begins tracking one Play attempt that launches <paramref name="loaderPath"/>. Dispose the attempt when the
	/// launch attempt finishes. Cancelling <paramref name="cancellationToken"/> stops discovery while the game is
	/// unclaimed; a game claimed before cancellation keeps being tracked until it exits or the scope is disposed.
	/// </summary>
	IGameTimeAttempt StartAttempt(SkyrimRelativePath loaderPath, CancellationToken cancellationToken);
}

/// <summary>One Play attempt and the target of its successful process-start callback.</summary>
public interface IGameTimeAttempt : IDisposable
{
	/// <summary>Reports the process the attempt actually started; only the first report is used.</summary>
	void ProcessStarted(ProcessIdentity process);
}
