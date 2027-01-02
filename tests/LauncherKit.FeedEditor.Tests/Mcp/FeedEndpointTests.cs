using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using LauncherKit.Core;
using LauncherKit.FeedEditor.Extensions;
using LauncherKit.FeedEditor.Mcp;
using LauncherKit.FeedEditor.Storage;
using LauncherKit.Infrastructure;
using LauncherKit.TestSupport;

namespace LauncherKit.FeedEditor.Tests.Mcp;

[TestFixture]
public sealed class FeedEndpointTests
{
	private const string ETag = "\"v1\"";
	private const string Edit = """
		[{"op":"test","path":"/Mods/3/Name","value":"WispShelter"},
		 {"op":"add","path":"/Mods/3/DisplayName/en","value":"Wisp Shelter"}]
		""";

	[TestCase("https", null, null, HttpStatusCode.Unauthorized)]
	[TestCase("https", "Bearer ticket", null, HttpStatusCode.Unauthorized)]
	[TestCase("https", "Basic invalid", null, HttpStatusCode.Unauthorized)]
	[TestCase("https", "Basic a2V5Og==", null, HttpStatusCode.Unauthorized)]
	[TestCase("https", "Basic a2V5OnNlY3JldA==", "https://other.test", HttpStatusCode.Forbidden)]
	[TestCase("http", null, null, HttpStatusCode.Unauthorized)]
	[TestCase("http", "Basic a2V5OnNlY3JldA==", "http://editor.test", HttpStatusCode.Forbidden)]
	public async Task Connect_UntrustedRequest_RefusesBeforeStorage(string scheme, string? header, string? origin, HttpStatusCode expected)
	{
		var mocker = new AutoMocker(MockBehavior.Strict);
		await using var app = await Start(mocker);
		using var http = app.GetTestClient();
		using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"{scheme}://editor.test/mcp"));
		if (header is not null)
		{
			request.Headers.Add("Authorization", header);
		}

		if (origin is not null)
		{
			request.Headers.Add("Origin", origin);
		}

		using var response = await http.SendAsync(request);

		Assert.That(response.StatusCode, Is.EqualTo(expected));
		if (expected == HttpStatusCode.Unauthorized)
		{
			Assert.That(response.Headers.WwwAuthenticate.Single().Scheme, Is.EqualTo("Basic"));
		}

		mocker.GetMock<IR2ClientFactory>().VerifyNoOtherCalls();
	}

	[Test]
	public async Task Connect_GuidanceAvailable_ReadsMarkdownWithoutAccessingStorage()
	{
		var mocker = new AutoMocker(MockBehavior.Strict);
		await using var app = await Start(mocker);
		await using var client = await Connect(app);

		var resources = await client.ListResourcesAsync();

		Assert.That(client.ServerInstructions, Does.Contain("get_feed_schema").And.Contain("dryRun: true").And.Contain("etag")
			.And.Not.Contain("feed:product"));
		var topics = new Dictionary<string, string>
		{
			["feed:installation"] = "StepIndex",
			["feed:dependencies"] = "VersionRange",
			["feed:releases"] = "SupportsUninstall",
			["feed:content"] = "BetaVersions",
		};
		Assert.That(resources.Select(x => x.Uri), Is.EquivalentTo(topics.Keys));
		foreach (var resource in resources)
		{
			Assert.That(resource.Name, Is.Not.Null.And.Not.Empty);
			Assert.That(resource.Description, Is.Not.Null.And.Not.Empty);
			Assert.That(resource.MimeType, Is.EqualTo("text/markdown"));
			var result = await resource.ReadAsync();
			var content = (TextResourceContents)result.Contents.Single();
			Assert.That(content.Uri, Is.EqualTo(resource.Uri));
			Assert.That(content.MimeType, Is.EqualTo("text/markdown"));
			Assert.That(content.Text, Does.StartWith("# ").And.Contain(topics[resource.Uri]));
			Assert.That(content.Text, Does.Not.Contain("feed:product"));
		}
		Assert.That(async () => await client.ReadResourceAsync("feed:product"),
			Throws.InstanceOf<McpException>().With.Message.Contains("feed:product"));
		mocker.GetMock<IR2ClientFactory>().VerifyNoOtherCalls();
	}

	[Test]
	public async Task Connect_ProductBuild_ExposesProductFactsAndCrossLinksWithoutAccessingStorage()
	{
		var mocker = new AutoMocker(MockBehavior.Strict);
		var product = ProductTestSupport.CreateProduct(
			skyrimDataDirectoryName: "skyrim-data-sentinel",
			localDatabaseFileName: "local-db-sentinel.db",
			oauthTokenEntropy: "entropy-sentinel",
			environmentVariablePrefix: "ENVIRONMENT_SENTINEL_",
			modOrganizerDirectoryName: "Sentinel MO Dir");
		await using var app = await Start(mocker, product: product);
		await using var client = await Connect(app);

		var resources = await client.ListResourcesAsync();
		var topics = new Dictionary<string, string>
		{
			["feed:installation"] = "StepIndex",
			["feed:dependencies"] = "VersionRange",
			["feed:releases"] = "SupportsUninstall",
			["feed:content"] = "BetaVersions",
			["feed:product"] = "Modpack version file",
		};
		Assert.That(resources.Select(x => x.Uri), Is.EquivalentTo(topics.Keys));
		Assert.That(client.ServerInstructions, Does.Contain("feed:product").And.Contain("dryRun: true").And.Contain("etag"));
		var texts = new Dictionary<string, string>(StringComparer.Ordinal);
		foreach (var resource in resources)
		{
			Assert.That(resource.Name, Is.Not.Null.And.Not.Empty);
			Assert.That(resource.Description, Is.Not.Null.And.Not.Empty);
			Assert.That(resource.MimeType, Is.EqualTo("text/markdown"));
			var result = await resource.ReadAsync();
			var content = (TextResourceContents)result.Contents.Single();
			Assert.That(content.Uri, Is.EqualTo(resource.Uri));
			Assert.That(content.MimeType, Is.EqualTo("text/markdown"));
			Assert.That(content.Text, Does.StartWith("# ").And.Contain(topics[resource.Uri]));
			texts[resource.Uri] = content.Text;
		}

		var productText = texts["feed:product"];
		Assert.That(texts["feed:installation"], Does.Contain("feed:product"));
		Assert.That(texts["feed:releases"], Does.Contain("feed:product")
			.And.Contain("Example MO/mods/Example/version.txt"));
		Assert.That(texts["feed:content"], Does.Contain("feed:product"));
		Assert.That(texts["feed:dependencies"], Is.EqualTo(new FeedGuidance().Dependencies()));
		Assert.That(texts["feed:dependencies"], Does.Not.Contain("feed:product"));
		Assert.Multiple(() =>
		{
			Assert.That(productText, Does.Contain("# Product identity and installation layout"));
			Assert.That(productText, Does.Contain("Example Modpack"));
			Assert.That(productText, Does.Contain("Sentinel MO Dir"));
			Assert.That(productText, Does.Contain("`Example`"));
			Assert.That(productText, Does.Contain("Example MO/mods/Example/version.txt"));
			Assert.That(productText, Does.Not.Contain(@"Example MO\mods\Example\version.txt"));
			Assert.That(productText, Does.Contain("USER MODS"));
			Assert.That(productText, Does.Contain("1.5.97.0"));
			Assert.That(productText, Does.Contain("plain NuGet version").And.Contain("no line break"));
			Assert.That(productText, Does.Contain("Rollback of").And.Contain("ChangeProfile"));
			Assert.That(productText, Does.Contain("full modpack archive"));
			Assert.That(productText, Does.Contain("`SkyrimSE.exe`"));
			var allText = client.ServerInstructions + string.Join('\n', texts.Values);
			foreach (var excluded in new[]
			         {
				         "skyrim-data-sentinel", "local-db-sentinel.db", "entropy-sentinel", "ENVIRONMENT_SENTINEL_",
				         "ExampleLauncher.exe", "ExampleLauncher", "HKEY_CURRENT_USER", "1.0.0",
			         })
			{
				Assert.That(allText, Does.Not.Contain(excluded), excluded);
			}
		});
		mocker.GetMock<IR2ClientFactory>().VerifyNoOtherCalls();
	}

	[Test]
	public async Task Connect_Guidance_ExplainsLauncherEditionDownloadsWithoutStorage()
	{
		var mocker = new AutoMocker(MockBehavior.Strict);
		await using var app = await Start(mocker);
		await using var client = await Connect(app);
		var contentResult = await client.ReadResourceAsync("feed:content");
		var content = (TextResourceContents)contentResult.Contents.Single();
		var releasesResult = await client.ReadResourceAsync("feed:releases");
		var releases = (TextResourceContents)releasesResult.Contents.Single();

		Assert.Multiple(() =>
		{
			Assert.That(content.Text, Does.Contain("Launcher editions").And.Contain("Downloads")
				.And.Contain(nameof(LauncherEdition.Standard)).And.Contain(nameof(LauncherEdition.Community)));
			Assert.That(content.Text, Does.Contain("no fallback").IgnoreCase);
			Assert.That(releases.Text, Does.Contain("## Launchers").And.Contain("Downloads")
				.And.Contain(nameof(LauncherEdition.Standard)).And.Contain(nameof(LauncherEdition.Community)));
		});
		mocker.GetMock<IR2ClientFactory>().VerifyNoOtherCalls();
	}

	[Test]
	public async Task CallTool_HeadlessEdit_PreviewsThenSavesOnceAndReadsNewVersion()
	{
		var mocker = new AutoMocker(MockBehavior.Strict);
		var feed = JsonNode.Parse(FeedFixtures.StoredFeedJson())!;
		feed["Launchers"]![0]!["Future"] = new JsonObject { ["enabled"] = true };
		feed["Mods"]![0]!["Items"]![0]!["InstallSteps"]![0]!["Actions"]![0]!["Future"] = new JsonObject { ["$id"] = "nested" };
		var json = feed.ToJsonString();
		var etag = ETag;
		var storage = SetupStorage(mocker, () => (json, etag));
		storage.Setup(x => x.PutObjectAsync(It.Is<PutObjectRequest>(r => r.IfMatch == ETag && r.BucketName == "bucket"
			&& r.Key == "feed.json" && r.ContentType == "application/json; charset=utf-8" && r.Headers.CacheControl == "no-cache"
			&& r.UseChunkEncoding == false), It.IsAny<CancellationToken>()))
			.ReturnsAsync((PutObjectRequest request, CancellationToken _) =>
			{
				json = request.ContentBody;
				etag = "\"v2\"";
				return new PutObjectResponse { ETag = etag };
			});
		await using var app = await Start(mocker);
		await using var client = await Connect(app);

		var tools = await client.ListToolsAsync();
		Assert.That(tools.Select(x => x.Name), Is.EquivalentTo(new[] { "browse_feed", "read_feed", "get_feed_schema", "patch_feed", "prepare_upload" }));
		var browse = Success(await client.CallToolAsync("browse_feed"));
		Assert.That(browse["etag"]!.GetValue<string>(), Is.EqualTo(ETag));
		Assert.That(browse["children"]!.ToJsonString(), Does.Contain("Mods"));
		var schema = Success(await client.CallToolAsync("get_feed_schema", new Dictionary<string, object?> { ["path"] = "/Launchers/0/SupportsNewModpackVersions" }));
		Assert.That(schema.ToJsonString(), Does.Contain("boolean"));

		var patch = Patch(Edit);
		patch["dryRun"] = true;
		var preview = Success(await client.CallToolAsync("patch_feed", patch));
		Assert.That(preview["saved"]!.GetValue<bool>(), Is.False);
		Assert.That(preview["preview"]!["Mods"]![3]!["DisplayName"]!["en"]!.GetValue<string>(), Is.EqualTo("Wisp Shelter"));
		storage.Verify(x => x.PutObjectAsync(It.IsAny<PutObjectRequest>(), It.IsAny<CancellationToken>()), Times.Never);

		patch.Remove("dryRun");
		var saved = Success(await client.CallToolAsync("patch_feed", patch));
		var result = Success(await client.CallToolAsync("read_feed", new Dictionary<string, object?> { ["path"] = "/Mods/3/DisplayName" }));

		Assert.That(saved["saved"]!.GetValue<bool>(), Is.True);
		Assert.That(saved["etag"]!.GetValue<string>(), Is.EqualTo("\"v2\""));
		Assert.That(result["etag"]!.GetValue<string>(), Is.EqualTo("\"v2\""));
		Assert.That(result["value"]!["en"]!.GetValue<string>(), Is.EqualTo("Wisp Shelter"));
		feed["Mods"]![3]!["DisplayName"]!["en"] = "Wisp Shelter";
		Assert.That(JsonNode.DeepEquals(JsonNode.Parse(json), feed), Is.True);
		storage.Verify(x => x.PutObjectAsync(It.IsAny<PutObjectRequest>(), It.IsAny<CancellationToken>()), Times.Once);
	}

	[Test]
	public async Task Patch_RemovingLastScreenshotPath_RejectsPreviewAndSave()
	{
		var mocker = new AutoMocker(MockBehavior.Strict);
		var storage = SetupStorage(mocker, () => (FeedFixtures.StoredFeedJson(), ETag));
		await using var app = await Start(mocker);
		await using var client = await Connect(app);
		var patch = Patch("""
			[{"op":"replace","path":"/Mods/0/ScreenshotPaths","value":["Shots/only.png"]},
			 {"op":"remove","path":"/Mods/0/ScreenshotPaths/0"}]
			""");

		foreach (var dryRun in new[] { true, false })
		{
			patch["dryRun"] = dryRun;
			var result = await client.CallToolAsync("patch_feed", patch);
			Assert.That(result.IsError, Is.True);
			Assert.That(Text(result), Does.Contain("ScreenshotPaths"));
		}

		storage.Verify(x => x.PutObjectAsync(It.IsAny<PutObjectRequest>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[TestCase("""[{"op":"remove","path":"/Launchers/0/Downloads"}]""")]
	[TestCase("""[{"op":"replace","path":"/Launchers/0/Downloads","value":{}}]""")]
	[TestCase("""[{"op":"add","path":"/Launchers/0/Downloads/Xbox","value":{"S3Path":"Launchers/other.exe","Hash":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"}}]""")]
	public async Task Patch_InvalidLauncherDownloads_RejectsPreviewAndSave(string operations)
	{
		var mocker = new AutoMocker(MockBehavior.Strict);
		var storage = SetupStorage(mocker, () => (FeedFixtures.StoredFeedJson(), ETag));
		await using var app = await Start(mocker);
		await using var client = await Connect(app);
		var patch = Patch(operations);

		foreach (var dryRun in new[] { true, false })
		{
			patch["dryRun"] = dryRun;
			var result = await client.CallToolAsync("patch_feed", patch);
			Assert.That(result.IsError, Is.True);
		}

		storage.Verify(x => x.PutObjectAsync(It.IsAny<PutObjectRequest>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[TestCase("/SkyrimDownloadInfo/Hash", "")]
	[TestCase("/SkyrimDownloadInfo/Hash", "   ")]
	[TestCase("/SkyrimDownloadInfo/Hash", "ABC")]
	[TestCase("/SkyrimDownloadInfo/Hash", "GGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGG")]
	[TestCase("/Mods/0/Items/0/ArchiveDownloadInfo/Hash", " 095E636082E0034D104ADAEFAF865A5514780DE76354DE65BECE768D9E3406B9 ")]
	public async Task Patch_InvalidHash_RejectsPreviewAndSave(string path, string hash)
	{
		var mocker = new AutoMocker(MockBehavior.Strict);
		var storage = SetupStorage(mocker, () => (FeedFixtures.StoredFeedJson(), ETag));
		await using var app = await Start(mocker);
		await using var client = await Connect(app);
		var patch = Patch($$"""[{"op":"replace","path":"{{path}}","value":"{{hash}}"}]""");

		foreach (var dryRun in new[] { true, false })
		{
			patch["dryRun"] = dryRun;
			var result = await client.CallToolAsync("patch_feed", patch);
			Assert.That(result.IsError, Is.True);
			Assert.That(Text(result), Does.Contain("SHA-256").IgnoreCase.Or.Contain("hexadecimal").IgnoreCase);
		}

		storage.Verify(x => x.PutObjectAsync(It.IsAny<PutObjectRequest>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[TestCase("/SkyrimDownloadInfo/Hash")]
	[TestCase("/Launchers/0/Downloads/Standard/Hash")]
	[TestCase("/Modpacks/0/DownloadInfo/Hash")]
	[TestCase("/Modpacks/0/Patches/0/DownloadInfo/Hash")]
	[TestCase("/Mods/0/Items/0/ArchiveDownloadInfo/Hash")]
	[TestCase("/Mods/0/Items/0/InstallSteps/0/Actions/2/DownloadInfo/Hash")]
	[TestCase("/Mods/5/Items/0/InstallSteps/0/Actions/3/DownloadInfo/Hash")]
	[TestCase("/Prerequisites/0/DownloadInfo/Hash")]
	public async Task Patch_RemovingRequiredDownloadHash_RejectsPreviewAndSave(string path)
	{
		var mocker = new AutoMocker(MockBehavior.Strict);
		var storage = SetupStorage(mocker, () => (FeedFixtures.StoredFeedJson(), ETag));
		await using var app = await Start(mocker);
		await using var client = await Connect(app);
		var patch = Patch($$"""[{"op":"remove","path":"{{path}}"}]""");

		foreach (var dryRun in new[] { true, false })
		{
			patch["dryRun"] = dryRun;
			var result = await client.CallToolAsync("patch_feed", patch);
			Assert.That(result.IsError, Is.True);
			Assert.That(Text(result), Does.Contain("Hash"));
		}

		storage.Verify(x => x.PutObjectAsync(It.IsAny<PutObjectRequest>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[TestCase("""[{"op":"replace","path":"/Launchers/0/Downloads/Standard","value":{"S3Path":"Launchers/new.exe"}}]""")]
	[TestCase("""[{"op":"add","path":"/Mods/0/Items/0/InstallSteps/0/Actions/-","value":{"$type":"InstallMod","DownloadInfo":{"S3Path":"Mods/a.7z"},"ModName":"A"}}]""")]
	public async Task Patch_OmittingHashFromNewDownload_RejectsPreviewAndSave(string operations)
	{
		var mocker = new AutoMocker(MockBehavior.Strict);
		var storage = SetupStorage(mocker, () => (FeedFixtures.StoredFeedJson(), ETag));
		await using var app = await Start(mocker);
		await using var client = await Connect(app);
		var patch = Patch(operations);

		foreach (var dryRun in new[] { true, false })
		{
			patch["dryRun"] = dryRun;
			var result = await client.CallToolAsync("patch_feed", patch);
			Assert.That(result.IsError, Is.True);
		}

		storage.Verify(x => x.PutObjectAsync(It.IsAny<PutObjectRequest>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Test]
	public async Task Patch_LegacyFeedMissingHash_RemainsReadableAndRepairsWithValidHash()
	{
		var mocker = new AutoMocker(MockBehavior.Strict);
		var feed = JsonNode.Parse(FeedFixtures.StoredFeedJson())!;
		feed["Modpacks"]![0]!["Patches"]![0]!["DownloadInfo"]!.AsObject().Remove("Hash");
		var json = feed.ToJsonString();
		var storage = SetupStorage(mocker, () => (json, ETag));
		storage.Setup(x => x.PutObjectAsync(It.Is<PutObjectRequest>(r => r.IfMatch == ETag), It.IsAny<CancellationToken>()))
			.ReturnsAsync((PutObjectRequest request, CancellationToken _) =>
			{
				json = request.ContentBody;
				return new PutObjectResponse { ETag = "\"v2\"" };
			});
		await using var app = await Start(mocker);
		await using var client = await Connect(app);
		const string path = "/Modpacks/0/Patches/0/DownloadInfo/Hash";
		const string hash = "fc66fa4919339f6c90f0e90e85a8bdefee2fb9912fec7a58f761479fe7017db0";

		var read = Success(await client.CallToolAsync("read_feed", new Dictionary<string, object?> { ["path"] = "/Modpacks/0/Patches/0/DownloadInfo" }));
		Assert.That(read["value"]!.AsObject().ContainsKey("Hash"), Is.False);
		var patch = Patch($$"""[{"op":"add","path":"{{path}}","value":"{{hash}}"}]""");
		patch["dryRun"] = true;
		var preview = Success(await client.CallToolAsync("patch_feed", patch));
		Assert.That(preview["saved"]!.GetValue<bool>(), Is.False);
		Assert.That(preview["preview"]!["Modpacks"]![0]!["Patches"]![0]!["DownloadInfo"]!["Hash"]!.GetValue<string>(), Is.EqualTo(hash));
		storage.Verify(x => x.PutObjectAsync(It.IsAny<PutObjectRequest>(), It.IsAny<CancellationToken>()), Times.Never);

		patch.Remove("dryRun");
		var saved = Success(await client.CallToolAsync("patch_feed", patch));

		Assert.That(saved["saved"]!.GetValue<bool>(), Is.True);
		Assert.That(JsonNode.Parse(json)!["Modpacks"]![0]!["Patches"]![0]!["DownloadInfo"]!["Hash"]!.GetValue<string>(), Is.EqualTo(hash));
		storage.Verify(x => x.PutObjectAsync(It.IsAny<PutObjectRequest>(), It.IsAny<CancellationToken>()), Times.Once);
	}

	[TestCase("""[{"op":"replace","path":"/Mods/0/Items/0/InstallSteps/0/Actions/0","value":{"$type":"ActivateMods","$id":"1","Activate":false,"Mods":["MD's Graphics Lite"]}}]""")]
	[TestCase("""[{"op":"add","path":"/Mods/1/Items/0/Dependencies","value":[{"$type":"AnotherMod","$id":"1","Mods":[{"ModName":"WispShelter","VersionRange":"[1.0.0, 2.0.0)"}]}]}]""")]
	[TestCase("""[{"op":"replace","path":"/Launchers/0/Version","value":"bad"}]""")]
	[TestCase("""[{"op":"add","path":"/Mods/-","value":null}]""")]
	[TestCase("""[{"op":"replace","path":"/SkyrimDownloadInfo","value":null}]""")]
	[TestCase("""[{"op":"remove","path":"/DefaultLanguage"}]""")]
	[TestCase("""[{"op":"remove","path":"/Mods/3"},{"op":"test","path":"/DefaultLanguage","value":"no"}]""")]
	[TestCase(Edit, "dryrun")]
	[TestCase(Edit, "dryRun")]
	public async Task Patch_InvalidEditOrAmbiguousPreview_DoesNotWrite(string operations, string? extra = null)
	{
		var mocker = new AutoMocker(MockBehavior.Strict);
		var storage = SetupStorage(mocker, () => (FeedFixtures.StoredFeedJson(), ETag));
		await using var app = await Start(mocker);
		await using var client = await Connect(app);
		var patch = Patch(operations);
		if (extra is not null)
		{
			patch[extra] = "true";
		}

		var result = await client.CallToolAsync("patch_feed", patch);

		Assert.That(result.IsError, Is.True);
		storage.Verify(x => x.PutObjectAsync(It.IsAny<PutObjectRequest>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[TestCase(true)]
	[TestCase(false)]
	public async Task Patch_ConcurrentChange_ReportsConflictWithoutOverwrite(bool changedBeforeRead)
	{
		var mocker = new AutoMocker(MockBehavior.Strict);
		var storage = SetupStorage(mocker, () => (FeedFixtures.StoredFeedJson(), changedBeforeRead ? "\"other\"" : ETag));
		storage.Setup(x => x.PutObjectAsync(It.Is<PutObjectRequest>(r => r.IfMatch == ETag), It.IsAny<CancellationToken>()))
			.ThrowsAsync(StorageError(HttpStatusCode.PreconditionFailed));
		await using var app = await Start(mocker);
		await using var client = await Connect(app);

		var result = await client.CallToolAsync("patch_feed", Patch(Edit));

		Assert.That(result.IsError, Is.True);
		Assert.That(Text(result), Does.Contain("Feed changed"));
		storage.Verify(x => x.PutObjectAsync(It.IsAny<PutObjectRequest>(), It.IsAny<CancellationToken>()), changedBeforeRead ? Times.Never() : Times.Once());
	}

	[Test]
	public async Task Read_DifferentClients_UsesEachIdentityAndRedactsStorageFailure()
	{
		var mocker = new AutoMocker(MockBehavior.Strict);
		SetupStorage(mocker, () => (FeedFixtures.StoredFeedJson(), ETag));
		mocker.GetMock<IR2ClientFactory>().Setup(x => x.Create("denied", "secret")).Throws(StorageError(HttpStatusCode.Forbidden));
		await using var app = await Start(mocker);
		await using var first = await Connect(app);
		await using var second = await Connect(app, "denied");

		var allowed = Success(await first.CallToolAsync("browse_feed"));
		var denied = await second.CallToolAsync("browse_feed");

		Assert.That(allowed["etag"]!.GetValue<string>(), Is.EqualTo(ETag));
		Assert.That(denied.IsError, Is.True);
		Assert.That(Text(denied), Does.Contain("R2 denied access").And.Not.Contain("secret"));
	}

	[Test]
	public async Task PrepareUpload_AmbiguousArgumentsOrUnsafeKey_RejectsBeforeOpeningStorage()
	{
		var mocker = new AutoMocker(MockBehavior.Strict);
		await using var app = await Start(mocker);
		await using var client = await Connect(app);
		foreach (var path in new object?[] { null, 42, "", " ", "feed.json", "folder/", "/path", "a//b", "a/./b", "../feed.json",
			@"C:\path", "https://other.test/file", "a?b", "a#b", "%2e%2e/path", "a\nb", new string('é', 513) })
		{
			var result = await client.CallToolAsync("prepare_upload", new Dictionary<string, object?> { ["s3Path"] = path });
			Assert.That(result.IsError, Is.True, $"Path: {path}");
		}

		foreach (var extra in new[] { "overwrite", "bucket", "S3Path", "uploadId" })
		{
			var args = new Dictionary<string, object?> { ["s3Path"] = "new.zip", [extra] = "other" };
			Assert.That((await client.CallToolAsync("prepare_upload", args)).IsError, Is.True);
		}
		Assert.That((await client.CallToolAsync("prepare_upload")).IsError, Is.True);
		mocker.GetMock<IR2ClientFactory>().VerifyNoOtherCalls();
	}

	[Test]
	public async Task PrepareUpload_DeniedHead_RedactsStorageDetails()
	{
		var mocker = new AutoMocker(MockBehavior.Strict);
		var storage = SetupStorage(mocker, () => throw new InvalidOperationException());
		mocker.GetMock<IObjectUploadService>().Setup(x => x.EnsureMissingAsync(storage.Object, "new.zip", It.IsAny<CancellationToken>()))
			.ThrowsAsync(new FeedStorageException("secret", StorageError(HttpStatusCode.Forbidden)));
		await using var app = await Start(mocker);
		await using var client = await Connect(app);

		var denied = await client.CallToolAsync("prepare_upload", new Dictionary<string, object?> { ["s3Path"] = "new.zip" });

		Assert.That(denied.IsError, Is.True);
		Assert.That(Text(denied), Does.Contain("denied access").And.Not.Contain("secret"));
		storage.Verify(x => x.Dispose(), Times.Once());
		storage.VerifyNoOtherCalls();
	}

	[TestCase("192.0.2.1", "/editor")]
	[TestCase("192.0.2.2", "")]
	public async Task PrepareUpload_ProxyTerminatesTls_UsesOnlyTrustedPrefixForPublicUrlsAndScopedUpload(string proxy, string prefix)
	{
		const string key = "Mods/Тест [1.0].zip";
		const string type = "application/zip";
		var mocker = new AutoMocker(MockBehavior.Strict);
		var storage = SetupStorage(mocker, () => throw new InvalidOperationException());
		var uploads = mocker.GetMock<IObjectUploadService>();
		var upload = new ObjectUpload(key, 3, type, null, [new UploadPart(1, 0, 3)]);
		uploads.Setup(x => x.EnsureMissingAsync(storage.Object, key, It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
		uploads.Setup(x => x.StartAsync(storage.Object, key, 3, type, It.IsAny<CancellationToken>())).ReturnsAsync(upload);
		uploads.Setup(x => x.SignAsync(storage.Object, upload, 1, true))
			.ReturnsAsync(new SignedUploadPart(new Uri("https://r2.test/signed"), new Dictionary<string, string> { ["If-None-Match"] = "*" }));
		uploads.Setup(x => x.CompleteAsync(storage.Object, upload, It.Is<IReadOnlyList<string?>>(tags => tags.Single() == ETag),
			true, It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
		await using var app = await Start(mocker, proxy);
		await using var client = await Connect(app);
		using var http = app.GetTestClient();

		var result = Success(await client.CallToolAsync("prepare_upload", new Dictionary<string, object?> { ["s3Path"] = key }));
		Assert.That(result.AsObject().Count, Is.EqualTo(4));
		var version = result["uploaderVersion"]!.GetValue<string>();
		var script = result["uploaderUrl"]!.GetValue<string>();
		var api = result["uploadUrl"]!.GetValue<string>();
		Assert.That(script, Is.EqualTo($"https://editor.test{prefix}/uploader/{version}/feed-upload.py"));
		Assert.That(api, Is.EqualTo($"https://editor.test{prefix}/api/uploads"));
		// The proxy strips the prefix before forwarding each request to the editor.
		script = script.Replace("/editor/", "/", StringComparison.Ordinal);
		api = api.Replace("/editor/", "/", StringComparison.Ordinal);
		using var download = await http.GetAsync(new Uri(script));
		Assert.That(download.StatusCode, Is.EqualTo(HttpStatusCode.OK));
		Assert.That(download.Content.Headers.ContentType!.MediaType, Is.EqualTo("text/x-python"));
		Assert.That(await download.Content.ReadAsByteArrayAsync(), Is.Not.Empty);

		http.DefaultRequestHeaders.Authorization = new("Bearer", result["ticket"]!.GetValue<string>());
		using var extra = await http.PostAsJsonAsync(new Uri(api + "/start"), new { size = 3, contentType = type, overwrite = true });
		Assert.That(extra.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
		using var start = await http.PostAsJsonAsync(new Uri(api + "/start"), new { size = 3, contentType = type });
		Assert.That(start.StatusCode, Is.EqualTo(HttpStatusCode.OK));
		Assert.That(start.Headers.CacheControl!.NoStore, Is.True);
		var plan = await start.Content.ReadFromJsonAsync<JsonObject>();
		Assert.That(plan!["partSize"]!.GetValue<long>(), Is.EqualTo(ObjectUpload.PartSize));
		Assert.That(plan["partCount"]!.GetValue<int>(), Is.EqualTo(1));
		using var part = await http.PostAsync(new Uri(api + "/parts/1"), null);
		var signed = await part.Content.ReadFromJsonAsync<JsonObject>();
		Assert.That(signed!["url"]!.GetValue<string>(), Is.EqualTo("https://r2.test/signed"));
		Assert.That(signed["headers"]!["If-None-Match"]!.GetValue<string>(), Is.EqualTo("*"));
		var hash = new string('a', 64);
		using var complete = await http.PostAsJsonAsync(new Uri(api + "/complete"), new { etags = new[] { ETag }, sha256 = hash });
		var completed = await complete.Content.ReadFromJsonAsync<JsonObject>();
		Assert.That(JsonNode.DeepEquals(completed, new JsonObject { ["S3Path"] = key, ["Hash"] = hash.ToUpperInvariant(), ["Size"] = 3 }), Is.True);
		using var replay = await http.PostAsync(new Uri(api + "/parts/1"), null);
		Assert.That(replay.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
		storage.Verify(x => x.Dispose(), Times.Once());
		storage.VerifyNoOtherCalls();
	}

	[TestCase(HttpStatusCode.Forbidden, HttpStatusCode.Forbidden)]
	[TestCase(HttpStatusCode.ServiceUnavailable, HttpStatusCode.BadGateway)]
	[TestCase(HttpStatusCode.Conflict, HttpStatusCode.Conflict)]
	public async Task Upload_StorageFailure_RedactsDetailsAndAllowsAbort(HttpStatusCode failure, HttpStatusCode expected)
	{
		var mocker = new AutoMocker(MockBehavior.Strict);
		var storage = SetupStorage(mocker, () => throw new InvalidOperationException());
		var uploads = mocker.GetMock<IObjectUploadService>();
		var upload = new ObjectUpload("file", 1, "image/png", null, [new UploadPart(1, 0, 1)]);
		uploads.Setup(x => x.EnsureMissingAsync(storage.Object, "file", It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
		uploads.Setup(x => x.StartAsync(storage.Object, "file", 1, "image/png", It.IsAny<CancellationToken>())).ReturnsAsync(upload);
		uploads.Setup(x => x.SignAsync(storage.Object, upload, 1, true)).ThrowsAsync(failure == HttpStatusCode.Conflict
			? new UploadConflictException("secret") : new FeedStorageException("secret", StorageError(failure)));
		uploads.Setup(x => x.AbortAsync(storage.Object, upload, It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
		await using var app = await Start(mocker);
		await using var client = await Connect(app);
		using var http = app.GetTestClient();
		var result = Success(await client.CallToolAsync("prepare_upload", new Dictionary<string, object?> { ["s3Path"] = "file" }));
		http.DefaultRequestHeaders.Authorization = new("Bearer", result["ticket"]!.GetValue<string>());
		var api = result["uploadUrl"]!.GetValue<string>();
		using var start = await http.PostAsJsonAsync(new Uri(api + "/start"), new { size = 1, contentType = "image/png" });
		Assert.That(start.StatusCode, Is.EqualTo(HttpStatusCode.OK));

		using var part = await http.PostAsync(new Uri(api + "/parts/1"), null);

		Assert.That(part.StatusCode, Is.EqualTo(expected));
		Assert.That(await part.Content.ReadAsStringAsync(), Does.Not.Contain("secret"));
		using var abort = await http.PostAsync(new Uri(api + "/abort"), null);
		Assert.That(abort.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
		storage.Verify(x => x.Dispose(), Times.Once());
	}

	[TestCase("start")]
	[TestCase("complete")]
	public async Task Upload_UnknownTicketWithMalformedJson_RejectsBeforeParsing(string operation)
	{
		await using var app = await Start(new AutoMocker(MockBehavior.Strict));
		using var http = app.GetTestClient();
		http.DefaultRequestHeaders.Authorization = new("Bearer", new string('A', 64));
		using var body = new StringContent("{", Encoding.UTF8, "application/json");

		using var response = await http.PostAsync(new Uri($"https://editor.test/api/uploads/{operation}"), body);

		Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
	}

	[TestCase("start", 8192)]
	[TestCase("complete", 1048577)]
	public async Task Upload_OversizedBodyWithValidTicket_Refused(string operation, int length)
	{
		var mocker = new AutoMocker(MockBehavior.Strict);
		var storage = SetupStorage(mocker, () => throw new InvalidOperationException());
		mocker.GetMock<IObjectUploadService>().Setup(x => x.EnsureMissingAsync(storage.Object, "file", It.IsAny<CancellationToken>()))
			.Returns(Task.CompletedTask);
		await using var app = await Start(mocker, proxy: "192.0.2.2");
		await using var client = await Connect(app);
		var result = Success(await client.CallToolAsync("prepare_upload", new Dictionary<string, object?> { ["s3Path"] = "file" }));
		Assert.That(result["uploadUrl"]!.GetValue<string>(), Is.EqualTo("https://editor.test/api/uploads"));
		using var http = app.GetTestClient();
		http.DefaultRequestHeaders.Authorization = new("Bearer", result["ticket"]!.GetValue<string>());
		using var body = new ByteArrayContent(new byte[length]);
		body.Headers.ContentType = new("application/json");

		using var response = await http.PostAsync(new Uri($"https://editor.test/api/uploads/{operation}"), body);

		Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.RequestEntityTooLarge));
		using var abort = await http.PostAsync(new Uri("https://editor.test/api/uploads/abort"), null);
		Assert.That(abort.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
	}

	[TestCase("http", null, HttpStatusCode.Unauthorized)]
	[TestCase("http", "https://other.test", HttpStatusCode.Forbidden)]
	[TestCase("https", "https://other.test", HttpStatusCode.Forbidden)]
	[TestCase("https", null, HttpStatusCode.Unauthorized)]
	public async Task Upload_BasicCredentialsOrUntrustedOrigin_Refused(string scheme, string? origin, HttpStatusCode expected)
	{
		await using var app = await Start(new AutoMocker(MockBehavior.Strict));
		using var http = app.GetTestClient();
		http.DefaultRequestHeaders.Authorization = new("Basic", "a2V5OnNlY3JldA==");
		if (origin is not null)
		{
			http.DefaultRequestHeaders.Add("Origin", origin);
		}

		using var response = await http.PostAsync(new Uri($"{scheme}://editor.test/api/uploads/start"), null);

		Assert.That(response.StatusCode, Is.EqualTo(expected));
		if (expected == HttpStatusCode.Unauthorized)
		{
			Assert.That(response.Headers.WwwAuthenticate.Single().Scheme, Is.EqualTo("Bearer"));
		}
	}

	[Test]
	public async Task Browser_HttpRequest_RedirectsToHttps()
	{
		await using var app = await Start(new AutoMocker(MockBehavior.Strict));
		using var http = app.GetTestClient();

		using var response = await http.GetAsync(new Uri("http://editor.test/"));

		Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.TemporaryRedirect));
		Assert.That(response.Headers.Location, Is.EqualTo(new Uri("https://editor.test/")));
	}

	private static async Task<WebApplication> Start(AutoMocker mocker, string? proxy = null,
		LauncherProductOptions? product = null)
	{
		var builder = WebApplication.CreateBuilder();
		builder.WebHost.UseTestServer();
		builder.Configuration["R2:ServiceUrl"] = "https://r2.test";
		builder.Configuration["R2:BucketName"] = "bucket";
		builder.Configuration["R2:FeedKey"] = "feed.json";
		builder.Configuration["Mcp:KnownProxies:0"] = "192.0.2.1";
		builder.Services.AddHttpsRedirection(options => options.HttpsPort = 443);
		builder.Services.AddFeedEditor(builder.Configuration, product);
		builder.Services.AddSingleton(mocker.GetMock<IR2ClientFactory>().Object);
		builder.Services.AddSingleton(mocker.GetMock<IObjectUploadService>().Object);
		var app = builder.Build();
		if (proxy is not null)
		{
			app.Use((context, next) =>
			{
				context.Connection.RemoteIpAddress = IPAddress.Parse(proxy);
				context.Request.Scheme = "http";
				context.Request.Headers.Origin = "https://editor.test";
				context.Request.Headers["X-Forwarded-Prefix"] = "/editor";
				return next(context);
			});
		}
		app.MapFeedMcp();
		await app.StartAsync();
		return app;
	}

	private static async Task<McpClient> Connect(WebApplication app, string key = "key")
	{
		var transport = new HttpClientTransport(new HttpClientTransportOptions
		{
			Endpoint = new Uri("https://editor.test/mcp"),
			TransportMode = HttpTransportMode.StreamableHttp,
			AdditionalHeaders = new Dictionary<string, string>
			{
				["Authorization"] = "Basic " + Convert.ToBase64String(Encoding.ASCII.GetBytes($"{key}:secret")),
				["X-Forwarded-Host"] = "other.test",
			},
		}, app.GetTestClient(), ownsHttpClient: true);
		return await McpClient.CreateAsync(transport);
	}

	private static Mock<IAmazonS3> SetupStorage(AutoMocker mocker, Func<(string Json, string ETag)> load)
	{
		var storage = mocker.GetMock<IAmazonS3>();
		mocker.GetMock<IR2ClientFactory>().Setup(x => x.Create("key", "secret")).Returns(storage.Object);
		storage.Setup(x => x.Dispose());
		storage.Setup(x => x.GetObjectAsync(It.Is<GetObjectRequest>(r => r.Key == "feed.json" && r.BucketName == "bucket"), It.IsAny<CancellationToken>()))
			.ReturnsAsync(() =>
			{
				var (json, etag) = load();
				var response = new GetObjectResponse { ETag = etag, ResponseStream = new MemoryStream(Encoding.UTF8.GetBytes(json)) };
				response.Headers.CacheControl = "no-cache";
				response.Headers.ContentType = "application/json; charset=utf-8";
				return response;
			});
		return storage;
	}

	private static AmazonS3Exception StorageError(HttpStatusCode status) => new("secret", ErrorType.Sender, "error", "request", status);

	private static Dictionary<string, object?> Patch(string operations) => new() { ["etag"] = ETag, ["operations"] = JsonNode.Parse(operations) };

	private static string Text(CallToolResult result) => ((TextContentBlock)result.Content.Single()).Text;

	private static JsonNode Success(CallToolResult result)
	{
		Assert.That(result.IsError, Is.Not.True, Text(result));
		return JsonNode.Parse(Text(result))!;
	}
}
