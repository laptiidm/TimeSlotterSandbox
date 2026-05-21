using TimeslotterSandbox.Core.Entities;
using TimeslotterSandbox.Core.Scheduling;

namespace TimeslotterSandbox.Infrastructure.Services;

public record SlotSchedulingPlan(
    int GridStartDay,
    int GridEndDay,
    int MonthTargetHours,
    int MonthTargetPairs,
    int TotalWeeksInRange,
    int SemesterTotalHours,
    DateOnly PlanningMonth,
    bool HasValidWindow);

public static class SchedulingCalendarMapper
{
    public const int MaxSemesterMonths = 6;

    public static int? MapDateToGridDay(DateOnly windowStart, DateOnly windowEnd, DateOnly date) =>
        AcademicCalendar.MapDateToGridDay(windowStart, windowEnd, date);

    public static DateOnly? MapGridDayToDate(DateOnly windowStart, int gridDay) =>
        AcademicCalendar.MapGridDayToDate(windowStart, gridDay);

    public static SlotSchedulingPlan BuildPlan(
        ScheduleGrid grid,
        DateOnly programStart,
        DateOnly programEnd,
        int semesterTotalHours)
    {
        var windowStart = grid.ActiveWindowStart;
        var windowEnd = grid.ActiveWindowEnd;
        var planningMonth = grid.CurrentPlanningMonth;

        var gridStartDay = 1;
        var mappedStart = MapDateToGridDay(windowStart, windowEnd, programStart);
        if (mappedStart is not null)
            gridStartDay = mappedStart.Value;
        else if (programStart < windowStart)
            gridStartDay = 1;
        else if (programStart > windowEnd)
            gridStartDay = ScheduleGrid.ActiveWindowDays + 1;

        var gridEndDay = ScheduleGrid.ActiveWindowDays;
        var mappedEnd = MapDateToGridDay(windowStart, windowEnd, programEnd);
        if (mappedEnd is not null)
            gridEndDay = mappedEnd.Value;
        else if (programEnd < windowStart)
            gridEndDay = 0;
        else if (programEnd > windowEnd)
            gridEndDay = ScheduleGrid.ActiveWindowDays;

        var overlapsWindow = programEnd >= windowStart && programStart <= windowEnd;
        var hasValidWindow = overlapsWindow
                             && gridStartDay <= gridEndDay
                             && gridStartDay >= 1
                             && gridEndDay <= ScheduleGrid.ActiveWindowDays;

        var totalDays = programEnd.DayNumber - programStart.DayNumber + 1;
        var totalWeeks = Math.Max(1, (int)Math.Ceiling(totalDays / 7.0));
        var monthHours = (int)Math.Round(semesterTotalHours / (double)totalWeeks * 4);
        if (monthHours < 2)
            monthHours = 2;
        if (monthHours % 2 != 0)
            monthHours--;

        if (!overlapsWindow)
        {
            monthHours = 0;
            hasValidWindow = false;
        }

        var monthPairs = monthHours / 2;

        return new SlotSchedulingPlan(
            gridStartDay,
            gridEndDay,
            monthHours,
            monthPairs,
            totalWeeks,
            semesterTotalHours,
            planningMonth,
            hasValidWindow);
    }

    public static bool IsSemesterRangeValid(DateOnly programStart, DateOnly programEnd, out string? error)
    {
        if (programEnd < programStart)
        {
            error = "Кінцева дата не може бути раніше дати початку.";
            return false;
        }

        var maxEnd = programStart.AddMonths(MaxSemesterMonths);
        if (programEnd > maxEnd)
        {
            error = $"Діапазон дат не може перевищувати {MaxSemesterMonths} місяців (семестр).";
            return false;
        }

        error = null;
        return true;
    }
}
