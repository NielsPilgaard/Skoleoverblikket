using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;

namespace Skoleoverblikket.Api;

public static class RateLimitingExtensions
{
	public static IServiceCollection AddApiRateLimiting(this IServiceCollection services)
	{
		// Behind Traefik, RemoteIpAddress is the proxy's until UseForwardedHeaders has run. Without it,
		// every visitor would share one bucket and five demo requests would block everyone.
		services.Configure<ForwardedHeadersOptions>(options =>
		{
			options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
			// The API is reachable only through Traefik, which replaces X-Forwarded-For from the internet
			// with the client's address. ForwardLimit 1 reads just that last entry, so it can't be spoofed.
			options.KnownIPNetworks.Clear();
			options.KnownProxies.Clear();
		});

		services.AddRateLimiter(options =>
		{
			options.AddPolicy("demo-request", context => PerClientIp(context, permits: 5, TimeSpan.FromMinutes(15)));
			// A school signs up once. This stops scripts creating schools and logins in bulk.
			options.AddPolicy("signup", context => PerClientIp(context, permits: 20, TimeSpan.FromHours(1)));
			// The signup form searches while the admin types. The register we ask is a free, shared service.
			options.AddPolicy("company-lookup", context => PerClientIp(context, permits: 100, TimeSpan.FromMinutes(15)));
			// The signup page asks once per visit how long the trial is.
			options.AddPolicy("signup-trial", context => PerClientIp(context, permits: 60, TimeSpan.FromMinutes(15)));
			options.AddPolicy("partner-invitation", context => PerClientIp(context, permits: 30, TimeSpan.FromMinutes(15)));
			options.OnRejected = async (context, _) =>
				await Results.Problem(
					statusCode: StatusCodes.Status429TooManyRequests,
					title: "For mange forsøg",
					detail: "Der er kommet for mange forsøg herfra. Vent lidt, og prøv igen.").ExecuteAsync(context.HttpContext);
		});

		return services;
	}

	private static RateLimitPartition<string> PerClientIp(HttpContext context, int permits, TimeSpan window) =>
		RateLimitPartition.GetFixedWindowLimiter(
			partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
			factory: _ => new FixedWindowRateLimiterOptions
			{
				PermitLimit = permits,
				Window = window,
				QueueLimit = 0,
			});
}
