using System.Runtime.Versioning;
using System.Security.Claims;
using System.Security.Principal;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;

namespace SpecOps.Web.Auth;

/// <summary>
/// "Continue with Windows" for servers in an Active Directory domain. Everything specific to Windows is here: it proves
/// who someone is, and from there they're a SpecOps user like anyone else (<see cref="ExternalSignInService"/>).
/// </summary>
public static class WindowsSignIn
{
    public const string Scheme = "Windows";

    public static AuthenticationBuilder AddWindowsSignIn(this AuthenticationBuilder auth) =>
        // No display name, so it isn't listed with the providers that redirect to another site.
        auth.AddNegotiate(
            Scheme,
            displayName: null,
            // Only the sign-in request is authenticated; SpecOps's cookie takes over. Never remember the person for the
            // connection, because a proxy may share it between people.
            options =>
            {
                options.PersistKerberosCredentials = false;
                options.PersistNtlmCredentials = false;
            }
        );

    /// <summary>NTLM can be relayed: someone tricked into signing in to another server could be impersonated here.</summary>
    public static bool IsNtlm(ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        return !string.Equals(principal.Identity?.AuthenticationType, "Kerberos", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The sign-in as <see cref="ExternalSignInService"/> takes it. People are known by their SID, which outlives a
    /// rename. Of their groups, only those in <paramref name="policyGroups"/> are kept: in a large domain people are in
    /// hundreds, too many for a cookie.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static ExternalLoginInfo LoginInfo(WindowsIdentity identity, IEnumerable<string> policyGroups)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(policyGroups);
        var memberOf = (identity.Groups ?? []).Select(g => g.Value).ToHashSet(StringComparer.Ordinal);
        var groups = policyGroups
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(g => FindSid(g) is { } sid && memberOf.Contains(sid.Value));
        var principal = new ClaimsPrincipal(
            new ClaimsIdentity(
                [
                    new Claim(ExternalIdentity.AccountNameClaim, identity.Name),
                    new Claim("name", identity.Name),
                    .. groups.Select(g => new Claim("groups", g)),
                ],
                Scheme
            )
        );
        return new ExternalLoginInfo(principal, Scheme, identity.User!.Value, Scheme);
    }

    /// <summary>The SID of a group written as DOMAIN\name or as a SID; null for anything else, or if there's none.</summary>
    [SupportedOSPlatform("windows")]
    private static SecurityIdentifier? FindSid(string group)
    {
        try
        {
            return group.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase) ? new SecurityIdentifier(group)
                : group.Contains('\\', StringComparison.Ordinal)
                    ? (SecurityIdentifier)new NTAccount(group).Translate(typeof(SecurityIdentifier))
                : null;
        }
        catch (SystemException)
        {
            // No such group, or no domain controller to ask: grant nothing.
            return null;
        }
    }
}
