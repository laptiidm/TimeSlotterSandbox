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

    public static int? MapDateToGridDay(DateOnly planningMonth, DateOnly date) =>
        AcademicCalendar.MapDateToGridDay(planningMonth, date);

    public static DateOnly? MapGridDayToDate(DateOnly planningMonth, int gridDay) =>
        AcademicCalendar.MapGridDayToDate(planningMonth, gridDay);

    public static SlotSchedulingPlan BuildPlan(
        ScheduleGrid grid,
        DateOnly programStart,
        DateOnly programEnd,
        int semesterTotalHours)
    {
        var planningMonth = grid.CurrentPlanningMonth;
        var firstInBounds = AcademicCalendar.GetFirstInBoundsGridDay(planningMonth);
        var lastInBounds = AcademicCalendar.GetLastInBoundsGridDay(planningMonth);

        var gridStartDay = ScheduleGrid.ActiveWindowDays + 1;
        var mappedStart = MapDateToGridDay(planningMonth, programStart);
        if (mappedStart is not null && AcademicCalendar.IsGridDayInPlanningMonth(planningMonth, mappedStart.Value))
            gridStartDay = mappedStart.Value;
        else if (programStart < planningMonth && firstInBounds is not null)
            gridStartDay = firstInBounds.Value;
        else if (programStart > AcademicCalendar.GetLastInMonthWorkingDay(planningMonth))
            gridStartDay = ScheduleGrid.ActiveWindowDays + 1;

        var gridEndDay = 0;
        var mappedEnd = MapDateToGridDay(planningMonth, programEnd);
        if (mappedEnd is not null && AcademicCalendar.IsGridDayInPlanningMonth(planningMonth, mappedEnd.Value))
            gridEndDay = mappedEnd.Value;
        else if (programEnd >= planningMonth && lastInBounds is not null)
            gridEndDay = lastInBounds.Value;
        else if (programEnd < planningMonth)
            gridEndDay = 0;

        var overlapsWindow = programEnd >= planningMonth
                             && programStart <= AcademicCalendar.GetLastInMonthWorkingDay(planningMonth)
                             && firstInBounds is not null
                             && lastInBounds is not null;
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
