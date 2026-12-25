using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading.Tasks;
using Avalonia;
using PriceCheckerAvalonia.Core.Model;

namespace PriceCheckerAvalonia.Services;

// Журнал подій пристрою
public static class EventLog
{
    public const string App = "Програма";
    public const string Customer = "Покупець";
    public const string Assistant = "Асистент";

    public static void Write(string source, string eventName, string? value = null, double? number = null)
    {
        if (Application.Current is not PriceCheckerAvalonia.App { LocalDb: { } db })
            return;

        var entry = new EventLogEntry
        {
            CreatedAt = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            Device = Environment.MachineName,
            Source = source,
            Event = eventName,
            NumericValue = number,
            Value = value
        };

        // У фоні: під час завантаження цін база може бути зайнята
        _ = Task.Run(() =>
        {
            try
            {
                db.AddEvent(entry);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[EventLog] {ex}");
            }
        });
    }
}
