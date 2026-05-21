namespace TimeslotterSandbox.Core.Scheduling;

public static class AcademicCalendar
{
    public const int ActiveWindowDays = 30;
    public const int DaysPerWeek = 5;
    public const int WeeksInGrid = 6;
    public const int MaxGridWeek = WeeksInGrid;

    public static bool IsWorkingDay(DateOnly date) =>
        date.DayOfWeek is not DayOfWeek.Saturday and not DayOfWeek.Sunday;

    public static DateOnly GetMondayOfWeekContaining(DateOnly date)
    {
        var daysSinceMonday = ((int)date.DayOfWeek - (int)DayOfWeek.Monday + 7) % 7;
        return date.AddDays(-daysSinceMonday);
    }

    public static DateOnly NormalizePlanningMonth(DateOnly month) =>
        new(month.Year, month.Month, 1);

    public static DateOnly GetGridWindowStart(DateOnly planningMonth) =>
        GetMondayOfWeekContaining(NormalizePlanningMonth(planningMonth));

    public static DateOnly GetGridWindowEnd(DateOnly planningMonth) =>
        GetGridWindowStart(planningMonth).AddDays((WeeksInGrid - 1) * 7 + (DaysPerWeek - 1));

    public static DateOnly GetFirstInMonthWorkingDay(DateOnly planningMonth)
    {
        var month = NormalizePlanningMonth(planningMonth);
        for (var gridDay = 1; gridDay <= ActiveWindowDays; gridDay++)
        {
            if (!IsGridDayInPlanningMonth(month, gridDay))
                continue;

            var date = MapGridDayToDate(month, gridDay);
            if (date is not null)
                return date.Value;
        }

        return month;
    }

    public static DateOnly GetLastInMonthWorkingDay(DateOnly planningMonth)
    {
        var month = NormalizePlanningMonth(planningMonth);
        for (var gridDay = ActiveWindowDays; gridDay >= 1; gridDay--)
        {
            if (!IsGridDayInPlanningMonth(month, gridDay))
                continue;

            var date = MapGridDayToDate(month, gridDay);
            if (date is not null)
                return date.Value;
        }

        return month.AddMonths(1).AddDays(-1);
    }

    public static int GetWeekNumber(int gridDay) => (gridDay - 1) / DaysPerWeek + 1;

    public static DayOfWeek GetWeekdayForGridDay(int gridDay) =>
        DayOfWeek.Monday + ((gridDay - 1) % DaysPerWeek);

    public static DateOnly? MapGridDayToDate(DateOnly planningMonth, int gridDay)
    {
        if (gridDay is < 1 or > ActiveWindowDays)
            return null;

        var month = NormalizePlanningMonth(planningMonth);
        var mondayOfWeekOne = GetGridWindowStart(month);
        var weekIndex = (gridDay - 1) / DaysPerWeek;
        var dayOffset = (gridDay - 1) % DaysPerWeek;
        return mondayOfWeekOne.AddDays(weekIndex * 7 + dayOffset);
    }

    public static bool IsGridDayInPlanningMonth(DateOnly planningMonth, int gridDay)
    {
        var date = MapGridDayToDate(planningMonth, gridDay);
        if (date is null || !IsWorkingDay(date.Value))
            return false;

        var month = NormalizePlanningMonth(planningMonth);
        return date.Value.Year == month.Year && date.Value.Month == month.Month;
    }

    public static int? MapDateToGridDay(DateOnly planningMonth, DateOnly date)
    {
        if (!IsWorkingDay(date))
            return null;

        var month = NormalizePlanningMonth(planningMonth);
        for (var gridDay = 1; gridDay <= ActiveWindowDays; gridDay++)
        {
            if (MapGridDayToDate(month, gridDay) == date)
                return gridDay;
        }

        return null;
    }

    public static int? GetFirstInBoundsGridDay(DateOnly planningMonth)
    {
        var month = NormalizePlanningMonth(planningMonth);
        for (var gridDay = 1; gridDay <= ActiveWindowDays; gridDay++)
        {
            if (IsGridDayInPlanningMonth(month, gridDay))
                return gridDay;
        }

        return null;
    }

    public static int? GetLastInBoundsGridDay(DateOnly planningMonth)
    {
        var month = NormalizePlanningMonth(planningMonth);
        for (var gridDay = ActiveWindowDays; gridDay >= 1; gridDay--)
        {
            if (IsGridDayInPlanningMonth(month, gridDay))
                return gridDay;
        }

        return null;
    }

    public static int GetWeekStartDay(int weekNumber) =>
        (weekNumber - 1) * DaysPerWeek + 1;

    public static int GetWeekEndDay(int weekNumber) =>
        weekNumber * DaysPerWeek;

    public static bool WeekHasInBoundsDays(DateOnly planningMonth, int weekNumber)
    {
        if (weekNumber is < 1 or > WeeksInGrid)
            return false;

        var month = NormalizePlanningMonth(planningMonth);
        var start = GetWeekStartDay(weekNumber);
        var end = GetWeekEndDay(weekNumber);
        for (var gridDay = start; gridDay <= end; gridDay++)
        {
            if (IsGridDayInPlanningMonth(month, gridDay))
                return true;
        }

        return false;
    }

    public static IEnumerable<int> EnumerateVisibleWeekNumbers(DateOnly planningMonth)
    {
        var month = NormalizePlanningMonth(planningMonth);
        for (var week = 1; week <= WeeksInGrid; week++)
        {
            if (WeekHasInBoundsDays(month, week))
                yield return week;
        }
    }
}
