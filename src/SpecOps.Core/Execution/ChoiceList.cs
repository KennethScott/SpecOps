using SpecOps.Core.Scripts;

namespace SpecOps.Core.Execution;

/// <summary>The choices a script listed for a drop-down, or why it couldn't list them (safe to show to the user).</summary>
public sealed record ChoiceListResult(IReadOnlyList<SelectOption> Options, string? Error)
{
    public bool Succeeded => Error is null;

    public static ChoiceListResult Fail(string error) => new([], error);
}

/// <summary>
/// Collects what a choices script reports instead of keeping it as a run: output lines, result rows and errors.
/// </summary>
internal sealed class ChoiceCollector(CancellationToken cancellationToken) : IRunReporter
{
    /// <summary>More than anyone can pick from; the rest are dropped.</summary>
    public const int MaxChoices = 5000;

    private const int MaxLines = MaxChoices * 2;
    private const int MaxErrors = 3;

    private readonly Lock _lock = new();
    private readonly List<string> _lines = [];
    private readonly List<ResultRow> _rows = [];
    private readonly List<string> _errors = [];
    private readonly TaskCompletionSource<RunStatus> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _errorCount;

    public CancellationToken CancellationToken => cancellationToken;

    public bool CancelRequested => false;

    public int ErrorCount => Volatile.Read(ref _errorCount);

    public int ResultCount
    {
        get
        {
            lock (_lock)
            {
                return _rows.Count;
            }
        }
    }

    public Task<RunStatus> Completion => _done.Task;

    public void MarkRunning() { }

    public void Append(OutputKind stream, string? text)
    {
        if (text is null)
        {
            return;
        }

        lock (_lock)
        {
            if (stream == OutputKind.Output && _lines.Count < MaxLines)
            {
                _lines.Add(text);
            }
            else if (stream == OutputKind.Error)
            {
                _errorCount++;
                if (_errors.Count < MaxErrors)
                {
                    _errors.Add(text.Trim());
                }
            }
        }
    }

    public void AddResult(ResultRow row)
    {
        lock (_lock)
        {
            _rows.Add(row);
        }
    }

    public void MarkResultsTruncated() { }

    public void Complete(RunStatus status) => _done.TrySetResult(status);

    /// <summary>The choices, once the script has finished with <paramref name="status"/>.</summary>
    public ChoiceListResult ToResult(RunStatus status, TimeSpan timeout)
    {
        lock (_lock)
        {
            var options = Parse(_lines, _rows);
            return status switch
            {
                RunStatus.TimedOut => ChoiceListResult.Fail(
                    $"Listing the choices didn't finish in time ({timeout.TotalSeconds:0}s)."
                ),
                RunStatus.Cancelled => ChoiceListResult.Fail("Listing the choices was cancelled."),
                // Errors with some choices still listed (say, a few items it couldn't read): use what it found.
                RunStatus.Succeeded or RunStatus.CompletedWithErrors when options.Count > 0 || _errors.Count == 0 =>
                    new ChoiceListResult(options, null),
                _ => ChoiceListResult.Fail(
                    _errors.Count > 0
                        ? $"Couldn't list the choices: {string.Join(" ", _errors)}"
                        : "Couldn't list the choices."
                ),
            };
        }
    }

    /// <summary>
    /// Objects with a Value column (and optionally Label) when the script emitted any; otherwise its output lines,
    /// each <c>value</c> or <c>value&lt;TAB&gt;label</c>. Blank and repeated values are skipped.
    /// </summary>
    internal static List<SelectOption> Parse(IEnumerable<string> lines, IReadOnlyList<ResultRow> rows)
    {
        var withValue = rows.Where(r => ColumnIndex(r, "Value") >= 0).ToList();
        IEnumerable<(string? Value, string? Label)> candidates =
            withValue.Count > 0 ? withValue.Select(r => (Cell(r, "Value"), Cell(r, "Label"))) : lines.Select(SplitLine);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var options = new List<SelectOption>();
        foreach (var (rawValue, rawLabel) in candidates)
        {
            var value = rawValue?.Trim();
            if (string.IsNullOrEmpty(value) || !seen.Add(value))
            {
                continue;
            }

            var label = rawLabel?.Trim();
            options.Add(new SelectOption { Value = value, Label = string.IsNullOrEmpty(label) ? null : label });
            if (options.Count == MaxChoices)
            {
                break;
            }
        }

        return options;
    }

    private static (string? Value, string? Label) SplitLine(string line)
    {
        var tab = line.IndexOf('\t', StringComparison.Ordinal);
        return tab < 0 ? (line, null) : (line[..tab], line[(tab + 1)..]);
    }

    private static int ColumnIndex(ResultRow row, string column)
    {
        for (var i = 0; i < row.Columns.Count; i++)
        {
            if (string.Equals(row.Columns[i], column, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    private static string? Cell(ResultRow row, string column) =>
        ColumnIndex(row, column) is var index and >= 0 ? row.Values[index] : null;
}
