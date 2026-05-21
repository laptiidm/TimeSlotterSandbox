using TimeslotterSandbox.Core.Entities;
using TimeslotterSandbox.Core.Enums;
using TimeslotterSandbox.Core.Interfaces;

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

        if (!IsValidGridDay(slot.GridStartDay) || !IsValidGridDay(slot.GridEndDay) || slot.GridStartDay > slot.GridEndDay)
        {
            logger.Log(
                Stage,
                $"Error: Program dates for [{slot.SubjectName}] do not overlap the active 20-day grid window " +
                $"(Days {slot.GridStartDay}-{slot.GridEndDay} invalid).");
            return false;
        }

        if (slot.TotalPairs <= 0)
        {
            logger.Log(Stage, $"Error: Slot '{slot.SubjectName}' has MonthTargetHours={slot.TotalHours}; nothing to schedule.");
            return false;
        }

        if (slot.PlacedPairsCount >= slot.TotalPairs)
        {
            slot.Status = SlotStatus.Placed;
            logger.Log(
                Stage,
                $"Slot '{slot.SubjectName}' already has all {slot.TotalPairs} sessions placed.");
            return true;
        }

        var maxHours = ResolveTeacherMaxHours(grid, slot.TeacherId);
        var currentPlacedHours = CountTeacherPlacedHours(grid, slot.TeacherId);

        logger.Log(
            Stage,
            $"Auto-schedule [{slot.SubjectName}] Id={slotId}. Priority/Urgency={slot.Priority:F6}. " +
            $"Semester={slot.SemesterTotalHours} hrs over {slot.ProgramStartDate:yyyy-MM-dd}..{slot.ProgramEndDate:yyyy-MM-dd}; " +
            $"Month target={slot.TotalHours} hrs ({slot.TotalPairs} sessions) for {grid.CurrentPlanningMonth:MMMM yyyy}; Grid window Days {slot.GridStartDay}-{slot.GridEndDay} ({grid.ActiveWindowStart:dd.MM.yyyy}–{grid.ActiveWindowEnd:dd.MM.yyyy}). " +
            $"Teacher workload: {currentPlacedHours}/{maxHours} hrs (dispatcher limit, soft). " +
            $"{(slot.MaxSubjectMonthlyQuotaHours is not null ? $"Subject quota: {slot.MaxSubjectMonthlyQuotaHours} hrs/month." : "No subject quota.")}");

        var totalDays = slot.GridEndDay - slot.GridStartDay + 1;
        var step = (double)totalDays / slot.TotalPairs;
        logger.Log(
            Stage,
            $"Roster smearing: {slot.TotalPairs} sessions across {totalDays} days (Days {slot.GridStartDay}-{slot.GridEndDay}), step={step:F2}.");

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
                slot.GridEndDay);
            var outsideWindow = false;

            if (placement is null)
            {
                placement = FindFirstAvailableCell(grid, slot, MinDay, MaxDay);
                if (placement is null)
                {
                    logger.Log(
                        Stage,
                        $"Blocked: Unable to place session {sessionNumber}/{slot.TotalPairs} for [{slot.SubjectName}] " +
                        $"within Days {slot.GridStartDay}-{slot.GridEndDay} or fallback 1-{MaxDay}. " +
                        DescribePlacementBlockers(grid, slot, slot.GridStartDay, slot.GridEndDay));
                    return false;
                }

                usedFallbackPlacement = true;
                outsideWindow = IsOutsideProgramWindow(slot, placement.Value.Day);
                logger.Log(
                    Stage,
                    $"Warning: Session {sessionNumber} for [{slot.SubjectName}] placed outside program window on Day {placement.Value.Day} (allowed {slot.GridStartDay}-{slot.GridEndDay}).");
            }

            var hoursBeforePlacement = CountTeacherPlacedHours(grid, slot.TeacherId);
            var subjectHoursBeforePlacement = CountSubjectTeacherPlacedHours(grid, slot.TeacherId, slot.SubjectName);
            var operational = ResolveOperationalSlot(grid, slot);
            ApplyCalendarPlacement(grid, operational, placement.Value.Day, placement.Value.Period);
            operational.Status = SlotStatus.Placed;
            slot.PlacedPairsCount++;

            var hoursAfterPlacement = hoursBeforePlacement + HoursPerSession;
            var subjectHoursAfterPlacement = subjectHoursBeforePlacement + HoursPerSession;
            var exceedsHourLimit = maxHours > 0 && hoursAfterPlacement > maxHours;
            if (exceedsHourLimit || outsideWindow || usedFallbackPlacement)
            {
                operational.IsOverTeacherLimit = true;
                if (exceedsHourLimit)
                {
                    logger.Log(
                        Stage,
                        $"Day {placement.Value.Day}, Period {placement.Value.Period}: Session [{slot.SubjectName}] placed but exceeds teacher's monthly hour limit " +
                        $"(Current: {hoursAfterPlacement} hrs / Max: {maxHours} hrs).");
                }
            }

            if (slot.MaxSubjectMonthlyQuotaHours is int quota
                && subjectHoursAfterPlacement > quota)
            {
                operational.IsOverSubjectQuota = true;
                logger.Log(
                    Stage,
                    $"Day {placement.Value.Day}, Period {placement.Value.Period}: Session [{slot.SubjectName}] exceeds the custom monthly subject quota of {quota} hours.");
            }

            logger.Log(
                Stage,
                $"Session {sessionNumber} for [{slot.SubjectName}] successfully placed on Day {placement.Value.Day}, Period {placement.Value.Period}.");
        }

        slot.Status = SlotStatus.Placed;
        logger.Log(
            Stage,
            $"Auto-schedule complete: {slot.TotalPairs} sessions ({slot.TotalHours} month hrs / {slot.SemesterTotalHours} semester hrs) for [{slot.SubjectName}] within grid Days {slot.GridStartDay}-{slot.GridEndDay}.");
        return true;
    }

    private (int Day, int Period)? FindSmearedAvailableCell(
        ScheduleGrid grid,
        ScheduleSlot slot,
        int sessionIndex,
        int totalSessions,
        int windowStartDay,
        int windowEndDay)
    {
        var totalDays = windowEndDay - windowStartDay + 1;
        var step = (double)totalDays / totalSessions;
        var preferredDay = windowStartDay + (int)Math.Round(sessionIndex * step);
        preferredDay = Math.Clamp(preferredDay, windowStartDay, windowEndDay);

        foreach (var day in EnumerateDaysOutwardFromPreferred(preferredDay, windowStartDay, windowEndDay))
        {
            if (TryGetDailySubjectDensitySkipReason(grid, slot, day, out var skipReason))
            {
                if (day == preferredDay)
                    logger.Log(Stage, skipReason);
                continue;
            }

            var cell = FindFirstAvailablePeriodOnDay(grid, slot, day);
            if (cell is null)
                continue;

            if (day != preferredDay)
            {
                logger.Log(
                    Stage,
                    $"Session {sessionIndex + 1}/{totalSessions}: preferred Day {preferredDay} unavailable; smeared to closest valid Day {day}, Period {cell.Value.Period}.");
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

    private static (int Day, int Period)? FindFirstAvailablePeriodOnDay(ScheduleGrid grid, ScheduleSlot slot, int day)
    {
        for (var period = MinPair; period <= MaxPair; period++)
        {
            if (CanPlaceAt(grid, slot, day, period))
                return (day, period);
        }

        return null;
    }

    private (int Day, int Period)? FindFirstAvailableCell(
        ScheduleGrid grid,
        ScheduleSlot slot,
        int searchStartDay,
        int searchEndDay)
    {
        for (var day = searchStartDay; day <= searchEndDay; day++)
        {
            if (TryGetDailySubjectDensitySkipReason(grid, slot, day, out var skipReason))
            {
                logger.Log(Stage, skipReason);
                continue;
            }

            var cell = FindFirstAvailablePeriodOnDay(grid, slot, day);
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
                s.AssignedDay == day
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

    private static bool CanPlaceAt(ScheduleGrid grid, ScheduleSlot slot, int day, int period)
    {
        if (!IsWithinAllowedTimeSlots(slot, day, period))
            return false;

        if (HasLockedSlotAt(grid, day, period))
            return false;

        var occupants = grid.Slots
            .Where(s => s.AssignedDay == day && s.AssignedPairNumber == period)
            .ToList();

        foreach (var other in occupants)
        {
            if (other.TeacherId == slot.TeacherId)
                return false;

            if (HasGroupIdOverlap(slot, other))
                return false;
        }

        return true;
    }

    public TeacherWorkloadSnapshot GetTeacherWorkload(string teacherId, ScheduleGrid grid) =>
        new(CountTeacherPlacedHours(grid, teacherId), ResolveTeacherMaxHours(grid, teacherId));

    public Dictionary<string, TeacherWorkloadSnapshot> GetAllTeacherWorkloads(ScheduleGrid grid)
    {
        var teacherIds = TeacherProfiles.Keys
            .Concat(grid.Slots.Select(s => s.TeacherId))
            .Concat(grid.TeacherMonthlyHourLimits.Keys)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase);

        return teacherIds.ToDictionary(
            id => id,
            id => GetTeacherWorkload(id, grid),
            StringComparer.OrdinalIgnoreCase);
    }

    private static int CountTeacherPlacedHours(ScheduleGrid grid, string teacherId) =>
        CountTeacherPlacedSessions(grid, teacherId) * HoursPerSession;

    private static int CountTeacherPlacedSessions(ScheduleGrid grid, string teacherId) =>
        grid.Slots.Count(s =>
            s.TeacherId.Equals(teacherId, StringComparison.OrdinalIgnoreCase)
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
            s.TeacherId.Equals(teacherId, StringComparison.OrdinalIgnoreCase)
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
        var maxHours = ResolveTeacherMaxHours(grid, placedSlot.TeacherId);
        var placedHours = CountTeacherPlacedHours(grid, placedSlot.TeacherId);
        var exceedsHourLimit = maxHours > 0 && placedHours > maxHours;
        if (!exceedsHourLimit && !forceFlag)
            return;

        placedSlot.IsOverTeacherLimit = true;
        if (exceedsHourLimit)
        {
            logger.Log(
                Stage,
                $"Day {day}, Period {period}: Session [{placedSlot.SubjectName}] placed but exceeds teacher's monthly hour limit " +
                $"(Current: {placedHours} hrs / Max: {maxHours} hrs).");
        }
    }

    private static int ResolveTeacherMaxHours(ScheduleGrid grid, string teacherId) =>
        grid.GetTeacherMonthlyHourLimit(teacherId);

    private static bool IsWithinAllowedTimeSlots(ScheduleSlot slot, int day, int period)
    {
        if (slot.AllowedTimeSlots.Count == 0)
            return true;

        var absoluteIndex = (day - 1) * MaxPair + (period - 1);
        return slot.AllowedTimeSlots.Contains(absoluteIndex);
    }

    private static bool HasLockedSlotAt(ScheduleGrid grid, int day, int period) =>
        grid.Slots.Any(s =>
            s.AssignedDay == day
            && s.AssignedPairNumber == period
            && s.Status == SlotStatus.Locked);

    private static ScheduleSlot ResolveOperationalSlot(ScheduleGrid grid, ScheduleSlot manager)
    {
        if (manager.AssignedDay is null || manager.AssignedPairNumber is null)
            return manager;

        var operational = CloneOperationalSlot(manager);
        grid.Slots.Add(operational);
        return operational;
    }

    private static ScheduleSlot CloneOperationalSlot(ScheduleSlot manager) =>
        new()
        {
            GroupIds = [.. manager.GroupIds],
            TeacherId = manager.TeacherId,
            SubjectName = manager.SubjectName,
            ResourceType = manager.ResourceType,
            SemesterTotalHours = manager.SemesterTotalHours,
            TotalHours = manager.TotalHours,
            ProgramStartDate = manager.ProgramStartDate,
            ProgramEndDate = manager.ProgramEndDate,
            GridStartDay = manager.GridStartDay,
            GridEndDay = manager.GridEndDay,
            DeadlineDay = manager.DeadlineDay,
            MaxSubjectMonthlyQuotaHours = manager.MaxSubjectMonthlyQuotaHours,
            PlanningMonth = manager.PlanningMonth,
            IsWorkloadManager = false,
            AllowedTimeSlots = [.. manager.AllowedTimeSlots],
            AssignedDay = null,
            AssignedPairNumber = null,
            Status = SlotStatus.Placed
        };

    private string DescribePlacementBlockers(ScheduleGrid grid, ScheduleSlot slot, int searchStartDay, int searchEndDay)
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
                    .Where(s => s.AssignedDay == day && s.AssignedPairNumber == period)
                    .ToList();

                if (occupants.Any(o => o.TeacherId == slot.TeacherId))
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

        if (teacherBlocked > 0)
            reasons.Add($"Teacher '{slot.TeacherId}' already occupies {teacherBlocked} candidate cell(s) (same period only)");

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
                    $"Conflict: Teacher {slot.TeacherId} or Groups [{groupDetail}] has overlapping sessions at Day {slot.AssignedDay}, Period {slot.AssignedPairNumber}.");
            }
            else
            {
                slot.Status = SlotStatus.Placed;
            }
        }
    }

    private static bool HasConflict(ScheduleGrid grid, ScheduleSlot slot)
    {
        if (slot.AssignedDay is null || slot.AssignedPairNumber is null)
            return false;

        return grid.Slots.Any(other =>
            other.Id != slot.Id
            && other.AssignedDay == slot.AssignedDay
            && other.AssignedPairNumber == slot.AssignedPairNumber
            && (other.TeacherId == slot.TeacherId || HasGroupIdOverlap(slot, other)));
    }

    private static bool HasGroupIdOverlap(ScheduleSlot a, ScheduleSlot b) =>
        a.GroupIds.Exists(id => b.GroupIds.Contains(id));

    private static List<Guid> GetOverlappingGroupIds(ScheduleGrid grid, ScheduleSlot slot)
    {
        if (slot.AssignedDay is null || slot.AssignedPairNumber is null)
            return [];

        return grid.Slots
            .Where(other =>
                other.Id != slot.Id
                && other.AssignedDay == slot.AssignedDay
                && other.AssignedPairNumber == slot.AssignedPairNumber)
            .SelectMany(other => slot.GroupIds.Intersect(other.GroupIds))
            .Distinct()
            .ToList();
    }

    private static bool IsValidGridDay(int day) => day is >= 1 and <= MaxDay;
}
