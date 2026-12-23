#:package Microsoft.Playwright
#:property PublishAot=false
#:property JsonSerializerIsReflectionEnabledByDefault=true

// Signs in to an installed SpecOps as the dev user, runs PowerShell in the Terminal and prints its output.
// Usage: dotnet run RunScript.cs -- <address> <PowerShell code>
using System.Text.Json;
using Microsoft.Playwright;

if (Microsoft.Playwright.Program.Main(["install", "chromium"]) != 0)
{
    return 1;
}

var address = args[0];
using var playwright = await Playwright.CreateAsync();
await using var browser = await playwright.Chromium.LaunchAsync();
var page = await browser.NewPageAsync();
await page.AddInitScriptAsync($"localStorage.setItem('specops-terminal-code', {JsonSerializer.Serialize(args[1])})");

await page.GotoAsync($"{address}/account/login");
await page.GetByRole(AriaRole.Button, new() { Name = "Sign in as dev user" }).ClickAsync();
await page.WaitForURLAsync($"{address}/");

await page.GotoAsync($"{address}/terminal");
var run = page.GetByRole(AriaRole.Button, new() { Name = "Run", Exact = true });
await Assertions.Expect(run).ToBeEnabledAsync(new() { Timeout = 60_000 });
await run.ClickAsync();
var log = page.GetByRole(AriaRole.Log);
await Assertions.Expect(log).ToContainTextAsync("Finished:", new() { Timeout = 60_000 });
Console.WriteLine(await log.InnerTextAsync());
return 0;
