using TimeslotterSandbox.Core.Interfaces;
using TimeslotterSandbox.Core.Models;

namespace TimeslotterSandbox.Infrastructure.Services;

public class InMemoryExecutionLogger : IExecutionLogger
{
    private readonly List<LogEntry> _logs = [];
    private readonly object _lock = new();

    public void Log(string stage, string message)
    {
        var entry = new LogEntry
        {
            Timestamp = DateTime.UtcNow,
            Stage = stage,
            Message = message
        };

        lock (_lock)
        {
            _logs.Add(entry);
        }
    }

    public IReadOnlyList<LogEntry> GetLogs()
    {
        lock (_lock)
        {
            return _logs.ToList().AsReadOnly();
        }
    }
}
