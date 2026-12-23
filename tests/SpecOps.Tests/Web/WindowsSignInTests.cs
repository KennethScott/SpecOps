using System.Net;
using System.Security.Claims;
using System.Security.Principal;
using Microsoft.AspNetCore.Mvc.Testing;
using SpecOps.Web.Auth;

namespace SpecOps.Tests.Web;

/// <summary>What Windows sign-in makes of a Windows account. The handshake itself is tested by the install test.</summary>
public sealed class WindowsSignInTests(SpecOpsWebFactory factory) : IClassFixture<SpecOpsWebFactory>
{
    [Fact]
    public void Only_groups_that_policies_name_are_kept()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows only.");
            return;
        }

        using var me = WindowsIdentity.GetCurrent();
        const string everyone = "S-1-1-0";
        const string entraGroup = "00000000-0000-0000-0000-000000000000";

        // Names depend on the Windows language, so look one up.
        var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null).Translate(typeof(NTAccount)).Value;
        var guests = new SecurityIdentifier(WellKnownSidType.BuiltinGuestsSid, null).Translate(typeof(NTAccount)).Value;

        var info = WindowsSignIn.LoginInfo(me, [everyone, users, guests, @"CORP\No such group", entraGroup, "S-1-bad"]);

        Assert.Equal(("Windows", me.User!.Value), (info.LoginProvider, info.ProviderKey));
        var identity = ExternalIdentity.Create(info.LoginProvider, info.ProviderKey, info.Principal, null);
        Assert.Equal(me.Name, identity.AccountName);
        Assert.Equal(me.Name, identity.DisplayName);
        Assert.Equal([everyone, users], identity.Groups);
    }

    [Theory]
    [InlineData("Kerberos", false)]
    [InlineData("NTLM", true)]
    [InlineData("", true)]
    public void Anything_but_kerberos_counts_as_ntlm(string type, bool ntlm) =>
        Assert.Equal(ntlm, WindowsSignIn.IsNtlm(new ClaimsPrincipal(new ClaimsIdentity([], type))));

    [Fact]
    public async Task Its_off_unless_turned_on()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var cancel = TestContext.Current.CancellationToken;

        Assert.DoesNotContain(
            "windows-login",
            await client.GetStringAsync("/account/login", cancel),
            StringComparison.Ordinal
        );
        var response = await client.GetAsync("/account/windows-login", cancel);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
