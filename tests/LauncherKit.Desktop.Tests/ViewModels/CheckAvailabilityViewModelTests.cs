using LauncherKit.Core.Services.Abstractions;
using LauncherKit.Desktop.ViewModels;
using LauncherKit.Infrastructure;

namespace LauncherKit.Desktop.Tests.ViewModels;

[TestFixture]
public sealed class CheckAvailabilityViewModelTests
{
	[Test]
	public async Task FinishCommand_BeforeCheckCompletes_CannotExecute()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		var check = new TaskCompletionSource<FeedAvailabilityCheckResult>();
		mocker.GetMock<IFeedAvailabilityChecker>().Setup(x => x.CheckFeed(It.IsAny<CancellationToken>())).Returns(check.Task);
		mocker.Use<Func<CancellationToken, Task>>(_ => Task.CompletedTask);
		var sut = mocker.CreateInstance<CheckAvailabilityViewModel>();

		// Act
		var execution = sut.CheckAvailabilityCommand.ExecuteAsync(null);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(sut.FinishCommand.CanExecute(null), Is.False);
			Assert.That(sut.IsAvailable, Is.False);
			Assert.That(sut.IsProxySuccess, Is.False);
			Assert.That(sut.CanRetry, Is.False);
		});
		check.SetResult(FeedAvailabilityCheckResult.Main.Instance);
		await execution;
	}

	[Test]
	public async Task CheckAvailability_MainResult_SetsSuccessAvailableWithoutRetry()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.GetMock<IFeedAvailabilityChecker>()
			.Setup(x => x.CheckFeed(It.IsAny<CancellationToken>())).ReturnsAsync(FeedAvailabilityCheckResult.Main.Instance);
		mocker.Use<Func<CancellationToken, Task>>(_ => Task.CompletedTask);
		var sut = mocker.CreateInstance<CheckAvailabilityViewModel>();

		// Act
		await sut.CheckAvailabilityCommand.ExecuteAsync(null);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(sut.CheckStatus, Is.EqualTo(CheckAvailabilityStatus.Success));
			Assert.That(sut.IsAvailable, Is.True);
			Assert.That(sut.IsUnavailable, Is.False);
			Assert.That(sut.IsProxySuccess, Is.False);
			Assert.That(sut.CanRetry, Is.False);
			Assert.That(sut.FinishCommand.CanExecute(null), Is.True);
		});
	}

	[Test]
	public async Task CheckAvailability_ProxyResult_SetsProxySuccessAvailableAndRetryable()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.GetMock<IFeedAvailabilityChecker>()
			.Setup(x => x.CheckFeed(It.IsAny<CancellationToken>())).ReturnsAsync(FeedAvailabilityCheckResult.Proxy.Instance);
		mocker.Use<Func<CancellationToken, Task>>(_ => Task.CompletedTask);
		var sut = mocker.CreateInstance<CheckAvailabilityViewModel>();

		// Act
		await sut.CheckAvailabilityCommand.ExecuteAsync(null);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(sut.CheckStatus, Is.EqualTo(CheckAvailabilityStatus.ProxySuccess));
			Assert.That(sut.IsAvailable, Is.True);
			Assert.That(sut.IsUnavailable, Is.False);
			Assert.That(sut.IsProxySuccess, Is.True);
			Assert.That(sut.CanRetry, Is.True);
			Assert.That(sut.FinishCommand.CanExecute(null), Is.True);
		});
	}

	[Test]
	public async Task CheckAvailability_UnavailableResult_SetsFailedUnavailableAndRetryable()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.GetMock<IFeedAvailabilityChecker>()
			.Setup(x => x.CheckFeed(It.IsAny<CancellationToken>())).ReturnsAsync(FeedAvailabilityCheckResult.Unavailable.Instance);
		mocker.Use<Func<CancellationToken, Task>>(_ => Task.CompletedTask);
		var sut = mocker.CreateInstance<CheckAvailabilityViewModel>();

		// Act
		await sut.CheckAvailabilityCommand.ExecuteAsync(null);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(sut.CheckStatus, Is.EqualTo(CheckAvailabilityStatus.Failed));
			Assert.That(sut.IsAvailable, Is.False);
			Assert.That(sut.IsUnavailable, Is.True);
			Assert.That(sut.IsProxySuccess, Is.False);
			Assert.That(sut.CanRetry, Is.True);
			Assert.That(sut.FinishCommand.CanExecute(null), Is.True);
		});
	}

	[Test]
	public async Task CheckAvailability_RetryAfterProxySuccess_HidesStaleProxyFactsWhileChecking()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		var retryCheck = new TaskCompletionSource<FeedAvailabilityCheckResult>();
		var results = new Queue<Task<FeedAvailabilityCheckResult>>(
		[
			Task.FromResult<FeedAvailabilityCheckResult>(FeedAvailabilityCheckResult.Proxy.Instance),
			retryCheck.Task,
		]);
		mocker.GetMock<IFeedAvailabilityChecker>()
			.Setup(x => x.CheckFeed(It.IsAny<CancellationToken>()))
			.Returns(() => results.Dequeue());
		mocker.Use<Func<CancellationToken, Task>>(_ => Task.CompletedTask);
		var sut = mocker.CreateInstance<CheckAvailabilityViewModel>();
		await sut.CheckAvailabilityCommand.ExecuteAsync(null);
		Assert.That(sut.IsProxySuccess, Is.True);

		// Act
		var retry = sut.CheckAvailabilityCommand.ExecuteAsync(null);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(sut.CheckStatus, Is.EqualTo(CheckAvailabilityStatus.InProgress));
			Assert.That(sut.IsProxySuccess, Is.False);
			Assert.That(sut.IsAvailable, Is.False);
			Assert.That(sut.CanRetry, Is.False);
			Assert.That(sut.FinishCommand.CanExecute(null), Is.False);
		});
		retryCheck.SetResult(FeedAvailabilityCheckResult.Main.Instance);
		await retry;
		Assert.Multiple(() =>
		{
			Assert.That(sut.CheckStatus, Is.EqualTo(CheckAvailabilityStatus.Success));
			Assert.That(sut.IsProxySuccess, Is.False);
			Assert.That(sut.IsAvailable, Is.True);
			Assert.That(sut.CanRetry, Is.False);
		});
	}

	[Test]
	public async Task CheckAvailability_RetryAfterFailureSucceedsOnProxy_BecomesAvailableAndFinishable()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		var results = new Queue<Task<FeedAvailabilityCheckResult>>(
		[
			Task.FromResult<FeedAvailabilityCheckResult>(FeedAvailabilityCheckResult.Unavailable.Instance),
			Task.FromResult<FeedAvailabilityCheckResult>(FeedAvailabilityCheckResult.Proxy.Instance),
		]);
		mocker.GetMock<IFeedAvailabilityChecker>()
			.Setup(x => x.CheckFeed(It.IsAny<CancellationToken>()))
			.Returns(() => results.Dequeue());
		mocker.Use<Func<CancellationToken, Task>>(_ => Task.CompletedTask);
		var sut = mocker.CreateInstance<CheckAvailabilityViewModel>();
		await sut.CheckAvailabilityCommand.ExecuteAsync(null);
		Assert.That(sut.IsUnavailable, Is.True);

		// Act
		await sut.CheckAvailabilityCommand.ExecuteAsync(null);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(sut.CheckStatus, Is.EqualTo(CheckAvailabilityStatus.ProxySuccess));
			Assert.That(sut.IsAvailable, Is.True);
			Assert.That(sut.IsUnavailable, Is.False);
			Assert.That(sut.IsProxySuccess, Is.True);
			Assert.That(sut.CanRetry, Is.True);
			Assert.That(sut.FinishCommand.CanExecute(null), Is.True);
		});
	}

	[Test]
	public async Task Deactivate_WhileCheckPending_CancelsCheckWithoutStaleResult()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		var started = new TaskCompletionSource<CancellationToken>();
		mocker.GetMock<IFeedAvailabilityChecker>()
			.Setup(x => x.CheckFeed(It.IsAny<CancellationToken>()))
			.Returns(async (CancellationToken cancellationToken) =>
			{
				started.SetResult(cancellationToken);
				await Task.Delay(Timeout.Infinite, cancellationToken);
				return FeedAvailabilityCheckResult.Main.Instance;
			});
		mocker.Use<Func<CancellationToken, Task>>(_ => Task.CompletedTask);
		var sut = mocker.CreateInstance<CheckAvailabilityViewModel>();
		var activation = await sut.Activator.Activate(CancellationToken.None);
		var token = await started.Task;
		Assert.That(sut.CheckStatus, Is.EqualTo(CheckAvailabilityStatus.InProgress));

		// Act
		activation.Dispose();
		await sut.CheckAvailabilityCommand.ExecutionTask!;

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(token.IsCancellationRequested, Is.True);
			Assert.That(sut.CheckStatus, Is.EqualTo(CheckAvailabilityStatus.InProgress));
			Assert.That(sut.IsAvailable, Is.False);
			Assert.That(sut.IsUnavailable, Is.False);
			Assert.That(sut.CanRetry, Is.False);
		});
	}

	[Test]
	public async Task Reactivate_WhilePreviousCheckUnwinds_StartsFreshAndIgnoresLateResult()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		var firstCheck = new TaskCompletionSource<FeedAvailabilityCheckResult>();
		var secondCheck = new TaskCompletionSource<FeedAvailabilityCheckResult>();
		var checks = new Queue<Task<FeedAvailabilityCheckResult>>([firstCheck.Task, secondCheck.Task]);
		var tokens = new List<CancellationToken>();
		mocker.GetMock<IFeedAvailabilityChecker>()
			.Setup(x => x.CheckFeed(It.IsAny<CancellationToken>()))
			.Returns((CancellationToken cancellationToken) =>
			{
				tokens.Add(cancellationToken);
				return checks.Dequeue();
			});
		mocker.Use<Func<CancellationToken, Task>>(_ => Task.CompletedTask);
		var sut = mocker.CreateInstance<CheckAvailabilityViewModel>();
		var firstActivation = await sut.Activator.Activate(CancellationToken.None);
		var firstExecution = sut.CheckAvailabilityCommand.ExecutionTask!;

		// Act: leave while first pending, return before it unwinds
		firstActivation.Dispose();
		var secondActivation = await sut.Activator.Activate(CancellationToken.None);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(tokens, Has.Count.EqualTo(2));
			Assert.That(tokens[0].IsCancellationRequested, Is.True);
			Assert.That(tokens[1].IsCancellationRequested, Is.False);
			Assert.That(sut.CheckStatus, Is.EqualTo(CheckAvailabilityStatus.InProgress));
			Assert.That(sut.CheckAvailabilityCommand.ExecutionTask, Is.Not.SameAs(firstExecution));
		});

		secondCheck.SetResult(FeedAvailabilityCheckResult.Main.Instance);
		await sut.CheckAvailabilityCommand.ExecutionTask!;
		Assert.That(sut.CheckStatus, Is.EqualTo(CheckAvailabilityStatus.Success));

		// A stale proxy result from the canceled check must not overwrite main success.
		firstCheck.SetResult(FeedAvailabilityCheckResult.Proxy.Instance);
		await firstExecution;
		Assert.Multiple(() =>
		{
			Assert.That(sut.CheckStatus, Is.EqualTo(CheckAvailabilityStatus.Success));
			Assert.That(sut.IsProxySuccess, Is.False);
			Assert.That(sut.CanRetry, Is.False);
			Assert.That(sut.FinishCommand.CanExecute(null), Is.True);
		});
		secondActivation.Dispose();
	}

	[Test]
	public async Task Retry_AfterCancelledCheck_StartsFreshAndCompletesNormally()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		var firstCheck = new TaskCompletionSource<FeedAvailabilityCheckResult>();
		var checks = new Queue<Task<FeedAvailabilityCheckResult>>(
		[
			firstCheck.Task,
			Task.FromResult<FeedAvailabilityCheckResult>(FeedAvailabilityCheckResult.Proxy.Instance),
			Task.FromResult<FeedAvailabilityCheckResult>(FeedAvailabilityCheckResult.Main.Instance),
		]);
		var tokens = new List<CancellationToken>();
		mocker.GetMock<IFeedAvailabilityChecker>()
			.Setup(x => x.CheckFeed(It.IsAny<CancellationToken>()))
			.Returns((CancellationToken cancellationToken) =>
			{
				tokens.Add(cancellationToken);
				return checks.Dequeue();
			});
		mocker.Use<Func<CancellationToken, Task>>(_ => Task.CompletedTask);
		var sut = mocker.CreateInstance<CheckAvailabilityViewModel>();
		var activation = await sut.Activator.Activate(CancellationToken.None);
		var firstExecution = sut.CheckAvailabilityCommand.ExecutionTask!;
		activation.Dispose();
		firstCheck.SetResult(FeedAvailabilityCheckResult.Unavailable.Instance);
		await firstExecution;
		Assert.That(sut.IsUnavailable, Is.False);

		// Act
		await sut.CheckAvailabilityCommand.ExecuteAsync(null);
		Assert.That(sut.CheckStatus, Is.EqualTo(CheckAvailabilityStatus.ProxySuccess));
		await sut.CheckAvailabilityCommand.ExecuteAsync(null);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(tokens, Has.Count.EqualTo(3));
			Assert.That(tokens[0].IsCancellationRequested, Is.True);
			Assert.That(tokens[2].IsCancellationRequested, Is.False);
			Assert.That(sut.CheckStatus, Is.EqualTo(CheckAvailabilityStatus.Success));
			Assert.That(sut.IsAvailable, Is.True);
			Assert.That(sut.FinishCommand.CanExecute(null), Is.True);
		});
	}

	[Test]
	public async Task Finish_AfterCheck_FinishesOnceForEveryCheckResult()
	{
		// Act / Assert
		await AssertFinishesOnce(FeedAvailabilityCheckResult.Main.Instance);
		await AssertFinishesOnce(FeedAvailabilityCheckResult.Proxy.Instance);
		await AssertFinishesOnce(FeedAvailabilityCheckResult.Unavailable.Instance);

		static async Task AssertFinishesOnce(FeedAvailabilityCheckResult result)
		{
			var finishes = 0;
			var mocker = new AutoMocker(MockBehavior.Strict);
			mocker.GetMock<IFeedAvailabilityChecker>().Setup(x => x.CheckFeed(It.IsAny<CancellationToken>())).ReturnsAsync(result);
			mocker.Use<Func<CancellationToken, Task>>(_ =>
			{
				finishes++;
				return Task.CompletedTask;
			});
			var sut = mocker.CreateInstance<CheckAvailabilityViewModel>();
			await sut.CheckAvailabilityCommand.ExecuteAsync(null);

			await sut.FinishCommand.ExecuteAsync(null);

			Assert.That(finishes, Is.EqualTo(1), result.ToString());
		}
	}
}
