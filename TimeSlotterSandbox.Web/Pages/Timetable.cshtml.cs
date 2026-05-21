using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TimeslotterSandbox.Core.Entities;
using TimeslotterSandbox.Core.Enums;
using TimeslotterSandbox.Core.Interfaces;
using TimeslotterSandbox.Core.Models;
using TimeslotterSandbox.Core.Scheduling;
using TimeslotterSandbox.Infrastructure.Services;

namespace TimeSlotterSandbox.Web.Pages;

public class TimetableModel(ScheduleGrid grid, ScheduleEngine engine, IExecutionLogger logger) : PageModel
{
    public const string OverTeacherLimitTooltip = "Увага! Перевищено ліміт робочих годин";
    public const string OverSubjectQuotaTooltip = "Увага! Перевищено встановлену місячну квоту годин для цієї дисципліни";

    private static readonly CultureInfo UkrainianCulture = CultureInfo.GetCultureInfo("uk-UA");

    public static readonly Guid Group25BdComp = new("a1000001-0000-4000-8000-000000000001");
    public static readonly Guid Group26BdIst = new("a1000002-0000-4000-8000-000000000002");
    public static readonly Guid Group27BdMatem = new("a1000003-0000-4000-8000-000000000003");
    public static readonly Guid Group33BdSoinf = new("a1000004-0000-4000-8000-000000000004");
    public static readonly Guid Group3SBdSoinf = new("a1000005-0000-4000-8000-000000000005");

    private static readonly IReadOnlyDictionary<string, string> TeacherNames =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ivanenko"] = "Prof. Ivanenko",
            ["petrenko"] = "Doc. Petrenko",
            ["kovalenko"] = "Prof. Kovalenko",
            ["shevchenko"] = "Doc. Shevchenko",
            ["bondarenko"] = "Prof. Bondarenko"
        };

    private static readonly IReadOnlyDictionary<Guid, string> GroupNames =
        new Dictionary<Guid, string>
        {
            [Group25BdComp] = "25Bd-Comp",
            [Group26BdIst] = "26Bd-IST",
            [Group27BdMatem] = "27Bd-Matem",
            [Group33BdSoinf] = "33Bd-SOinf",
            [Group3SBdSoinf] = "3SBd-SOinf"
        };

    public ScheduleGrid Grid => grid;
    public IReadOnlyList<LogEntry> Logs => logger.GetLogs();
    public PlanningMonthNavModel MonthNavigation { get; private set; } = null!;
    public IReadOnlyList<TimetableWeekView> VisibleWeeks { get; private set; } = [];

    public void OnGet()
    {
        PrepareTimetablePage();
    }

    public IActionResult OnGetNavigateMonth(int direction)
    {
        grid.ShiftPlanningMonth(direction);
        PrepareTimetablePage();
        return Page();
    }

    private void PrepareTimetablePage()
    {
        EnsureMonthFrameworks();
        VisibleWeeks = BuildVisibleWeeks(grid.CurrentPlanningMonth);
        MonthNavigation = IndexModel.BuildMonthNavigation("/Timetable", grid);
    }

    public static IReadOnlyList<TimetableWeekView> BuildVisibleWeeks(DateOnly planningMonth) =>
        AcademicCalendar.EnumerateVisibleWeekNumbers(planningMonth)
            .Select(week => new TimetableWeekView(
                week,
                AcademicCalendar.GetWeekStartDay(week),
                AcademicCalendar.GetWeekEndDay(week)))
            .ToList();

    private void EnsureMonthFrameworks() => engine.EnsureFrameworkSnapshotsForActiveMonth(grid);

    public IReadOnlyList<ScheduleSlot> GetSlotsAt(int day, int pairNumber) =>
        Grid.GetSlotsAt(day, pairNumber).ToList();

    public string GetTeacherName(string? teacherId) => GetTeacherDisplayName(teacherId);

    public static string GetTeacherDisplayName(string? teacherId) =>
        string.IsNullOrWhiteSpace(teacherId)
            ? "— (каркас)"
            : TeacherNames.TryGetValue(teacherId, out var name)
                ? name
                : teacherId;

    public string GetGroupName(Guid groupId) =>
        GroupNames.TryGetValue(groupId, out var name) ? name : groupId.ToString()[..8];

    public bool IsGridDayInBounds(int day) => Grid.IsGridDayInBounds(day);

    public string GetDayColumnLabel(int day)
    {
        var week = AcademicCalendar.GetWeekNumber(day);

        if (!IsGridDayInBounds(day))
        {
            var weekday = AcademicCalendar.GetWeekdayForGridDay(day);
            var weekdayLabel = UkrainianCulture.DateTimeFormat.GetAbbreviatedDayName(weekday);
            return $"W{week} {weekdayLabel} —";
        }

        var calendarDate = Grid.MapGridDayToCalendarDate(day);
        if (calendarDate is null)
            return $"W{week} D{day}";

        return $"W{week} {calendarDate.Value.ToString("ddd dd.MM", UkrainianCulture)}";
    }

    public string GetCellCssClass(int day, int pairNumber)
    {
        var slots = GetSlotsAt(day, pairNumber);
        if (slots.Count == 0)
            return "timetable-cell-empty";

        if (slots.Any(s => s.Status == SlotStatus.UnassignedFramework || s.IsUnassignedFramework))
            return "cell-framework";

        if (slots.Any(s => s.IsOverTeacherLimit))
            return "cell-over-limit";

        if (slots.Any(s => s.IsOverSubjectQuota))
            return "cell-over-quota";

        if (slots.Count > 1 || slots.Any(s => s.Status == SlotStatus.Conflict))
            return "cell-conflict";

        if (slots.Any(s => s.Status == SlotStatus.Locked))
            return "cell-locked";

        return "cell-placed";
    }

    public string? GetCellTitle(int day, int pairNumber)
    {
        var slots = GetSlotsAt(day, pairNumber);
        if (slots.Count == 0)
            return null;

        var tips = new List<string>();
        if (slots.Any(s => s.IsOverTeacherLimit))
            tips.Add(OverTeacherLimitTooltip);
        if (slots.Any(s => s.IsOverSubjectQuota))
            tips.Add(OverSubjectQuotaTooltip);

        return tips.Count > 0 ? string.Join(" ", tips) : null;
    }
}

public record TimetableWeekView(int WeekNumber, int StartDay, int EndDay);
