namespace TimeslotterSandbox.Core.Models;

public record WorkloadPreview(
    int ProjectedTotalHours,
    bool IsOverGlobalLimit,
    bool IsOverSubjectQuota);
