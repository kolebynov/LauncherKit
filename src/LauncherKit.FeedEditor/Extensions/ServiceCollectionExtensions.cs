using System.Net;
using Microsoft.AspNetCore.HttpOverrides;
using ModelContextProtocol.AspNetCore;
using LauncherKit.FeedEditor.Mcp;
using LauncherKit.FeedEditor.Storage;

namespace LauncherKit.FeedEditor.Extensions;

public static class ServiceCollectionExtensions
{
	public static IServiceCollection AddFeedEditor(this IServiceCollection services, IConfiguration configuration)
	{
		services.AddOptions<R2Settings>()
			.Bind(configuration.GetSection(R2Settings.SectionName))
			.ValidateDataAnnotations()
			.ValidateOnStart();
		services.AddSingleton<IR2ClientFactory, R2ClientFactory>();
		services.AddSingleton<IObjectUploadService, ObjectUploadService>();
		services.AddSingleton(TimeProvider.System);
		services.AddSingleton<UploadTickets>();
		services.AddHostedService(provider => provider.GetRequiredService<UploadTickets>());
		services.AddScoped<FeedSession>();
		services.AddHttpContextAccessor();
		services.Configure<ForwardedHeadersOptions>(options =>
		{
			options.ForwardedHeaders = ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedPrefix;
			foreach (var proxy in configuration.GetSection("Mcp:KnownProxies").GetChildren())
			{
				options.KnownProxies.Add(IPAddress.Parse(proxy.Value!));
			}
		});
		services.AddMcpServer(options => options.ServerInstructions = FeedGuidance.Instructions)
			.WithHttpTransport(options => options.SessionMode = HttpServerSessionMode.Stateless)
			.WithRequestFilters(filters => filters.AddCallToolFilter(FeedTools.ValidateArguments))
			.WithResources<FeedGuidance>()
			.WithTools<FeedTools>();
		return services;
	}

	internal static void MapFeedMcp(this WebApplication app)
	{
		const string path = "/mcp";
		static bool IsFeedRequest(HttpContext context) =>
			context.Request.Path.StartsWithSegments(path, StringComparison.OrdinalIgnoreCase)
			|| context.Request.Path.StartsWithSegments(UploadEndpoints.ApiPath, StringComparison.OrdinalIgnoreCase)
			|| context.Request.Path.StartsWithSegments("/uploader", StringComparison.OrdinalIgnoreCase);

		// The proxy can terminate TLS for feed clients without forwarding the public scheme.
		app.UseWhen(context => !IsFeedRequest(context), branch => branch.UseHttpsRedirection());
		app.UseWhen(IsFeedRequest, branch =>
		{
			branch.UseForwardedHeaders();
			branch.UseMiddleware<FeedAccess>();
		});
		app.MapMcp(path);
		UploadEndpoints.Map(app);
	}
}
