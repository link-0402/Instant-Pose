namespace InstantPose.Game;

/// <summary>
/// The Eorzea clock's maths, on <c>ClientTime.EorzeaTime</c>'s count of Eorzea seconds: a day of 86,400, a month of 32 days (Brio's 2,764,800,
/// <c>Game/World/TimeService.cs</c>, GPL-3.0) and a year of 12 months. The time of day is set to the minute and the day of the month on its own,
/// each keeping every other part (the day, the month and the year; Brio's minute and day writes drop the month and the year, p6-map section
/// 4). Which day of the month shows which moon phase is p6-map open check 2. No game access: the offline tests compile this file.
/// </summary>
internal static class EorzeaClock
{
    public const long Minute = 60;
    public const long Day = 86_400;
    public const int MinutesPerDay = 1440;
    public const int DaysPerMonth = 32;
    public const int MonthsPerYear = 12;
    public const long Month = Day * DaysPerMonth;
    public const long Year = Month * MonthsPerYear;

    /// <summary>The minute of the day, 0 to 1439.</summary>
    public static int MinuteOfDay(long time) => (int)(Mod(time, Day) / Minute);

    /// <summary>The day of the month, 1 to 32.</summary>
    public static int DayOfMonth(long time) => (int)(Mod(time, Month) / Day) + 1;

    /// <summary>The month of the year, 1 to 12.</summary>
    public static int MonthOfYear(long time) => (int)(Mod(time, Year) / Month) + 1;

    /// <summary>The year, counted from 0 (rounded down for a time before 0).</summary>
    public static long YearOf(long time) => (time - Mod(time, Year)) / Year;

    /// <summary><paramref name="time"/> at the start of <paramref name="minute"/> (clamped to the day) of its own day: the seconds go, the day, month and year stay.</summary>
    public static long WithMinute(long time, int minute) => time - Mod(time, Day) + Math.Clamp(minute, 0, MinutesPerDay - 1) * Minute;

    /// <summary><paramref name="time"/> on <paramref name="day"/> (clamped to 1 to 32) of its own month: the time of day, the month and the year stay.</summary>
    public static long WithDay(long time, int day) => time - Mod(time, Month) + (Math.Clamp(day, 1, DaysPerMonth) - 1) * Day + Mod(time, Day);

    /// <summary>
    /// The time the time function hands on (0xE15700, p6-map section 3, read offline and not yet measured: open check 2): the clock, then the
    /// unnamed pair (<c>ClientTime</c>+0x20 and +0x28), then the override pair, each taking the place of the time when its flag is set and
    /// added to it when the flag is clear.
    /// </summary>
    public static long Shown(long clock, long unnamedOverride, bool unnamedFlag, WorldTime named)
    {
        var time = unnamedFlag ? unnamedOverride : clock + unnamedOverride;
        return named.Overridden ? named.Override : time + named.Override;
    }

    /// <summary>A minute of the day as the game's clock shows it, "07:05".</summary>
    public static string Text(int minute) => $"{minute / 60:00}:{minute % 60:00}";

    private static long Mod(long value, long by) => (value % by + by) % by;
}
