using System.Globalization;
using Microsoft.Extensions.Logging;
using R3;
using LauncherKit.Core.Services.Abstractions;

namespace LauncherKit.Core.Services;

/// <summary>
/// Records the cumulative time the configured Skyrim game runs from launches started by Play. Owned by the scoped
/// application services: the pending launch task is timed while it runs, and the scope's disposal flushes the
/// accounted time without waiting for the launch to finish.
/// </summary>
public sealed class GameTimeTracker : IGameTimeTracker, IDisposable
{
	internal const string GameTimeTicksKey = "GameTimeTicks";
	internal static readonly TimeSpan CheckpointInterval = TimeSpan.FromMinutes(1);

	private readonly IGlobalKeyValueStorage _globalKeyValueStorage;
	private readonly TimeProvider _timeProvider;
	private readonly ILogger<GameTimeTracker> _logger;
	private readonly Lock _lock = new();
	private readonly BehaviorSubject<TimeSpan> _gameTime;
	private long _totalTicks;
	private long _persistedTicks;
	private TrackingSession? _session;
	private bool _disposed;

	public GameTimeTracker(IGlobalKeyValueStorage globalKeyValueStorage, TimeProvider timeProvider,
		ILogger<GameTimeTracker> logger)
	{
		_globalKeyValueStorage = globalKeyValueStorage;
		_timeProvider = timeProvider;
		_logger = logger;
		_totalTicks = LoadTotalTicks();
		_persistedTicks = _totalTicks;
		_gameTime = new BehaviorSubject<TimeSpan>(TimeSpan.FromTicks(_totalTicks));
	}

	public Observable<TimeSpan> GameTime => _gameTime;

	public async Task Track(Task launch)
	{
		ArgumentNullException.ThrowIfNull(launch);
		TrackingSession? session = null;
		lock (_lock)
		{
			if (!_disposed && _session is null && !launch.IsCompleted)
			{
				session = new TrackingSession(this, _timeProvider.GetTimestamp());
				session.Timer = _timeProvider.CreateTimer(static state => ((TrackingSession)state!).Checkpoint(), session,
					CheckpointInterval, CheckpointInterval);
				_session = session;
			}
		}

		try
		{
			await launch.ConfigureAwait(false);
		}
		finally
		{
			if (session is not null)
			{
				EndSession(session);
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
			if (_session is { } session)
			{
				_session = null;
				session.Timer?.Dispose();
				AccountElapsedLocked(session);
			}

			// Flush before the scope tears down the global storage. No launch is awaited.
			TryPersistLocked();
		}

		_gameTime.Dispose();
	}

	private void OnCheckpoint(TrackingSession session)
	{
		lock (_lock)
		{
			if (!ReferenceEquals(_session, session))
			{
				return;
			}

			AccountElapsedLocked(session);
			TryPersistLocked();
		}
	}

	private void EndSession(TrackingSession session)
	{
		lock (_lock)
		{
			if (!ReferenceEquals(_session, session))
			{
				return;
			}

			_session = null;
			session.Timer?.Dispose();
			AccountElapsedLocked(session);
			TryPersistLocked();
		}
	}

	private void AccountElapsedLocked(TrackingSession session)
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

	private sealed class TrackingSession
	{
		public TrackingSession(GameTimeTracker tracker, long lastAccountedTimestamp)
		{
			Tracker = tracker;
			LastAccountedTimestamp = lastAccountedTimestamp;
		}

		public GameTimeTracker Tracker { get; }

		public long LastAccountedTimestamp { get; set; }

		public ITimer? Timer { get; set; }

		public void Checkpoint() => Tracker.OnCheckpoint(this);
	}
}
