using System.Net;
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
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using LauncherKit.Core;
using LauncherKit.FeedEditor.Extensions;
using LauncherKit.FeedEditor.Storage;

namespace LauncherKit.FeedEditor.Tests.Mcp;

[TestFixture]
public sealed class FeedEndpointTests
{
	private const string ETag = "\"v1\"";
	private const string Edit = """
		[{"op":"test","path":"/Mods/3/Name","value":"WispShelter"},
		 {"op":"add","path":"/Mods/3/DisplayName/en","value":"Wisp Shelter"},
		 {"op":"remove","path":"/SkyrimDownloadInfo/Hash"}]
		""";

	[TestCase("https", null, null, HttpStatusCode.Unauthorized)]
	[TestCase("https", "Basic invalid", null, HttpStatusCode.Unauthorized)]
	[TestCase("https", "Basic a2V5Og==", null, HttpStatusCode.Unauthorized)]
	[TestCase("https", "Basic a2V5OnNlY3JldA==", "https://other.test", HttpStatusCode.Forbidden)]
	[TestCase("http", "Basic a2V5OnNlY3JldA==", null, HttpStatusCode.Forbidden)]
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
		mocker.GetMock<IR2ClientFactory>().VerifyNoOtherCalls();
	}

	[Test]
	public async Task Connect_GuidanceAvailable_ReadsMarkdownWithoutAccessingStorage()
	{
		var mocker = new AutoMocker(MockBehavior.Strict);
		await using var app = await Start(mocker);
		await using var client = await Connect(app);

		var resources = await client.ListResourcesAsync();

		Assert.That(client.ServerInstructions, Does.Contain("get_feed_schema").And.Contain("dryRun: true").And.Contain("etag"));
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
		}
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
		Assert.That(tools.Select(x => x.Name), Is.EquivalentTo(new[] { "browse_feed", "read_feed", "get_feed_schema", "patch_feed" }));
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
		feed["SkyrimDownloadInfo"]!.AsObject().Remove("Hash");
		Assert.That(JsonNode.DeepEquals(JsonNode.Parse(json), feed), Is.True);
		var runtimeFeed = JsonSerializer.Deserialize(json, SourceGeneratedJsonContext.Default.FeedData)!;
		Assert.That(runtimeFeed.SkyrimDownloadInfo.Hash, Is.Null);
		storage.Verify(x => x.PutObjectAsync(It.IsAny<PutObjectRequest>(), It.IsAny<CancellationToken>()), Times.Once);
	}

	[TestCase("/SkyrimDownloadInfo/Hash", "")]
	[TestCase("/SkyrimDownloadInfo/Hash", "   ")]
	[TestCase("/Mods/0/Items/0/ArchiveDownloadInfo/Hash", " 095E636082E0034D104ADAEFAF865A5514780DE76354DE65BECE768D9E3406B9 ")]
	public async Task Patch_HashWouldBeNormalizedByEditor_RejectsPreviewAndSave(string path, string hash)
	{
		var mocker = new AutoMocker(MockBehavior.Strict);
		var storage = SetupStorage(mocker, () => (FeedFixtures.StoredFeedJson(), ETag));
		await using var app = await Start(mocker);
		await using var client = await Connect(app);
		var patch = Patch($$"""[{"op":"add","path":"{{path}}","value":"{{hash}}"}]""");

		foreach (var dryRun in new[] { true, false })
		{
			patch["dryRun"] = dryRun;
			var result = await client.CallToolAsync("patch_feed", patch);
			Assert.That(result.IsError, Is.True);
		}

		storage.Verify(x => x.PutObjectAsync(It.IsAny<PutObjectRequest>(), It.IsAny<CancellationToken>()), Times.Never);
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

	[TestCase("192.0.2.1", HttpStatusCode.Unauthorized)]
	[TestCase("192.0.2.2", HttpStatusCode.Forbidden)]
	public async Task Connect_ForwardedHttps_OnlyTrustedProxyReachesAuthentication(string address, HttpStatusCode expected)
	{
		await using var app = await Start(new AutoMocker(MockBehavior.Strict));

		var context = await app.GetTestServer().SendAsync(http =>
		{
			http.Connection.RemoteIpAddress = IPAddress.Parse(address);
			http.Request.Scheme = "http";
			http.Request.Method = "POST";
			http.Request.Path = "/mcp";
			http.Request.Headers["X-Forwarded-Proto"] = "https";
		});

		Assert.That(context.Response.StatusCode, Is.EqualTo((int)expected));
	}

	private static async Task<WebApplication> Start(AutoMocker mocker)
	{
		var builder = WebApplication.CreateBuilder();
		builder.WebHost.UseTestServer();
		builder.Configuration["R2:ServiceUrl"] = "https://r2.test";
		builder.Configuration["R2:BucketName"] = "bucket";
		builder.Configuration["R2:FeedKey"] = "feed.json";
		builder.Configuration["Mcp:KnownProxies:0"] = "192.0.2.1";
		builder.Services.AddFeedEditor(builder.Configuration);
		builder.Services.AddSingleton(mocker.GetMock<IR2ClientFactory>().Object);
		var app = builder.Build();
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
