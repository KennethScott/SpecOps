using System.Globalization;
using System.Threading.RateLimiting;
using SpecOps.Web.Auth;

namespace SpecOps.Web.Infrastructure;

/// <summary>
/// HTTP rate limits. Script runs are limited per user inside the runner (they don't arrive as HTTP requests),
/// see RunnerOptions.MaxActiveRunsPerUser / MaxRunsPerMinutePerUser.
/// </summary>
public static class RateLimiting
{
    /// <summary>Sign-in, callback, dev sign-in and sign-out endpoints: per client IP.</summary>
    public const string AuthPolicy = "auth";

    /// <summary>API calls: per key. Mostly for systems checking on their runs; starting runs has its own limits.</summary>
    public const string ApiPolicy = "api";

    public static IServiceCollection AddSpecOpsRateLimiting(this IServiceCollection services) =>
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = (context, _) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var wait))
                {
                    context.HttpContext.Response.Headers.RetryAfter = Math.Ceiling(wait.TotalSeconds)
                        .ToString(CultureInfo.InvariantCulture);
                }

                return ValueTask.CompletedTask;
            };
            options.AddPolicy(ApiPolicy, http =>
                RateLimitPartition.GetFixedWindowLimiter(
                    http.User.UserId() ?? http.ClientIp() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 300,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                    }
                )
            );
            options.AddPolicy(AuthPolicy, http =>
                RateLimitPartition.GetFixedWindowLimiter(
                    http.ClientIp() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 20,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                    }
                )
            );
        });
}
