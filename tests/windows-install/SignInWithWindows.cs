#:package Microsoft.Playwright
#:property PublishAot=false
#:property JsonSerializerIsReflectionEnabledByDefault=true

// Signs in to an installed SpecOps with a Windows account, in a browser, and opens an administrators' page.
// Usage: dotnet run SignInWithWindows.cs -- <address> <account> <password>
using Microsoft.Playwright;

if (Microsoft.Playwright.Program.Main(["install", "chromium"]) != 0)
{
    return 1;
}

var address = args[0];
using var playwright = await Playwright.CreateAsync();
await using var browser = await playwright.Chromium.LaunchAsync();
await using var context = await browser.NewContextAsync(
    new()
    {
        // The certificate is for another name: see Test-Install.ps1.
        IgnoreHTTPSErrors = true,
        HttpCredentials = new() { Username = args[1], Password = args[2] },
    }
);
var page = await context.NewPageAsync();
await page.GotoAsync($"{address}/account/login");
await page.GetByRole(AriaRole.Link, new() { Name = "Continue with Windows" }).ClickAsync();
await page.WaitForURLAsync($"{address}/");
await page.GotoAsync($"{address}/admin/users");
await Assertions.Expect(page.GetByText(args[1]).First).ToBeVisibleAsync(new() { Timeout = 30_000 });
Console.WriteLine($"Signed in as {args[1]}");
return 0;
