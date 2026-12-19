using LauncherKit.Core.Services;
using LauncherKit.Core.Services.Abstractions;

namespace LauncherKit.Core.Tests.TestSupport;

internal static class DownloadServerFallbackStubs
{
	/// <summary>
	/// Configures the fallback to run operations returning <typeparamref name="T"/> once, with <paramref name="baseUri"/>.
	/// </summary>
	public static void SingleServer<T>(AutoMocker mocker, Uri baseUri) =>
		mocker.GetMock<IDownloadServerFallback>()
			.Setup(x => x.Execute(
				It.IsAny<string>(), It.IsAny<Func<Uri, CancellationToken, Task<T>>>(), It.IsAny<DownloadServer?>(),
				It.IsAny<CancellationToken>()))
			.Returns(async (string _, Func<Uri, CancellationToken, Task<T>> operation, DownloadServer? _,
				CancellationToken cancellationToken) =>
				new DownloadServerResult<T>(await operation(baseUri, cancellationToken), DownloadServer.Main));

	/// <summary>
	/// Configures the main-first availability check to run its operation once with <paramref name="baseUri"/> and report
	/// <paramref name="server"/> as the working one.
	/// </summary>
	public static void SingleCheckServer(AutoMocker mocker, DownloadServer server, Uri baseUri) =>
		mocker.GetMock<IDownloadServerFallback>()
			.Setup(x => x.Execute(
				It.IsAny<string>(), It.IsAny<Func<Uri, CancellationToken, Task<bool>>>(), DownloadServer.Main,
				It.IsAny<CancellationToken>()))
			.Returns(async (string _, Func<Uri, CancellationToken, Task<bool>> operation, DownloadServer? _,
				CancellationToken cancellationToken) =>
				new DownloadServerResult<bool>(await operation(baseUri, cancellationToken), server));
}
