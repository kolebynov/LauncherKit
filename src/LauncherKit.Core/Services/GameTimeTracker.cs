using System.Globalization;
using Microsoft.Extensions.Logging;
using R3;
using LauncherKit.Core.Extensions;
using LauncherKit.Core.Models;
using LauncherKit.Core.Services.Abstractions;

namespace LauncherKit.Core.Services;

/// <summary>
/// Records the cumulative time the configured Skyrim game runs from launches started by Play. Owned by the scoped
/// application services: the running attempt's discovery and the claimed game's exit observation are independent of the
/// launch call, and the scope's disposal flushes the accounted time without waiting for the game to exit.
/// </summary>
public sealed class GameTimeTracker : IGameTimeTracker, IDisposable
{
	internal const string GameTimeTicksKey = "GameTimeTicks";
	internal static readonly TimeSpan CheckpointInterval = TimeSpan.FromMinutes(1);
	internal static readonly TimeSpan DiscoveryInterval = TimeSpan.FromSeconds(1);

	private readonly IGlobalKeyValueStorage _globalKeyValueStorage;
	private readonly ISkyrimProcessProbe _processProbe;
	private readonly TimeProvider _timeProvider;
	private readonly ILogger<GameTimeTracker> _logger;
	private readonly Lock _lock = new();
	private readonly BehaviorSubject<TimeSpan> _gameTime;
	private readonly HashSet<GameTimeAttempt> _attempts = [];
	private long _totalTicks;
	private long _persistedTicks;
	private GameSession? _session;
	private bool _disposed;

	public GameTimeTracker(IGlobalKeyValueStorage globalKeyValueStorage, ISkyrimProcessProbe processProbe,
		TimeProvider timeProvider, ILogger<GameTimeTracker> logger)
	{
		_globalKeyValueStorage = globalKeyValueStorage;
		_processProbe = processProbe;
		_timeProvider = timeProvider;
		_logger = logger;
		_totalTicks = LoadTotalTicks();
		_persistedTicks = _totalTicks;
		_gameTime = new BehaviorSubject<TimeSpan>(TimeSpan.FromTicks(_totalTicks));
	}

	public Observable<TimeSpan> GameTime => _gameTime;

	public IGameTimeAttempt StartAttempt(SkyrimRelativePath loaderPath, CancellationToken cancellationToken)
	{
		var attempt = new GameTimeAttempt(this, loaderPath, cancellationToken);
		bool disposeCancellation;
		lock (_lock)
		{
			disposeCancellation = _disposed;
			if (disposeCancellation)
			{
				attempt.Ended = true;
			}
			else
			{
				_attempts.Add(attempt);
			}
		}

		if (disposeCancellation)
		{
			attempt.DisposeCancellation();
		}

		return attempt;
	}

	public void Dispose()
	{
		GameSession? session;
		GameTimeAttempt[] attempts;
		lock (_lock)
		{
			if (_disposed)
			{
				return;
			}

			_disposed = true;
			session = _session;
			if (session is not null)
			{
				session.Ended = true;
				_session = null;
				AccountElapsedLocked(session);
			}

			attempts = [.. _attempts];
			_attempts.Clear();
			foreach (var attempt in attempts)
			{
				attempt.Ended = true;
			}

			// Flush before the scope tears down the global storage. No game exit is awaited.
			TryPersistLocked();
		}

		foreach (var attempt in attempts)
		{
			Cancel(attempt.Cancellation);
			if (!attempt.DiscoveryStarted)
			{
				attempt.DisposeCancellation();
			}
		}

		if (session is not null)
		{
			Cancel(session.Cancellation);
			DisposeGame(session);
		}

		_gameTime.Dispose();
	}

	private void ProcessStarted(GameTimeAttempt attempt, ProcessIdentity process)
	{
		CancellationToken cancellationToken;
		lock (_lock)
		{
			if (_disposed || attempt.Ended || attempt.Claimed || attempt.Root is not null ||
				attempt.LaunchCancellation.IsCancellationRequested)
			{
				return;
			}

			attempt.Root = process;
			attempt.DiscoveryStarted = true;
			cancellationToken = attempt.Cancellation.Token;
		}

		// Discovery starts off the caller's thread (the successful process-start callback) so it never delays the launch.
		Task.Run(() => DiscoveryAsync(attempt, process, cancellationToken)).Forget(_logger);
	}

	private void EndAttempt(GameTimeAttempt attempt)
	{
		bool cancelDiscovery;
		bool disposeCancellation;
		lock (_lock)
		{
			if (attempt.Ended)
			{
				return;
			}

			attempt.Ended = true;
			_attempts.Remove(attempt);
			// A claimed game follows its own lifetime, independently of the wrapper's completion, failure or cancellation.
			cancelDiscovery = !attempt.Claimed;
			disposeCancellation = !attempt.DiscoveryStarted;
		}

		if (cancelDiscovery)
		{
			Cancel(attempt.Cancellation);
		}

		if (disposeCancellation)
		{
			attempt.DisposeCancellation();
		}
	}

	private async Task DiscoveryAsync(GameTimeAttempt attempt, ProcessIdentity rootProcess, CancellationToken cancellationToken)
	{
		using var discoveryCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken,
			attempt.LaunchCancellation);
		var discoveryToken = discoveryCancellation.Token;
		try
		{
			while (!discoveryToken.IsCancellationRequested)
			{
				ISkyrimGameProcess? game;
				try
				{
					game = _processProbe.FindGame(rootProcess, attempt.LoaderPath);
				}
				catch (Exception e)
				{
					_logger.LogWarning(e, "Failed to discover the game process for game time tracking");
					return;
				}

				if (game is not null)
				{
					if (!TryClaim(attempt, game))
					{
						game.Dispose();
					}

					return;
				}

				await Task.Delay(DiscoveryInterval, _timeProvider, discoveryToken).ConfigureAwait(false);
			}
		}
		catch (OperationCanceledException) when (discoveryToken.IsCancellationRequested)
		{
		}
		finally
		{
			lock (_lock)
			{
				if (!attempt.Claimed)
				{
					attempt.Ended = true;
					_attempts.Remove(attempt);
				}
			}

			attempt.DisposeCancellation();
		}
	}

	private bool TryClaim(GameTimeAttempt attempt, ISkyrimGameProcess game)
	{
		GameSession session;
		lock (_lock)
		{
			if (_disposed || attempt.Ended || attempt.Claimed || _session is not null ||
				attempt.LaunchCancellation.IsCancellationRequested)
			{
				return false;
			}

			session = new GameSession(game, _timeProvider.GetTimestamp());
			_session = session;
			attempt.Claimed = true;
			_attempts.Remove(attempt);
		}

		// The checkpoint timer is armed before exit observation starts, so a game that exits immediately still reaches a
		// claimed session.
		RunCheckpointLoopAsync(session).Forget(_logger);
		RunExitAsync(session).Forget(_logger);
		return true;
	}

	private async Task RunCheckpointLoopAsync(GameSession session)
	{
		var cancellationToken = session.Cancellation.Token;
		try
		{
			while (!cancellationToken.IsCancellationRequested)
			{
				await Task.Delay(CheckpointInterval, _timeProvider, cancellationToken).ConfigureAwait(false);
				AccountCheckpoint(session);
			}
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
		}
		catch (Exception e)
		{
			_logger.LogWarning(e, "Game time checkpoint failed");
		}
		finally
		{
			CompleteTask(session);
		}
	}

	private async Task RunExitAsync(GameSession session)
	{
		var cancellationToken = session.Cancellation.Token;
		try
		{
			if (!cancellationToken.IsCancellationRequested)
			{
				try
				{
					await session.Game.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
				}
				catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
				{
					return;
				}
				catch (Exception e)
				{
					_logger.LogWarning(e, "Failed while observing the game process for game time tracking");
				}
			}

			if (!cancellationToken.IsCancellationRequested)
			{
				CompleteSession(session);
			}
		}
		finally
		{
			DisposeGame(session);
			CompleteTask(session);
		}
	}

	private void AccountCheckpoint(GameSession session)
	{
		lock (_lock)
		{
			if (_disposed || session.Ended || _session != session)
			{
				return;
			}

			AccountElapsedLocked(session);
			TryPersistLocked();
		}
	}

	private void CompleteSession(GameSession session)
	{
		var completed = false;
		lock (_lock)
		{
			if (session.Ended || _session != session)
			{
				return;
			}

			session.Ended = true;
			_session = null;
			AccountElapsedLocked(session);
			TryPersistLocked();
			completed = true;
		}

		if (completed)
		{
			Cancel(session.Cancellation);
		}
	}

	private void DisposeGame(GameSession session)
	{
		lock (_lock)
		{
			if (session.GameDisposed)
			{
				return;
			}

			session.GameDisposed = true;
		}

		session.Game.Dispose();
	}

	private void AccountElapsedLocked(GameSession session)
	{
		var now = _timeProvider.GetTimestamp();
		var elapsed = _timeProvider.GetElapsedTime(session.LastAccountedTimestamp, now);
		session.LastAccountedTimestamp = now;
		if (elapsed.Ticks <= 0 || _totalTicks == long.MaxValue)
		{
			return;
		}

		_totalTicks = elapsed.Ticks >= long.MaxValue - _totalTicks ? long.MaxValue : _totalTicks + elapsed.Ticks;
	}

	private void TryPersistLocked()
	{
		if (_totalTicks == _persistedTicks)
		{
			return;
		}

		var ticks = _totalTicks;
		try
		{
			_globalKeyValueStorage.Set(GameTimeTicksKey, ticks.ToString(CultureInfo.InvariantCulture));
		}
		catch (Exception e)
		{
			// The unsaved amount stays in _totalTicks for the next ordinary save.
			_logger.LogWarning(e, "Failed to save recorded game time");
			return;
		}

		_persistedTicks = ticks;
		_gameTime.OnNext(TimeSpan.FromTicks(ticks));
	}

	private long LoadTotalTicks()
	{
		string? value;
		try
		{
			value = _globalKeyValueStorage.Get(GameTimeTicksKey);
		}
		catch (Exception e)
		{
			_logger.LogWarning(e, "Failed to read recorded game time");
			return 0;
		}

		if (value is null)
		{
			return 0;
		}

		if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ticks) && ticks >= 0)
		{
			return ticks;
		}

		// A malformed value is treated as zero for this run and left in storage until ordinary tracking saves.
		_logger.LogWarning("Ignoring malformed recorded game time value {GameTimeTicks}", value);
		return 0;
	}

	private static void Cancel(CancellationTokenSource cancellation)
	{
		try
		{
			cancellation.Cancel();
		}
		catch (ObjectDisposedException)
		{
		}
	}

	private static void CompleteTask(GameSession session)
	{
		if (Interlocked.Decrement(ref session.RemainingTasks) == 0)
		{
			session.Cancellation.Dispose();
		}
	}

	private sealed class GameTimeAttempt : IGameTimeAttempt
	{
		private readonly GameTimeTracker _tracker;

		public GameTimeAttempt(GameTimeTracker tracker, SkyrimRelativePath loaderPath, CancellationToken launchCancellation)
		{
			_tracker = tracker;
			LoaderPath = loaderPath;
			LaunchCancellation = launchCancellation;
		}

		public SkyrimRelativePath LoaderPath { get; }

		public CancellationToken LaunchCancellation { get; }

		public CancellationTokenSource Cancellation { get; } = new();

		public ProcessIdentity? Root { get; set; }

		public bool Ended { get; set; }

		public bool Claimed { get; set; }

		public bool DiscoveryStarted { get; set; }

		private int _cancellationDisposed;

		public void ProcessStarted(ProcessIdentity process) => _tracker.ProcessStarted(this, process);

		public void Dispose() => _tracker.EndAttempt(this);

		public void DisposeCancellation()
		{
			if (Interlocked.Exchange(ref _cancellationDisposed, 1) == 0)
			{
				Cancellation.Dispose();
			}
		}
	}

	private sealed class GameSession
	{
		public GameSession(ISkyrimGameProcess game, long startedTimestamp)
		{
			Game = game;
			LastAccountedTimestamp = startedTimestamp;
		}

		public ISkyrimGameProcess Game { get; }

		public CancellationTokenSource Cancellation { get; } = new();

		public long LastAccountedTimestamp { get; set; }

		public int RemainingTasks = 2;

		public bool Ended { get; set; }

		public bool GameDisposed { get; set; }
	}
}
