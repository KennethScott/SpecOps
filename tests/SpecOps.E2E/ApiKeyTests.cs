using System.Net;
using System.Net.Http.Headers;

namespace SpecOps.E2E;

/// <summary>Admin > Configure > API keys: create a key in the browser, call the API with it, then delete it.</summary>
public sealed class ApiKeyTests(SpecOpsApp app)
{
    [Fact]
    public async Task An_admin_creates_a_key_that_starts_a_script_and_then_deletes_it()
    {
        var page = await app.SignedInPageAsync();
        await page.GotoInteractiveAsync("admin/config/api-keys");
        await app.WithDiagnosticsAsync(page, async () =>
        {
            await page.GetByRole(AriaRole.Button, new() { Name = "Add API key" }).ClickAsync();
            await page.GetByLabel("API key name").FillAsync("E2E system");
            await page.Locator("#scripts-new").FillAsync("warm");
            await page.GetByRole(AriaRole.Option, new() { Name = "Demo (warm runspace)" }).ClickAsync();
            await page.Keyboard.PressAsync("Escape");
            await page.GetByRole(AriaRole.Button, new() { Name = "Create key" }).ClickAsync();
            var key = await page.GetByLabel("New API key").TextContentAsync();

            using var client = new HttpClient { BaseAddress = app.BaseAddress };
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
            var started = await client.PostAsJsonAsync(
                "api/scripts/demo-pooled/runs",
                new { requestedBy = "jsmith", reference = "INC42" },
                TestContext.Current.CancellationToken
            );
            Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);

            // Everyone can tell where the run came from.
            await page.GotoInteractiveAsync(started.Headers.Location!.ToString()["/api/".Length..]);
            await Expect(page.GetByText("Started by API: E2E system, for jsmith (INC42)")).ToBeVisibleAsync();

            // The key itself is never shown again.
            await page.GotoInteractiveAsync("admin/config/api-keys");
            await Expect(page.GetByText($"{key![..12]}…")).ToBeVisibleAsync();
            await Expect(page.GetByText(key)).ToHaveCountAsync(0);
            await page.GetByRole(AriaRole.Button, new() { Name = "Delete", Exact = true }).ClickAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "Delete key" }).ClickAsync();
            await Expect(page.GetByRole(AriaRole.Status)).ToHaveTextAsync("Deleted 'E2E system'.");

            var refused = await client.GetAsync("api/scripts", TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        });
    }
}
