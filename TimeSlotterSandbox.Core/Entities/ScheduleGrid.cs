using TimeslotterSandbox.Core.Scheduling;

namespace TimeslotterSandbox.Core.Entities;

public class ScheduleGrid
{
    public const int ActiveWindowDays = AcademicCalendar.ActiveWindowDays;

    public List<ScheduleSlot> Slots { get; } = [];
    public Dictionary<string, int> TeacherMonthlyHourLimits { get; } = new(StringComparer.OrdinalIgnoreCase);

    public DateOnly CurrentPlanningMonth { get; private set; } =
        AcademicCalendar.NormalizePlanningMonth(DateOnly.FromDateTime(DateTime.Today));

    public DateOnly ActiveWindowStart { get; private set; } = DateOnly.FromDateTime(DateTime.Today);

    public DateOnly ActiveWindowEnd { get; private set; } = DateOnly.FromDateTime(DateTime.Today);

    public ScheduleGrid()
    {
        SetPlanningMonth(CurrentPlanningMonth);
    }

    public IEnumerable<ScheduleSlot> GetSlotsAt(int day, int pairNumber) =>
        Slots.Where(s =>
            s.AssignedPairNumber == pairNumber
            && ResolveGridDay(s) == day);

    public int? ResolveGridDay(ScheduleSlot slot)
    {
        if (slot.AssignedCalendarDate is DateOnly calendarDate)
            return MapCalendarDateToGridDay(calendarDate);

        if (slot.AssignedDay is >= 1 and <= ActiveWindowDays
            && slot.PlanningMonth == CurrentPlanningMonth)
            return slot.AssignedDay;

        return null;
    }

    public int? MapCalendarDateToGridDay(DateOnly date) =>
        AcademicCalendar.MapDateToGridDay(CurrentPlanningMonth, date);

    public DateOnly? MapGridDayToCalendarDate(int gridDay) =>
        AcademicCalendar.MapGridDayToDate(CurrentPlanningMonth, gridDay);

    public bool IsGridDayInBounds(int gridDay) =>
        AcademicCalendar.IsGridDayInPlanningMonth(CurrentPlanningMonth, gridDay);

    public void SetPlanningMonth(DateOnly month)
    {
        CurrentPlanningMonth = AcademicCalendar.NormalizePlanningMonth(month);
        ActiveWindowStart = AcademicCalendar.GetGridWindowStart(CurrentPlanningMonth);
        ActiveWindowEnd = AcademicCalendar.GetGridWindowEnd(CurrentPlanningMonth);
    }

    public void ShiftPlanningMonth(int deltaMonths) => SetPlanningMonth(CurrentPlanningMonth.AddMonths(deltaMonths));

    public bool IsDateInActiveWindow(DateOnly date)
    {
        var gridDay = MapCalendarDateToGridDay(date);
        return gridDay is not null && IsGridDayInBounds(gridDay.Value);
    }

    public int GetTeacherMonthlyHourLimit(string teacherId) =>
        TeacherMonthlyHourLimits.TryGetValue(teacherId, out var limit) ? limit : 0;

    public void SetTeacherMonthlyHourLimit(string teacherId, int monthlyHourLimit) =>
        TeacherMonthlyHourLimits[teacherId] = monthlyHourLimit;

    public int CalculateTotalPenalty() => 0;
}
