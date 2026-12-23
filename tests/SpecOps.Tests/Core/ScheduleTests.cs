using SpecOps.Core.Configuration;
using SpecOps.Core.Scripts;

namespace SpecOps.Tests.Core;

public sealed class ScheduleTests
{
    [Theory]
    [InlineData("5 * * * *", ScheduleRepeat.Hourly, "Every hour at 05 minutes past")]
    [InlineData("0 2 * * *", ScheduleRepeat.Daily, "Every day at 02:00")]
    [InlineData("30 17 * * 1-5", ScheduleRepeat.Weekdays, "Monday to Friday at 17:30")]
    [InlineData("0 6 * * 0", ScheduleRepeat.Weekly, "Every Sunday at 06:00")]
    [InlineData("15 0 31 * *", ScheduleRepeat.Monthly, "Day 31 of every month at 00:15")]
    [InlineData("*/15 8-17 * * 1-5", ScheduleRepeat.Custom, "*/15 8-17 * * 1-5")]
    [InlineData("0 2 * 6 *", ScheduleRepeat.Custom, "0 2 * 6 *")]
    [InlineData("0 2 0 * *", ScheduleRepeat.Custom, "0 2 0 * *")]
    [InlineData("nonsense", ScheduleRepeat.Custom, "nonsense")]
    public void Common_schedules_are_recognised_and_written_back(string cron, ScheduleRepeat repeat, string description)
    {
        var timing = ScheduleTiming.FromCron(cron);

        Assert.Equal(repeat, timing.Repeat);
        Assert.Equal(description, timing.Describe());
        Assert.Equal(cron, timing.ToCron());
    }

    [Fact]
    public void Times_follow_the_time_zone_through_daylight_saving()
    {
        var schedule = new ScheduleDefinition { Cron = "0 9 * * *", TimeZone = "America/New_York" };

        // Clocks go forward on 14 March 2027: 09:00 is 14:00 UTC the day before, and 13:00 UTC that day.
        var before = schedule.NextAfter(new DateTimeOffset(2027, 3, 13, 0, 0, 0, TimeSpan.Zero))!.Value;
        var after = schedule.NextAfter(before)!.Value;

        Assert.Equal(new DateTime(2027, 3, 13, 14, 0, 0, DateTimeKind.Utc), before.UtcDateTime);
        Assert.Equal(new DateTime(2027, 3, 14, 13, 0, 0, DateTimeKind.Utc), after.UtcDateTime);
    }

    [Fact]
    public void Schedules_need_a_known_script_time_zone_and_time()
    {
        var options = new SpecOpsOptions
        {
            Categories = { new CategoryDefinition { Id = "demo" } },
            Scripts =
            {
                new ScriptDefinition
                {
                    Id = "report",
                    Name = "Report",
                    CategoryId = "demo",
                    Path = "x.ps1",
                },
            },
            Schedules =
            {
                new ScheduleDefinition
                {
                    Id = "ok",
                    Name = "Fine",
                    ScriptId = "report",
                    Cron = "0 2 * * *",
                },
            },
        };
        Assert.True(new SpecOpsOptionsValidator().Validate(null, options).Succeeded);

        foreach (
            var (script, cron, zone) in new[]
            {
                ("gone", "0 2 * * *", "UTC"),
                ("report", "0 2 30 2 *", "UTC"),
                ("report", "soon", "UTC"),
                ("report", "0 2 * * *", "Mars/Olympus"),
            }
        )
        {
            options.Schedules.Clear();
            options.Schedules.Add(
                new ScheduleDefinition
                {
                    Id = "bad",
                    Name = "Bad",
                    ScriptId = script,
                    Cron = cron,
                    TimeZone = zone,
                }
            );
            Assert.Single(new SpecOpsOptionsValidator().Validate(null, options).Failures!);
        }
    }

    [Fact]
    public void Saved_values_are_checked_but_passwords_are_never_kept()
    {
        var script = new ScriptDefinition
        {
            Parameters =
            [
                new()
                {
                    Name = "Days",
                    Type = ParameterType.Number,
                    Min = 1,
                },
                new()
                {
                    Name = "Server",
                    Type = ParameterType.Select,
                    ChoicesFrom = "servers.ps1",
                    Multiple = true,
                },
                new() { Name = "Secret", Type = ParameterType.Password },
            ],
        };
        var schedule = new ScheduleDefinition { Parameters = { ["Days"] = "7", ["Server"] = "web01\nweb02" } };
        Assert.Empty(schedule.ParameterErrors(script));

        schedule.Parameters["Days"] = "0";
        schedule.Parameters["Secret"] = "hunter2";
        Assert.Equal(["Days", "Secret"], schedule.ParameterErrors(script).Keys.Order(StringComparer.Ordinal));
    }
}
