using System.Globalization;

namespace SpecOps.Core.Scripts;

public enum ScheduleRepeat
{
    Hourly,
    Daily,
    Weekdays,
    Weekly,
    Monthly,

    /// <summary>Anything else: a cron expression.</summary>
    Custom,
}

/// <summary>
/// The common schedules ("every day at 02:00") behind a cron expression, so nobody has to write cron for them.
/// </summary>
public sealed record ScheduleTiming(ScheduleRepeat Repeat, TimeOnly Time, DayOfWeek Day, int DayOfMonth, string Cron)
{
    public static ScheduleTiming Default { get; } =
        new(ScheduleRepeat.Daily, new TimeOnly(2, 0), DayOfWeek.Monday, 1, "0 2 * * *");

    /// <summary>The cron expression for this choice.</summary>
    public string ToCron() =>
        Repeat switch
        {
            ScheduleRepeat.Hourly => Invariant($"{Time.Minute} * * * *"),
            ScheduleRepeat.Daily => Invariant($"{Time.Minute} {Time.Hour} * * *"),
            ScheduleRepeat.Weekdays => Invariant($"{Time.Minute} {Time.Hour} * * 1-5"),
            ScheduleRepeat.Weekly => Invariant($"{Time.Minute} {Time.Hour} * * {(int)Day}"),
            ScheduleRepeat.Monthly => Invariant($"{Time.Minute} {Time.Hour} {DayOfMonth} * *"),
            _ => Cron.Trim(),
        };

    /// <summary>The choice a cron expression stands for; <see cref="ScheduleRepeat.Custom"/> if it's none of them.</summary>
    public static ScheduleTiming FromCron(string? cron)
    {
        cron = cron?.Trim() ?? "";
        var custom = Default with { Repeat = ScheduleRepeat.Custom, Cron = cron };
        var fields = cron.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields is not [var minute, var hour, var dayOfMonth, "*", var dayOfWeek] || !Number(minute, 59, out var m))
        {
            return custom;
        }

        if ((hour, dayOfMonth, dayOfWeek) is ("*", "*", "*"))
        {
            return custom with { Repeat = ScheduleRepeat.Hourly, Time = new TimeOnly(0, m) };
        }

        if (!Number(hour, 23, out var h))
        {
            return custom;
        }

        var at = custom with { Time = new TimeOnly(h, m) };
        return (dayOfMonth, dayOfWeek) switch
        {
            ("*", "*") => at with { Repeat = ScheduleRepeat.Daily },
            ("*", "1-5") => at with { Repeat = ScheduleRepeat.Weekdays },
            ("*", _) when Number(dayOfWeek, 6, out var day) => at with
            {
                Repeat = ScheduleRepeat.Weekly,
                Day = (DayOfWeek)day,
            },
            (_, "*") when Number(dayOfMonth, 31, out var day) && day > 0 => at with
            {
                Repeat = ScheduleRepeat.Monthly,
                DayOfMonth = day,
            },
            _ => custom,
        };
    }

    /// <summary>In words, e.g. "Every Monday at 02:00".</summary>
    public string Describe()
    {
        var time = Time.ToString("HH:mm", CultureInfo.InvariantCulture);
        return Repeat switch
        {
            ScheduleRepeat.Hourly => Invariant($"Every hour at {Time.Minute:00} minutes past"),
            ScheduleRepeat.Daily => $"Every day at {time}",
            ScheduleRepeat.Weekdays => $"Monday to Friday at {time}",
            ScheduleRepeat.Weekly => $"Every {Day} at {time}",
            ScheduleRepeat.Monthly => Invariant($"Day {DayOfMonth} of every month at {time}"),
            _ => Cron,
        };
    }

    private static bool Number(string text, int max, out int value) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value <= max;

    private static string Invariant(FormattableString text) => FormattableString.Invariant(text);
}
