using System.Text.RegularExpressions;

namespace SpecOps.E2E;

public sealed partial class ScriptTests(SpecOpsApp app)
{
    [Fact]
    public async Task Signing_in_shows_the_script_catalog_and_search_filters_it()
    {
        var page = await app.SignedInPageAsync();

        // The cards: "Recently used" may link to them too, as other tests run them.
        var systemInfo = page.Locator(".card a[href='scripts/system-info']");
        var demo = page.Locator(".card a[href='scripts/demo']");
        await Expect(systemInfo).ToContainTextAsync("System info");
        await Expect(demo).ToContainTextAsync("Demo");

        await page.GetByLabel("Search scripts").FillAsync("system");

        await Expect(systemInfo).ToBeVisibleAsync();
        await Expect(demo).ToBeHiddenAsync();
    }

    [Fact]
    public async Task Starred_and_recently_used_scripts_are_at_the_top_of_the_page()
    {
        var page = await app.SignedInPageAsync();
        var favorites = page.GetByRole(AriaRole.Region, new() { Name = "Favorites" });
        var recent = page.GetByRole(AriaRole.Region, new() { Name = "Recently used" });
        var link = new LocatorGetByRoleOptions { Name = "System info" };

        await app.WithDiagnosticsAsync(page, async () =>
        {
            await page.GotoInteractiveAsync("scripts/system-info");
            await page.GetByRole(AriaRole.Button, new() { Name = "Run", Exact = true }).ClickAsync();
            await Expect(page.GetByText("Succeeded", new() { Exact = true })).ToBeVisibleAsync();
            await page.GotoInteractiveAsync("");
            await Expect(recent.GetByRole(AriaRole.Link, link)).ToBeVisibleAsync();

            // Starring it moves it from the recent ones to the favorites, and it's still there after a reload.
            await page.GetByRole(AriaRole.Button, new() { Name = "Add System info to favorites" }).ClickAsync();
            await Expect(favorites.GetByRole(AriaRole.Link, link)).ToBeVisibleAsync();
            await Expect(recent.GetByRole(AriaRole.Link, link)).ToBeHiddenAsync();
            await page.GotoInteractiveAsync("");
            await favorites.GetByRole(AriaRole.Link, link).ClickAsync();
            await Expect(page).ToHaveURLAsync(new Regex("/scripts/system-info$"));

            await page.GotoInteractiveAsync("");
            await favorites
                .GetByRole(AriaRole.Button, new() { Name = "Remove System info from favorites" })
                .ClickAsync();
            await Expect(favorites).ToBeHiddenAsync();
        });
    }

    [Fact]
    public async Task Running_a_script_streams_its_output_until_it_succeeds()
    {
        var page = await app.SignedInPageAsync();
        await page.GotoInteractiveAsync("scripts/system-info");

        await page.GetByRole(AriaRole.Button, new() { Name = "Run", Exact = true }).ClickAsync();

        await Expect(page.GetByText("Succeeded", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Log)).ToContainTextAsync("PowerShell");
        await Expect(page.GetByRole(AriaRole.Log)).ToContainTextAsync(".NET");
    }

    [Fact]
    public async Task Parameters_are_passed_to_the_script_and_a_run_can_be_cancelled()
    {
        var page = await app.SignedInPageAsync();
        await page.GotoInteractiveAsync("scripts/demo");

        await page.GetByLabel("Message").FillAsync("Hello from Playwright");
        await page.GetByLabel("Delay (seconds)").FillAsync("60");
        await page.GetByRole(AriaRole.Button, new() { Name = "Run", Exact = true }).ClickAsync();

        // The parameter value arrives in the output; the script then sleeps, so cancel it.
        await Expect(page.GetByRole(AriaRole.Log)).ToContainTextAsync("Hello from Playwright");
        await Expect(page.GetByRole(AriaRole.Log)).ToContainTextAsync("Sleeping 60 seconds");
        await page.GetByRole(AriaRole.Button, new() { Name = "Cancel" }).ClickAsync();

        await Expect(page.GetByText("Cancelled", new() { Exact = true })).ToBeVisibleAsync();
    }

    [Fact]
    public async Task Files_a_script_writes_can_be_downloaded_from_the_run()
    {
        var page = await app.SignedInPageAsync();
        await page.GotoInteractiveAsync("scripts/demo");

        await app.WithDiagnosticsAsync(page, async () =>
        {
            await page.GetByLabel("Message").FillAsync("Files from Playwright");
            await page.GetByLabel("Delay (seconds)").FillAsync("0");
            await page.GetByRole(AriaRole.Button, new() { Name = "Run", Exact = true }).ClickAsync();
            await Expect(page.GetByText("Succeeded", new() { Exact = true })).ToBeVisibleAsync();

            await page.GetByRole(AriaRole.Tab, new() { Name = "Files" }).ClickAsync();
            var summary = page.GetByRole(AriaRole.Row).Filter(new() { HasText = "summary.txt" });
            await Expect(page.GetByRole(AriaRole.Row).Filter(new() { HasText = "processes.csv" })).ToBeVisibleAsync();
            await Expect(page.GetByRole(AriaRole.Link, new() { Name = "Download all (.zip)" })).ToBeVisibleAsync();

            var download = await page.RunAndWaitForDownloadAsync(() =>
                summary.GetByRole(AriaRole.Link, new() { Name = "Download" }).ClickAsync()
            );
            Assert.Equal("summary.txt", download.SuggestedFilename);
            var text = await File.ReadAllTextAsync(await download.PathAsync(), TestContext.Current.CancellationToken);
            Assert.Contains("Files from Playwright", text, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task A_drop_down_filled_by_a_script_lists_choices_to_run_with()
    {
        var page = await app.SignedInPageAsync();
        await page.GotoInteractiveAsync("scripts/process-details");

        await app.WithDiagnosticsAsync(page, async () =>
        {
            // Disabled while ListProcesses.ps1 runs, then filled with the running processes.
            var processes = page.GetByRole(AriaRole.Combobox, new() { Name = "Processes" });
            await Expect(processes).ToBeEnabledAsync();
            await processes.ClickAsync();
            var options = page.GetByRole(AriaRole.Option);
            await Expect(options.First).ToBeVisibleAsync();

            // Ones still running when the script runs: the app itself (its worker runs ListProcesses.ps1). Labels
            // read "name" or "name (N running)".
            var listed = (await options.AllInnerTextsAsync()).Select(t => t.Split(" (")[0].Trim()).ToList();
            string[] chosen =
            [
                .. listed.Where(n => n is "dotnet" or "SpecOps.Web" or "SpecOps.E2E" or "testhost" or "pwsh").Take(2),
            ];
            Assert.NotEmpty(chosen);

            // Type to narrow the list, then pick; the list stays open for more.
            foreach (var name in chosen)
            {
                await processes.FillAsync(name);
                await options.Filter(new() { HasTextRegex = new($"^{Regex.Escape(name)}( \\(|$)") }).ClickAsync();
            }

            await processes.PressAsync("Escape");
            foreach (var name in chosen)
            {
                await Expect(page.GetByRole(AriaRole.Button, new() { Name = $"Remove {name}" })).ToBeVisibleAsync();
            }

            await page.GetByRole(AriaRole.Button, new() { Name = "Run", Exact = true }).ClickAsync();

            await Expect(page.GetByText("Succeeded", new() { Exact = true })).ToBeVisibleAsync();
            foreach (var name in chosen)
            {
                await Expect(page.GetByRole(AriaRole.Log)).ToContainTextAsync(name);
            }
        });
    }

    [Fact]
    public async Task A_run_can_be_reopened_and_is_listed_in_run_history()
    {
        var page = await app.SignedInPageAsync();
        await page.GotoInteractiveAsync("scripts/system-info");
        await page.GetByRole(AriaRole.Button, new() { Name = "Run", Exact = true }).ClickAsync();
        await Expect(page.GetByText("Succeeded", new() { Exact = true })).ToBeVisibleAsync();

        await page.Locator("a[href^='runs/']").ClickAsync();

        await Expect(page).ToHaveURLAsync(RunUrl());
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "System info" })).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Log)).ToContainTextAsync("PowerShell");

        // ...and it's in the run history list.
        var runPath = new Uri(page.Url).AbsolutePath.TrimStart('/');
        await page.GotoInteractiveAsync("runs");
        await Expect(page.Locator($"a[href='{runPath}']")).ToHaveTextAsync("System info");
    }

    [Fact]
    public async Task A_python_script_gets_its_parameters_and_shows_its_streams_and_results()
    {
        SpecOps.Testing.TestPython.Require();
        var page = await app.SignedInPageAsync();
        await page.GotoInteractiveAsync("scripts/demo-python");

        await app.WithDiagnosticsAsync(page, async () =>
        {
            await page.GetByLabel("Message").FillAsync("Hello from Playwright");
            await page.GetByLabel("Delay (seconds)").FillAsync("0");
            await page.GetByRole(AriaRole.Button, new() { Name = "Run", Exact = true }).ClickAsync();

            await Expect(page.GetByText("Succeeded", new() { Exact = true })).ToBeVisibleAsync();
            var log = page.GetByRole(AriaRole.Log);
            await Expect(log).ToContainTextAsync("[1/3] Hello from Playwright");
            await Expect(log).ToContainTextAsync("Hello Dev User!");
            await Expect(log).ToContainTextAsync("This is a warning.");
            await Expect(log).ToContainTextAsync("stderr (including the logging module) shows as information.");

            await page.GetByRole(AriaRole.Tab, new() { Name = "Results" }).ClickAsync();
            await Expect(page.GetByRole(AriaRole.Cell, new() { Name = "Executable", Exact = true })).ToBeVisibleAsync();
        });
    }

    [Fact]
    public async Task A_bash_script_gets_its_parameters_and_shows_its_streams_and_results()
    {
        SpecOps.Testing.TestBash.Require();
        var page = await app.SignedInPageAsync();
        await page.GotoInteractiveAsync("scripts/demo-bash");

        await app.WithDiagnosticsAsync(page, async () =>
        {
            await page.GetByLabel("Message").FillAsync("Hello from Playwright; $(echo not run)");
            await page.GetByLabel("Delay (seconds)").FillAsync("0");
            await page.GetByRole(AriaRole.Button, new() { Name = "Run", Exact = true }).ClickAsync();

            await Expect(page.GetByText("Succeeded", new() { Exact = true })).ToBeVisibleAsync();
            var log = page.GetByRole(AriaRole.Log);
            await Expect(log).ToContainTextAsync("[1/3] Hello from Playwright; $(echo not run)");
            await Expect(log).ToContainTextAsync("Hello Dev User!");
            await Expect(log).ToContainTextAsync("This is a warning.");
            await Expect(log).ToContainTextAsync("stderr shows as information.");

            await page.GetByRole(AriaRole.Tab, new() { Name = "Results" }).ClickAsync();
            await Expect(page.GetByRole(AriaRole.Cell, new() { Name = "Machine", Exact = true })).ToBeVisibleAsync();
        });
    }

    [GeneratedRegex("/runs/[0-9a-f-]{36}$")]
    private static partial Regex RunUrl();
}
