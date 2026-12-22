using Bunit;
using Microsoft.AspNetCore.Components.Web;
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

    private static List<string> ListedOptions(IRenderedComponent<ParameterField> cut) =>
        [.. cut.FindAll("[role=option]").Select(o => o.TextContent.Trim())];

    [Fact]
    public void Select_is_a_searchable_list_of_its_options()
    {
        _context.JSInterop.Mode = JSRuntimeMode.Loose;
        string? received = null;
        var cut = RenderField(
            new ScriptParameterDefinition
            {
                Name = "Env",
                Type = ParameterType.Select,
                Options =
                {
                    new SelectOption { Value = "dev", Label = "Development" },
                    new SelectOption { Value = "prod" },
                    new SelectOption { Value = "test", Label = "Testing" },
                },
            },
            value: "dev",
            changed: v => received = v
        );

        var input = cut.Find("input[role=combobox]");
        Assert.Equal("param-Env", input.Id);
        Assert.Equal("Development", input.GetAttribute("value"));
        Assert.Empty(cut.FindAll("[role=listbox]"));

        input.Focus();
        Assert.Equal("true", cut.Find("input").GetAttribute("aria-expanded"));
        Assert.Equal(["Development", "prod", "Testing"], ListedOptions(cut));
        Assert.Equal("true", cut.Find("[role=option][aria-selected=true]").GetAttribute("aria-selected"));
        Assert.Contains(
            "Development",
            cut.Find("[role=option][aria-selected=true]").TextContent,
            StringComparison.Ordinal
        );

        // Typing filters by label or value; the arrows and Enter pick from what's left.
        cut.Find("input").Input("t");
        Assert.Equal(["Development", "Testing"], ListedOptions(cut));
        cut.Find("input").KeyDown(new KeyboardEventArgs { Key = "ArrowDown" });
        cut.Find("input").KeyDown(new KeyboardEventArgs { Key = "Enter" });
        Assert.Equal("test", received);
        Assert.Empty(cut.FindAll("[role=listbox]"));

        cut.Find("input").Focus();
        cut.Find("input").Input("zzz");
        Assert.Contains("No matches", cut.Markup, StringComparison.Ordinal);
        cut.Find("input").KeyDown(new KeyboardEventArgs { Key = "Escape" });
        Assert.Empty(cut.FindAll("[role=listbox]"));

        cut.Find("button[aria-label=Clear]").Click();
        Assert.Null(received);
    }

    [Fact]
    public void Multi_select_shows_chips_and_toggles_choices()
    {
        _context.JSInterop.Mode = JSRuntimeMode.Loose;
        string? received = "unset";
        var cut = RenderField(
            new ScriptParameterDefinition
            {
                Name = "Servers",
                Type = ParameterType.Select,
                Multiple = true,
                Options =
                {
                    new SelectOption { Value = "a", Label = "Alpha" },
                    new SelectOption { Value = "b", Label = "Beta" },
                    new SelectOption { Value = "c", Label = "Gamma" },
                },
            },
            value: "a\nb",
            changed: v => received = v
        );

        Assert.Equal(
            ["Remove Alpha", "Remove Beta"],
            cut.FindAll("button[aria-label^=Remove]").Select(b => b.GetAttribute("aria-label"))
        );

        cut.Find("input").Focus();
        Assert.Equal("true", cut.Find("[role=listbox]").GetAttribute("aria-multiselectable"));
        Assert.Equal(2, cut.FindAll("[role=option][aria-selected=true]").Count);
        Assert.Contains("2 selected", cut.Markup, StringComparison.Ordinal);

        cut.FindAll("[role=option]")[2].Click();
        Assert.Equal("a\nb\nc", received);
        cut.FindAll("[role=option]")[0].Click();
        Assert.Equal("b", received);
        cut.Find("button[aria-label='Remove Beta']").Click();
        Assert.Equal("a", received);
        cut.Find("input").KeyDown(new KeyboardEventArgs { Key = "Backspace" });
        Assert.Equal("a", received);

        cut.Find("input").Focus();
        cut.Find("input").Input("a");
        Assert.Equal(["Alpha", "Beta", "Gamma"], ListedOptions(cut));
        cut.Find("input").Input("gam");
        cut.FindAll("button").First(b => b.TextContent == "Select matches").Click();
        Assert.Equal("a\nb\nc", received);
        cut.FindAll("button").First(b => b.TextContent == "Clear").Click();
        Assert.Null(received);
    }

    [Fact]
    public void Multi_select_with_a_most_count_has_no_select_all()
    {
        _context.JSInterop.Mode = JSRuntimeMode.Loose;
        var cut = RenderField(
            new ScriptParameterDefinition
            {
                Name = "Servers",
                Type = ParameterType.Select,
                Multiple = true,
                Max = 2,
                Options =
                {
                    new SelectOption { Value = "a" },
                    new SelectOption { Value = "b" },
                },
            }
        );

        cut.Find("input").Focus();
        Assert.DoesNotContain("Select all", cut.Markup, StringComparison.Ordinal);
        Assert.Contains("Clear", cut.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void Long_lists_show_the_first_options_until_narrowed()
    {
        _context.JSInterop.Mode = JSRuntimeMode.Loose;
        var definition = new ScriptParameterDefinition { Name = "Item", Type = ParameterType.Select };
        foreach (var i in Enumerable.Range(1, 250))
        {
            definition.Options.Add(new SelectOption { Value = $"item{i}" });
        }

        var cut = RenderField(definition);
        cut.Find("input").Focus();

        Assert.Equal(100, cut.FindAll("[role=option]").Count);
        Assert.Contains("Showing 100 of 250", cut.Markup, StringComparison.Ordinal);
        cut.Find("input").Input("item25");
        Assert.Equal(["item25", "item250"], ListedOptions(cut));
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
        _context.JSInterop.Mode = JSRuntimeMode.Loose;
        var refreshed = 0;
        var cut = _context.Render<ParameterField>(p =>
            p.Add(x => x.Definition, definition)
                .Add(x => x.ChoicesLoading, true)
                .Add(x => x.OnRefreshChoices, () => refreshed++)
        );

        var input = cut.Find("input[role=combobox]");
        Assert.True(input.HasAttribute("disabled"));
        Assert.Equal("Loading…", input.GetAttribute("placeholder"));
        Assert.Equal("true", input.GetAttribute("aria-busy"));

        cut.Render(p => p.Add(x => x.ChoicesLoading, false).Add(x => x.Choices, []));
        Assert.Equal("No choices available", cut.Find("input").GetAttribute("placeholder"));

        cut.Render(p => p.Add(x => x.Choices, [new SelectOption { Value = "web01", Label = "Web 1" }]));
        Assert.False(cut.Find("input").HasAttribute("disabled"));
        Assert.Equal("Select…", cut.Find("input").GetAttribute("placeholder"));
        cut.Find("input").Focus();
        Assert.Equal(["Web 1"], ListedOptions(cut));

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
