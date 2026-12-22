using Bunit;
using Microsoft.Extensions.Logging.Abstractions;
using SpecOps.Core.Execution;
using SpecOps.Core.Scripts;
using SpecOps.Web.Components.Shared;

namespace SpecOps.Tests.Web;

/// <summary>bUnit tests for the reusable UI components.</summary>
public sealed class ComponentTests : IDisposable
{
    private readonly BunitContext _context = new();

    public void Dispose() => _context.Dispose();

    private IRenderedComponent<ParameterField> RenderField(
        ScriptParameterDefinition definition,
        string? value = null,
        string? error = null,
        Action<string?>? changed = null
    ) =>
        _context.Render<ParameterField>(p =>
            p.Add(x => x.Definition, definition)
                .Add(x => x.Value, value)
                .Add(x => x.Error, error)
                .Add(x => x.ValueChanged, v => changed?.Invoke(v))
        );

    [Fact]
    public void Text_field_carries_html_validation_attributes()
    {
        var cut = RenderField(
            new ScriptParameterDefinition
            {
                Name = "Code",
                Label = "Site code",
                Required = true,
                Pattern = "[A-Z]{3}",
                Placeholder = "ABC",
            }
        );

        var input = cut.Find("input#param-Code");
        Assert.True(input.HasAttribute("required"));
        Assert.Equal("[A-Z]{3}", input.GetAttribute("pattern"));
        Assert.Equal("ABC", input.GetAttribute("placeholder"));
        Assert.Contains("Site code", cut.Find("label").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void Select_lists_its_options_with_labels()
    {
        var cut = RenderField(
            new ScriptParameterDefinition
            {
                Name = "Env",
                Type = ParameterType.Select,
                Options =
                {
                    new SelectOption { Value = "dev", Label = "Development" },
                    new SelectOption { Value = "prod" },
                },
            }
        );

        var options = cut.FindAll("option").Select(o => (o.GetAttribute("value"), o.TextContent)).ToList();
        Assert.Equal([("", "Select…"), ("dev", "Development"), ("prod", "prod")], options);
    }

    [Fact]
    public void Select_filled_by_a_script_shows_loading_choices_and_errors_with_retry()
    {
        var definition = new ScriptParameterDefinition
        {
            Name = "Server",
            Type = ParameterType.Select,
            ChoicesFrom = "ListServers.ps1",
        };
        var refreshed = 0;
        var cut = _context.Render<ParameterField>(p =>
            p.Add(x => x.Definition, definition)
                .Add(x => x.ChoicesLoading, true)
                .Add(x => x.OnRefreshChoices, () => refreshed++)
        );

        Assert.True(cut.Find("select").HasAttribute("disabled"));
        Assert.Equal("Loading…", cut.Find("option").TextContent);

        cut.Render(p =>
            p.Add(x => x.ChoicesLoading, false)
                .Add(x => x.Choices, [new SelectOption { Value = "web01", Label = "Web 1" }])
        );
        Assert.False(cut.Find("select").HasAttribute("disabled"));
        Assert.Equal(
            [("", "Select…"), ("web01", "Web 1")],
            cut.FindAll("option").Select(o => (o.GetAttribute("value"), o.TextContent)).ToList()
        );

        cut.Render(p => p.Add(x => x.ChoicesError, "Couldn't list the choices: offline"));
        Assert.Contains("offline", cut.Find("[role=alert]").TextContent, StringComparison.Ordinal);
        cut.Find("[role=alert] button").Click();
        cut.Find("button[title='List the choices again']").Click();
        Assert.Equal(2, refreshed);
    }

    [Fact]
    public void Input_type_follows_the_parameter_type()
    {
        Assert.Equal(
            "datetime-local",
            RenderField(new() { Name = "When", Type = ParameterType.DateTime }).Find("input").GetAttribute("type")
        );
        Assert.Equal(
            "password",
            RenderField(new() { Name = "Secret", Type = ParameterType.Password }).Find("input").GetAttribute("type")
        );
    }

    [Fact]
    public void Shows_the_validation_error_and_marks_the_input()
    {
        var cut = RenderField(new ScriptParameterDefinition { Name = "Name" }, error: "Required.");

        Assert.Contains("Required.", cut.Markup, StringComparison.Ordinal);
        Assert.Contains("input-invalid", cut.Find("input").GetAttribute("class"), StringComparison.Ordinal);
    }

    [Fact]
    public void Changes_are_reported_to_the_parent()
    {
        string? received = null;
        var cut = RenderField(new ScriptParameterDefinition { Name = "Name" }, changed: v => received = v);

        cut.Find("input").Change("hello");

        Assert.Equal("hello", received);
    }

    [Fact]
    public void Checkbox_reports_true_and_false()
    {
        string? received = null;
        var cut = RenderField(
            new ScriptParameterDefinition { Name = "Force", Type = ParameterType.Checkbox },
            changed: v => received = v
        );

        cut.Find("input[type=checkbox]").Change(true);
        Assert.Equal("true", received);
    }

    [Theory]
    [InlineData(RunStatus.Succeeded, "Succeeded")]
    [InlineData(RunStatus.CompletedWithErrors, "Completed with errors")]
    [InlineData(RunStatus.TimedOut, "Timed out")]
    public void Status_badge_uses_friendly_text(RunStatus status, string text)
    {
        var cut = _context.Render<RunStatusBadge>(p => p.Add(x => x.Status, status));

        Assert.Equal(text, cut.Find("span").TextContent.Trim());
    }

    [Fact]
    public async Task Output_console_streams_counts_and_exports_only_the_visible_streams()
    {
        _context.JSInterop.Mode = JSRuntimeMode.Loose;
        var copy = _context.JSInterop.Setup<bool>("specops.copyText", _ => true).SetResult(true);
        using var runner = new ScriptRunner(TestOptions.Create(), NullLogger<ScriptRunner>.Instance);
        var run = runner.Start(
            new ScriptRunRequest
            {
                ScriptId = "t",
                ScriptName = "T",
                Code = "1..250 | ForEach-Object { \"line $_\" }; Write-Information 'note'",
                UserName = "tester",
            }
        );

        var cut = _context.Render<OutputConsole>(p => p.Add(x => x.Run, run));

        // Output arrives in batches; the stream chips show running totals. Waiting for the run to finish too means
        // no background render can race the clicks below.
        cut.WaitForAssertion(
            () =>
            {
                Assert.True(run.IsFinished);
                Assert.Contains("Output 250", Chips(cut), StringComparison.Ordinal);
                Assert.Contains("Information 1", Chips(cut), StringComparison.Ordinal);
            },
            TimeSpan.FromSeconds(30)
        );
        await cut.InvokeAsync(() => { });

        // Hide Information, then copy: only the visible streams are exported.
        cut.Find("button[title='Hide Information']").Click();
        cut.Find("button[title^='Copy']").Click();

        cut.WaitForAssertion(() => Assert.Single(copy.Invocations), TimeSpan.FromSeconds(10));
        var exported = (string)copy.Invocations.Single().Arguments[0]!;
        Assert.Contains("line 250", exported, StringComparison.Ordinal);
        Assert.DoesNotContain("note", exported, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Results_view_sorts_filters_and_exports_csv()
    {
        _context.JSInterop.Mode = JSRuntimeMode.Loose;
        var download = _context.JSInterop.SetupVoid("specops.downloadText", _ => true).SetVoidResult();
        using var runner = new ScriptRunner(TestOptions.Create(), NullLogger<ScriptRunner>.Instance);
        var run = runner.Start(
            new ScriptRunRequest
            {
                ScriptId = "t",
                ScriptName = "T",
                Code = "@(9, 10, 2) | ForEach-Object { [pscustomobject]@{ Name = \"item, $_\"; Size = $_ } }",
                UserName = "tester",
            }
        );
        await foreach (var _ in run.WatchAsync(Xunit.TestContext.Current.CancellationToken)) { }

        var cut = _context.Render<ResultsView>(p => p.Add(x => x.Run, run));

        Assert.Equal(["Name", "Size"], cut.FindAll("th").Select(h => h.TextContent.Trim()));
        string[] SizeColumn() => [.. cut.FindAll("tbody tr").Select(r => r.QuerySelectorAll("td")[1].TextContent)];

        // Numeric sort, not text sort (2 < 9 < 10).
        cut.FindAll("th")[1].Click();
        Assert.Equal(["2", "9", "10"], SizeColumn());
        cut.FindAll("th")[1].Click();
        Assert.Equal(["10", "9", "2"], SizeColumn());

        cut.Find("input[type=search]").Input("item, 9");
        Assert.Equal(["9"], SizeColumn());

        cut.FindAll("button").Single(b => b.TextContent == "CSV").Click();
        var csv = (string)download.Invocations.Single().Arguments[1]!;
        Assert.Equal("Name,Size\n\"item, 9\",9\n", csv.ReplaceLineEndings("\n"));
    }

    private static string Chips(IRenderedComponent<OutputConsole> cut) =>
        string.Join(
                " | ",
                cut.FindAll("button[title^='Hide'], button[title^='Show']").Select(b => b.TextContent.Trim())
            )
            .Replace("\n", " ", StringComparison.Ordinal);

    [Fact]
    public void Running_badge_pulses()
    {
        var cut = _context.Render<RunStatusBadge>(p => p.Add(x => x.Status, RunStatus.Running));

        Assert.NotNull(cut.Find(".animate-pulse"));
    }
}
