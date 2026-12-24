using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PriceCheckerAvalonia.Views;

namespace PriceCheckerAvalonia.Services;

public sealed class BackgroundTaskScheduler : IDisposable
{
    private static readonly ScheduledTask[] Tasks =
    [
        new("Синхронізація залишків у склад", TimeSpan.FromDays(1)),
        new("Зміни залишків", TimeSpan.FromMinutes(3)),
        new("Завдання товарів", TimeSpan.FromDays(1)),
        new("Типи цінників", TimeSpan.FromDays(1)),
        new("Синхронізація штрихкодів (t_bar)", TimeSpan.FromMinutes(30))
    ];

    private readonly PriceCheckerAvalonia.Core.Services.LocalDatabase _localDb;
    private readonly CancellationTokenSource _cancellation = new();
    private Task? _worker;

    public BackgroundTaskScheduler(PriceCheckerAvalonia.Core.Services.LocalDatabase localDb)
    {
        _localDb = localDb;
    }

    public void Start()
    {
        _worker ??= Task.Run(() => RunAsync(_cancellation.Token));
    }

    public void Dispose()
    {
        _cancellation.Cancel();
        _cancellation.Dispose();
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        var nextRuns = Tasks.ToDictionary(task => task.Name, _ => DateTimeOffset.UtcNow);

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var now = DateTimeOffset.UtcNow;
                var dueTasks = Tasks
                    .Where(task => nextRuns.TryGetValue(task.Name, out var nextRun) && nextRun <= now)
                    .ToArray();

                if (dueTasks.Length == 0)
                {
                    await Task.Delay(nextRuns.Values.Min() - now, cancellationToken);
                    continue;
                }

                foreach (var task in dueTasks)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        await TaskConsoleWindow.RunTaskInBackgroundAsync(_localDb, task.Name);
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[BackgroundTasks] {task.Name} failed: {ex}");
                    }

                    if (task.Interval is { } interval)
                        nextRuns[task.Name] = DateTimeOffset.UtcNow + interval;
                    else
                        nextRuns.Remove(task.Name);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private sealed record ScheduledTask(string Name, TimeSpan? Interval);
}
