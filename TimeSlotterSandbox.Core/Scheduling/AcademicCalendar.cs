namespace TimeslotterSandbox.Core.Scheduling;

public static class AcademicCalendar
{
    public const int ActiveWindowDays = 20;

    public static bool IsWorkingDay(DateOnly date) =>
        date.DayOfWeek is not DayOfWeek.Saturday and not DayOfWeek.Sunday;

    public static DateOnly GetFirstWorkingDayOfMonth(DateOnly month) =>
        GetFirstWorkingDayOfMonth(month.Year, month.Month);

    public static DateOnly GetFirstWorkingDayOfMonth(int year, int month)
    {
        var date = new DateOnly(year, month, 1);
        while (!IsWorkingDay(date))
            date = date.AddDays(1);

        return date;
    }

    public static DateOnly GetActiveWindowEnd(DateOnly windowStart)
    {
        var workingDaysFound = IsWorkingDay(windowStart) ? 1 : 0;
        var cursor = windowStart;

        while (workingDaysFound < ActiveWindowDays)
        {
            cursor = cursor.AddDays(1);
            if (IsWorkingDay(cursor))
                workingDaysFound++;
        }

        return cursor;
    }

    public static int? MapDateToGridDay(DateOnly windowStart, DateOnly windowEnd, DateOnly date)
    {
        if (!IsWorkingDay(date) || date < windowStart || date > windowEnd)
            return null;

        var index = 0;
        var cursor = windowStart;
        while (cursor <= date)
        {
            if (IsWorkingDay(cursor))
            {
                index++;
                if (cursor == date)
                    return index <= ActiveWindowDays ? index : null;
            }

            cursor = cursor.AddDays(1);
        }

        return null;
    }

    public static DateOnly? MapGridDayToDate(DateOnly windowStart, int gridDay)
    {
        if (gridDay is < 1 or > ActiveWindowDays)
            return null;

        var index = 0;
        var cursor = windowStart;
        while (index < gridDay)
        {
            if (IsWorkingDay(cursor))
                index++;

            if (index == gridDay)
                return cursor;

            cursor = cursor.AddDays(1);
        }

        return null;
    }
}
