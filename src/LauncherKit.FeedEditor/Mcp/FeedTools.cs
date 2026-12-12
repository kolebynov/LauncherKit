using System.ComponentModel;
using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Amazon.Runtime;
using Amazon.S3;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using LauncherKit.FeedEditor.Feed;
using LauncherKit.FeedEditor.Feed.Json;
using LauncherKit.FeedEditor.Storage;

namespace LauncherKit.FeedEditor.Mcp;

internal sealed class FeedTools(IHttpContextAccessor accessor, IR2ClientFactory factory, IOptions<R2Settings> settings,
	UploadTickets tickets, ILogger<FeedTools> logger)
{
	private const string Conflict = "Feed changed. Read it again and reconsider the patch against the new etag.";
	private static readonly JsonSerializerOptions StoredJson = new()
	{
		WriteIndented = true,
		NewLine = "\n",
		Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
	};

	// Validate the raw keys before SDK binding: a misspelled dryRun must never become a live write.
	internal static McpRequestHandler<CallToolRequestParams, CallToolResult> ValidateArguments(
		McpRequestHandler<CallToolRequestParams, CallToolResult> next) => async (request, cancellationToken) =>
	{
		var parameters = request.Params;
		var arguments = parameters?.Arguments;
		if (parameters?.Name == "patch_feed")
		{
			if (arguments is null || arguments.Keys.Any(key => key is not ("etag" or "operations" or "dryRun"))
				|| !arguments.TryGetValue("etag", out var etag) || etag.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(etag.GetString())
				|| !arguments.TryGetValue("operations", out var operations) || operations.ValueKind != JsonValueKind.Array || operations.GetArrayLength() == 0
				|| (arguments.TryGetValue("dryRun", out var dryRun) && dryRun.ValueKind is not (JsonValueKind.True or JsonValueKind.False)))
			{
				return Error("Expected etag (string), operations (nonempty array) and optional dryRun (boolean). No other arguments are accepted.");
			}
		}
		else if (parameters?.Name == "prepare_upload")
		{
			if (arguments is not { Count: 1 } || !arguments.TryGetValue("s3Path", out var key) || key.ValueKind != JsonValueKind.String)
			{
				return Error("Expected only s3Path (string).");
			}
		}
		else if (parameters?.Name is "browse_feed" or "read_feed" or "get_feed_schema")
		{
			if (arguments is not { Count: > 0 } ? parameters.Name == "read_feed"
				: arguments.Count != 1 || !arguments.TryGetValue("path", out var path) || path.ValueKind != JsonValueKind.String)
			{
				return Error("Expected a string path (JSON Pointer, empty string for the root).");
			}
		}

		return await next(request, cancellationToken);
	};

	[McpServerTool(Name = "browse_feed", ReadOnly = true, Destructive = false)]
	[Description("Summarize immediate feed children with their JSON Pointers and the current etag. Start at the root (empty path).")]
	public Task<CallToolResult> Browse(string path = "", CancellationToken cancellationToken = default) =>
		WithFeed((_, stored, root) =>
		{
			var summary = FeedDocument.Browse(root, path);
			summary["etag"] = stored.ETag;
			return Task.FromResult(Result(summary));
		}, cancellationToken);

	[McpServerTool(Name = "read_feed", ReadOnly = true, Destructive = false)]
	[Description("Read the exact JSON value at a JSON Pointer and its feed etag. Empty path reads the entire feed.")]
	public Task<CallToolResult> Read(string path, CancellationToken cancellationToken) =>
		WithFeed((_, stored, root) => Task.FromResult(Result(new JsonObject
		{
			["etag"] = stored.ETag,
			["value"] = FeedDocument.Read(root, path),
		})), cancellationToken);

	[McpServerTool(Name = "get_feed_schema", ReadOnly = true, Destructive = false)]
	[Description("Get JSON Schema for a feed JSON Pointer, including absent fields and variants. Empty path gives the whole schema. Put $type first in case objects.")]
	public static CallToolResult Schema(string path = "")
	{
		try
		{
			return Result(FeedSchema.Get(path));
		}
		catch (ArgumentException e)
		{
			return Error(e.Message);
		}
	}

	[McpServerTool(Name = "prepare_upload", Destructive = false, ReadOnly = false)]
	[Description("Prepare one create-only upload to a bucket-relative s3Path. Read feed:content first. Keep the ticket secret. Does not edit the feed.")]
	public async Task<CallToolResult> PrepareUpload(string s3Path, CancellationToken cancellationToken)
	{
		if (string.IsNullOrWhiteSpace(s3Path) || Encoding.UTF8.GetByteCount(s3Path) > 1024
			|| s3Path == settings.Value.FeedKey || s3Path.AsSpan().ContainsAny("\\:?#%") || s3Path.Any(char.IsControl)
			|| s3Path.Split('/').Any(segment => segment is "" or "." or ".." || segment.AsSpan().Trim().Length != segment.Length))
		{
			return Error("Expected a safe bucket-relative file path of at most 1024 UTF-8 bytes, different from the feed key.");
		}

		var context = accessor.HttpContext!;
		var request = context.Request;
		string Url(string path) => UriHelper.BuildAbsolute(Uri.UriSchemeHttps, request.Host, request.PathBase, path);
		try
		{
			var client = context.Features.Get<FeedAccess.Credentials>()!.Open(factory);
			var ticket = await tickets.PrepareAsync(client, s3Path, cancellationToken);
			return Result(new JsonObject
			{
				["uploaderVersion"] = UploadEndpoints.Version,
				["uploaderUrl"] = Url(UploadEndpoints.ScriptPath),
				["uploadUrl"] = Url(UploadEndpoints.ApiPath),
				["ticket"] = ticket,
			});
		}
		catch (Exception e) when (UploadEndpoints.IsUploadFailure(e, cancellationToken))
		{
			return Error(UploadEndpoints.Describe(e).Message);
		}
	}

	[McpServerTool(Name = "patch_feed", Destructive = true, ReadOnly = false)]
	[Description("Apply one ordered RFC 6902 JSON Patch, validate the entire feed, and SAVE immediately unless dryRun is true. Use the exact etag from browse/read. On conflict reread and reconsider; never blindly retry.")]
	public Task<CallToolResult> Patch(string etag,
		[Description("Array of 1–256 operations with op, path, and value or from as appropriate. Use JSON Pointers. Use test to check indexed identities. Put $type first in case objects.")]
		JsonElement[] operations, bool dryRun = false, CancellationToken cancellationToken = default) =>
		WithFeed(async (client, stored, root) =>
		{
			if (etag != stored.ETag)
			{
				return Error(Conflict);
			}

			var patched = FeedDocument.Apply(root, operations);
			FeedSchema.Validate(patched);
			// Persist the patched wire document, not model defaults that could undo a remove or omit an empty list.
			var json = patched.ToJsonString(StoredJson);
			var errors = FeedValidator.Validate(FeedJson.Deserialize(json));
			if (errors.Count > 0)
			{
				return Error(string.Join('\n', errors.Select(error => $"{error.Location}: {error.Message}")));
			}

			if (dryRun)
			{
				return Result(new JsonObject { ["saved"] = false, ["etag"] = stored.ETag, ["preview"] = patched });
			}

			var response = await stored.SaveAsync(client, settings.Value, json, overwrite: false, cancellationToken);
			return Result(new JsonObject { ["saved"] = true, ["etag"] = response.ETag });
		}, cancellationToken);

	private async Task<CallToolResult> WithFeed(Func<IAmazonS3, StoredFeed, JsonNode, Task<CallToolResult>> execute, CancellationToken cancellationToken)
	{
		var credentials = accessor.HttpContext!.Features.Get<FeedAccess.Credentials>()!;
		try
		{
			using var client = credentials.Open(factory);
			var stored = await StoredFeed.LoadAsync(client, settings.Value, cancellationToken);
			if (string.IsNullOrWhiteSpace(stored.ETag) || stored.ETag == "*")
			{
				return Error("Storage did not return a usable feed etag.");
			}

			try
			{
				var root = JsonNode.Parse(stored.Json, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false });
				return root is JsonObject ? await execute(client, stored, root) : Error("The stored feed must be a JSON object.");
			}
			catch (JsonException e)
			{
				return Error($"Invalid feed JSON at {e.Path ?? "the root"}. Check the schema and $type ordering.");
			}
			catch (ArgumentException e)
			{
				return Error(e.Message);
			}
		}
		catch (AmazonServiceException e) when (e.StatusCode is HttpStatusCode.PreconditionFailed or HttpStatusCode.Conflict)
		{
			return Error(Conflict);
		}
		catch (AmazonServiceException e) when (e.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
		{
			return Error("R2 denied access. Check the configured credentials and permissions.");
		}
		catch (Exception e) when (e is AmazonServiceException or AmazonClientException or HttpRequestException or IOException or ArgumentException)
		{
			// SDK exceptions can include credentials and request details.
			logger.LogWarning("MCP feed storage request failed ({ExceptionType})", e.GetType().Name);
			return Error("R2 request failed. Read the feed again before retrying an edit.");
		}
	}

	private static CallToolResult Result(JsonNode value) => new()
	{
		Content = [new TextContentBlock { Text = value.ToJsonString() }],
	};

	private static CallToolResult Error(string message) => new()
	{
		IsError = true,
		Content = [new TextContentBlock { Text = message }],
	};
}
