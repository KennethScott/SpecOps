namespace SpecOps.E2E;

/// <summary>The Admin > Configure pages: scripts, their parameters and code, edited in the browser.</summary>
public sealed class ConfigureTests(SpecOpsApp app)
{
    [Fact]
    public async Task An_admin_can_create_a_script_with_code_and_run_it()
    {
        var page = await app.SignedInPageAsync();
        await app.WithDiagnosticsAsync(page, async () =>
        {
            await page.GetByRole(AriaRole.Link, new() { Name = "Configure" }).ClickAsync();
            await page.GetByRole(AriaRole.Link, new() { Name = "New script" }).ClickAsync();
            await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/admin/config/scripts/new$"));

            await page.GetByLabel("Id", new() { Exact = true }).FillAsync("e2e-greeting");
            await page.GetByLabel("Name", new() { Exact = true }).FillAsync("E2E greeting");
            await page.GetByLabel("File", new() { Exact = true }).FillAsync("e2e/Greeting.ps1");
            await page.GetByRole(AriaRole.Button, new() { Name = "Add parameter" }).ClickAsync();
            await page.GetByLabel("Parameter name").FillAsync("Who");

            await page.GetByRole(AriaRole.Tab, new() { Name = "Code" }).ClickAsync();
            var editor = page.Locator(".monaco-editor").First;
            await Expect(editor).ToBeVisibleAsync();
            // The starter template already declares the parameter.
            await Expect(editor).ToContainTextAsync("$Who");
            await editor.ClickAsync();
            await page.Keyboard.PressAsync("ControlOrMeta+A");
            await page.Keyboard.PressAsync("Delete");
            await page.Keyboard.InsertTextAsync("param([string]$Who) \"Greetings, $Who\"");
            await page.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).ClickAsync();
            await Expect(page.GetByRole(AriaRole.Status)).ToHaveTextAsync("Saved E2E greeting.");

            await page.GotoInteractiveAsync("scripts/e2e-greeting");
            await page.GetByLabel("Who").FillAsync("Playwright");
            await page.GetByRole(AriaRole.Button, new() { Name = "Run", Exact = true }).ClickAsync();

            await Expect(page.GetByText("Succeeded", new() { Exact = true })).ToBeVisibleAsync();
            await Expect(page.GetByRole(AriaRole.Log)).ToContainTextAsync("Greetings, Playwright");
        });
    }

    [Fact]
    public async Task A_stored_credential_reaches_the_script_as_a_PSCredential()
    {
        var page = await app.SignedInPageAsync();
        await page.GotoInteractiveAsync("admin/config/credentials");
        await app.WithDiagnosticsAsync(page, async () =>
        {
            await page.GetByRole(AriaRole.Button, new() { Name = "Add credential" }).ClickAsync();
            await page.GetByLabel("Credential id").FillAsync("e2e-account");
            await page.GetByLabel("Credential name").FillAsync("E2E account");
            await page.GetByLabel("User name").FillAsync("e2e-user");
            await page.GetByLabel("Password").FillAsync("Pa55word!");
            await page.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).ClickAsync();
            await Expect(page.GetByRole(AriaRole.Status)).ToHaveTextAsync("Saved 'E2E account'.");
            // The password is never sent back to the browser.
            await Expect(page.GetByLabel("Password")).ToHaveValueAsync("");

            await page.GotoInteractiveAsync("admin/config/scripts/new");
            await page.GetByLabel("Id", new() { Exact = true }).FillAsync("e2e-credential");
            await page.GetByLabel("Name", new() { Exact = true }).FillAsync("E2E credential");
            await page.GetByLabel("File", new() { Exact = true }).FillAsync("e2e/Credential.ps1");
            await page.GetByRole(AriaRole.Button, new() { Name = "Add parameter" }).ClickAsync();
            await page.GetByLabel("Parameter name").FillAsync("Account");
            await page.GetByLabel("Parameter type").SelectOptionAsync("Credential");
            await page.GetByLabel("E2E account").CheckAsync();

            await page.GetByRole(AriaRole.Tab, new() { Name = "Code" }).ClickAsync();
            var editor = page.Locator(".monaco-editor").First;
            await Expect(editor).ToContainTextAsync("[pscredential]$Account");
            await editor.ClickAsync();
            await page.Keyboard.PressAsync("ControlOrMeta+A");
            await page.Keyboard.PressAsync("Delete");
            await page.Keyboard.InsertTextAsync(
                "param([pscredential]$Account) \"$($Account.UserName) has a $($Account.GetNetworkCredential().Password.Length)-character password\""
            );
            await page.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).ClickAsync();
            await Expect(page.GetByRole(AriaRole.Status)).ToHaveTextAsync("Saved E2E credential.");

            // Only one credential allowed, so the form just says which one.
            await page.GotoInteractiveAsync("scripts/e2e-credential");
            await Expect(page.Locator("#param-Account")).ToHaveTextAsync("E2E account");
            await page.GetByRole(AriaRole.Button, new() { Name = "Run", Exact = true }).ClickAsync();

            await Expect(page.GetByText("Succeeded", new() { Exact = true })).ToBeVisibleAsync();
            await Expect(page.GetByRole(AriaRole.Log)).ToContainTextAsync("e2e-user has a 9-character password");
        });
    }

    [Fact]
    public async Task Script_files_can_be_uploaded_into_a_folder()
    {
        var page = await app.SignedInPageAsync();
        await page.GotoInteractiveAsync("admin/config/files");

        await app.WithDiagnosticsAsync(page, async () =>
        {
            await page.GetByLabel("Into folder").FillAsync("uploads");
            await page.GetByLabel("Files to upload")
                .SetInputFilesAsync(
                    new FilePayload
                    {
                        Name = "Uploaded.ps1",
                        MimeType = "text/plain",
                        Buffer = System.Text.Encoding.UTF8.GetBytes("Write-Output 'uploaded'"),
                    }
                );

            await Expect(page.GetByRole(AriaRole.Status)).ToHaveTextAsync("Uploaded uploads/Uploaded.ps1.");
            await Expect(page.GetByRole(AriaRole.Cell, new() { Name = "uploads/Uploaded.ps1", Exact = true }))
                .ToBeVisibleAsync();
        });
    }

    [Fact]
    public async Task An_earlier_version_of_a_script_file_can_be_compared_and_restored()
    {
        var page = await app.SignedInPageAsync();
        await page.GotoInteractiveAsync("admin/config/files");
        await app.WithDiagnosticsAsync(page, async () =>
        {
            foreach (var text in (string[])["first", "second"])
            {
                await page.GetByLabel("Files to upload")
                    .SetInputFilesAsync(
                        new FilePayload
                        {
                            Name = "E2EVersions.ps1",
                            MimeType = "text/plain",
                            Buffer = System.Text.Encoding.UTF8.GetBytes($"Write-Output '{text}'"),
                        }
                    );
                await Expect(page.GetByRole(AriaRole.Status)).ToHaveTextAsync("Uploaded E2EVersions.ps1.");
                // The message is the same for both uploads: wait for the second on a fresh page.
                await page.GotoInteractiveAsync("admin/config/files");
            }

            await page.GetByRole(AriaRole.Link, new() { Name = "History of E2EVersions.ps1" }).ClickAsync();
            var versions = page.GetByRole(AriaRole.List, new() { Name = "Versions" }).GetByRole(AriaRole.Button);
            await Expect(versions).ToHaveCountAsync(2);
            var before = page.Locator(".monaco-diff-editor .editor.original .view-lines");
            var after = page.Locator(".monaco-diff-editor .editor.modified .view-lines");
            await Expect(before).ToContainTextAsync("first");
            await Expect(after).ToContainTextAsync("second");

            await versions.Last.ClickAsync();
            await Expect(after).ToContainTextAsync("first");
            await page.GetByLabel("Show", new() { Exact = true }).SelectOptionAsync("current");
            await Expect(before).ToContainTextAsync("first");
            await Expect(after).ToContainTextAsync("second");
            await Expect(page.GetByLabel("Show", new() { Exact = true })).ToHaveValueAsync("current");
            await page.GetByRole(AriaRole.Button, new() { Name = "Restore version 1" }).ClickAsync();

            await Expect(page.GetByRole(AriaRole.Status)).ToContainTextAsync("Restored version 1.");
            await Expect(versions).ToHaveCountAsync(3);
            await Expect(before).ToContainTextAsync("second");
            await Expect(after).ToContainTextAsync("first");
        });
    }

    [Fact]
    public async Task Policy_and_history_pages_load()
    {
        var page = await app.SignedInPageAsync();

        // The section's start page is the Scripts tab.
        await page.GotoInteractiveAsync("admin/config");
        var sections = page.GetByRole(AriaRole.Navigation, new() { Name = "Configuration sections" });
        await Expect(sections.GetByRole(AriaRole.Link, new() { Name = "Scripts" }))
            .ToHaveAttributeAsync("aria-current", "page");

        await page.GotoInteractiveAsync("admin/config/policies");
        await Expect(sections.GetByRole(AriaRole.Link, new() { Name = "Policies" }))
            .ToHaveAttributeAsync("aria-current", "page");
        await Expect(page.GetByLabel("Policy name").First).ToHaveValueAsync("Help desk");
        await page.GotoInteractiveAsync("admin/config/history");
        await Expect(page.GetByRole(AriaRole.Cell, new() { Name = "Imported from specops.json" })).ToBeVisibleAsync();
    }

    [Fact]
    public async Task A_script_can_be_scheduled_and_run_now()
    {
        var page = await app.SignedInPageAsync();
        await page.GotoInteractiveAsync("scripts/demo");
        await app.WithDiagnosticsAsync(page, async () =>
        {
            await page.GetByRole(AriaRole.Link, new() { Name = "Schedule", Exact = true }).ClickAsync();
            await Expect(page.GetByLabel("Script", new() { Exact = true })).ToHaveValueAsync("demo");
            await page.GetByLabel("Schedule name").FillAsync("E2E weekly");
            await page.GetByLabel("Repeats").SelectOptionAsync("Weekly");
            await page.GetByLabel("Day of the week").SelectOptionAsync("Friday");
            await page.GetByLabel("Time", new() { Exact = true }).FillAsync("18:30");
            await Expect(page.GetByRole(AriaRole.Note)).ToContainTextAsync("18:30");
            await page.GetByLabel("Delay (seconds)").FillAsync("0");

            // The message is required, as when running it.
            await page.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).ClickAsync();
            await Expect(page.GetByRole(AriaRole.Alert)).ToContainTextAsync("Some parameters need attention");
            await page.Locator("#param-Message").FillAsync("From a schedule");
            await page.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).ClickAsync();

            var row = page.GetByRole(AriaRole.Row).Filter(new() { HasText = "E2E weekly" });
            await Expect(row).ToContainTextAsync("Every Friday at 18:30");
            await row.GetByRole(AriaRole.Button, new() { Name = "Run E2E weekly now" }).ClickAsync();
            await row.GetByText("Succeeded").Or(row.GetByText("Completed with errors")).ClickAsync();
            await Expect(page.GetByText("Schedule: E2E weekly").First).ToBeVisibleAsync();
            await Expect(page.GetByRole(AriaRole.Log)).ToContainTextAsync("From a schedule");

            // From the schedule to its runs only, then narrowed down on the Runs page.
            await page.GotoInteractiveAsync("admin/config/schedules");
            await page.GetByRole(AriaRole.Link, new() { Name = "See all runs of E2E weekly" }).ClickAsync();
            await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex(@"/runs\?schedule="));
            var runs = page.Locator("tbody").GetByRole(AriaRole.Row);
            await Expect(runs).ToHaveCountAsync(1);
            await Expect(runs).ToContainTextAsync("Schedule: E2E weekly");
            await page.GetByLabel("Status").SelectOptionAsync("Cancelled");
            await Expect(page.GetByText("No matching runs")).ToBeVisibleAsync();
            await page.GoBackAsync();
            await Expect(runs).ToHaveCountAsync(1);
            await page.GetByRole(AriaRole.Button, new() { Name = "Clear filters" }).ClickAsync();
            await page.GetByLabel("Person or ticket").FillAsync("e2e WEEKLY");
            await Expect(runs).ToHaveCountAsync(1);
            await page.GetByLabel("Started by").SelectOptionAsync("Through the API");
            await Expect(page.GetByText("No matching runs")).ToBeVisibleAsync();
        });
    }
}
