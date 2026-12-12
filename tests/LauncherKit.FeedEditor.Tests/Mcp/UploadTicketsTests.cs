using Amazon.S3;
using LauncherKit.FeedEditor.Mcp;
using LauncherKit.FeedEditor.Storage;

namespace LauncherKit.FeedEditor.Tests.Mcp;

[TestFixture]
public sealed class UploadTicketsTests
{
	private const string Key = "Mods/Тест [1].7z";
	private const string ContentType = "application/octet-stream";
	private const string Digest = "abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789";

	[Test]
	public async Task PrepareAsync_ShutdownDuringProbe_RejectsLateTicketAndDisposesClient()
	{
		var mocker = new AutoMocker(MockBehavior.Strict);
		var probe = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var client = mocker.GetMock<IAmazonS3>();
		client.Setup(c => c.Dispose());
		mocker.GetMock<IObjectUploadService>().Setup(s => s.EnsureMissingAsync(client.Object, Key, default)).Returns(probe.Task);
		using var tickets = mocker.CreateInstance<UploadTickets>();

		var preparing = tickets.PrepareAsync(client.Object, Key, default);
		await tickets.StopAsync(default);
		probe.SetResult();

		await AssertStatusAsync(409, () => preparing);
		client.Verify(c => c.Dispose(), Times.Once);
	}

	[Test]
	public async Task StartAsync_ExpiredWithoutSweep_RejectsBeforeStorage()
	{
		var mocker = new AutoMocker(MockBehavior.Strict);
		var (tickets, clock, client, _) = Create(mocker);
		using var service = tickets;
		var ticket = await tickets.PrepareAsync(client.Object, Key, default);

		clock.Advance(TimeSpan.FromMinutes(5));

		await AssertStatusAsync(401, () => tickets.StartAsync(ticket, 1, ContentType, default));
		mocker.GetMock<IAmazonS3>().Verify(c => c.Dispose(), Times.Once);
	}

	[Test]
	public async Task SignAsync_LastSuccessfulRequestExtendsIdleTimeout_InvalidRequestsDoNot()
	{
		var mocker = new AutoMocker(MockBehavior.Strict);
		var (tickets, clock, client, upload) = Create(mocker);
		using var service = tickets;
		var ticket = await tickets.PrepareAsync(client.Object, Key, default);
		await tickets.StartAsync(ticket, upload.Length, ContentType, default);
		clock.Advance(TimeSpan.FromMinutes(59));
		await tickets.SignAsync(ticket, 2, default);
		clock.Advance(TimeSpan.FromMinutes(59));
		await tickets.CleanupAsync();
		await AssertStatusAsync(400, () => tickets.SignAsync(ticket, 3, default));

		clock.Advance(TimeSpan.FromMinutes(1));
		await tickets.CleanupAsync();

		mocker.GetMock<IObjectUploadService>().Verify(s => s.AbortAsync(client.Object, upload, It.IsAny<CancellationToken>()), Times.Once);
		mocker.GetMock<IAmazonS3>().Verify(c => c.Dispose(), Times.Once);
		await AssertStatusAsync(401, () => tickets.SignAsync(ticket, 1, default));
	}

	[Test]
	public async Task CompleteAsync_InvalidTransitionsAndInputs_OnlyCommitsOrderedPartsOnce()
	{
		var mocker = new AutoMocker(MockBehavior.Strict);
		var (tickets, _, client, upload) = Create(mocker);
		using var service = tickets;
		var ticket = await tickets.PrepareAsync(client.Object, Key, default);
		string[] tags = ["first", "second"];
		mocker.GetMock<IObjectUploadService>().Setup(s => s.CompleteAsync(client.Object, upload, tags, true, default))
			.Returns(Task.CompletedTask);

		await AssertStatusAsync(409, () => tickets.SignAsync(ticket, 1, default));
		await AssertStatusAsync(400, () => tickets.StartAsync(ticket, -1, ContentType, default));
		await AssertStatusAsync(400, () => tickets.StartAsync(ticket, ObjectUpload.MaxLength + 1, ContentType, default));
		await AssertStatusAsync(400, () => tickets.StartAsync(ticket, upload.Length, "text/plain\r\nX: value", default));
		await tickets.StartAsync(ticket, upload.Length, ContentType, default);
		await AssertStatusAsync(409, () => tickets.StartAsync(ticket, upload.Length, ContentType, default));
		await tickets.SignAsync(ticket, 2, default);
		await tickets.SignAsync(ticket, 2, default);
		await AssertStatusAsync(409, () => tickets.CompleteAsync(ticket, tags, Digest, default));
		await tickets.SignAsync(ticket, 1, default);
		await AssertStatusAsync(400, () => tickets.CompleteAsync(ticket, tags, new string('z', 64), default));
		await AssertStatusAsync(400, () => tickets.CompleteAsync(ticket, ["first"], Digest, default));
		await AssertStatusAsync(400, () => tickets.CompleteAsync(ticket, ["first", " "], Digest, default));
		var result = await tickets.CompleteAsync(ticket, tags, Digest, default);

		Assert.That(result, Is.EqualTo(new UploadResult(Key, Digest.ToUpperInvariant(), upload.Length)));
		await AssertStatusAsync(401, () => tickets.CompleteAsync(ticket, tags, Digest, default));
		mocker.GetMock<IObjectUploadService>().Verify(s => s.CompleteAsync(client.Object, upload, tags, true, default), Times.Once);
		mocker.GetMock<IObjectUploadService>().Verify(s => s.AbortAsync(client.Object, upload, It.IsAny<CancellationToken>()), Times.Never);
		mocker.GetMock<IAmazonS3>().Verify(c => c.Dispose(), Times.Once);
	}

	[Test]
	public async Task CompleteAsync_CancelledCommitRacingExpiryAndAbort_AbortsOnceAndRejectsWaiters()
	{
		var mocker = new AutoMocker(MockBehavior.Strict);
		var (tickets, clock, client, upload) = Create(mocker);
		using var service = tickets;
		var ticket = await tickets.PrepareAsync(client.Object, Key, default);
		await tickets.StartAsync(ticket, upload.Length, ContentType, default);
		await tickets.SignAsync(ticket, 1, default);
		await tickets.SignAsync(ticket, 2, default);
		var commit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		using var cancellation = new CancellationTokenSource();
		string[] tags = ["first", "second"];
		mocker.GetMock<IObjectUploadService>().Setup(s => s.CompleteAsync(client.Object, upload, tags, true, cancellation.Token))
			.Returns(commit.Task);

		var completing = tickets.CompleteAsync(ticket, tags, Digest, cancellation.Token);
		var aborting = tickets.AbortAsync(ticket, default);
		clock.Advance(TimeSpan.FromHours(2));
		await tickets.CleanupAsync();
		mocker.GetMock<IAmazonS3>().Verify(c => c.Dispose(), Times.Never);
		await cancellation.CancelAsync();
		commit.SetCanceled(cancellation.Token);

		await Assert.CatchAsync<OperationCanceledException>(() => completing);
		await AssertStatusAsync(401, () => aborting);
		mocker.GetMock<IObjectUploadService>().Verify(s => s.AbortAsync(client.Object, upload, It.IsAny<CancellationToken>()), Times.Once);
		mocker.GetMock<IAmazonS3>().Verify(c => c.Dispose(), Times.Once);
	}

	[Test]
	public async Task StopAsync_IndependentPreparedAndStartedTickets_ReleasesBothAndAbortsOnlyStartedUpload()
	{
		var mocker = new AutoMocker(MockBehavior.Strict);
		var (tickets, _, client, upload) = Create(mocker);
		using var service = tickets;
		var other = new AutoMocker(MockBehavior.Strict).GetMock<IAmazonS3>();
		other.Setup(c => c.Dispose());
		mocker.GetMock<IObjectUploadService>().Setup(s => s.EnsureMissingAsync(other.Object, "other", default))
			.Returns(Task.CompletedTask);
		var first = await tickets.PrepareAsync(client.Object, Key, default);
		var second = await tickets.PrepareAsync(other.Object, "other", default);
		await tickets.StartAsync(first, upload.Length, ContentType, default);
		await AssertStatusAsync(409, () => tickets.SignAsync(second, 1, default));
		await tickets.SignAsync(first, 1, default);

		await tickets.StopAsync(default);

		mocker.GetMock<IObjectUploadService>().Verify(s => s.AbortAsync(client.Object, upload, It.IsAny<CancellationToken>()), Times.Once);
		mocker.GetMock<IAmazonS3>().Verify(c => c.Dispose(), Times.Once);
		other.Verify(c => c.Dispose(), Times.Once);
	}

	[TestCase(true)]
	[TestCase(false)]
	public async Task StopAsync_DeadlineDuringStorageCall_DisposesOnlyAfterCallFinishes(bool alreadyAborting)
	{
		var mocker = new AutoMocker(MockBehavior.Strict);
		var (tickets, _, client, upload) = Create(mocker);
		using var service = tickets;
		var ticket = await tickets.PrepareAsync(client.Object, Key, default);
		await tickets.StartAsync(ticket, upload.Length, ContentType, default);
		var abort = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var disposed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		client.Setup(c => c.Dispose()).Callback(() => disposed.SetResult());
		CancellationToken cleanup = default;
		mocker.GetMock<IObjectUploadService>().Setup(s => s.AbortAsync(client.Object, upload, It.IsAny<CancellationToken>()))
			.Returns((IAmazonS3 _, ObjectUpload _, CancellationToken token) =>
			{
				cleanup = token;
				return abort.Task;
			});
		using var deadline = new CancellationTokenSource();

		var request = alreadyAborting ? tickets.AbortAsync(ticket, default) : Task.CompletedTask;
		var stopping = tickets.StopAsync(deadline.Token);
		await deadline.CancelAsync();
		await stopping.WaitAsync(TimeSpan.FromSeconds(5));

		Assert.That(cleanup.IsCancellationRequested, Is.True);
		client.Verify(c => c.Dispose(), Times.Never);
		abort.SetCanceled(cleanup);
		await request;
		await disposed.Task.WaitAsync(TimeSpan.FromSeconds(5));
		client.Verify(c => c.Dispose(), Times.Once);
	}

	private static async Task AssertStatusAsync(int statusCode, Func<Task> action)
	{
		var error = await Assert.ThrowsAsync<TicketException>(action);
		Assert.That(error!.StatusCode, Is.EqualTo(statusCode));
	}

	private static (UploadTickets Tickets, Clock Clock, Mock<IAmazonS3> Client, ObjectUpload Upload) Create(AutoMocker mocker)
	{
		var clock = new Clock();
		mocker.Use<TimeProvider>(clock);
		var client = mocker.GetMock<IAmazonS3>();
		client.Setup(c => c.Dispose());
		const long size = ObjectUpload.PartSize;
		var upload = new ObjectUpload(Key, size + 1, ContentType, "multipart", [new(1, 0, size), new(2, size, 1)]);
		var storage = mocker.GetMock<IObjectUploadService>();
		storage.Setup(s => s.EnsureMissingAsync(client.Object, Key, default)).Returns(Task.CompletedTask);
		storage.Setup(s => s.StartAsync(client.Object, Key, upload.Length, ContentType, default)).ReturnsAsync(upload);
		storage.Setup(s => s.SignAsync(client.Object, upload, It.IsAny<int>(), true))
			.ReturnsAsync(new SignedUploadPart(new Uri("https://storage.test/part"), new Dictionary<string, string>()));
		storage.Setup(s => s.AbortAsync(client.Object, upload, It.Is<CancellationToken>(t => !t.IsCancellationRequested))).Returns(Task.CompletedTask);
		return (mocker.CreateInstance<UploadTickets>(), clock, client, upload);
	}

	private sealed class Clock : TimeProvider
	{
		private DateTimeOffset now = DateTimeOffset.UnixEpoch;
		public override DateTimeOffset GetUtcNow() => now;
		public void Advance(TimeSpan duration) => now += duration;
	}
}
