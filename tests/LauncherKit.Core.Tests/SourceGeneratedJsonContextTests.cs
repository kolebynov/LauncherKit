using System.Text.Json;
using System.Text.Json.Nodes;

namespace LauncherKit.Core.Tests;

[TestFixture]
public sealed class SourceGeneratedJsonContextTests
{
	[Test]
	public void FeedData_ConvertedRealFeed_ReadsEveryCaseAsItsType()
	{
		// Arrange
		var feedJson = ReadFixture("feedV13.json");
		var mods = JsonNode.Parse(feedJson)!["Mods"]!.AsArray();

		// Act
		var feed = JsonSerializer.Deserialize(feedJson, SourceGeneratedJsonContext.Default.FeedData)!;

		// Assert
		Assert.That(
			feed.Mods!.SelectMany(mod => mod.Items).SelectMany(item => item.InstallSteps ?? []).SelectMany(step => step.Actions)
				.Select(action => action.GetType().Name),
			Is.EqualTo(Actions(mods).Select(TypeOf)).And.Not.Empty);
	}

	[Test]
	public void FeedData_ConvertedRealFeed_WritesSameCases()
	{
		// Arrange
		var feedJson = ReadFixture("feedV13.json");
		var feed = JsonSerializer.Deserialize(feedJson, SourceGeneratedJsonContext.Default.FeedData);

		// Act
		var writtenJson = JsonSerializer.Serialize(feed, SourceGeneratedJsonContext.Default.FeedData);

		// Assert
		var expectedMods = JsonNode.Parse(feedJson)!["Mods"]!.AsArray();
		var writtenMods = JsonNode.Parse(writtenJson)!["Mods"]!.AsArray();
		Assert.That(
			Actions(writtenMods).Select(action => WithoutWriteOnlyValues(action).ToJsonString()),
			Is.EqualTo(Actions(expectedMods).Select(action => action.ToJsonString())));
	}

	[Test]
	public void FeedData_ConvertedRealFeed_ReadsLauncherEditionDownloads()
	{
		// Arrange
		var feedJson = ReadFixture("feedV13.json");
		var launcherNodes = JsonNode.Parse(feedJson)!["Launchers"]!.AsArray();

		// Act
		var feed = JsonSerializer.Deserialize(feedJson, SourceGeneratedJsonContext.Default.FeedData)!;

		// Assert
		var count = Math.Min(feed.Launchers.Count, launcherNodes.Count);
		Assert.Multiple(() =>
		{
			Assert.That(feed.Launchers, Has.Count.EqualTo(launcherNodes.Count));
			for (var index = 0; index < count; index++)
			{
				var expectedDownloads = launcherNodes[index]!["Downloads"]!.AsObject();
				var actualDownloads = feed.Launchers[index].Downloads;
				Assert.That(actualDownloads.Keys, Is.EquivalentTo(expectedDownloads.Select(x => x.Key)));
				foreach (var (edition, expectedDownload) in expectedDownloads)
				{
					Assert.That(actualDownloads.TryGetValue(edition, out var actualDownload), Is.True);
					if (actualDownload is not null)
					{
						Assert.That(actualDownload.S3Path,
							Is.EqualTo(expectedDownload!["S3Path"]!.GetValue<string>()));
					}
				}
			}
		});
	}

	[Test]
	public void FeedData_ScreenshotPaths_ReadsOptionalOrderedListAndWritesItBack()
	{
		// Arrange
		var root = JsonNode.Parse(ReadFixture("feedV13.json"))!;
		var mods = root["Mods"]!.AsArray();
		mods[0]!["ScreenshotPaths"] = new JsonArray("Shots/first.png", "Shots/second.jpg");
		mods[1]!["ScreenshotPaths"] = new JsonArray();
		mods[2]!.AsObject().Remove("ScreenshotPaths");

		// Act
		var feed = JsonSerializer.Deserialize(root.ToJsonString(), SourceGeneratedJsonContext.Default.FeedData)!;
		var writtenMods = JsonNode.Parse(JsonSerializer.Serialize(feed, SourceGeneratedJsonContext.Default.FeedData))!
			["Mods"]!.AsArray();

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(feed.Mods[0].ScreenshotPaths, Is.EqualTo(new[] { "Shots/first.png", "Shots/second.jpg" }));
			Assert.That(feed.Mods[1].ScreenshotPaths, Is.Empty);
			Assert.That(feed.Mods[2].ScreenshotPaths, Is.Null);
			Assert.That(
				writtenMods[0]!["ScreenshotPaths"]!.AsArray().Select(x => x!.GetValue<string>()),
				Is.EqualTo(new[] { "Shots/first.png", "Shots/second.jpg" }));
			Assert.That(writtenMods[1]!["ScreenshotPaths"]!.AsArray(), Is.Empty);
		});
	}

	private static IEnumerable<JsonNode> Actions(JsonArray mods) =>
		mods.SelectMany(mod => mod!["Items"]!.AsArray())
			.SelectMany(item => item!["InstallSteps"]?.AsArray() ?? [])
			.SelectMany(step => step!["Actions"]!.AsArray())
			.Select(action => action!);

	private static string TypeOf(JsonNode? node) => node!["$type"]!.GetValue<string>();

	/// <summary>
	/// Drops what only the launcher writes: the computed <c>DownloadInfo.FileName</c>, a null hash and the default
	/// <c>FailOnFailedDelete</c>, which the feed omits.
	/// </summary>
	private static JsonNode WithoutWriteOnlyValues(JsonNode action)
	{
		if (action["DownloadInfo"] is JsonObject downloadInfo)
		{
			downloadInfo.Remove("FileName");
			if (downloadInfo["Hash"] is null)
			{
				downloadInfo.Remove("Hash");
			}
		}

		if (action["FailOnFailedDelete"]?.GetValue<bool>() == true)
		{
			action.AsObject().Remove("FailOnFailedDelete");
		}

		return action;
	}

	private static string ReadFixture(string fileName) =>
		File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "Feed", fileName));
}
