using System.Security.Principal;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using SpecOps.Core.Configuration;
using SpecOps.Data;
using SpecOps.Web.Infrastructure;
using SpecOps.Web.Services;

namespace SpecOps.Web.Auth;

/// <summary>
/// Sign-in/out endpoints. Handlers return TypedResults with declared result types, so the possible outcomes of each
/// endpoint are visible in its signature (and to OpenAPI/tests).
/// </summary>
public static class AccountEndpoints
{
    public static IEndpointRouteBuilder MapAccountEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var account = endpoints.MapGroup("/account").AllowAnonymous().RequireRateLimiting(RateLimiting.AuthPolicy);

        account.MapPost("/external-login", ExternalLoginAsync);
        account.MapGet("/external-callback", ExternalCallbackAsync);
        // The handshake's first answers are 401s. The "not found" page would run those requests again, which breaks it.
        account.MapGet("/windows-login", WindowsLoginAsync).WithMetadata(new SkipStatusCodePagesAttribute());
        account.MapPost("/dev-login", DevLoginAsync);
        account.MapPost("/logout", LogoutAsync);

        return endpoints;
    }

    /// <summary>Starts the challenge with the chosen identity provider.</summary>
    internal static async Task<Results<ChallengeHttpResult, RedirectHttpResult>> ExternalLoginAsync(
        HttpContext http,
        [FromForm] string provider,
        [FromForm] string? returnUrl,
        SignInManager<SpecOpsUser> signIn
    )
    {
        var schemes = await signIn.GetExternalAuthenticationSchemesAsync();
        if (!schemes.Any(s => string.Equals(s.Name, provider, StringComparison.Ordinal)))
        {
            return TypedResults.LocalRedirect("~/account/login?error=unknown-provider");
        }

        var callback =
            $"{http.Request.PathBase}/account/external-callback{QueryString.Create("returnUrl", SafeReturnUrl(returnUrl))}";
        var properties = signIn.ConfigureExternalAuthenticationProperties(provider, callback);
        return TypedResults.Challenge(properties, [provider]);
    }

    /// <summary>Where the identity provider sends the user back: provision/refresh the user and sign them in.</summary>
    internal static async Task<RedirectHttpResult> ExternalCallbackAsync(
        HttpContext http,
        string? returnUrl,
        string? remoteError,
        SignInManager<SpecOpsUser> signIn,
        ExternalSignInService externalSignIn
    )
    {
        if (remoteError is not null)
        {
            return TypedResults.LocalRedirect("~/account/login?error=provider");
        }

        var info = await signIn.GetExternalLoginInfoAsync();
        if (info is null)
        {
            return TypedResults.LocalRedirect("~/account/login?error=no-login-info");
        }

        var result = await externalSignIn.SignInExternalAsync(info, http.ClientIp());
        await http.SignOutAsync(IdentityConstants.ExternalScheme);
        return Redirect(result, returnUrl);
    }

    /// <summary>
    /// Signs in with the browser's Windows account. A GET, because the browser repeats the request while it proves who it is.
    /// </summary>
    internal static async Task<Results<ContentHttpResult, RedirectHttpResult, NotFound>> WindowsLoginAsync(
        HttpContext http,
        string? returnUrl,
        IOptions<AuthSettings> settings,
        IOptionsMonitor<SpecOpsOptions> options,
        ExternalSignInService externalSignIn
    )
    {
        if (!settings.Value.Windows.Enabled || !OperatingSystem.IsWindows())
        {
            return TypedResults.NotFound();
        }

        var windows = await http.AuthenticateAsync(WindowsSignIn.Scheme);
        if (windows.Principal?.Identity is not WindowsIdentity { User: not null } identity || identity.IsAnonymous)
        {
            // The browser answers the challenge by itself; the page only shows if it can't, or someone cancels its prompt.
            await http.ChallengeAsync(WindowsSignIn.Scheme);
            return TypedResults.Content(
                "<!DOCTYPE html><title>SpecOps</title><p>Windows sign-in didn't complete. <a href=\"login\">Back to sign in</a></p>",
                "text/html",
                statusCode: StatusCodes.Status401Unauthorized
            );
        }

        if (WindowsSignIn.IsNtlm(windows.Principal) && !settings.Value.Windows.AllowNtlm)
        {
            return TypedResults.LocalRedirect("~/account/login?error=ntlm");
        }

        var info = WindowsSignIn.LoginInfo(identity, options.CurrentValue.Policies.SelectMany(p => p.Groups));
        return Redirect(await externalSignIn.SignInExternalAsync(info, http.ClientIp()), returnUrl);
    }

    private static RedirectHttpResult Redirect(ExternalSignInResult result, string? returnUrl) =>
        result.Outcome switch
        {
            SignInOutcome.SignedIn => TypedResults.LocalRedirect(SafeReturnUrl(returnUrl)),
            // The sign-in ID lets an admin add this person to Auth:BootstrapAdmins or find them on the Users page.
            SignInOutcome.PendingApproval => TypedResults.LocalRedirect(
                $"~/account/pending{QueryString.Create("id", result.SignInId ?? "")}"
            ),
            SignInOutcome.Disabled => TypedResults.LocalRedirect("~/account/denied"),
            _ => TypedResults.LocalRedirect("~/account/login?error=failed"),
        };

    /// <summary>Development only: sign in as an admin without an identity provider.</summary>
    internal static async Task<Results<RedirectHttpResult, NotFound>> DevLoginAsync(
        HttpContext http,
        [FromForm] string? returnUrl,
        IOptions<AuthSettings> settings,
        IHostEnvironment environment,
        ExternalSignInService externalSignIn
    )
    {
        if (!settings.Value.DevSignIn || !environment.IsDevelopment())
        {
            return TypedResults.NotFound();
        }

        await externalSignIn.SignInDevUserAsync(http.ClientIp());
        return TypedResults.LocalRedirect(SafeReturnUrl(returnUrl));
    }

    internal static async Task<RedirectHttpResult> LogoutAsync(
        HttpContext http,
        SignInManager<SpecOpsUser> signIn,
        AuditLog audit
    )
    {
        if (http.User.Identity?.IsAuthenticated == true)
        {
            await audit.RecordAsync(http.User, AuditActions.SignOut, clientIp: http.ClientIp());
        }

        await signIn.SignOutAsync();
        return TypedResults.LocalRedirect("~/account/login?signedOut=true");
    }

    /// <summary>Only same-site paths; anything else (absolute URLs, protocol-relative "//host") goes home.</summary>
    internal static string SafeReturnUrl(string? returnUrl) =>
        !string.IsNullOrEmpty(returnUrl)
        && returnUrl[0] == '/'
        && (returnUrl.Length == 1 || (returnUrl[1] != '/' && returnUrl[1] != '\\'))
            ? returnUrl
            : "~/";
}
