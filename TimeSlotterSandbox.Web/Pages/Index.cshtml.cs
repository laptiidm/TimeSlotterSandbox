using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using TimeslotterSandbox.Core.Entities;
using TimeslotterSandbox.Core.Interfaces;
using TimeslotterSandbox.Core.Models;
using TimeslotterSandbox.Infrastructure.Services;

namespace TimeSlotterSandbox.Web.Pages;

public class IndexModel(ScheduleGrid grid, ScheduleEngine engine, IExecutionLogger logger) : PageModel
{
    private static readonly CultureInfo UkrainianCulture = CultureInfo.GetCultureInfo("uk-UA");

    [BindProperty]
    public string SubjectName { get; set; } = string.Empty;

    [BindProperty]
    public string TeacherId { get; set; } = "ivanenko";

    [BindProperty]
    public Guid SelectedGroupId { get; set; } = TimetableModel.Group25BdComp;

    [BindProperty]
    public int TeacherMonthlyHourLimit { get; set; }

    [BindProperty]
    public DateOnly StartDate { get; set; }

    [BindProperty]
    public DateOnly EndDate { get; set; }

    [BindProperty]
    public int TotalHours { get; set; }

    [BindProperty]
    public int? MaxSubjectMonthlyQuotaHours { get; set; }

    [BindProperty]
    public string ResourceType { get; set; } = "Lecture";

    public ScheduleGrid Grid => grid;
    public IReadOnlyList<LogEntry> Logs => logger.GetLogs();
    public string? StatusMessage { get; private set; }
    public bool LastOperationSucceeded { get; private set; }
    public int SelectedTeacherPlacedHours { get; private set; }
    public int? SelectedTeacherMaxHours { get; private set; }
    public string TeacherWorkloadsJson { get; private set; } = "{}";
    public string GridWindowLabel { get; private set; } = string.Empty;
    public PlanningMonthNavModel MonthNavigation { get; private set; } = null!;

    public IReadOnlyList<SelectListItem> TeacherOptions { get; } =
    [
        new("Prof. Ivanenko", "ivanenko"),
        new("Doc. Petrenko", "petrenko"),
        new("Prof. Kovalenko", "kovalenko"),
        new("Doc. Shevchenko", "shevchenko"),
        new("Prof. Bondarenko", "bondarenko")
    ];

    public IReadOnlyList<SelectListItem> GroupOptions { get; } =
    [
        new("25Bd-Comp", TimetableModel.Group25BdComp.ToString()),
        new("26Bd-IST", TimetableModel.Group26BdIst.ToString()),
        new("27Bd-Matem", TimetableModel.Group27BdMatem.ToString()),
        new("33Bd-SOinf", TimetableModel.Group33BdSoinf.ToString()),
        new("3SBd-SOinf", TimetableModel.Group3SBdSoinf.ToString())
    ];

    public void OnGet() => PreparePage();

    public IActionResult OnGetNavigateMonth(int direction)
    {
        grid.ShiftPlanningMonth(direction);
        PreparePage();
        return Page();
    }

    public IActionResult OnPostAddSlot()
    {
        PreparePage();

        if (string.IsNullOrWhiteSpace(SubjectName))
        {
            StatusMessage = "Вкажіть назву предмета.";
            LastOperationSucceeded = false;
            RefreshTeacherWorkloadState();
            return Page();
        }

        if (TeacherMonthlyHourLimit <= 0)
        {
            StatusMessage = "Вкажіть місячний ліміт викладача (в годинах).";
            LastOperationSucceeded = false;
            RefreshTeacherWorkloadState();
            return Page();
        }

        if (TotalHours < 2)
        {
            StatusMessage = "Обсяг програми має бути не менше 2 годин.";
            LastOperationSucceeded = false;
            RefreshTeacherWorkloadState();
            return Page();
        }

        if (TotalHours % 2 != 0)
            TotalHours--;

        if (!SchedulingCalendarMapper.IsSemesterRangeValid(StartDate, EndDate, out var dateError))
        {
            StatusMessage = dateError;
            LastOperationSucceeded = false;
            RefreshTeacherWorkloadState();
            return Page();
        }

        grid.SetTeacherMonthlyHourLimit(TeacherId, TeacherMonthlyHourLimit);

        var plan = SchedulingCalendarMapper.BuildPlan(grid, StartDate, EndDate, TotalHours);
        if (!plan.HasValidWindow || plan.MonthTargetPairs <= 0)
        {
            StatusMessage =
                $"Програма не перетинає активне вікно {grid.CurrentPlanningMonth:MMMM yyyy} ({grid.ActiveWindowStart:dd.MM.yyyy}–{grid.ActiveWindowEnd:dd.MM.yyyy}). Перейдіть до потрібного місяця або змініть дати.";
            LastOperationSucceeded = false;
            RefreshTeacherWorkloadState();
            return Page();
        }

        var groupIds = new List<Guid> { SelectedGroupId };
        if (SelectedGroupId == TimetableModel.Group25BdComp)
            groupIds.Add(TimetableModel.Group26BdIst);

        var newSlot = new ScheduleSlot
        {
            SubjectName = SubjectName.Trim(),
            TeacherId = TeacherId,
            ResourceType = ResourceType,
            GroupIds = groupIds,
            SemesterTotalHours = plan.SemesterTotalHours,
            TotalHours = plan.MonthTargetHours,
            PlacedPairsCount = 0,
            ProgramStartDate = StartDate,
            ProgramEndDate = EndDate,
            GridStartDay = plan.GridStartDay,
            GridEndDay = plan.GridEndDay,
            DeadlineDay = plan.GridEndDay,
            PlanningMonth = plan.PlanningMonth,
            MaxSubjectMonthlyQuotaHours = MaxSubjectMonthlyQuotaHours is > 0 ? MaxSubjectMonthlyQuotaHours : null,
            IsWorkloadManager = true
        };

        grid.Slots.Add(newSlot);

        logger.Log(
            "ScheduleEngine",
            $"Dispatcher plan [{plan.PlanningMonth:MMMM yyyy}]: Semester {plan.SemesterTotalHours} hrs / {plan.TotalWeeksInRange} wks → Month target {plan.MonthTargetHours} hrs ({plan.MonthTargetPairs} pairs); Grid Days {plan.GridStartDay}-{plan.GridEndDay}.");

        var success = engine.AutoScheduleWorkload(grid, newSlot.Id);
        LastOperationSucceeded = success;
        var placedInMonth = CountPlacedInViewMonth(newSlot);
        StatusMessage = success
            ? $"«{newSlot.SubjectName}» ({grid.CurrentPlanningMonth:MMMM yyyy}): розподілено {placedInMonth}/{plan.MonthTargetPairs} пар ({plan.MonthTargetHours} год цього місяця з {plan.SemesterTotalHours} год семестру)."
            : $"Не вдалося повністю розподілити «{newSlot.SubjectName}» у {grid.CurrentPlanningMonth:MMMM yyyy} ({placedInMonth}/{plan.MonthTargetPairs} пар). Деталі — у журналі.";

        RefreshTeacherWorkloadState();
        return Page();
    }

    public IEnumerable<ScheduleSlot> GetManagerSlots() =>
        grid.Slots.Where(s => s.IsWorkloadManager);

    public int CountPlacedInViewMonth(ScheduleSlot manager) =>
        grid.Slots.Count(s =>
            !s.IsWorkloadManager
            && s.TeacherId == manager.TeacherId
            && s.SubjectName == manager.SubjectName
            && s.AssignedCalendarDate is DateOnly date
            && grid.IsDateInActiveWindow(date));

    public SlotSchedulingPlan GetMonthPlanForSlot(ScheduleSlot manager) =>
        SchedulingCalendarMapper.BuildPlan(grid, manager.ProgramStartDate, manager.ProgramEndDate, manager.SemesterTotalHours);

    private void PreparePage()
    {
        InitializeDefaultDates();
        RefreshTeacherWorkloadState();
        MonthNavigation = BuildMonthNavigation("/Index");
    }

    private void InitializeDefaultDates()
    {
        if (StartDate == default)
            StartDate = grid.ActiveWindowStart;

        if (EndDate == default)
            EndDate = StartDate.AddMonths(4);

        GridWindowLabel =
            $"День 1 = перший робочий день місяця ({grid.ActiveWindowStart:dd.MM.yyyy}), День 20 = {grid.ActiveWindowEnd:dd.MM.yyyy}";
    }

    private void RefreshTeacherWorkloadState()
    {
        var workloads = engine.GetAllTeacherWorkloads(grid);
        var selected = engine.GetTeacherWorkload(TeacherId, grid);
        SelectedTeacherPlacedHours = selected.PlacedHours;

        var limitFromForm = TeacherMonthlyHourLimit > 0 ? TeacherMonthlyHourLimit : (int?)null;
        var limitFromGrid = grid.GetTeacherMonthlyHourLimit(TeacherId);
        SelectedTeacherMaxHours = limitFromForm ?? (limitFromGrid > 0 ? limitFromGrid : null);

        TeacherWorkloadsJson = JsonSerializer.Serialize(
            workloads.ToDictionary(
                pair => pair.Key,
                pair => new
                {
                    placed = pair.Value.PlacedHours,
                    max = pair.Value.MaxHours > 0
                        ? pair.Value.MaxHours
                        : (TeacherId.Equals(pair.Key, StringComparison.OrdinalIgnoreCase) ? SelectedTeacherMaxHours : null)
                },
                StringComparer.OrdinalIgnoreCase));
    }

    public static PlanningMonthNavModel BuildMonthNavigation(string pageName, ScheduleGrid grid)
    {
        var culture = UkrainianCulture;
        return new PlanningMonthNavModel
        {
            PageName = pageName,
            MonthTitle = grid.CurrentPlanningMonth.ToString("MMMM yyyy", culture),
            WindowRangeLabel = $"Робочі дні: {grid.ActiveWindowStart:dd.MM.yyyy} – {grid.ActiveWindowEnd:dd.MM.yyyy}"
        };
    }

    private PlanningMonthNavModel BuildMonthNavigation(string pageName) =>
        BuildMonthNavigation(pageName, grid);
}
