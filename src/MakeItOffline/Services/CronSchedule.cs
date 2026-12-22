using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// A cron expression: minute, hour, day of the month, month and weekday. Each part is *, a number, a range (1-5), a
/// list (9,18) or steps (*/15, 8-18/2). Months and weekdays may be names (JAN, MON); Sunday is 0 or 7. As in cron,
/// when both the day of the month and the weekday are given, either of them is enough.
/// </summary>
public sealed class CronSchedule
{
    private static readonly string[] MonthNames = ["JAN", "FEB", "MAR", "APR", "MAY", "JUN", "JUL", "AUG", "SEP", "OCT", "NOV", "DEC"];
    private static readonly string[] DayNames = ["SUN", "MON", "TUE", "WED", "THU", "FRI", "SAT"];

    // 29 February comes back after eight years at most (2096 to 2104)
    private const int DaysToSearch = 366 * 8 + 2;

    private readonly SortedSet<int> _minutes, _hours, _days, _months, _weekdays;
    private readonly bool _anyDay, _anyWeekday;

    private CronSchedule(SortedSet<int>[] parts, bool anyDay, bool anyWeekday)
    {
        (_minutes, _hours, _days, _months, _weekdays) = (parts[0], parts[1], parts[2], parts[3], parts[4]);
        (_anyDay, _anyWeekday) = (anyDay, anyWeekday);
    }

    /// <summary>Reads an expression. False when it is not one, or when it names a day that never comes (31 February).</summary>
    public static bool TryParse(string? expression, out CronSchedule schedule)
    {
        schedule = null!;
        var parts = (expression ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 5)
            return false;

        SortedSet<int>?[] sets =
        [
            Part(parts[0], 0, 59), Part(parts[1], 0, 23), Part(parts[2], 1, 31),
            Part(parts[3], 1, 12, MonthNames, firstName: 1), Part(parts[4], 0, 7, DayNames, firstName: 0)
        ];
        if (sets.Any(s => s == null))
            return false;
        if (sets[4]!.Remove(7))
            sets[4]!.Add(0);

        var read = new CronSchedule(sets!, parts[2].StartsWith('*'), parts[4].StartsWith('*'));
        if (read.NextAfter(new DateTime(2000, 1, 1)) == null)
            return false;
        schedule = read;
        return true;
    }

    /// <summary>The first time after <paramref name="time"/>, in the same kind of time, or null when there is none.</summary>
    public DateTime? NextAfter(DateTime time)
    {
        var day = time.Date;
        for (var i = 0; i < DaysToSearch; i++, day = day.AddDays(1))
        {
            if (!IsOnDay(day))
                continue;
            foreach (var hour in _hours)
            {
                foreach (var minute in _minutes)
                {
                    var next = day.AddHours(hour).AddMinutes(minute);
                    if (next > time)
                        return next;
                }
            }
        }

        return null;
    }

    private bool IsOnDay(DateTime day)
    {
        if (!_months.Contains(day.Month))
            return false;
        var dayOfMonth = _days.Contains(day.Day);
        var weekday = _weekdays.Contains((int)day.DayOfWeek);
        return _anyDay || _anyWeekday ? dayOfMonth && weekday : dayOfMonth || weekday;
    }

    private static SortedSet<int>? Part(string text, int min, int max, string[]? names = null, int firstName = 0)
    {
        var values = new SortedSet<int>();
        foreach (var item in text.Split(','))
        {
            var stepped = item.Split('/');
            var step = 1;
            if (stepped.Length > 2 || (stepped.Length == 2 && (!Number(stepped[1], out step) || step < 1)))
                return null;

            int from, to;
            if (stepped[0] == "*")
            {
                // Weekday 7 is Sunday once more
                (from, to) = (min, max == 7 ? 6 : max);
            }
            else
            {
                var ends = stepped[0].Split('-');
                if (ends.Length > 2 || !Value(ends[0], out from))
                    return null;
                to = from;
                if (ends.Length == 2 && !Value(ends[1], out to))
                    return null;
                // "5/10" is every ten from five on
                if (ends.Length == 1 && stepped.Length == 2)
                    to = max == 7 ? 6 : max;
            }

            if (from < min || to > max || from > to)
                return null;
            for (var value = from; value <= to; value += step)
                values.Add(value);
        }

        return values;

        bool Value(string word, out int value)
        {
            if (Number(word, out value))
                return true;
            var name = names == null ? -1 : Array.FindIndex(names, n => n.Equals(word, StringComparison.OrdinalIgnoreCase));
            value = name + firstName;
            return name >= 0;
        }
    }

    // At most three digits, so adding a step can never overflow
    private static bool Number(string text, out int value) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value < 1000;
}
