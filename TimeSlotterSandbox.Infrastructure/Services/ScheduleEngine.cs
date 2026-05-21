using TimeslotterSandbox.Core.Entities;
using TimeslotterSandbox.Core.Enums;
using TimeslotterSandbox.Core.Interfaces;
using TimeslotterSandbox.Core.Models;

namespace TimeslotterSandbox.Infrastructure.Services;

public record TeacherWorkloadSnapshot(int PlacedHours, int MaxHours);

public class ScheduleEngine(IExecutionLogger logger)
{
    private const string Stage = "ScheduleEngine";
    private const int MinDay = 1;
    private const int MaxDay = ScheduleGrid.ActiveWindowDays;
    private const int MinPair = 1;
    private const int MaxPair = 5;
    private const int HoursPerSession = 2;

    private static readonly Dictionary<string, Teacher> TeacherProfiles =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["ivanenko"] = new() { Id = "ivanenko", Name = "Prof. Ivanenko" },
            ["petrenko"] = new() { Id = "petrenko", Name = "Doc. Petrenko" },
            ["kovalenko"] = new() { Id = "kovalenko", Name = "Prof. Kovalenko" },
            ["shevchenko"] = new() { Id = "shevchenko", Name = "Doc. Shevchenko" },
            ["bondarenko"] = new() { Id = "bondarenko", Name = "Prof. Bondarenko" }
        };

    public bool TryPlaceSlot(ScheduleGrid grid, Guid slotId, int day, int pairNumber)
    {
        var targetSlot = grid.Slots.FirstOrDefault(s => s.Id == slotId);
        if (targetSlot is null)
        {
            logger.Log(Stage, $"Error: Slot with Id '{slotId}' was not found on the grid.");
            return false;
        }

        if (targetSlot.Status == SlotStatus.Locked)
        {
            logger.Log(Stage, $"Cannot place slot '{slotId}': slot is locked and cannot be moved.");
            return false;
        }

        if (day < MinDay || day > MaxDay || pairNumber < MinPair || pairNumber > MaxPair)
        {
            logger.Log(
                Stage,
                $"Error: Invalid placement coordinates Day={day}, Period={pairNumber}. Allowed range is Day {MinDay}-{MaxDay}, Period {MinPair}-{MaxPair}.");
            return false;
        }

        ApplyCalendarPlacement(grid, targetSlot, day, pairNumber);

        ValidateGrid(grid);

        if (targetSlot.Status == SlotStatus.Conflict)
            return false;

        targetSlot.PlacedPairsCount++;
        if (!targetSlot.IsUnassignedFramework)
            ApplySoftTeacherHourLimit(grid, targetSlot, day, pairNumber, forceFlag: IsOutsideProgramWindow(targetSlot, day));

        logger.Log(Stage, "Successfully placed slot without conflicts.");
        return true;
    }

    public bool AutoScheduleWorkload(ScheduleGrid grid, Guid slotId)
    {
        var slot = grid.Slots.FirstOrDefault(s => s.Id == slotId);
        if (slot is null)
        {
            logger.Log(Stage, $"Error: Slot with Id '{slotId}' was not found on the grid.");
            return false;
        }

        if (slot.Status == SlotStatus.Locked)
        {
            logger.Log(Stage, $"Cannot auto-schedule slot '{slotId}': slot is locked.");
            return false;
        }

        return slot.IsUnassignedFramework
            ? AutoScheduleFramework(grid, slot)
            : AutoScheduleWithTeacher(grid, slot);
    }

    public void EnsureFrameworkSnapshotsForActiveMonth(ScheduleGrid grid)
    {
        var managersToProcess = grid.Slots
            .Where(s => s.IsWorkloadManager && s.IsUnassignedFramework)
            .ToList();

        foreach (var manager in managersToProcess)
        {
            var plan = SchedulingCalendarMapper.BuildPlan(
                grid,
                manager.ProgramStartDate,
                manager.ProgramEndDate,
                manager.SemesterTotalHours);

            if (!plan.HasValidWindow || plan.MonthTargetPairs <= 0)
                continue;

            var placedInMonth = CountFrameworkSessionsInActiveMonth(grid, manager);
            if (placedInMonth >= plan.MonthTargetPairs)
                continue;

            GenerateFrameworkMonthSnapshot(grid, manager, plan, placedInMonth);
        }
    }

    public WorkloadPreview AssessmentTeacherCoverage(
        ScheduleGrid grid,
        Guid slotId,
        string teacherId,
        int dispatcherLimit)
    {
        var manager = grid.Slots.FirstOrDefault(s => s.Id == slotId && s.IsWorkloadManager);
        if (manager is null)
        {
            logger.Log(Stage, $"Phase 2: Teacher assignment evaluated — manager slot '{slotId}' not found.");
            return new WorkloadPreview(0, false, false);
        }

        var frameworkHours = CountFrameworkHoursForManager(grid, manager);
        var currentHours = CountTeacherPlacedHours(grid, teacherId);
        var projected = currentHours + frameworkHours;

        var subjectHours = CountSubjectTeacherPlacedHours(grid, teacherId, manager.SubjectName);
        var projectedSubject = subjectHours + frameworkHours;

        var isOverGlobal = dispatcherLimit > 0 && projected > dispatcherLimit;
        var isOverQuota = manager.MaxSubjectMonthlyQuotaHours is int quota
                          && quota > 0
                          && projectedSubject > quota;

        logger.Log(
            Stage,
            $"Phase 2: Teacher assignment evaluated — overlay '{teacherId}' on [{manager.SubjectName}]: " +
            $"projected {projected}/{dispatcherLimit} hrs (global), subject {projectedSubject}/" +
            $"{(manager.MaxSubjectMonthlyQuotaHours?.ToString() ?? "—")} hrs.");

        return new WorkloadPreview(projected, isOverGlobal, isOverQuota);
    }

    public bool ConfirmTeacherAssignment(
        ScheduleGrid grid,
        Guid slotId,
        string teacherId,
        int dispatcherLimit)
    {
        var manager = grid.Slots.FirstOrDefault(s => s.Id == slotId && s.IsWorkloadManager);
        if (manager is null)
        {
            logger.Log(Stage, $"Error: Cannot confirm assignment — manager slot '{slotId}' not found.");
            return false;
        }

        if (!manager.IsUnassignedFramework)
        {
            logger.Log(Stage, $"Error: Slot [{manager.SubjectName}] already has teacher '{manager.TeacherId}'.");
            return false;
        }

        if (string.IsNullOrWhiteSpace(teacherId))
        {
            logger.Log(Stage, "Error: Cannot confirm assignment without a teacher.");
            return false;
        }

        if (dispatcherLimit > 0)
            grid.SetTeacherMonthlyHourLimit(teacherId, dispatcherLimit);

        foreach (var session in GetFrameworkFamily(grid, manager))
            session.TeacherId = teacherId;

        ValidateGrid(grid);
        ApplyPostAssignmentLimits(grid, manager, teacherId, dispatcherLimit);

        var hasConflict = GetFrameworkFamily(grid, manager).Any(s => s.Status == SlotStatus.Conflict);
        if (hasConflict)
        {
            logger.Log(Stage, $"Phase 2: Teacher '{teacherId}' fixed on [{manager.SubjectName}] with scheduling conflicts.");
            return false;
        }

        foreach (var session in GetFrameworkFamily(grid, manager))
        {
            if (session.Status != SlotStatus.Locked)
                session.Status = SlotStatus.Placed;
        }

        logger.Log(
            Stage,
            $"Phase 2: Teacher assignment confirmed — '{teacherId}' covers [{manager.SubjectName}] ({CountFrameworkSessionsForManager(grid, manager)} sessions).");
        return true;
    }

    private bool AutoScheduleFramework(ScheduleGrid grid, ScheduleSlot manager)
    {
        var plan = SchedulingCalendarMapper.BuildPlan(
            grid,
            manager.ProgramStartDate,
            manager.ProgramEndDate,
            manager.SemesterTotalHours);

        if (!plan.HasValidWindow || plan.MonthTargetPairs <= 0)
            return false;

        ApplyMonthPlanToManager(manager, plan);
        var placedInMonth = CountFrameworkSessionsInActiveMonth(grid, manager);
        return GenerateFrameworkMonthSnapshot(grid, manager, plan, placedInMonth);
    }

    private bool GenerateFrameworkMonthSnapshot(
        ScheduleGrid grid,
        ScheduleSlot manager,
        SlotSchedulingPlan plan,
        int placedInMonth)
    {
        if (plan.MonthTargetPairs <= 0 || placedInMonth >= plan.MonthTargetPairs)
        {
            manager.Status = SlotStatus.UnassignedFramework;
            return true;
        }

        var template = CreateMonthSchedulingTemplate(manager, plan);
        if (!IsValidProgramWindow(template))
            return false;

        logger.Log(
            Stage,
            $"Phase 1: On-demand framework for [{manager.SubjectName}] — {grid.CurrentPlanningMonth:MMMM yyyy}, " +
            $"{plan.MonthTargetPairs} sessions across Days {plan.GridStartDay}-{plan.GridEndDay}.");

        var sessionNumber = placedInMonth;
        var placed = placedInMonth;
        while (placed < plan.MonthTargetPairs)
        {
            var sessionIndex = placed;
            sessionNumber++;
            var placement = FindSmearedAvailableCell(
                grid,
                template,
                sessionIndex,
                plan.MonthTargetPairs,
                plan.GridStartDay,
                plan.GridEndDay,
                frameworkMode: true);

            if (placement is null)
            {
                placement = FindFirstAvailableCell(grid, template, MinDay, MaxDay, frameworkMode: true);
                if (placement is null)
                {
                    logger.Log(
                        Stage,
                        $"Phase 1 blocked: session {sessionNumber}/{plan.MonthTargetPairs} for [{manager.SubjectName}] in {grid.CurrentPlanningMonth:MMMM yyyy}. " +
                        DescribePlacementBlockers(grid, template, plan.GridStartDay, plan.GridEndDay, frameworkMode: true));
                    return false;
                }

                logger.Log(
                    Stage,
                    $"Phase 1 warning: session {sessionNumber} for [{manager.SubjectName}] placed outside program window on Day {placement.Value.Day}.");
            }

            var operational = ResolveOperationalSlot(grid, manager, plan);
            ApplyCalendarPlacement(grid, operational, placement.Value.Day, placement.Value.Period);
            operational.Status = SlotStatus.UnassignedFramework;
            placed++;

            logger.Log(
                Stage,
                $"Phase 1: session {sessionNumber} for [{manager.SubjectName}] ({grid.CurrentPlanningMonth:MMMM yyyy}) on Day {placement.Value.Day}, Period {placement.Value.Period}.");
        }

        ApplyMonthPlanToManager(manager, plan);
        manager.Status = SlotStatus.UnassignedFramework;
        logger.Log(
            Stage,
            $"Phase 1: Academic framework generated — {plan.MonthTargetPairs} unassigned sessions for [{manager.SubjectName}] in {grid.CurrentPlanningMonth:MMMM yyyy}.");
        return true;
    }

    private static void ApplyMonthPlanToManager(ScheduleSlot manager, SlotSchedulingPlan plan)
    {
        manager.GridStartDay = plan.GridStartDay;
        manager.GridEndDay = plan.GridEndDay;
        manager.TotalHours = plan.MonthTargetHours;
        manager.PlanningMonth = plan.PlanningMonth;
    }

    private static ScheduleSlot CreateMonthSchedulingTemplate(ScheduleSlot manager, SlotSchedulingPlan plan) =>
        new()
        {
            GroupIds = [.. manager.GroupIds],
            TeacherId = manager.TeacherId,
            SubjectName = manager.SubjectName,
            ResourceType = manager.ResourceType,
            SemesterTotalHours = manager.SemesterTotalHours,
            TotalHours = plan.MonthTargetHours,
            ProgramStartDate = manager.ProgramStartDate,
            ProgramEndDate = manager.ProgramEndDate,
            GridStartDay = plan.GridStartDay,
            GridEndDay = plan.GridEndDay,
            MaxSubjectMonthlyQuotaHours = manager.MaxSubjectMonthlyQuotaHours,
            AllowedTimeSlots = [.. manager.AllowedTimeSlots],
            IsWorkloadManager = false
        };

    private static int CountFrameworkSessionsInActiveMonth(ScheduleGrid grid, ScheduleSlot manager) =>
        GetFrameworkFamily(grid, manager).Count(s =>
            s.AssignedPairNumber is not null && IsPlacedInActiveWindow(grid, s));

    private bool AutoScheduleWithTeacher(ScheduleGrid grid, ScheduleSlot slot)
    {
        if (!IsValidProgramWindow(slot))
            return false;

        var teacherId = slot.TeacherId!;
        var maxHours = ResolveTeacherMaxHours(grid, teacherId);
        var currentPlacedHours = CountTeacherPlacedHours(grid, teacherId);

        logger.Log(
            Stage,
            $"Auto-schedule with teacher [{slot.SubjectName}] / '{teacherId}'. " +
            $"Teacher workload: {currentPlacedHours}/{maxHours} hrs (soft).");

        var totalDays = slot.GridEndDay - slot.GridStartDay + 1;
        var step = (double)totalDays / slot.TotalPairs;
        logger.Log(Stage, $"Roster smearing: {slot.TotalPairs} sessions, step={step:F2}.");

        var sessionNumber = slot.PlacedPairsCount;
        var usedFallbackPlacement = false;
        while (slot.PlacedPairsCount < slot.TotalPairs)
        {
            var sessionIndex = slot.PlacedPairsCount;
            sessionNumber++;
            var placement = FindSmearedAvailableCell(
                grid,
                slot,
                sessionIndex,
                slot.TotalPairs,
                slot.GridStartDay,
                slot.GridEndDay,
                frameworkMode: false);
            var outsideWindow = false;

            if (placement is null)
            {
                placement = FindFirstAvailableCell(grid, slot, MinDay, MaxDay, frameworkMode: false);
                if (placement is null)
                {
                    logger.Log(
                        Stage,
                        $"Blocked: session {sessionNumber}/{slot.TotalPairs} for [{slot.SubjectName}]. " +
                        DescribePlacementBlockers(grid, slot, slot.GridStartDay, slot.GridEndDay, frameworkMode: false));
                    return false;
                }

                usedFallbackPlacement = true;
                outsideWindow = IsOutsideProgramWindow(slot, placement.Value.Day);
            }

            var hoursBeforePlacement = CountTeacherPlacedHours(grid, teacherId);
            var subjectHoursBeforePlacement = CountSubjectTeacherPlacedHours(grid, teacherId, slot.SubjectName);
            var operational = ResolveOperationalSlot(grid, slot);
            ApplyCalendarPlacement(grid, operational, placement.Value.Day, placement.Value.Period);
            operational.Status = SlotStatus.Placed;
            slot.PlacedPairsCount++;

            var hoursAfterPlacement = hoursBeforePlacement + HoursPerSession;
            var subjectHoursAfterPlacement = subjectHoursBeforePlacement + HoursPerSession;
            var exceedsHourLimit = maxHours > 0 && hoursAfterPlacement > maxHours;
            if (exceedsHourLimit || outsideWindow || usedFallbackPlacement)
            {
                operational.IsOverTeacherLimit = exceedsHourLimit || outsideWindow || usedFallbackPlacement;
                if (exceedsHourLimit)
                {
                    logger.Log(
                        Stage,
                        $"Day {placement.Value.Day}, Period {placement.Value.Period}: exceeds teacher limit ({hoursAfterPlacement}/{maxHours} hrs).");
                }
            }

            if (slot.MaxSubjectMonthlyQuotaHours is int quota
                && subjectHoursAfterPlacement > quota)
            {
                operational.IsOverSubjectQuota = true;
                logger.Log(
                    Stage,
                    $"Day {placement.Value.Day}, Period {placement.Value.Period}: exceeds subject quota ({quota} hrs).");
            }

            logger.Log(
                Stage,
                $"Session {sessionNumber} for [{slot.SubjectName}] on Day {placement.Value.Day}, Period {placement.Value.Period}.");
        }

        slot.Status = SlotStatus.Placed;
        logger.Log(Stage, $"Auto-schedule complete for [{slot.SubjectName}] with teacher '{teacherId}'.");
        return true;
    }

    private bool IsValidProgramWindow(ScheduleSlot slot)
    {
        if (!IsValidGridDay(slot.GridStartDay) || !IsValidGridDay(slot.GridEndDay) || slot.GridStartDay > slot.GridEndDay)
        {
            logger.Log(
                Stage,
                $"Error: Program dates for [{slot.SubjectName}] do not overlap the active grid (Days {slot.GridStartDay}-{slot.GridEndDay}).");
            return false;
        }

        if (slot.TotalPairs <= 0)
        {
            logger.Log(Stage, $"Error: Slot '{slot.SubjectName}' has no sessions to schedule (MonthTargetHours={slot.TotalHours}).");
            return false;
        }

        return true;
    }

    private (int Day, int Period)? FindSmearedAvailableCell(
        ScheduleGrid grid,
        ScheduleSlot slot,
        int sessionIndex,
        int totalSessions,
        int windowStartDay,
        int windowEndDay,
        bool frameworkMode)
    {
        var totalDays = windowEndDay - windowStartDay + 1;
        var step = (double)totalDays / totalSessions;
        var preferredDay = windowStartDay + (int)Math.Round(sessionIndex * step);
        preferredDay = Math.Clamp(preferredDay, windowStartDay, windowEndDay);

        foreach (var day in EnumerateDaysOutwardFromPreferred(preferredDay, windowStartDay, windowEndDay))
        {
            if (!grid.IsGridDayInBounds(day))
                continue;

            if (TryGetDailySubjectDensitySkipReason(grid, slot, day, out var skipReason))
            {
                if (day == preferredDay)
                    logger.Log(Stage, skipReason);
                continue;
            }

            var cell = FindFirstAvailablePeriodOnDay(grid, slot, day, frameworkMode);
            if (cell is null)
                continue;

            if (day != preferredDay)
            {
                logger.Log(
                    Stage,
                    $"Session {sessionIndex + 1}/{totalSessions}: preferred Day {preferredDay} unavailable; smeared to Day {day}, Period {cell.Value.Period}.");
            }

            return cell;
        }

        return null;
    }

    private static IEnumerable<int> EnumerateDaysOutwardFromPreferred(int preferredDay, int windowStartDay, int windowEndDay)
    {
        yield return preferredDay;

        var maxOffset = Math.Max(preferredDay - windowStartDay, windowEndDay - preferredDay);
        for (var offset = 1; offset <= maxOffset; offset++)
        {
            var later = preferredDay + offset;
            if (later <= windowEndDay)
                yield return later;

            var earlier = preferredDay - offset;
            if (earlier >= windowStartDay)
                yield return earlier;
        }
    }

    private static (int Day, int Period)? FindFirstAvailablePeriodOnDay(
        ScheduleGrid grid,
        ScheduleSlot slot,
        int day,
        bool frameworkMode)
    {
        for (var period = MinPair; period <= MaxPair; period++)
        {
            if (CanPlaceAt(grid, slot, day, period, frameworkMode))
                return (day, period);
        }

        return null;
    }

    private (int Day, int Period)? FindFirstAvailableCell(
        ScheduleGrid grid,
        ScheduleSlot slot,
        int searchStartDay,
        int searchEndDay,
        bool frameworkMode)
    {
        for (var day = searchStartDay; day <= searchEndDay; day++)
        {
            if (!grid.IsGridDayInBounds(day))
                continue;

            if (TryGetDailySubjectDensitySkipReason(grid, slot, day, out var skipReason))
            {
                logger.Log(Stage, skipReason);
                continue;
            }

            var cell = FindFirstAvailablePeriodOnDay(grid, slot, day, frameworkMode);
            if (cell is not null)
                return cell;
        }

        return null;
    }

    private static bool IsOutsideProgramWindow(ScheduleSlot slot, int day) =>
        day < slot.GridStartDay || day > slot.GridEndDay;

    private static bool TryGetDailySubjectDensitySkipReason(
        ScheduleGrid grid,
        ScheduleSlot slot,
        int day,
        out string skipReason)
    {
        foreach (var groupId in slot.GroupIds)
        {
            var existing = grid.Slots.FirstOrDefault(s =>
                OccupiesGridCell(grid, s, day)
                && s.SubjectName.Equals(slot.SubjectName, StringComparison.OrdinalIgnoreCase)
                && s.GroupIds.Contains(groupId));

            if (existing is null)
                continue;

            skipReason =
                $"Day {day} skipped: daily subject limit per group — group {groupId} already has " +
                $"[{slot.SubjectName}] scheduled on this day (existing slot {existing.Id}).";
            return true;
        }

        skipReason = string.Empty;
        return false;
    }

    private static bool CanPlaceAt(ScheduleGrid grid, ScheduleSlot slot, int day, int period, bool frameworkMode)
    {
        if (!grid.IsGridDayInBounds(day))
            return false;

        if (!IsWithinAllowedTimeSlots(slot, day, period))
            return false;

        if (HasLockedSlotAt(grid, day, period))
            return false;

        var occupants = grid.Slots
            .Where(s => s.AssignedPairNumber == period && OccupiesGridCell(grid, s, day))
            .ToList();

        foreach (var other in occupants)
        {
            if (!frameworkMode && TeachersConflict(slot, other))
                return false;

            if (HasGroupIdOverlap(slot, other))
                return false;
        }

        return true;
    }

    private static bool OccupiesGridCell(ScheduleGrid grid, ScheduleSlot slot, int day) =>
        grid.ResolveGridDay(slot) == day;

    private static bool TeachersConflict(ScheduleSlot a, ScheduleSlot b)
    {
        if (string.IsNullOrWhiteSpace(a.TeacherId) || string.IsNullOrWhiteSpace(b.TeacherId))
            return false;

        return a.TeacherId.Equals(b.TeacherId, StringComparison.OrdinalIgnoreCase);
    }

    public TeacherWorkloadSnapshot GetTeacherWorkload(string teacherId, ScheduleGrid grid) =>
        new(CountTeacherPlacedHours(grid, teacherId), ResolveTeacherMaxHours(grid, teacherId));

    public Dictionary<string, TeacherWorkloadSnapshot> GetAllTeacherWorkloads(ScheduleGrid grid)
    {
        var teacherIds = TeacherProfiles.Keys
            .Concat(grid.TeacherMonthlyHourLimits.Keys)
            .Concat(
                grid.Slots
                    .Select(s => s.TeacherId)
                    .Where(id => !string.IsNullOrWhiteSpace(id))
                    .Select(id => id!))
            .Distinct(StringComparer.OrdinalIgnoreCase);

        return teacherIds.ToDictionary(
            id => id,
            id => GetTeacherWorkload(id, grid),
            StringComparer.OrdinalIgnoreCase);
    }

    private static int CountFrameworkHoursForManager(ScheduleGrid grid, ScheduleSlot manager) =>
        CountFrameworkSessionsForManager(grid, manager) * HoursPerSession;

    private static int CountFrameworkSessionsForManager(ScheduleGrid grid, ScheduleSlot manager) =>
        CountFrameworkSessionsInActiveMonth(grid, manager);

    private static IEnumerable<ScheduleSlot> GetFrameworkFamily(ScheduleGrid grid, ScheduleSlot manager) =>
        grid.Slots.Where(s => s.Id == manager.Id || s.FrameworkManagerId == manager.Id);

    private void ApplyPostAssignmentLimits(
        ScheduleGrid grid,
        ScheduleSlot manager,
        string teacherId,
        int dispatcherLimit)
    {
        var maxHours = dispatcherLimit > 0 ? dispatcherLimit : ResolveTeacherMaxHours(grid, teacherId);
        var placedHours = CountTeacherPlacedHours(grid, teacherId);
        var subjectHours = CountSubjectTeacherPlacedHours(grid, teacherId, manager.SubjectName);

        foreach (var session in GetFrameworkFamily(grid, manager).Where(s => IsPlacedInActiveWindow(grid, s)))
        {
            if (maxHours > 0 && placedHours > maxHours)
                session.IsOverTeacherLimit = true;

            if (manager.MaxSubjectMonthlyQuotaHours is int quota && quota > 0 && subjectHours > quota)
                session.IsOverSubjectQuota = true;
        }
    }

    private static int CountTeacherPlacedHours(ScheduleGrid grid, string teacherId)
    {
        if (string.IsNullOrWhiteSpace(teacherId))
            return 0;

        return CountTeacherPlacedSessions(grid, teacherId) * HoursPerSession;
    }

    private static int CountTeacherPlacedSessions(ScheduleGrid grid, string teacherId) =>
        grid.Slots.Count(s =>
            !string.IsNullOrWhiteSpace(s.TeacherId)
            && s.TeacherId.Equals(teacherId, StringComparison.OrdinalIgnoreCase)
            && IsPlacedInActiveWindow(grid, s));

    private static bool IsPlacedInActiveWindow(ScheduleGrid grid, ScheduleSlot slot) =>
        slot.AssignedCalendarDate is DateOnly date
            ? grid.IsDateInActiveWindow(date)
            : slot.AssignedDay is not null
              && slot.AssignedPairNumber is not null
              && slot.PlanningMonth == grid.CurrentPlanningMonth;

    private static int CountSubjectTeacherPlacedHours(ScheduleGrid grid, string teacherId, string subjectName) =>
        CountSubjectTeacherPlacedSessions(grid, teacherId, subjectName) * HoursPerSession;

    private static int CountSubjectTeacherPlacedSessions(ScheduleGrid grid, string teacherId, string subjectName) =>
        grid.Slots.Count(s =>
            !string.IsNullOrWhiteSpace(s.TeacherId)
            && s.TeacherId.Equals(teacherId, StringComparison.OrdinalIgnoreCase)
            && s.SubjectName.Equals(subjectName, StringComparison.OrdinalIgnoreCase)
            && IsPlacedInActiveWindow(grid, s));

    private static void ApplyCalendarPlacement(ScheduleGrid grid, ScheduleSlot slot, int day, int period)
    {
        slot.AssignedDay = day;
        slot.AssignedPairNumber = period;
        slot.AssignedCalendarDate = grid.MapGridDayToCalendarDate(day);
        slot.PlanningMonth = grid.CurrentPlanningMonth;
    }

    private void ApplySoftTeacherHourLimit(ScheduleGrid grid, ScheduleSlot placedSlot, int day, int period, bool forceFlag = false)
    {
        if (placedSlot.IsUnassignedFramework)
            return;

        var teacherId = placedSlot.TeacherId!;
        var maxHours = ResolveTeacherMaxHours(grid, teacherId);
        var placedHours = CountTeacherPlacedHours(grid, teacherId);
        var exceedsHourLimit = maxHours > 0 && placedHours > maxHours;
        if (!exceedsHourLimit && !forceFlag)
            return;

        placedSlot.IsOverTeacherLimit = true;
        if (exceedsHourLimit)
        {
            logger.Log(
                Stage,
                $"Day {day}, Period {period}: Session [{placedSlot.SubjectName}] exceeds teacher limit ({placedHours}/{maxHours} hrs).");
        }
    }

    private static int ResolveTeacherMaxHours(ScheduleGrid grid, string teacherId) =>
        string.IsNullOrWhiteSpace(teacherId) ? 0 : grid.GetTeacherMonthlyHourLimit(teacherId);

    private static bool IsWithinAllowedTimeSlots(ScheduleSlot slot, int day, int period)
    {
        if (slot.AllowedTimeSlots.Count == 0)
            return true;

        var absoluteIndex = (day - 1) * MaxPair + (period - 1);
        return slot.AllowedTimeSlots.Contains(absoluteIndex);
    }

    private static bool HasLockedSlotAt(ScheduleGrid grid, int day, int period) =>
        grid.Slots.Any(s =>
            s.AssignedPairNumber == period
            && OccupiesGridCell(grid, s, day)
            && s.Status == SlotStatus.Locked);

    private static ScheduleSlot ResolveOperationalSlot(ScheduleGrid grid, ScheduleSlot manager) =>
        ResolveOperationalSlot(grid, manager, plan: null);

    private static ScheduleSlot ResolveOperationalSlot(
        ScheduleGrid grid,
        ScheduleSlot manager,
        SlotSchedulingPlan? plan)
    {
        var managerPlacedThisMonth = manager.AssignedCalendarDate is DateOnly managerDate
                                     && grid.IsDateInActiveWindow(managerDate);

        if (!managerPlacedThisMonth && manager.AssignedDay is null)
            return manager;

        var operational = CloneOperationalSlot(manager, plan);
        grid.Slots.Add(operational);
        return operational;
    }

    private static ScheduleSlot CloneOperationalSlot(ScheduleSlot manager, SlotSchedulingPlan? plan = null) =>
        new()
        {
            FrameworkManagerId = manager.Id,
            GroupIds = [.. manager.GroupIds],
            TeacherId = manager.TeacherId,
            SubjectName = manager.SubjectName,
            ResourceType = manager.ResourceType,
            SemesterTotalHours = manager.SemesterTotalHours,
            TotalHours = plan?.MonthTargetHours ?? manager.TotalHours,
            ProgramStartDate = manager.ProgramStartDate,
            ProgramEndDate = manager.ProgramEndDate,
            GridStartDay = plan?.GridStartDay ?? manager.GridStartDay,
            GridEndDay = plan?.GridEndDay ?? manager.GridEndDay,
            DeadlineDay = plan?.GridEndDay ?? manager.DeadlineDay,
            MaxSubjectMonthlyQuotaHours = manager.MaxSubjectMonthlyQuotaHours,
            PlanningMonth = plan?.PlanningMonth ?? manager.PlanningMonth,
            IsWorkloadManager = false,
            AllowedTimeSlots = [.. manager.AllowedTimeSlots],
            AssignedDay = null,
            AssignedPairNumber = null,
            Status = manager.IsUnassignedFramework ? SlotStatus.UnassignedFramework : SlotStatus.Placed
        };

    private string DescribePlacementBlockers(
        ScheduleGrid grid,
        ScheduleSlot slot,
        int searchStartDay,
        int searchEndDay,
        bool frameworkMode)
    {
        var reasons = new List<string>();
        var allowedCells = 0;
        var lockedCells = 0;
        var teacherBlocked = 0;
        var groupBlocked = 0;
        var allowedSlotBlocked = 0;
        var dailySubjectDaysSkipped = 0;

        for (var day = searchStartDay; day <= searchEndDay; day++)
        {
            if (!grid.IsGridDayInBounds(day))
                continue;

            if (TryGetDailySubjectDensitySkipReason(grid, slot, day, out _))
            {
                dailySubjectDaysSkipped++;
                continue;
            }

            for (var period = MinPair; period <= MaxPair; period++)
            {
                if (!IsWithinAllowedTimeSlots(slot, day, period))
                {
                    allowedSlotBlocked++;
                    continue;
                }

                allowedCells++;

                if (HasLockedSlotAt(grid, day, period))
                {
                    lockedCells++;
                    continue;
                }

                var occupants = grid.Slots
                    .Where(s => s.AssignedPairNumber == period && OccupiesGridCell(grid, s, day))
                    .ToList();

                if (!frameworkMode && occupants.Any(o => TeachersConflict(slot, o)))
                    teacherBlocked++;

                if (occupants.Any(o => HasGroupIdOverlap(slot, o)))
                    groupBlocked++;
            }
        }

        if (dailySubjectDaysSkipped > 0)
            reasons.Add($"{dailySubjectDaysSkipped} day(s) skipped by daily subject limit per group");

        if (allowedSlotBlocked > 0)
            reasons.Add($"{allowedSlotBlocked} cell(s) excluded by AllowedTimeSlots");

        if (lockedCells > 0)
            reasons.Add($"{lockedCells} cell(s) blocked by Locked slot(s)");

        if (!frameworkMode && teacherBlocked > 0)
            reasons.Add($"Teacher '{slot.TeacherId}' already occupies {teacherBlocked} candidate cell(s)");

        if (groupBlocked > 0)
            reasons.Add($"Group intersection blocks {groupBlocked} candidate cell(s)");

        if (allowedCells == 0 && dailySubjectDaysSkipped == 0)
            reasons.Add("no cells remain inside the program window on the active grid");

        return reasons.Count > 0
            ? "Blockers: " + string.Join("; ", reasons) + "."
            : "Blockers: all candidate cells within the program window are occupied or constrained.";
    }

    private void ValidateGrid(ScheduleGrid grid)
    {
        foreach (var slot in grid.Slots)
        {
            if (slot.Status == SlotStatus.Locked)
                continue;

            if (HasConflict(grid, slot))
            {
                slot.Status = SlotStatus.Conflict;
                var overlappingGroupIds = GetOverlappingGroupIds(grid, slot);
                var groupDetail = overlappingGroupIds.Count > 0
                    ? string.Join(", ", overlappingGroupIds)
                    : "none";
                logger.Log(
                    Stage,
                    $"Conflict: Teacher {slot.TeacherId ?? "(unassigned)"} or Groups [{groupDetail}] at Day {slot.AssignedDay}, Period {slot.AssignedPairNumber}.");
            }
            else if (slot.IsUnassignedFramework && slot.AssignedDay is not null)
            {
                slot.Status = SlotStatus.UnassignedFramework;
            }
            else if (slot.AssignedDay is not null)
            {
                slot.Status = SlotStatus.Placed;
            }
        }
    }

    private static bool HasConflict(ScheduleGrid grid, ScheduleSlot slot)
    {
        if (slot.AssignedPairNumber is null || !IsPlacedInActiveWindow(grid, slot))
            return false;

        var slotDay = grid.ResolveGridDay(slot);
        if (slotDay is null)
            return false;

        return grid.Slots.Any(other =>
            other.Id != slot.Id
            && IsPlacedInActiveWindow(grid, other)
            && grid.ResolveGridDay(other) == slotDay
            && other.AssignedPairNumber == slot.AssignedPairNumber
            && (TeachersConflict(slot, other) || HasGroupIdOverlap(slot, other)));
    }

    private static bool HasGroupIdOverlap(ScheduleSlot a, ScheduleSlot b) =>
        a.GroupIds.Exists(id => b.GroupIds.Contains(id));

    private static List<Guid> GetOverlappingGroupIds(ScheduleGrid grid, ScheduleSlot slot)
    {
        if (slot.AssignedPairNumber is null || !IsPlacedInActiveWindow(grid, slot))
            return [];

        var slotDay = grid.ResolveGridDay(slot);
        if (slotDay is null)
            return [];

        return grid.Slots
            .Where(other =>
                other.Id != slot.Id
                && IsPlacedInActiveWindow(grid, other)
                && grid.ResolveGridDay(other) == slotDay
                && other.AssignedPairNumber == slot.AssignedPairNumber)
            .SelectMany(other => slot.GroupIds.Intersect(other.GroupIds))
            .Distinct()
            .ToList();
    }

    private static bool IsValidGridDay(int day) => day is >= 1 and <= MaxDay;
}
