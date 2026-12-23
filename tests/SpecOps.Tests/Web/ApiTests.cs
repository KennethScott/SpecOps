using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SpecOps.Core.Security;
using SpecOps.Data;
using SpecOps.Web.Services;

namespace SpecOps.Tests.Web;

/// <summary>The API other systems call, and the keys they call it with, against the sample scripts.</summary>
public sealed class ApiTests(SpecOpsWebFactory factory) : IClassFixture<SpecOpsWebFactory>
{
    private static readonly string[] DemoOnly = ["demo"];

    private static readonly ClaimsPrincipal Admin = new(
        new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, "admin-1"), new Claim(ClaimTypes.Role, SpecOpsAuthorizer.AdminRole)],
            "test"
        )
    );

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private ApiKeys Keys => factory.Services.GetRequiredService<ApiKeys>();

    private static ApiKeySettings Settings(params string[] scripts) => new($"Key {Guid.NewGuid():N}", scripts, []);

    private async Task<string> NewKeyAsync(ApiKeySettings? settings = null)
    {
        var result = await Keys.CreateAsync(Admin, settings ?? Settings(DemoOnly), 30);
        Assert.Empty(result.Errors);
        return result.Key!;
    }

    private async Task<Guid> IdOfAsync(ApiKeySettings settings) =>
        (await Keys.ListAsync())
            .Single(k => string.Equals(k.Settings.Name, settings.Name, StringComparison.Ordinal))
            .Id;

    private HttpClient Client(string? key)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = key is null ? null : new AuthenticationHeaderValue("Bearer", key);
        return client;
    }

    private static Task<HttpResponseMessage> StartAsync(HttpClient client, object body, string script = "demo") =>
        client.PostAsJsonAsync($"/api/scripts/{script}/runs", body, Cancel);

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>(Cancel);

    private static async Task<JsonElement> FinishedAsync(HttpClient client, string id)
    {
        while (true)
        {
            var run = await client.GetFromJsonAsync<JsonElement>($"/api/runs/{id}", Cancel);
            if (run.GetProperty("finished").GetBoolean())
            {
                return run;
            }

            await Task.Delay(200, Cancel);
        }
    }

    [Fact]
    public async Task A_key_starts_a_script_and_reads_everything_it_produced()
    {
        var settings = Settings(DemoOnly);
        var client = Client(await NewKeyAsync(settings));

        var started = await StartAsync(
            client,
            new
            {
                parameters = new
                {
                    message = "From the API",
                    Count = 1,
                    DelaySeconds = 0,
                    IncludeErrors = false,
                },
                requestedBy = "jsmith",
                reference = "INC0012345",
            }
        );

        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        var id = (await JsonAsync(started)).GetProperty("id").GetString()!;
        Assert.Equal($"/api/runs/{id}", started.Headers.Location?.ToString());

        var run = await FinishedAsync(client, id);
        Assert.Equal("Succeeded", run.GetProperty("status").GetString());
        Assert.Equal("jsmith", run.GetProperty("requestedBy").GetString());
        Assert.Equal("INC0012345", run.GetProperty("reference").GetString());
        Assert.Equal(1, run.GetProperty("warningCount").GetInt32());

        var output = await client.GetFromJsonAsync<JsonElement>($"/api/runs/{id}/output", Cancel);
        var last = output.EnumerateArray().Last();
        Assert.Contains(output.EnumerateArray(), l =>
            string.Equals(l.GetProperty("text").GetString(), "[1/1] From the API", StringComparison.Ordinal)
        );
        var rest = await client.GetFromJsonAsync<JsonElement>(
            $"/api/runs/{id}/output?after={last.GetProperty("sequence").GetInt64()}",
            Cancel
        );
        Assert.Equal(0, rest.GetArrayLength());

        var results = await client.GetFromJsonAsync<JsonElement>($"/api/runs/{id}/results", Cancel);
        Assert.Equal(run.GetProperty("resultCount").GetInt32(), results.GetArrayLength());
        Assert.NotEmpty(results[0].GetProperty("Name").GetString()!);

        Assert.Contains(run.GetProperty("files").EnumerateArray(), f =>
            string.Equals(f.GetProperty("path").GetString(), "summary.txt", StringComparison.Ordinal)
        );
        var file = await client.GetStringAsync($"/api/runs/{id}/files/summary.txt", Cancel);
        Assert.Contains($"by API: {settings.Name}: From the API", file, StringComparison.Ordinal);

        var runs = await client.GetFromJsonAsync<JsonElement>("/api/runs", Cancel);
        Assert.Equal(id, Assert.Single(runs.EnumerateArray()).GetProperty("id").GetString());

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SpecOpsDbContext>();
        var actor = $"API: {settings.Name}";
        var audit = await db.AuditEvents.SingleAsync(
            e => e.Action == AuditActions.ScriptRun && e.Actor == actor,
            Cancel
        );
        Assert.Contains("INC0012345", audit.Details, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Only_the_ticked_scripts_exist_for_a_key()
    {
        var client = Client(await NewKeyAsync());

        var scripts = await client.GetFromJsonAsync<JsonElement>("/api/scripts", Cancel);
        var other = await StartAsync(client, new { }, "demo-python");
        var missing = await StartAsync(client, new { }, "no-such-script");

        Assert.Equal("demo", Assert.Single(scripts.EnumerateArray()).GetProperty("id").GetString());
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        // The same answer, so a key can't find out which other scripts there are.
        Assert.Equal(
            (await JsonAsync(missing)).GetProperty("detail").GetString(),
            (await JsonAsync(other)).GetProperty("detail").GetString()
        );
    }

    [Fact]
    public async Task A_key_cant_see_or_cancel_runs_it_didnt_start()
    {
        var owner = Client(await NewKeyAsync());
        var other = Client(await NewKeyAsync());
        var started = await StartAsync(owner, new { parameters = new { Message = "Mine", DelaySeconds = 60 } });
        var id = (await JsonAsync(started)).GetProperty("id").GetString()!;

        foreach (var path in new[] { "", "/output", "/results", "/files/summary.txt" })
        {
            var response = await other.GetAsync($"/api/runs/{id}{path}", Cancel);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        Assert.Equal(0, (await other.GetFromJsonAsync<JsonElement>("/api/runs", Cancel)).GetArrayLength());
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await other.PostAsync($"/api/runs/{id}/cancel", null, Cancel)).StatusCode
        );

        Assert.Equal(
            HttpStatusCode.Accepted,
            (await owner.PostAsync($"/api/runs/{id}/cancel", null, Cancel)).StatusCode
        );
        Assert.Equal("Cancelled", (await FinishedAsync(owner, id)).GetProperty("status").GetString());
        Assert.Equal(
            HttpStatusCode.Conflict,
            (await owner.PostAsync($"/api/runs/{id}/cancel", null, Cancel)).StatusCode
        );
    }

    [Fact]
    public async Task Parameters_are_checked_like_the_form()
    {
        var response = await StartAsync(
            Client(await NewKeyAsync()),
            new { parameters = new { Count = 99, typo = "x" } }
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var errors = (await JsonAsync(response)).GetProperty("errors");
        Assert.True(errors.TryGetProperty("Message", out _), errors.ToString());
        Assert.True(errors.TryGetProperty("Count", out _), errors.ToString());
        Assert.True(errors.TryGetProperty("typo", out _), errors.ToString());
    }

    [Theory]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("""{ "params": {} }""")]
    [InlineData("""{ "parameters": { "Message": ["a", "b"] } }""")]
    [InlineData("""{ "parameters": { "Message": "x" }, "reference": "two\nlines" }""")]
    public async Task Bad_requests_are_explained(string body)
    {
        using var content = new StringContent(body, Encoding.UTF8, "application/json");

        var response = await Client(await NewKeyAsync()).PostAsync("/api/scripts/demo/runs", content, Cancel);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.NotEmpty((await JsonAsync(response)).GetProperty("detail").GetString()!);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("nonsense")]
    [InlineData("specops_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public async Task Calls_without_a_valid_key_are_refused(string? key)
    {
        var response = await Client(key).GetAsync("/api/scripts", Cancel);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer", response.Headers.WwwAuthenticate.ToString());
        Assert.NotEmpty((await JsonAsync(response)).GetProperty("detail").GetString()!);
    }

    [Fact]
    public async Task A_browser_sign_in_doesnt_work_for_the_api()
    {
        var client = await factory.SignedInClientAsync(Cancel);

        var response = await client.GetAsync("/api/scripts", Cancel);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/terminal")]
    [InlineData("/admin/config/api-keys")]
    [InlineData("/runs")]
    public async Task A_key_doesnt_open_pages(string path)
    {
        var response = await Client(await NewKeyAsync()).GetAsync(path, Cancel);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/account/login", response.Headers.Location?.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unknown_calls_get_an_api_answer_not_a_page()
    {
        var response = await Client(await NewKeyAsync()).GetAsync("/api/nope", Cancel);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Keys_must_be_sent_over_https_in_production()
    {
        var key = await NewKeyAsync();
        await using var production = factory.WithWebHostBuilder(b => b.UseEnvironment("Production"));

        HttpClient At(string address)
        {
            var client = production.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new(address) });
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
            return client;
        }

        var http = await At("http://specops.example").GetAsync("/api/scripts", Cancel);
        var https = await At("https://specops.example").GetAsync("/api/scripts", Cancel);

        Assert.Equal(HttpStatusCode.Unauthorized, http.StatusCode);
        Assert.Contains("HTTPS", (await JsonAsync(http)).GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, https.StatusCode);
    }

    [Fact]
    public async Task Too_many_calls_are_slowed_down()
    {
        var client = Client(await NewKeyAsync());

        // Two windows' worth, so a new minute starting halfway doesn't matter.
        HttpResponseMessage response;
        var calls = 0;
        do
        {
            response = await client.GetAsync("/api/runs", Cancel);
        } while (response.StatusCode == HttpStatusCode.OK && ++calls < 700);

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.NotNull(response.Headers.RetryAfter);
    }

    [Fact]
    public async Task Only_a_hash_of_the_key_is_stored()
    {
        var settings = Settings(DemoOnly);
        var key = await NewKeyAsync(settings);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SpecOpsDbContext>();
        var row = await db.ApiKeys.AsNoTracking().SingleAsync(k => k.Name == settings.Name, Cancel);

        Assert.Equal(64, row.Hash.Length);
        Assert.DoesNotContain(key, JsonSerializer.Serialize(row), StringComparison.Ordinal);
        Assert.Equal(12, row.Hint.Length);
        Assert.False(await db.AuditEvents.AnyAsync(e => e.Details != null && e.Details.Contains(key), Cancel));
    }

    [Fact]
    public async Task Turning_off_replacing_or_deleting_a_key_applies_at_once()
    {
        var settings = Settings(DemoOnly);
        var key = await NewKeyAsync(settings);
        var id = await IdOfAsync(settings);
        Assert.NotNull((await Keys.CheckAsync(key, null)).Principal);

        Assert.Empty(await Keys.UpdateAsync(Admin, id, settings with { Enabled = false }));
        Assert.Contains("turned off", (await Keys.CheckAsync(key, null)).Problem, StringComparison.Ordinal);

        Assert.Empty(await Keys.UpdateAsync(Admin, id, settings));
        var replacement = (await Keys.ReplaceAsync(Admin, id, 30)).Key!;
        Assert.Null((await Keys.CheckAsync(key, null)).Principal);
        Assert.NotNull((await Keys.CheckAsync(replacement, null)).Principal);

        Assert.Null(await Keys.DeleteAsync(Admin, id));
        Assert.Null((await Keys.CheckAsync(replacement, null)).Principal);
    }

    [Fact]
    public async Task Expired_keys_are_refused()
    {
        var settings = Settings(DemoOnly);
        var key = await NewKeyAsync(settings);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SpecOpsDbContext>();
        await db
            .ApiKeys.Where(k => k.Name == settings.Name)
            .ExecuteUpdateAsync(s => s.SetProperty(k => k.ExpiresAtUtc, DateTime.UtcNow.AddMinutes(-1)), Cancel);

        var check = await Keys.CheckAsync(key, null);

        Assert.Null(check.Principal);
        Assert.Contains("expired", check.Problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("10.0.0.5", true)]
    [InlineData("::ffff:10.0.0.5", true)]
    [InlineData("192.168.7.200", true)]
    [InlineData("10.0.0.6", false)]
    [InlineData("192.168.8.1", false)]
    [InlineData(null, false)]
    public async Task Keys_can_be_limited_to_addresses(string? address, bool allowed)
    {
        var key = await NewKeyAsync(Settings(DemoOnly) with { AllowedAddresses = ["10.0.0.5", "192.168.7.0/24"] });

        var check = await Keys.CheckAsync(key, address is null ? null : IPAddress.Parse(address));

        Assert.Equal(allowed, check.Principal is not null);
    }

    [Fact]
    public async Task Settings_are_checked()
    {
        var existing = Settings(DemoOnly);
        await NewKeyAsync(existing);

        var result = await Keys.CreateAsync(
            Admin,
            new ApiKeySettings(existing.Name, ["no-such-script"], ["10.0.0.300"]),
            0
        );

        Assert.Null(result.Key);
        Assert.Equal(4, result.Errors.Count);
        Assert.NotEmpty((await Keys.CreateAsync(Admin, Settings(), 30)).Errors);
    }

    [Fact]
    public async Task Only_admins_manage_keys()
    {
        var settings = Settings(DemoOnly);
        var key = await NewKeyAsync(settings);
        var id = await IdOfAsync(settings);
        // An API key itself, the most tempting one to try.
        var user = (await Keys.CheckAsync(key, null)).Principal!;

        Assert.Null((await Keys.CreateAsync(user, Settings(DemoOnly), 30)).Key);
        Assert.NotEmpty(await Keys.UpdateAsync(user, id, settings));
        Assert.Null((await Keys.ReplaceAsync(user, id, 30)).Key);
        Assert.NotNull(await Keys.DeleteAsync(user, id));
        Assert.NotNull((await Keys.CheckAsync(key, null)).Principal);
    }
}
