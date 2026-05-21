using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using TimeslotterSandbox.Core.Entities;
using TimeslotterSandbox.Core.Enums;
using TimeslotterSandbox.Core.Interfaces;
using TimeslotterSandbox.Core.Models;
using TimeslotterSandbox.Core.Scheduling;
using TimeslotterSandbox.Infrastructure.Services;

namespace TimeSlotterSandbox.Web.Pages;

public class IndexModel(ScheduleGrid grid, ScheduleEngine engine, IExecutionLogger logger) : PageModel
{
    private static readonly CultureInfo UkrainianCulture = CultureInfo.GetCultureInfo("uk-UA");

    [BindProperty]
    public string SubjectName { get; set; } = string.Empty;

    [BindProperty]
    public string? TeacherId { get; set; }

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
        new("-- Без викладача / Створити каркас програми --", ""),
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

        var isFrameworkOnly = string.IsNullOrWhiteSpace(TeacherId);
        if (!isFrameworkOnly && TeacherMonthlyHourLimit <= 0)
        {
            StatusMessage = "Вкажіть місячний ліміт викладача (в годинах) або оберіть режим каркасу без викладача.";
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

        if (!isFrameworkOnly)
            grid.SetTeacherMonthlyHourLimit(TeacherId!, TeacherMonthlyHourLimit);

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
            TeacherId = isFrameworkOnly ? null : TeacherId,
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
            IsWorkloadManager = true,
            Status = isFrameworkOnly ? SlotStatus.UnassignedFramework : SlotStatus.Placed
        };

        grid.Slots.Add(newSlot);

        logger.Log(
            "ScheduleEngine",
            isFrameworkOnly
                ? $"Phase 1 request [{plan.PlanningMonth:MMMM yyyy}]: framework [{newSlot.SubjectName}] — {plan.MonthTargetHours} hrs ({plan.MonthTargetPairs} pairs)."
                : $"Dispatcher plan [{plan.PlanningMonth:MMMM yyyy}]: [{newSlot.SubjectName}] with teacher '{TeacherId}' — {plan.MonthTargetHours} hrs ({plan.MonthTargetPairs} pairs).");

        var success = engine.AutoScheduleWorkload(grid, newSlot.Id);
        LastOperationSucceeded = success;
        var placedInMonth = CountPlacedInViewMonth(newSlot);
        StatusMessage = success
            ? isFrameworkOnly
                ? $"Каркас «{newSlot.SubjectName}» ({grid.CurrentPlanningMonth:MMMM yyyy}): {placedInMonth}/{plan.MonthTargetPairs} пар на сітці. Призначте викладача в списку нижче."
                : $"«{newSlot.SubjectName}» ({grid.CurrentPlanningMonth:MMMM yyyy}): розподілено {placedInMonth}/{plan.MonthTargetPairs} пар."
            : $"Не вдалося повністю розподілити «{newSlot.SubjectName}» ({placedInMonth}/{plan.MonthTargetPairs} пар). Деталі — у журналі.";

        RefreshTeacherWorkloadState();
        return Page();
    }

    public IActionResult OnPostAssessCoverage(Guid slotId, string teacherId, int dispatcherLimit)
    {
        if (string.IsNullOrWhiteSpace(teacherId))
            return new JsonResult(new { error = "Оберіть викладача." });

        var preview = engine.AssessmentTeacherCoverage(grid, slotId, teacherId, dispatcherLimit);
        return new JsonResult(new
        {
            preview.ProjectedTotalHours,
            preview.IsOverGlobalLimit,
            preview.IsOverSubjectQuota,
            dispatcherLimit
        });
    }

    public IActionResult OnPostConfirmAssignment(Guid slotId, string teacherId, int dispatcherLimit)
    {
        if (string.IsNullOrWhiteSpace(teacherId))
        {
            StatusMessage = "Оберіть викладача перед підтвердженням.";
            LastOperationSucceeded = false;
            PreparePage();
            return Page();
        }

        var success = engine.ConfirmTeacherAssignment(grid, slotId, teacherId, dispatcherLimit);
        PreparePage();
        LastOperationSucceeded = success;
        var slot = grid.Slots.FirstOrDefault(s => s.Id == slotId);
        StatusMessage = success
            ? $"Викладача «{GetTeacherDisplayName(teacherId)}» зафіксовано для «{slot?.SubjectName}»."
            : "Не вдалося зафіксувати викладача (конфлікт або помилка). Деталі — у журналі.";
        return Page();
    }

    public IEnumerable<ScheduleSlot> GetManagerSlots() =>
        grid.Slots.Where(s => s.IsWorkloadManager);

    public int CountPlacedInViewMonth(ScheduleSlot manager) =>
        grid.Slots.Count(s =>
            (s.FrameworkManagerId == manager.Id || s.Id == manager.Id)
            && s.AssignedPairNumber is not null
            && s.AssignedCalendarDate is DateOnly date
            && grid.IsDateInActiveWindow(date));

    public SlotSchedulingPlan GetMonthPlanForSlot(ScheduleSlot manager) =>
        SchedulingCalendarMapper.BuildPlan(grid, manager.ProgramStartDate, manager.ProgramEndDate, manager.SemesterTotalHours);

    public string GetTeacherDisplayName(string? teacherId) =>
        TimetableModel.GetTeacherDisplayName(teacherId);

    public bool NeedsTeacherAssignment(ScheduleSlot manager) =>
        manager.IsUnassignedFramework && manager.Status == SlotStatus.UnassignedFramework;

    private void PreparePage()
    {
        InitializeDefaultDates();
        engine.EnsureFrameworkSnapshotsForActiveMonth(grid);
        RefreshTeacherWorkloadState();
        MonthNavigation = BuildMonthNavigation("/Index");
    }

    private void InitializeDefaultDates()
    {
        if (StartDate == default)
            StartDate = AcademicCalendar.GetFirstInMonthWorkingDay(grid.CurrentPlanningMonth);

        if (EndDate == default)
            EndDate = StartDate.AddMonths(4);

        var firstWorking = AcademicCalendar.GetFirstInMonthWorkingDay(grid.CurrentPlanningMonth);
        var lastWorking = AcademicCalendar.GetLastInMonthWorkingDay(grid.CurrentPlanningMonth);
        GridWindowLabel =
            $"Сітка до 6×(Пн–Пт): перший робочий день {firstWorking:dd.MM.yyyy}, останній {lastWorking:dd.MM.yyyy}";
    }

    private void RefreshTeacherWorkloadState()
    {
        var workloads = engine.GetAllTeacherWorkloads(grid);
        if (string.IsNullOrWhiteSpace(TeacherId))
        {
            SelectedTeacherPlacedHours = 0;
            SelectedTeacherMaxHours = null;
            TeacherWorkloadsJson = JsonSerializer.Serialize(
                workloads.ToDictionary(
                    pair => pair.Key,
                    pair => new { placed = pair.Value.PlacedHours, max = pair.Value.MaxHours > 0 ? pair.Value.MaxHours : (int?)null },
                    StringComparer.OrdinalIgnoreCase));
            return;
        }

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
            WindowRangeLabel =
                $"Робочі дні місяця: {AcademicCalendar.GetFirstInMonthWorkingDay(grid.CurrentPlanningMonth):dd.MM.yyyy} – {AcademicCalendar.GetLastInMonthWorkingDay(grid.CurrentPlanningMonth):dd.MM.yyyy} (до {AcademicCalendar.WeeksInGrid} тижнів Пн–Пт)"
        };
    }

    private PlanningMonthNavModel BuildMonthNavigation(string pageName) =>
        BuildMonthNavigation(pageName, grid);
}
