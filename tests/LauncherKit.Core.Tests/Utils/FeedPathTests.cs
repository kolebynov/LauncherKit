using LauncherKit.Core.Utils;

namespace LauncherKit.Core.Tests.Utils;

[TestFixture]
public sealed class FeedPathTests
{
	private const string FeedRoot = "https://feed.test/feed/";

	[TestCase("shot.png")]
	[TestCase("Shots/1.jpg")]
	[TestCase("Shots/my screenshot.png")]
	[TestCase("Shots/мой скриншот.png")]
	[TestCase("Shots/a%20b.png")]
	[TestCase("Shots/a.b.png")]
	[TestCase("v1.2/shots/x_y-z(1).png")]
	public void TryResolve_ValidRelativePath_ResolvesThroughFeedUtils(string path)
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		var feedUtils = mocker.GetMock<IFeedUtils>();
		var root = new Uri(FeedRoot);
		var expected = new Uri(root, path);
		feedUtils.Setup(x => x.GetUri(string.Empty)).Returns(root);
		feedUtils.Setup(x => x.GetUri(path)).Returns(expected);

		// Act
		var resolved = FeedPath.TryResolve(feedUtils.Object, path, out var uri);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(resolved, Is.True);
			Assert.That(uri, Is.EqualTo(expected));
		});
		feedUtils.Verify(x => x.GetUri(string.Empty), Times.Once);
		feedUtils.Verify(x => x.GetUri(path), Times.Once);
	}

	[TestCase("Shots/a%20b.png", "Shots/a%2520b.png")]
	[TestCase("Shots/a%2Eb.png", "Shots/a%252Eb.png")]
	[TestCase("Shots/a%2520b.png", "Shots/a%252520b.png")]
	public void TryResolveObjectKey_LiteralPercent_ResolvesEscapedObjectKey(string path, string expectedPath)
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		var feedUtils = mocker.GetMock<IFeedUtils>();
		var root = new Uri(FeedRoot);
		var expected = new Uri(root, expectedPath);
		feedUtils.Setup(x => x.GetUri(string.Empty)).Returns(root);
		feedUtils.Setup(x => x.GetUri(expectedPath)).Returns(expected);

		// Act
		var resolved = FeedPath.TryResolveObjectKey(feedUtils.Object, path, out var uri);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(resolved, Is.True);
			Assert.That(uri, Is.EqualTo(expected));
		});
		feedUtils.Verify(x => x.GetUri(expectedPath), Times.Once);
		feedUtils.Verify(x => x.GetUri(path), Times.Never);
	}

	[Test]
	public void TryResolve_MarkdownPercentEscape_KeepsUriReferenceBehavior()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		var feedUtils = mocker.GetMock<IFeedUtils>();
		var root = new Uri(FeedRoot);
		var expected = new Uri("https://feed.test/feed/Mods/a%20b.md");
		feedUtils.Setup(x => x.GetUri(string.Empty)).Returns(root);
		feedUtils.Setup(x => x.GetUri("Mods/a%20b.md")).Returns(expected);

		// Act
		var resolved = FeedPath.TryResolve(feedUtils.Object, "Mods/a%20b.md", out var uri);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(resolved, Is.True);
			Assert.That(uri, Is.EqualTo(expected));
		});
		feedUtils.Verify(x => x.GetUri("Mods/a%20b.md"), Times.Once);
	}

	[TestCase("https://evil.test/Shots/a.png")]
	[TestCase("Shots/%2e%2e/a.png")]
	[TestCase("Shots%2Fa.png")]
	[TestCase("Shots/a.png?x=1")]
	public void TryResolveObjectKey_UnsafePath_ReturnsFalseWithoutResolving(string path)
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		var feedUtils = mocker.GetMock<IFeedUtils>();

		// Act
		var resolved = FeedPath.TryResolveObjectKey(feedUtils.Object, path, out var uri);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(resolved, Is.False);
			Assert.That(uri, Is.Null);
		});
		feedUtils.VerifyNoOtherCalls();
	}

	[TestCase(null)]
	[TestCase("")]
	[TestCase(" ")]
	[TestCase(" shot.png")]
	[TestCase("shot.png ")]
	[TestCase("Shots/a b.png ")]
	[TestCase("Shots/ shot.png")]
	[TestCase("Shots/shot.png /")]
	[TestCase("/shot.png")]
	[TestCase("//evil.test/shot.png")]
	[TestCase("https://evil.test/shot.png")]
	[TestCase("http://feed.test/shot.png")]
	[TestCase("file:///C:/shot.png")]
	[TestCase("C:/shots/a.png")]
	[TestCase("http:shots/a.png")]
	[TestCase("Shots\\shot.png")]
	[TestCase("Shots/\tshot.png")]
	[TestCase("Shots/\nshot.png")]
	[TestCase("Shots/\0shot.png")]
	[TestCase("Shots/../secret.png")]
	[TestCase("..")]
	[TestCase(".")]
	[TestCase("Shots/./a.png")]
	[TestCase("Shots//a.png")]
	[TestCase("Shots/")]
	[TestCase("Shots/a.png?x=1")]
	[TestCase("Shots/a.png#fragment")]
	[TestCase("Shots/%2e%2e/secret.png")]
	[TestCase("Shots/%2E%2E/secret.png")]
	[TestCase("Shots%2Fsecret.png")]
	[TestCase("Shots%2fsecret.png")]
	[TestCase("Shots%5Csecret.png")]
	[TestCase("Shots/a%3Fb.png")]
	[TestCase("Shots/a%23b.png")]
	[TestCase("Shots/a%00b.png")]
	[TestCase("Shots/%252e%252e/secret.png")]
	[TestCase("Shots/a%252Fb.png")]
	[TestCase("Shots/%2")]
	[TestCase("Shots/%zz")]
	[TestCase("Shots/a%25b.png")]
	public void TryResolve_UnsafePath_ReturnsFalseWithoutResolving(string? path)
	{
		// Arrange: strict mocks fail the test if resolution or a request is attempted.
		var mocker = new AutoMocker(MockBehavior.Strict);
		var feedUtils = mocker.GetMock<IFeedUtils>();

		// Act
		var resolved = FeedPath.TryResolve(feedUtils.Object, path, out var uri);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(resolved, Is.False);
			Assert.That(uri, Is.Null);
		});
		feedUtils.VerifyNoOtherCalls();
	}

	[TestCase("https://feed.test/releases", "https://feed.test/shots/a.png")]
	[TestCase("https://feed.test/feed/releases", "https://feed.test/feed/shots/a.png")]
	[TestCase("https://feed.test/feed/releases/", "https://feed.test/feed/releases/shots/a.png")]
	public void TryResolve_BaseUri_UsesEffectiveDirectory(string feedRoot, string expected)
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		var feedUtils = mocker.GetMock<IFeedUtils>();
		var root = new Uri(feedRoot);
		feedUtils.Setup(x => x.GetUri(It.IsAny<string>())).Returns((string path) => new Uri(root, path));

		// Act
		var resolved = FeedPath.TryResolve(feedUtils.Object, "shots/a.png", out var uri);
		var keyResolved = FeedPath.TryResolveObjectKey(feedUtils.Object, "shots/a.png", out var keyUri);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(resolved, Is.True);
			Assert.That(uri.AbsoluteUri, Is.EqualTo(expected));
			Assert.That(keyResolved, Is.True);
			Assert.That(keyUri.AbsoluteUri, Is.EqualTo(expected));
		});
	}

	[TestCase("https://evil.test/feed/shots/a.png")]
	[TestCase("http://feed.test/feed/shots/a.png")]
	[TestCase("https://feed.test/other/shots/a.png")]
	[TestCase("https://feed.test/feed2/shots/a.png")]
	[TestCase("https://feed.test/feed/shots/a.png?x=1")]
	[TestCase("https://feed.test/feed/shots/a.png#fragment")]
	[TestCase("https://feed.test/feed")]
	[TestCase("ftp://feed.test/feed/shots/a.png")]
	public void TryResolve_ResolvedUriOutsideSameFeedOriginOrRoot_ReturnsFalse(string candidate)
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		var feedUtils = mocker.GetMock<IFeedUtils>();
		feedUtils.Setup(x => x.GetUri(string.Empty)).Returns(new Uri(FeedRoot));
		feedUtils.Setup(x => x.GetUri("shots/a.png")).Returns(new Uri(candidate));

		// Act
		var resolved = FeedPath.TryResolve(feedUtils.Object, "shots/a.png", out var uri);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(resolved, Is.False);
			Assert.That(uri, Is.Null);
		});
	}

	[Test]
	public void TryResolve_RelativeRootUri_ReturnsFalse()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		var feedUtils = mocker.GetMock<IFeedUtils>();
		feedUtils.Setup(x => x.GetUri(string.Empty)).Returns(new Uri("/feed/", UriKind.Relative));
		feedUtils.Setup(x => x.GetUri("shots/a.png")).Returns(new Uri("https://feed.test/feed/shots/a.png"));

		// Act
		var resolved = FeedPath.TryResolve(feedUtils.Object, "shots/a.png", out var uri);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(resolved, Is.False);
			Assert.That(uri, Is.Null);
		});
	}

	[Test]
	public void TryResolve_UriFormatError_ReturnsFalse()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		var feedUtils = mocker.GetMock<IFeedUtils>();
		feedUtils.Setup(x => x.GetUri(string.Empty)).Returns(new Uri(FeedRoot));
		feedUtils.Setup(x => x.GetUri("shots/a.png")).Throws(new UriFormatException("bad path"));

		// Act
		var resolved = FeedPath.TryResolve(feedUtils.Object, "shots/a.png", out var uri);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(resolved, Is.False);
			Assert.That(uri, Is.Null);
		});
	}

	[Test]
	public void TryResolve_NullFeedUtils_ThrowsArgumentNullException()
	{
		Assert.That(() => FeedPath.TryResolve(null!, "shots/a.png", out _), Throws.ArgumentNullException);
	}
}
