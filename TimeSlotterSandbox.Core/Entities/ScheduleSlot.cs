using TimeslotterSandbox.Core.Enums;

namespace TimeslotterSandbox.Core.Entities;

public class ScheduleSlot
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? FrameworkManagerId { get; set; }
    public List<Guid> GroupIds { get; set; } = [];
    public string? TeacherId { get; set; }
    public string SubjectName { get; set; } = string.Empty;
    public string ResourceType { get; set; } = string.Empty;
    public int SemesterTotalHours { get; set; }
    public int TotalHours { get; set; }
    public int PlacedPairsCount { get; set; }
    public DateOnly ProgramStartDate { get; set; }
    public DateOnly ProgramEndDate { get; set; }
    public int GridStartDay { get; set; } = 1;
    public int GridEndDay { get; set; } = ScheduleGrid.ActiveWindowDays;
    public int DeadlineDay { get; set; } = ScheduleGrid.ActiveWindowDays;
    public DateOnly? AssignedCalendarDate { get; set; }
    public DateOnly PlanningMonth { get; set; }
    public int? AssignedDay { get; set; }
    public int? AssignedPairNumber { get; set; }
    public List<int> AllowedTimeSlots { get; set; } = [];
    public bool IsOverTeacherLimit { get; set; }
    public int? MaxSubjectMonthlyQuotaHours { get; set; }
    public bool IsOverSubjectQuota { get; set; }
    public bool IsWorkloadManager { get; set; } = true;
    public int TotalPairs => TotalHours / 2;
    public double Priority =>
        AllowedTimeSlots.Count > 0
            ? 1.0 / AllowedTimeSlots.Count
            : double.MaxValue;
    public SlotStatus Status { get; set; } = SlotStatus.Placed;
    public bool IsUnassignedFramework => string.IsNullOrWhiteSpace(TeacherId);
}
