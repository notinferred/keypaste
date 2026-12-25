using System.Globalization;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.Globalization;

/// <summary>A time as a person reads it, in the current culture's own patterns and calendar; with no culture to follow, or outside the range of that culture's calendar, as ISO 8601.</summary>
/// <remarks>Only for reading: a file, a hash, a sort and a value a person copies as data keep the time itself or its invariant form.</remarks>
internal static class PersonTime
{
    private const char _rightToLeftMark = '\u200F';

    private static CultureInfo Culture => CultureInfo.CurrentCulture;

    /// <summary>The date and the time to the minute.</summary>
    internal static string Moment(DateTimeOffset at) => Read(at.DateTime, "g", "yyyy-MM-dd HH:mm");

    /// <summary>The date and the time to the second.</summary>
    internal static string MomentWithSeconds(DateTimeOffset at) => Read(at.DateTime, "G", "yyyy-MM-dd HH:mm:ss");

    /// <summary>The date alone.</summary>
    internal static string Date(DateTimeOffset at) => Read(at.DateTime, "d", "yyyy-MM-dd");

    /// <summary>
    /// The day, the month abbreviated and the year in the culture's own order, "12 Aug 2025" or "Aug 12, 2025"; with no culture to follow,
    /// "12 Aug 2025", as the design writes a day.
    /// </summary>
    internal static string DayMonthYear(DateTimeOffset at)
    {
        var monthDay = Culture.DateTimeFormat.MonthDayPattern.Replace("MMMM", "MMM", StringComparison.Ordinal);
        var pattern = monthDay.StartsWith('M', StringComparison.Ordinal) ? $"{monthDay}, yyyy" : $"{monthDay} yyyy";
        return Read(at.DateTime, pattern, "d MMM yyyy");
    }

    /// <summary>The time to the minute.</summary>
    internal static string Clock(DateTimeOffset at) => Read(at.DateTime, "t", "HH:mm");

    /// <summary>The time to the second.</summary>
    internal static string ClockWithSeconds(DateTimeOffset at) => Read(at.DateTime, "T", "HH:mm:ss");

    /// <summary>The day of the week in full, as the culture writes it.</summary>
    internal static string WeekdayName(DateTimeOffset at) => Read(at.DateTime, "dddd", "dddd");

    /// <summary>The day and the time to the minute: "Today, 14:02", "Yesterday, 09:41", or "12 Dec 2026, 18:20" for an earlier day.</summary>
    internal static string DayAndClock(DateTimeOffset at, DateTimeOffset now)
    {
        var day = (now.Date - at.Date).Days switch
        {
            0 => Strings.Today,
            1 => Strings.Yesterday,
            _ => DayMonthYear(at),
        };

        return UseText.DayAndClock(day, Clock(at));
    }

    /// <summary>The day in full and the time to the minute: "13 December, 14:31", or with its year when that is another.</summary>
    internal static string MonthDayAndClock(DateTimeOffset at, DateTimeOffset now) =>
        UseText.DayAndClock(at.Year == now.Year ? Read(at.DateTime, Culture.DateTimeFormat.MonthDayPattern, "d MMMM") : DayMonthYear(at), Clock(at));

    /// <summary>When something was replaced, as short as tells it apart: "Today, 14:02", "12 December", or with its year when that is another.</summary>
    internal static string DayOrClock(DateTimeOffset at, DateTimeOffset now) =>
        at.Date == now.Date ? DayAndClock(at, now) : at.Year == now.Year ? Read(at.DateTime, Culture.DateTimeFormat.MonthDayPattern, "d MMMM") : DayMonthYear(at);

    /// <summary>The month and the day, the month abbreviated, in the culture's order.</summary>
    internal static string MonthDay(DateTimeOffset at) =>
        Read(at.DateTime, Culture.DateTimeFormat.MonthDayPattern.Replace("MMMM", "MMM", StringComparison.Ordinal), "MM-dd");

    /// <summary>The day and the month abbreviated in the culture's own order, "8 Dec" or "Dec 8"; with no culture to follow, "8 Dec", as the design writes a day.</summary>
    internal static string DayMonth(DateTime day) =>
        Read(day, Culture.DateTimeFormat.MonthDayPattern.Replace("MMMM", "MMM", StringComparison.Ordinal), "d MMM");

    private static string Read(DateTime at, string culturePattern, string isoPattern)
    {
        var culture = Culture;

        if (culture.Name.Length == 0 || !InCalendar(at, culture.DateTimeFormat.Calendar))
        {
            return at.ToString(isoPattern, CultureInfo.InvariantCulture);
        }

        var read = at.ToString(culturePattern, culture);

        // Inside left-to-right text the date's parts would scatter, its first and last numbers left out of its order; Avalonia draws an isolate's characters as missing glyphs.
        return culture.TextInfo.IsRightToLeft
            ? string.Concat(_rightToLeftMark.ToString(), read, _rightToLeftMark.ToString())
            : read;
    }

    private static bool InCalendar(DateTime at, Calendar calendar) =>
        at >= calendar.MinSupportedDateTime && at <= calendar.MaxSupportedDateTime;
}
