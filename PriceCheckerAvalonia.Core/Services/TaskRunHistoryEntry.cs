namespace PriceCheckerAvalonia.Core.Services;

public sealed class TaskRunHistoryEntry
{
    public long Id { get; set; }
    public string TaskName { get; set; } = string.Empty;
    public string StartedAt { get; set; } = string.Empty;
    public string? FinishedAt { get; set; }
    public string Status { get; set; } = string.Empty;
    public string Details { get; set; } = string.Empty;
}
