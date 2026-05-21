namespace TimeslotterSandbox.Core.Models;

public class LogEntry
{
    public DateTime Timestamp { get; set; }
    public string Stage { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
}
