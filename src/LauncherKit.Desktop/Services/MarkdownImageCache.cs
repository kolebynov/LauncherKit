namespace LauncherKit.Desktop.Services;

/// <summary>
/// The application-lifetime, in-memory store of Markdown image responses that <see cref="MarkdownImageCachingHandler"/>
/// serves. An entry is fresh for <see cref="Lifetime"/> from its download; reading it does not extend that. The retained
/// bodies never exceed <see cref="MaxTotalBytes"/>: the least recently read entries are dropped to admit new ones.
/// </summary>
internal sealed class MarkdownImageCache
{
	public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);
	public const long MaxTotalBytes = 100 * 1024 * 1024;
	public const int MaxEntryBytes = 10 * 1024 * 1024;

	private readonly TimeProvider _timeProvider;
	private readonly Lock _lock = new();
	private readonly Dictionary<string, LinkedListNode<Entry>> _entries = new(StringComparer.Ordinal);
	// Most recently read or added first.
	private readonly LinkedList<Entry> _recency = [];
	private long _totalBytes;

	public MarkdownImageCache(TimeProvider timeProvider) => _timeProvider = timeProvider;

	public bool TryGet(string key, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Entry? entry)
	{
		lock (_lock)
		{
			if (!_entries.TryGetValue(key, out var node))
			{
				entry = null;
				return false;
			}

			if (_timeProvider.GetUtcNow() >= node.Value.ExpiresAt)
			{
				Remove(node);
				entry = null;
				return false;
			}

			_recency.Remove(node);
			_recency.AddFirst(node);
			entry = node.Value;
			return true;
		}
	}

	/// <summary>Stores <paramref name="body"/> (not copied) unless it is larger than <see cref="MaxEntryBytes"/>.</summary>
	public void Add(string key, byte[] body, string? contentType)
	{
		if (body.Length > MaxEntryBytes)
		{
			return;
		}

		lock (_lock)
		{
			var now = _timeProvider.GetUtcNow();
			if (_entries.TryGetValue(key, out var existing))
			{
				Remove(existing);
			}

			for (var node = _recency.First; node != null;)
			{
				var next = node.Next;
				if (now >= node.Value.ExpiresAt)
				{
					Remove(node);
				}

				node = next;
			}

			while (_totalBytes + body.Length > MaxTotalBytes)
			{
				Remove(_recency.Last!);
			}

			_entries.Add(key, _recency.AddFirst(new Entry(key, body, contentType, now + Lifetime)));
			_totalBytes += body.Length;
		}
	}

	private void Remove(LinkedListNode<Entry> node)
	{
		_recency.Remove(node);
		_entries.Remove(node.Value.Key);
		_totalBytes -= node.Value.Body.Length;
	}

	public sealed record Entry(string Key, byte[] Body, string? ContentType, DateTimeOffset ExpiresAt);
}
