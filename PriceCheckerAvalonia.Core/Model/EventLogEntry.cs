namespace PriceCheckerAvalonia.Core.Model;

public sealed class EventLogEntry
{
    public string CreatedAt { get; init; } = string.Empty; // UTC, ISO 8601
    public string Device { get; init; } = string.Empty;
    public string Source { get; init; } = string.Empty;
    public string Event { get; init; } = string.Empty;
    public double? NumericValue { get; init; }
    public string? Value { get; init; }
}
