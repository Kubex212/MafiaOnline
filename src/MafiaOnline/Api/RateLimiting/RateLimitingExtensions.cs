using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace Api.RateLimiting;

public static class RateLimitingExtensions
{
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    // Limits are per client IP per minute. They are deliberately loose enough for a group of
    // friends sharing one network to play together, and tight where abuse is cheap
    // (creating guest users, starting OAuth flows, creating lobbies, guessing lobby codes).
    private const int OAuthLimit = 10;
    private const int GuestSessionLimit = 30;
    private const int LobbyCreateLimit = 5;
    private const int LobbyJoinLimit = 30;
    private const int GeneralLimit = 300;

    public static IServiceCollection AddMafiaRateLimiting(this IServiceCollection services)
    {
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
            {
                var (bucket, limit) = Classify(context.Request);
                if (limit is null)
                    return RateLimitPartition.GetNoLimiter("exempt");

                var client = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
                return RateLimitPartition.GetFixedWindowLimiter($"{bucket}:{client}", _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = limit.Value,
                    Window = Window,
                    QueueLimit = 0
                });
            });

            options.OnRejected = async (context, cancellationToken) =>
            {
                var http = context.HttpContext;

                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    http.Response.Headers.RetryAfter =
                        ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                }

                http.RequestServices.GetRequiredService<ILoggerFactory>()
                    .CreateLogger("RateLimiting")
                    .LogWarning("Rate limit exceeded: {Method} {Path} from {Client}",
                        http.Request.Method, http.Request.Path, http.Connection.RemoteIpAddress);

                await http.Response.WriteAsJsonAsync(
                    new { error = "Too many requests. Please slow down and try again shortly." },
                    cancellationToken);
            };
        });

        return services;
    }

    // Returns the limit bucket for a request; a null limit means the request is not rate limited.
    private static (string Bucket, int? Limit) Classify(HttpRequest request)
    {
        var path = request.Path;

        if (path.StartsWithSegments("/health"))
            return ("health", null);

        if (path.StartsWithSegments("/api/auth/session"))
            return ("auth-session", GuestSessionLimit);

        if (path.StartsWithSegments("/api/auth"))
            return ("auth-oauth", OAuthLimit);

        if (HttpMethods.IsPost(request.Method))
        {
            var normalized = (path.Value ?? string.Empty).TrimEnd('/');

            if (normalized.Equals("/api/lobbies", StringComparison.OrdinalIgnoreCase))
                return ("lobby-create", LobbyCreateLimit);

            if (normalized.Equals("/api/lobbies/join", StringComparison.OrdinalIgnoreCase))
                return ("lobby-join", LobbyJoinLimit);
        }

        return ("general", GeneralLimit);
    }
}
