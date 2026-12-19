using System.Text.Json;
using System.Text.Json.Nodes;
using LauncherKit.Core.Feed;
using LauncherKit.Infrastructure;
using NuGet.Versioning;

namespace LauncherKit.Core.Tests.Feed;

[TestFixture]
public sealed class InstallComponentTests
{
	private static IEnumerable<TestCaseData> DefaultChoices()
	{
		yield return Case(ModComponentDefaultChoice.Nothing.Instance, """{"$type":"Nothing"}""");
		yield return Case(ModComponentDefaultChoice.Install.Instance, """{"$type":"Install"}""");
		yield return Case(ModComponentDefaultChoice.NotInstall.Instance, """{"$type":"NotInstall"}""");
	}

	[TestCaseSource(nameof(DefaultChoices))]
	public void Serialize_ModComponentDefaultChoice_WritesTypeDiscriminator(
		ModComponentDefaultChoice defaultChoice, string expectedJson)
	{
		// Arrange
		var feed = CreateFeedWithComponent(defaultChoice);

		// Act
		var json = JsonSerializer.Serialize(feed, SourceGeneratedJsonContext.Default.FeedData);

		// Assert
		var componentNode = JsonNode.Parse(json)!["InstallComponents"]![0]!;
		Assert.That(componentNode["DefaultChoice"]!.ToJsonString(), Is.EqualTo(expectedJson));
	}

	[TestCaseSource(nameof(DefaultChoices))]
	public void Deserialize_ModComponentDefaultChoice_ReadsSameCase(
		ModComponentDefaultChoice expected, string defaultChoiceJson)
	{
		// Arrange
		var feed = CreateFeedWithComponent(expected);
		var jsonNode = JsonNode.Parse(JsonSerializer.Serialize(feed, SourceGeneratedJsonContext.Default.FeedData))!;
		jsonNode["InstallComponents"]![0]!["DefaultChoice"] = JsonNode.Parse(defaultChoiceJson);

		// Act
		var result = JsonSerializer.Deserialize(jsonNode.ToJsonString(), SourceGeneratedJsonContext.Default.FeedData)!;

		// Assert
		Assert.That(result.InstallComponents[0].DefaultChoice, Is.TypeOf(expected.GetType()));
	}

	[TestCase("""{"$type":"Unknown"}""", TestName = "Deserialize_UnknownDefaultChoiceType_Throws")]
	[TestCase("{}", TestName = "Deserialize_MissingDefaultChoiceType_Throws")]
	[TestCase("\"Nothing\"", TestName = "Deserialize_StringDefaultChoice_Throws")]
	public void Deserialize_InvalidDefaultChoiceJson_Throws(string defaultChoiceJson)
	{
		// Arrange
		var feed = CreateFeedWithComponent(ModComponentDefaultChoice.Nothing.Instance);
		var jsonNode = JsonNode.Parse(JsonSerializer.Serialize(feed, SourceGeneratedJsonContext.Default.FeedData))!;
		jsonNode["InstallComponents"]![0]!["DefaultChoice"] = JsonNode.Parse(defaultChoiceJson);

		// Act & Assert
		Assert.That(
			() => JsonSerializer.Deserialize(jsonNode.ToJsonString(), SourceGeneratedJsonContext.Default.FeedData),
			Throws.InstanceOf<JsonException>().Or.InstanceOf<NotSupportedException>());
	}

	private static FeedData CreateFeedWithComponent(ModComponentDefaultChoice defaultChoice) => new()
	{
		DefaultLanguage = "ru",
		SkyrimDownloadInfo = new() { S3Path = "skyrim.7z" },
		SevenZipDownloadInfo = new() { S3Path = "7z.zip" },
		Modpacks = [],
		ModpackChangelogs = [],
		Launchers = [],
		InstallComponents =
		[
			new InstallComponent
			{
				Id = "mod",
				Kind = InstallComponentKind.Mod,
				ModName = "Voices",
				DefaultChoice = defaultChoice,
				Title = new() { ["ru"] = "T" },
				Description = new() { ["ru"] = "D" },
				SupportedModpackVersion = VersionRange.Parse("[1.0.0,)"),
			},
		],
	};

	private static TestCaseData Case(ModComponentDefaultChoice choice, string json) =>
		new TestCaseData(choice, json).SetArgDisplayNames(choice.GetType().Name);
}
