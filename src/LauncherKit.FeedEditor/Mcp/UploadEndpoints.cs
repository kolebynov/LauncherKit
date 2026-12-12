using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Amazon.Runtime;
using Microsoft.AspNetCore.Http.Features;
using LauncherKit.FeedEditor.Storage;

namespace LauncherKit.FeedEditor.Mcp;

internal static class UploadEndpoints
{
	// Bump whenever the embedded script changes: clients cache it by origin and version.
	internal const string Version = "1.0.0";
	internal const string ScriptPath = $"/uploader/{Version}/feed-upload.py";
	internal const string ApiPath = "/api/uploads";

	private static readonly JsonSerializerOptions RequestJson = new()
	{
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		AllowDuplicateProperties = false,
		UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
		RespectRequiredConstructorParameters = true,
		RespectNullableAnnotations = true,
	};

	private sealed record StartRequest(long Size, string ContentType);
	private sealed record CompleteRequest(string[] Etags, string Sha256);

	internal static void Map(WebApplication app)
	{
		app.MapGet(ScriptPath, (HttpResponse response) =>
		{
			response.Headers.CacheControl = "public, max-age=31536000, immutable";
			response.Headers.XContentTypeOptions = "nosniff";
			return Results.Stream(typeof(UploadEndpoints).Assembly.GetManifestResourceStream("feed-upload.py")!,
				"text/x-python", "feed-upload.py");
		});

		var api = app.MapGroup(ApiPath).AddEndpointFilter(HandleErrors);
		api.MapPost("/start", async (HttpContext context, UploadTickets tickets, CancellationToken token) =>
		{
			var ticket = Ticket(context);
			await tickets.CheckAdmissionAsync(ticket, token);
			var request = await Read<StartRequest>(context.Request, 4096, token);
			return await tickets.StartAsync(ticket, request.Size, request.ContentType, token);
		});
		api.MapPost("/parts/{number}", (HttpContext context, UploadTickets tickets, int number, CancellationToken token) =>
			tickets.SignAsync(Ticket(context, bodyAllowed: false), number, token));
		api.MapPost("/complete", async (HttpContext context, UploadTickets tickets, CancellationToken token) =>
		{
			var ticket = Ticket(context);
			await tickets.CheckAdmissionAsync(ticket, token);
			// Enough for 10,000 quoted R2 ETags plus JSON escaping and the digest.
			var request = await Read<CompleteRequest>(context.Request, 1024 * 1024, token);
			return await tickets.CompleteAsync(ticket, request.Etags, request.Sha256, token);
		});
		api.MapPost("/abort", async (HttpContext context, UploadTickets tickets, CancellationToken token) =>
		{
			await tickets.AbortAsync(Ticket(context, bodyAllowed: false), token);
			return Results.NoContent();
		});
	}

	private static string Ticket(HttpContext context, bool bodyAllowed = true)
	{
		if (!bodyAllowed && context.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true)
		{
			throw new JsonException();
		}

		return context.Features.Get<FeedAccess.UploadAuthorization>()!.Ticket;
	}

	private static async ValueTask<T> Read<T>(HttpRequest request, int limit, CancellationToken token) where T : class
	{
		if (request.ContentLength > limit)
		{
			throw new TicketException(413, "Upload request too large.");
		}

		if (request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } body
			&& (body.MaxRequestBodySize is null || body.MaxRequestBodySize > limit))
		{
			body.MaxRequestBodySize = limit;
		}

		if (!request.HasJsonContentType())
		{
			throw new JsonException();
		}

		return await JsonSerializer.DeserializeAsync<T>(request.Body, RequestJson, token) ?? throw new JsonException();
	}

	private static async ValueTask<object?> HandleErrors(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
	{
		var context = invocation.HttpContext;
		if (context.Request.QueryString.HasValue)
		{
			return Results.BadRequest();
		}

		try
		{
			return await next(invocation);
		}
		catch (Exception e) when (IsUploadFailure(e, context.RequestAborted))
		{
			var (status, message) = Describe(e);
			if (status == StatusCodes.Status401Unauthorized)
			{
				context.Response.Headers.WWWAuthenticate = "Bearer";
			}

			return Results.Json(new { error = message }, statusCode: status);
		}
	}

	internal static bool IsUploadFailure(Exception error, CancellationToken token) =>
		error is TicketException or UploadConflictException or FeedStorageException or AmazonServiceException or AmazonClientException
			or HttpRequestException or IOException or ArgumentException or JsonException or TimeoutException
		|| error is OperationCanceledException && !token.IsCancellationRequested;

	internal static (int Status, string Message) Describe(Exception error) => error switch
	{
		TicketException ticket => (ticket.StatusCode, ticket.Message),
		UploadConflictException => (409, "Object already exists or does not match the upload. Choose a different key."),
		BadHttpRequestException { StatusCode: 413 } => (413, "Upload request too large."),
		ArgumentException or JsonException or BadHttpRequestException => (400, "Invalid upload request."),
		_ when (error is FeedStorageException ? error.InnerException : error) is AmazonServiceException
			{ StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden } => (403, "R2 denied access. Check credentials and permissions."),
		_ => (502, "R2 upload request failed. Check the destination before retrying."),
	};
}
