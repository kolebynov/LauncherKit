using System.Collections;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using Amazon.S3;
using LauncherKit.FeedEditor.Storage;

namespace LauncherKit.FeedEditor.Mcp;

internal sealed record UploadPlan(long PartSize, int PartCount);

internal sealed record UploadResult(
	[property: JsonPropertyName("S3Path")] string S3Path,
	[property: JsonPropertyName("Hash")] string Hash,
	[property: JsonPropertyName("Size")] long Size);

internal sealed class TicketException : Exception
{
	public TicketException()
	{
	}

	public TicketException(string message)
		: base(message)
	{
	}

	public TicketException(string message, Exception innerException)
		: base(message, innerException)
	{
	}

	public TicketException(int statusCode, string message)
		: base(message)
	{
		StatusCode = statusCode;
	}

	public int StatusCode { get; } = StatusCodes.Status400BadRequest;
}

internal sealed class UploadTickets(TimeProvider timeProvider, IObjectUploadService uploads) : BackgroundService
{
	private const int Capacity = 128;
	private readonly Lock sync = new();
	private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
	private readonly CancellationTokenSource shutdownDeadline = new();
	private bool stopping;

	// The registry lock protects admission and lookup only. Each gate serializes storage calls,
	// expiry and disposal for one client, never transfers to unrelated destinations.
	private sealed class Entry(IAmazonS3 client, string key, DateTimeOffset expires)
	{
		public IAmazonS3 Client { get; } = client;
		public string Key { get; } = key;
		public SemaphoreSlim Gate { get; } = new(1, 1);
		public DateTimeOffset Expires { get; set; } = expires;
		public bool Closed { get; set; }
		public ObjectUpload? Upload { get; set; }
		public BitArray? Signed { get; set; }

		public ObjectUpload Started => Upload ?? throw new TicketException(409, "The upload has not started.");
	}

	public async Task<string> PrepareAsync(IAmazonS3 client, string key, CancellationToken token)
	{
		try
		{
			await uploads.EnsureMissingAsync(client, key, token);
			token.ThrowIfCancellationRequested();
			var ticket = RandomNumberGenerator.GetHexString(64);
			lock (sync)
			{
				if (stopping || entries.Count >= Capacity)
				{
					throw new TicketException(409, "Upload tickets are unavailable. Try again later.");
				}

				entries.Add(ticket, new Entry(client, key, timeProvider.GetUtcNow().AddMinutes(5)));
			}

			return ticket;
		}
		catch
		{
			client.Dispose();
			throw;
		}
	}

	public async Task<UploadPlan> StartAsync(string ticket, long size, string contentType, CancellationToken token)
	{
		var entry = await AcquireAsync(ticket, token);
		try
		{
			if (entry.Upload is not null)
			{
				throw new TicketException(409, "The upload has already started.");
			}

			if (size is < 0 or > ObjectUpload.MaxLength)
			{
				throw new TicketException(400, "Invalid upload size.");
			}

			if (contentType is not { Length: > 0 and <= 255 } || contentType.Any(c => c is < ' ' or > '~') ||
				!MediaTypeHeaderValue.TryParse(contentType, out var type) || type.MediaType!.Contains('*', StringComparison.Ordinal))
			{
				throw new TicketException(400, "Invalid content type.");
			}

			try
			{
				entry.Upload = await uploads.StartAsync(entry.Client, entry.Key, size, contentType, token);
				token.ThrowIfCancellationRequested();
			}
			catch
			{
				await CloseAsync(ticket, entry);
				throw;
			}

			entry.Signed = new BitArray(entry.Upload.Parts.Count);
			entry.Expires = timeProvider.GetUtcNow().AddHours(1);
			return new UploadPlan(ObjectUpload.PartSize, entry.Upload.Parts.Count);
		}
		finally
		{
			entry.Gate.Release();
		}
	}

	public async Task<SignedUploadPart> SignAsync(string ticket, int number, CancellationToken token)
	{
		var entry = await AcquireAsync(ticket, token);
		try
		{
			var upload = entry.Started;
			if (number < 1 || number > upload.Parts.Count)
			{
				throw new TicketException(400, "Invalid part number.");
			}

			var part = await uploads.SignAsync(entry.Client, upload, number, createOnly: true);
			entry.Signed![number - 1] = true;
			entry.Expires = timeProvider.GetUtcNow().AddHours(1);
			return part;
		}
		finally
		{
			entry.Gate.Release();
		}
	}

	public async Task<UploadResult> CompleteAsync(string ticket, string[] etags, string sha256, CancellationToken token)
	{
		var entry = await AcquireAsync(ticket, token);
		try
		{
			var upload = entry.Started;
			if (sha256 is not { Length: 64 } || !sha256.All(char.IsAsciiHexDigit))
			{
				throw new TicketException(400, "Invalid SHA-256 digest.");
			}

			if (etags is null || etags.Length != upload.Parts.Count ||
				etags.Any(tag => string.IsNullOrWhiteSpace(tag) || tag.Any(char.IsControl)))
			{
				throw new TicketException(400, "Expected one ETag per part, in part order.");
			}

			if (!entry.Signed!.HasAllSet())
			{
				throw new TicketException(409, "Not all upload parts have been requested.");
			}

			// A lost completion response is ambiguous. Never allow another commit with this ticket.
			try
			{
				await uploads.CompleteAsync(entry.Client, upload, etags, createOnly: true, token);
				entry.Upload = null;
				return new UploadResult(entry.Key, sha256.ToUpperInvariant(), upload.Length);
			}
			finally
			{
				await CloseAsync(ticket, entry);
			}
		}
		finally
		{
			entry.Gate.Release();
		}
	}

	public async Task AbortAsync(string ticket, CancellationToken token)
	{
		var entry = await AcquireAsync(ticket, token);
		try
		{
			await CloseAsync(ticket, entry);
		}
		finally
		{
			entry.Gate.Release();
		}
	}

	// Do not hold a client's gate while receiving a request body. AcquireAsync rechecks after parsing.
	internal async Task CheckAdmissionAsync(string ticket, CancellationToken token)
	{
		var entry = await AcquireAsync(ticket, token);
		entry.Gate.Release();
	}

	private async Task<Entry> AcquireAsync(string ticket, CancellationToken token)
	{
		Entry entry;
		lock (sync)
		{
			if (stopping || !entries.TryGetValue(ticket, out entry!))
			{
				throw InvalidTicket();
			}
		}

		await entry.Gate.WaitAsync(token);
		try
		{
			// An earlier request or the reaper may have consumed it while we waited.
			if (entry.Closed || timeProvider.GetUtcNow() >= entry.Expires)
			{
				await CloseAsync(ticket, entry);
				throw InvalidTicket();
			}

			return entry;
		}
		catch
		{
			entry.Gate.Release();
			throw;
		}

		static TicketException InvalidTicket() => new(401, "Invalid or expired upload ticket.");
	}

	private async Task CloseAsync(string ticket, Entry entry)
	{
		if (entry.Closed)
		{
			return;
		}

		entry.Closed = true;
		try
		{
			if (entry.Upload is { UploadId: not null } upload)
			{
				CancellationToken deadline;
				lock (sync)
				{
					if (shutdownDeadline.IsCancellationRequested)
					{
						return;
					}

					deadline = shutdownDeadline.Token;
				}

				await uploads.AbortAsync(entry.Client, upload, deadline);
			}
		}
		catch (OperationCanceledException) when (shutdownDeadline.IsCancellationRequested)
		{
			// Storage expires abandoned multipart uploads.
		}
		finally
		{
			lock (sync)
			{
				entries.Remove(ticket);
			}

			entry.Client.Dispose();
		}
	}

	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
		using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), timeProvider);
		while (await timer.WaitForNextTickAsync(stoppingToken))
		{
			await CleanupAsync();
		}
	}

	public override void Dispose()
	{
		base.Dispose();
		lock (sync)
		{
			shutdownDeadline.Dispose();
		}
	}

	public override async Task StopAsync(CancellationToken cancellationToken)
	{
		using var registration = cancellationToken.Register(shutdownDeadline.Cancel);
		KeyValuePair<string, Entry>[] snapshot;
		lock (sync)
		{
			stopping = true;
			snapshot = entries.ToArray();
		}

		// Start every close before waiting for the reaper or another client. If a storage call
		// outlives the deadline its gate still protects the client until it is safe to dispose.
		var cleanup = Task.WhenAll(snapshot.Select(pair => CleanupEntryAsync(pair, shutdown: true)));
		await base.StopAsync(cancellationToken);
		try
		{
			await cleanup.WaitAsync(cancellationToken);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			shutdownDeadline.Cancel();
		}
	}

	internal async Task CleanupAsync()
	{
		KeyValuePair<string, Entry>[] snapshot;
		lock (sync)
		{
			snapshot = entries.ToArray();
		}

		foreach (var pair in snapshot)
		{
			await CleanupEntryAsync(pair, shutdown: false);
		}
	}

	private async Task CleanupEntryAsync(KeyValuePair<string, Entry> pair, bool shutdown)
	{
		var (ticket, entry) = pair;
		if (!await entry.Gate.WaitAsync(shutdown ? Timeout.Infinite : 0))
		{
			return;
		}

		try
		{
			if (shutdown || timeProvider.GetUtcNow() >= entry.Expires)
			{
				await CloseAsync(ticket, entry);
			}
		}
		finally
		{
			entry.Gate.Release();
		}
	}
}
