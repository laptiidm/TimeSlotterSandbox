namespace TimeslotterSandbox.Core.Entities;

public class Teacher
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int MaxMonthlyHours { get; set; } = 80;
}
