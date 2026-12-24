using Microsoft.UI.Dispatching;
using ToDooo.Models;

namespace ToDooo.Services;

public sealed class ReminderService : IDisposable
{
    private readonly TodoRepository _repository;
    private readonly Notifier _notifier;
    private readonly DispatcherQueue _dispatcher;
    private DispatcherQueueTimer? _timer;
    private DateTime _lastDate = DateTime.Today;

    public ReminderService(TodoRepository repository, Notifier notifier, DispatcherQueue dispatcher)
    {
        _repository = repository;
        _notifier = notifier;
        _dispatcher = dispatcher;
    }

    public Func<IReadOnlyList<TodoItem>>? Source { get; set; }

    /// <summary>跨午夜换日时回调，刷新今天/明天/本周/逾期和日历当天徽章。</summary>
    public Action? DayChanged { get; set; }

    /// <summary>提前多少分钟提醒；0 = 到期时提醒。</summary>
    public int LeadMinutes { get; set; }

    public void Start()
    {
        _timer = _dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(30);
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        Tick();
    }

    public void Dispose()
    {
        _timer?.Stop();
        _timer = null;
    }

    private void Tick()
    {
        if (Source is null)
        {
            return;
        }

        var now = DateTime.Now;
        if (now.Date != _lastDate)
        {
            _lastDate = now.Date;
            DayChanged?.Invoke();
        }

        foreach (var item in Source())
        {
            item.RaiseDerived();
            foreach (var subtask in item.Subtasks)
            {
                subtask.RaiseDerived();
            }

            if (item.IsDone)
            {
                continue;
            }

            if (item.DueAt is { } due && !item.DueNotified &&
                (item.SnoozeUntil is not { } snooze || now >= snooze) &&
                now >= due.AddMinutes(-Math.Max(0, LeadMinutes)))
            {
                item.DueNotified = true;
                _repository.Update(item);

                if ((now - due).TotalHours <= 1)
                {
                    var status = now < due
                        ? $"{Math.Ceiling((due - now).TotalMinutes)} 分钟后到期 · {due:M月d日 HH:mm}"
                        : $"已到期 · {due:M月d日 HH:mm}";
                    _notifier.Show(item.Title, status, item.Id);
                }
            }

            foreach (var subtask in item.Subtasks)
            {
                if (subtask.IsDone || subtask.DueAt is not { } subDue || subtask.DueNotified)
                {
                    continue;
                }

                if (now < subDue.AddMinutes(-Math.Max(0, LeadMinutes)))
                {
                    continue;
                }

                subtask.DueNotified = true;
                if (subtask.Id > 0)
                {
                    _repository.UpdateSubtask(subtask);
                }

                if ((now - subDue).TotalHours <= 1)
                {
                    var status = now < subDue
                        ? $"{Math.Ceiling((subDue - now).TotalMinutes)} 分钟后到期 · {subDue:M月d日 HH:mm}"
                        : $"已到期 · {subDue:M月d日 HH:mm}";
                    _notifier.Show(subtask.Title, $"{item.Title} · {status}", item.Id, subtask.Id);
                }
            }
        }
    }
}
