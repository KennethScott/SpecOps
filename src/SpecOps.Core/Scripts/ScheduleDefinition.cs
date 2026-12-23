using System.Text.Json.Serialization;
using Cronos;
using SpecOps.Core.Validation;

namespace SpecOps.Core.Scripts;

/// <summary>Runs a script by itself at set times, with saved parameter values. Only admins manage schedules.</summary>
public sealed class ScheduleDefinition
{
    /// <summary>Stable id; keeps the schedule's last result through renames.</summary>
    public string Id { get; set; } = "";

    /// <summary>Shown as who started its runs ("Schedule: Nightly report").</summary>
    public string Name { get; set; } = "";

    public string ScriptId { get; set; } = "";

    /// <summary>When it runs, as a five-field cron expression: minute, hour, day of month, month, day of week.</summary>
    public string Cron { get; set; } = "";

    /// <summary>The time zone <see cref="Cron"/> is in, e.g. "America/Chicago"; the server's when empty.</summary>
    public string? TimeZone { get; set; }

    public bool Enabled { get; set; } = true;

    /// <summary>If SpecOps was stopped at the time, run once when it starts again.</summary>
    public bool RunIfMissed { get; set; }

    /// <summary>Send an alert when a run fails or can't start (see the Alerts settings).</summary>
    public bool AlertOnFailure { get; set; } = true;

    /// <summary>Form values by parameter name, as the run form would submit them.</summary>
    public IDictionary<string, string?> Parameters { get; init; } =
        new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Id : Name;

    /// <summary>The next time it's due after <paramref name="after"/>; null if never, or if it isn't valid.</summary>
    public DateTimeOffset? NextAfter(DateTimeOffset after) =>
        CronExpression.TryParse(Cron, out var cron) && FindTimeZone(TimeZone) is { } zone
            ? cron.GetNextOccurrence(after, zone)
            : null;

    /// <summary>
    /// What's wrong with the saved values, by parameter name, for the schedule editor. Values of script-filled
    /// drop-downs were picked from the list, and are checked against it again at every run.
    /// </summary>
    public IReadOnlyDictionary<string, string> ParameterErrors(ScriptDefinition script)
    {
        ArgumentNullException.ThrowIfNull(script);
        var values = new Dictionary<string, string?>(Parameters, StringComparer.OrdinalIgnoreCase);
        var picked = script
            .Parameters.Where(p => p.HasDynamicChoices)
            .ToDictionary(
                p => p.Name,
                IReadOnlyList<SelectOption> (p) =>
                    [
                        .. (
                            p.Multiple
                                ? ScriptParameterDefinition.SplitValues(values.GetValueOrDefault(p.Name))
                                : [values.GetValueOrDefault(p.Name)?.Trim() ?? ""]
                        ).Select(v => new SelectOption { Value = v }),
                    ],
                StringComparer.OrdinalIgnoreCase
            );
        var errors = new Dictionary<string, string>(
            ParameterValidator.Validate(script.Parameters, values, picked).Errors,
            StringComparer.OrdinalIgnoreCase
        );
        foreach (
            var parameter in script.Parameters.Where(p =>
                p.IsSensitive && (p.Required || !string.IsNullOrEmpty(values.GetValueOrDefault(p.Name)))
            )
        )
        {
            errors[parameter.Name] = "Sensitive values can't be saved in a schedule.";
        }

        return errors;
    }

    /// <summary>The time zone with this id (IANA or Windows), the server's if it's empty, or null if there's none.</summary>
    public static TimeZoneInfo? FindTimeZone(string? id) =>
        string.IsNullOrWhiteSpace(id) ? TimeZoneInfo.Local
        : TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) ? zone
        : null;
}
