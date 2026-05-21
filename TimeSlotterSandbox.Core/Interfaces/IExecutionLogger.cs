using TimeslotterSandbox.Core.Models;

namespace TimeslotterSandbox.Core.Interfaces;

public interface IExecutionLogger
{
    void Log(string stage, string message);
    IReadOnlyList<LogEntry> GetLogs();
}
