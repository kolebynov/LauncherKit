using R3;

namespace LauncherKit.TestSupport;

/// <summary>
/// Records values, completion and errors of an R3 <see cref="Observable{T}"/> for sequence assertions.
/// </summary>
public sealed class ObservableRecorder<T> : IDisposable
{
	private readonly Lock _sync = new();
	private readonly List<T> _values = [];
	private readonly IDisposable _subscription;
	private Exception? _error;
	private bool _isCompleted;

	public ObservableRecorder(Observable<T> source)
	{
		ArgumentNullException.ThrowIfNull(source);
		_subscription = source.Subscribe(OnNext, OnCompleted);
	}

	public IReadOnlyList<T> Values
	{
		get
		{
			lock (_sync)
			{
				return _values.ToArray();
			}
		}
	}

	public Exception? Error
	{
		get
		{
			lock (_sync)
			{
				return _error;
			}
		}
	}

	public bool IsCompleted
	{
		get
		{
			lock (_sync)
			{
				return _isCompleted;
			}
		}
	}

	public void Dispose() => _subscription.Dispose();

	private void OnNext(T value)
	{
		lock (_sync)
		{
			_values.Add(value);
		}
	}

	private void OnCompleted(Result result)
	{
		lock (_sync)
		{
			_isCompleted = true;
			_error = result.Exception;
		}
	}
}
