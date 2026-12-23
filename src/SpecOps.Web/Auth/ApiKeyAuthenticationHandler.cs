using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using SpecOps.Web.Services;

namespace SpecOps.Web.Auth;

/// <summary>
/// Signs API requests in by their key (<c>Authorization: Bearer specops_…</c>). Only the API uses this scheme, and
/// it's the only one the API accepts: a key can't open pages, and a browser's sign-in cookie can't call the API.
/// </summary>
public sealed class ApiKeyAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory loggerFactory,
    UrlEncoder encoder,
    ApiKeys keys,
    IHostEnvironment environment
) : AuthenticationHandler<AuthenticationSchemeOptions>(options, loggerFactory, encoder)
{
    public const string SchemeName = "ApiKey";

    private const string Bearer = "Bearer ";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith(Bearer, StringComparison.OrdinalIgnoreCase))
        {
            return AuthenticateResult.NoResult();
        }

        if (!Request.IsHttps && !environment.IsDevelopment() && !IsLocalhost(Request.Host.Host))
        {
            return AuthenticateResult.Fail(
                "Use HTTPS. This key was sent unencrypted, so replace it if others could have seen it."
            );
        }

        var (principal, problem) = await keys.CheckAsync(
            header[Bearer.Length..].Trim(),
            Context.Connection.RemoteIpAddress
        );
        return principal is null
            ? AuthenticateResult.Fail(problem!)
            : AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name));
    }

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        var result = await HandleAuthenticateOnceSafeAsync();
        Response.Headers.WWWAuthenticate = "Bearer";
        await TypedResults
            .Problem(
                result.Failure?.Message ?? "Send an API key: 'Authorization: Bearer <key>'.",
                statusCode: StatusCodes.Status401Unauthorized
            )
            .ExecuteAsync(Context);
    }

    private static bool IsLocalhost(string host) => host is "localhost" or "127.0.0.1" or "[::1]";
}
