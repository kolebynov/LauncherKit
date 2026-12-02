using System.Net;
using LauncherKit.Desktop.Controls;
using LauncherKit.TestSupport;
using Polly.Timeout;
using RichardSzalay.MockHttp;

namespace LauncherKit.Desktop.Tests.Controls;

[TestFixture]
public sealed class MarkdownImagePathResolverTests
{
	private static readonly byte[] Body = [1, 2, 3];

	private static readonly Exception[] TransportFailures =
		[new HttpRequestException("refused"), new TimeoutRejectedException(), new TaskCanceledException()];

	[Test]
	public async Task ResolveImageResource_AbsoluteHttpUrl_DownloadsWithImageClient()
	{
		// Arrange
		using var http = MockHttpClientFactory.StrictHandler();
		http.Expect(HttpMethod.Get, "https://img.test/a.png").Respond("image/png", new MemoryStream(Body));
		var sut = new MarkdownImagePathResolver(() => new HttpClient(http, disposeHandler: false));

		// Act
		await using var stream = await sut.ResolveImageResource("https://img.test/a.png");

		// Assert
		Assert.That(await ReadAll(stream), Is.EqualTo(Body));
		http.VerifyNoOutstandingExpectation();
	}

	[Test]
	public async Task ResolveImageResource_RelativeToRemoteDocument_DownloadsWithImageClient()
	{
		// Arrange
		using var http = MockHttpClientFactory.StrictHandler();
		http.Expect(HttpMethod.Get, "https://feed.test/Changelogs/img/a.png").Respond("image/png", new MemoryStream(Body));
		var sut = new MarkdownImagePathResolver(() => new HttpClient(http, disposeHandler: false))
		{
			AssetPathRoot = "https://feed.test/Changelogs/first.md",
		};

		// Act
		await using var stream = await sut.ResolveImageResource("img/a.png");

		// Assert
		Assert.That(await ReadAll(stream), Is.EqualTo(Body));
		http.VerifyNoOutstandingExpectation();
	}

	[Test]
	public async Task ResolveImageResource_ErrorStatus_ReturnsNull()
	{
		// Arrange
		using var http = MockHttpClientFactory.StrictHandler();
		http.Expect(HttpMethod.Get, "https://img.test/a.png").Respond(HttpStatusCode.NotFound, "text/html", "<html>Not Found</html>");
		var sut = new MarkdownImagePathResolver(() => new HttpClient(http, disposeHandler: false));

		// Act
		var stream = await sut.ResolveImageResource("https://img.test/a.png");

		// Assert
		Assert.That(stream, Is.Null);
	}

	[Test]
	public async Task ResolveImageResource_AbsoluteUrlErrorUnderRemoteDocument_RequestsOnceAndReturnsNull()
	{
		// Arrange
		using var http = MockHttpClientFactory.StrictHandler();
		var request = http.When(HttpMethod.Get, "https://img.test/a.png").Respond(HttpStatusCode.NotFound);
		var sut = new MarkdownImagePathResolver(() => new HttpClient(http, disposeHandler: false))
		{
			AssetPathRoot = "https://feed.test/Changelogs/first.md",
		};

		// Act
		var stream = await sut.ResolveImageResource("https://img.test/a.png");

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(stream, Is.Null);
			Assert.That(http.GetMatchCount(request), Is.EqualTo(1));
		});
	}

	[TestCaseSource(nameof(TransportFailures))]
	public async Task ResolveImageResource_TransportFailure_RequestsOnceAndReturnsNull(Exception failure)
	{
		// Arrange
		using var http = MockHttpClientFactory.StrictHandler();
		var request = http.When(HttpMethod.Get, "https://img.test/a.png").Throw(failure);
		var sut = new MarkdownImagePathResolver(() => new HttpClient(http, disposeHandler: false))
		{
			AssetPathRoot = "https://feed.test/Changelogs/first.md",
		};

		// Act
		var stream = await sut.ResolveImageResource("https://img.test/a.png");

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(stream, Is.Null);
			Assert.That(http.GetMatchCount(request), Is.EqualTo(1));
		});
	}

	[Test]
	public async Task ResolveImageResource_LocalFiles_OpensThemWithoutHttp()
	{
		// Arrange
		var directory = Directory.CreateTempSubdirectory();
		try
		{
			var file = Path.Combine(directory.FullName, "local.png");
			await File.WriteAllBytesAsync(file, Body);
			var sut = new MarkdownImagePathResolver(() => throw new InvalidOperationException("Unexpected image request"))
			{
				AssetPathRoot = directory.FullName,
			};

			// Act
			await using var absolute = await sut.ResolveImageResource(file);
			await using var relative = await sut.ResolveImageResource("local.png");

			// Assert
			Assert.Multiple(async () =>
			{
				Assert.That(await ReadAll(absolute), Is.EqualTo(Body));
				Assert.That(await ReadAll(relative), Is.EqualTo(Body));
			});
		}
		finally
		{
			directory.Delete(recursive: true);
		}
	}

	private static async Task<byte[]> ReadAll(Stream? stream)
	{
		Assert.That(stream, Is.Not.Null);
		using var memory = new MemoryStream();
		await stream!.CopyToAsync(memory);
		return memory.ToArray();
	}
}
