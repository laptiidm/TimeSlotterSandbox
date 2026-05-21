using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TimeslotterSandbox.Core.Entities;
using TimeslotterSandbox.Core.Enums;
using TimeslotterSandbox.Core.Interfaces;
using TimeslotterSandbox.Core.Models;
namespace TimeSlotterSandbox.Web.Pages;

public class TimetableModel(ScheduleGrid grid, IExecutionLogger logger) : PageModel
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

    public static readonly IReadOnlyList<TimetableWeekView> Weeks =
    [
        new(1, 1, 5),
        new(2, 6, 10),
        new(3, 11, 15),
        new(4, 16, 20)
    ];

    public ScheduleGrid Grid => grid;
    public IReadOnlyList<LogEntry> Logs => logger.GetLogs();
    public PlanningMonthNavModel MonthNavigation { get; private set; } = null!;

    public void OnGet() => MonthNavigation = IndexModel.BuildMonthNavigation("/Timetable", grid);

    public IActionResult OnGetNavigateMonth(int direction)
    {
        grid.ShiftPlanningMonth(direction);
        MonthNavigation = IndexModel.BuildMonthNavigation("/Timetable", grid);
        return Page();
    }

    public IReadOnlyList<ScheduleSlot> GetSlotsAt(int day, int pairNumber) =>
        Grid.GetSlotsAt(day, pairNumber).ToList();

    public string GetTeacherName(string teacherId) =>
        TeacherNames.TryGetValue(teacherId, out var name)
            ? name
            : string.IsNullOrWhiteSpace(teacherId) ? "—" : teacherId;

    public string GetGroupName(Guid groupId) =>
        GroupNames.TryGetValue(groupId, out var name) ? name : groupId.ToString()[..8];

    public string GetDayColumnLabel(int day)
    {
        var calendarDate = Grid.MapGridDayToCalendarDate(day);
        if (calendarDate is null)
            return $"D{day}";

        var week = (day - 1) / 5 + 1;
        return $"W{week} {calendarDate.Value.ToString("ddd dd.MM", UkrainianCulture)}";
    }

    public string GetCellCssClass(int day, int pairNumber)
    {
        var slots = GetSlotsAt(day, pairNumber);
        if (slots.Count == 0)
            return string.Empty;

        if (slots.Any(s => s.IsOverTeacherLimit))
            return "bg-danger text-white border border-danger border-3";

        if (slots.Any(s => s.IsOverSubjectQuota))
            return "border border-warning border-4 bg-warning-subtle";

        if (slots.Count > 1 || slots.Any(s => s.Status == SlotStatus.Conflict))
            return "table-danger text-white";

        if (slots.Any(s => s.Status == SlotStatus.Locked))
            return "table-warning border border-warning border-3";

        return "table-success border border-success border-3";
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
