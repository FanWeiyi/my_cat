namespace MyCat.CatCore;

public sealed record DailyReminder(string Text, TimeOnly Time, bool Enabled = true, bool Weekdays = true)
{
    public static DailyReminder[] Defaults() =>
    [
        new("上班", new(9, 0)), new("午饭开始", new(12, 0)),
        new("下午上班", new(13, 30)), new("晚饭开始", new(18, 0)),
        new("晚饭结束", new(19, 0)), new("下班", new(20, 0))
    ];

    public bool IsDue(DateTime local) => Enabled
        && (!Weekdays || local.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
        && Time.Hour == local.Hour && Time.Minute == local.Minute;
}
