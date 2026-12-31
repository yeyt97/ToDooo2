using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using ToDooo.Helpers;
using ToDooo.Models;
using ToDooo.Services;

namespace ToDooo.ViewModels;

public enum TodoFilter
{
    All,
    Active,
    Important,
    Done,
}

/// <summary>「已完成」视图里按完成时间筛选。</summary>
public enum DoneRange
{
    All = 0,
    Today = 1,
    Yesterday = 2,
    ThisWeek = 3,
    ThisMonth = 4,
}

public sealed partial class MainViewModel : ObservableObject
{
    // DeskBox-style color markers: red / orange / yellow / green / blue / purple / pink / teal
    public static readonly string[] TagColors =
    {
        "#E34D4D", "#F08A3C", "#F2C94C", "#4CAF6D", "#4D8FE3", "#9B6BE8", "#E66AA2", "#2DB7A3",
    };

    private readonly TodoRepository _repository;
    private readonly List<TodoItem> _all = new();
    private readonly HashSet<string> _collapsedCloudListIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _hiddenCloudListIds = new(StringComparer.Ordinal);
    private readonly Dictionary<TodoItem, IDisposable> _delayedRemovals = new();
    private readonly HashSet<TodoItem> _recentlyCompleted = new();
    private readonly Action<Action> _dispatch;
    private readonly Func<TimeSpan, Action, IDisposable> _scheduleRemoval;
    private string _selectedCloudListId = string.Empty;
    private readonly Dictionary<string, int> _cloudTabPositions = new(StringComparer.Ordinal);
    private static readonly TimeSpan CompletedRemovalDelay = TimeSpan.FromSeconds(3);

    [ObservableProperty]
    private int activeCount;

    [ObservableProperty]
    private int importantCount;

    [ObservableProperty]
    private int doneCount;

    /// <summary>当前选中的智能视图；-1 = 不按智能视图筛。</summary>
    public int SelectedSmartView { get; private set => SetProperty(ref field, value); } = -1;

    /// <summary>「已完成」视图的完成时间范围；只在 Filter = Done 时生效。</summary>
    public int SelectedDoneRange { get; private set => SetProperty(ref field, value); }

    /// <summary>智能视图只在未完成类视图里有意义，「已完成」里一律不应用。</summary>
    public bool IsDoneView => Filter == TodoFilter.Done;

    public MainViewModel(
        TodoRepository repository,
        Action<Action>? dispatch = null,
        Func<TimeSpan, Action, IDisposable>? scheduleRemoval = null)
    {
        _repository = repository;
        _dispatch = dispatch ?? (action => action());
        _scheduleRemoval = scheduleRemoval ?? ScheduleRemoval;
    }

    public ObservableCollection<TodoItem> Items { get; } = new BulkObservableCollection<TodoItem>();

    private readonly BulkObservableCollection<object> _groupedRows = new();
    private bool _showGroupedRows;

    public IEnumerable<object> TodoRows => _showGroupedRows ? _groupedRows : Items;

    public ObservableCollection<CloudListTab> CloudTabs { get; } = new();

    public IReadOnlyList<CloudListTabInfo> CloudLists { get; private set; } = [];

    public IReadOnlyList<string> KnownAppleTags => _repository.GetAppleTags();

    [ObservableProperty]
    private bool tabbedListMode;

    [ObservableProperty]
    private bool tabComposerActive;

    public bool GroupItemsByList { get; set; }

    public string SelectedCloudListId => _selectedCloudListId;

    public bool IsAllListsSelected { get; private set => SetProperty(ref field, value); }

    public CloudListTab? SelectedCloudTab => CloudTabs.FirstOrDefault(tab => tab.Id == _selectedCloudListId);

    public string? SelectedCloudListColor => SelectedCloudTab?.Color;

    public IReadOnlyList<string> CollapsedCloudListIds =>
        _collapsedCloudListIds.OrderBy(id => id, StringComparer.Ordinal).ToArray();

    public IReadOnlyList<string> HiddenCloudListIds =>
        _hiddenCloudListIds.OrderBy(id => id, StringComparer.Ordinal).ToArray();

    public void RestoreCollapsedCloudLists(IEnumerable<string>? listIds)
    {
        _collapsedCloudListIds.Clear();
        if (listIds is not null)
        {
            foreach (var listId in listIds)
            {
                if (!string.IsNullOrEmpty(listId))
                {
                    _collapsedCloudListIds.Add(listId);
                }
            }
        }

        ApplyFilter(incremental: true);
    }

    public bool ToggleCloudListCollapsed(string listId)
    {
        if (!GroupItemsByList || string.IsNullOrEmpty(listId))
        {
            return false;
        }

        var collapsed = _collapsedCloudListIds.Add(listId);
        if (!collapsed)
        {
            _collapsedCloudListIds.Remove(listId);
        }

        ApplyFilter(incremental: true);
        return collapsed;
    }

    public void SetTabbedListMode(bool tabbed)
    {
        if (TabbedListMode == tabbed)
        {
            return;
        }

        TabbedListMode = tabbed;
        ApplyFilter();
    }

    public void ReplaceCloudTabs(IReadOnlyList<CloudListTabInfo> lists, IReadOnlyList<string>? savedOrder)
    {
        if (!CloudLists.SequenceEqual(lists))
        {
            CloudLists = Array.AsReadOnly(lists.ToArray());
            OnPropertyChanged(nameof(CloudLists));
        }

        var order = new Dictionary<string, int>(StringComparer.Ordinal);
        if (savedOrder is not null)
        {
            foreach (var id in savedOrder)
            {
                if (!string.IsNullOrEmpty(id))
                {
                    order.TryAdd(id, order.Count);
                }
            }
        }

        var ordered = CloudLists
            .Where(info => !_hiddenCloudListIds.Contains(info.Id))
            .Select((info, index) => (Info: info, Index: index))
            .OrderBy(entry => order.TryGetValue(entry.Info.Id, out var position) ? position : int.MaxValue)
            .ThenBy(entry => entry.Index)
            .Select(entry => entry.Info)
            .ToList();
        var selected = string.Empty;
        if (!IsAllListsSelected)
        {
            selected = ordered.Any(info => info.Id == _selectedCloudListId)
                ? _selectedCloudListId
                : ordered.FirstOrDefault()?.Id ?? string.Empty;
        }

        var rebuild = CloudTabs.Count != ordered.Count;
        if (!rebuild)
        {
            for (var index = 0; index < ordered.Count; index++)
            {
                var current = CloudTabs[index];
                var info = ordered[index];
                if (current.Id != info.Id ||
                    current.Title != info.Title ||
                    current.Color != info.Color ||
                    current.Rank != info.Rank)
                {
                    rebuild = true;
                    break;
                }
            }
        }

        if (rebuild)
        {
            CloudTabs.Clear();
            foreach (var info in ordered)
            {
                CloudTabs.Add(new CloudListTab
                {
                    Id = info.Id,
                    Title = info.Title,
                    Color = info.Color,
                    Rank = info.Rank,
                    IsSelected = info.Id == selected,
                });
            }
        }
        else
        {
            foreach (var tab in CloudTabs)
            {
                tab.IsSelected = tab.Id == selected;
            }
        }

        var selectionChanged = _selectedCloudListId != selected;
        if (selectionChanged)
        {
            _selectedCloudListId = selected;
            OnPropertyChanged(nameof(SelectedCloudListId));
        }

        OnPropertyChanged(nameof(SelectedCloudListColor));

        if (rebuild)
        {
            UpdateCloudTabPositions();
        }

        if (TabbedListMode && (selectionChanged || (IsAllListsSelected && rebuild)))
        {
            ApplyFilter();
        }
        else if (rebuild)
        {
            RefreshCounts();
        }
    }

    public void SelectCloudList(string listId)
    {
        if (listId.Length == 0 || _selectedCloudListId == listId || !CloudTabs.Any(tab => tab.Id == listId))
        {
            return;
        }

        SetCloudListSelection(listId, allLists: false);
    }

    public void SelectAllCloudLists()
    {
        if (!IsAllListsSelected)
        {
            SetCloudListSelection(string.Empty, allLists: true);
        }
    }

    private void SetCloudListSelection(string listId, bool allLists)
    {
        _selectedCloudListId = listId;
        IsAllListsSelected = allLists;
        OnPropertyChanged(nameof(SelectedCloudListId));
        OnPropertyChanged(nameof(SelectedCloudListColor));
        foreach (var tab in CloudTabs)
        {
            tab.IsSelected = tab.Id == listId;
        }

        ApplyFilter();
    }

    public bool MoveCloudTab(string draggedId, string targetId, bool after)
    {
        if (draggedId == targetId || draggedId.Length == 0 || targetId.Length == 0)
        {
            return false;
        }

        var dragged = CloudTabs.FirstOrDefault(tab => tab.Id == draggedId);
        var target = CloudTabs.FirstOrDefault(tab => tab.Id == targetId);
        if (dragged is null || target is null)
        {
            return false;
        }

        CloudTabs.Remove(dragged);
        var targetIndex = CloudTabs.IndexOf(target);
        CloudTabs.Insert(targetIndex + (after ? 1 : 0), dragged);
        UpdateCloudTabPositions();
        if (IsAllListsSelected)
        {
            ApplyFilter(incremental: true);
        }
        return true;
    }

    private void UpdateCloudTabPositions()
    {
        _cloudTabPositions.Clear();
        for (var index = 0; index < CloudTabs.Count; index++)
        {
            _cloudTabPositions[CloudTabs[index].Id] = index;
        }
    }

    public void RestoreHiddenCloudLists(IEnumerable<string>? listIds)
    {
        var next = new HashSet<string>(StringComparer.Ordinal);
        if (listIds is not null)
        {
            foreach (var listId in listIds)
            {
                if (!string.IsNullOrEmpty(listId))
                {
                    next.Add(listId);
                }
            }
        }

        if (_hiddenCloudListIds.SetEquals(next))
        {
            return;
        }

        _hiddenCloudListIds.Clear();
        _hiddenCloudListIds.UnionWith(next);
        ApplyFilter(incremental: true);
    }

    public bool SetCloudListVisible(string listId, bool visible)
    {
        if (string.IsNullOrEmpty(listId))
        {
            return false;
        }

        var changed = visible
            ? _hiddenCloudListIds.Remove(listId)
            : _hiddenCloudListIds.Add(listId);
        if (changed)
        {
            ApplyFilter(incremental: true);
        }

        return changed;
    }

    /// <summary>可替换的当前时间来源：单元测试注入固定时钟，生产默认真实时间。</summary>
    public Func<DateTime> Clock { get; set; } = () => DateTime.Now;

    public IReadOnlyList<TodoItem> AllItems => _all;

    public TodoFilter Filter
    {
        get => _filter;
        private set
        {
            if (_filter == value)
            {
                return;
            }

            _filter = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsDoneView));
        }
    }

    private TodoFilter _filter = TodoFilter.All;

    private bool _hideCompleted;

    public void SetHideCompleted(bool hide)
    {
        _hideCompleted = hide;
        ApplyFilter();
    }

    public int SelectedTag { get; private set; } = -1;

    private string _searchQuery = string.Empty;

    public string SearchQuery => _searchQuery;

    public bool IsEmpty => Items.Count == 0;

    public bool ShowEmptyState => IsEmpty && (!_showGroupedRows || _groupedRows.Count == 0);

    public enum EmptyReason
    {
        NoTodos,
        Search,
        Filter,
        NoLists,
    }

    public EmptyReason EmptyState
    {
        get
        {
            if (TabbedListMode && CloudTabs.Count == 0) return EmptyReason.NoLists;
            if (_searchQuery.Length > 0) return EmptyReason.Search;
            if (SelectedTag != -1 || Filter != TodoFilter.All || SelectedSmartView != -1 || SelectedDoneRange != 0)
            {
                return EmptyReason.Filter;
            }

            return EmptyReason.NoTodos;
        }
    }

    public string EmptyTitle => EmptyState switch
    {
        EmptyReason.NoLists => "暂无可用列表",
        EmptyReason.Search => "没有找到匹配的待办",
        EmptyReason.Filter => "没有符合条件的待办",
        _ => "暂无待办",
    };

    public string EmptyActionText => EmptyState switch
    {
        EmptyReason.NoLists => "管理提醒列表",
        EmptyReason.Search => "清空搜索",
        EmptyReason.Filter => "清除筛选",
        _ => "新建待办",
    };

    public bool ShowFloatingAdd => EmptyState != EmptyReason.NoLists && !(IsEmpty && EmptyState == EmptyReason.Search);

    public bool ShowEmptyAction => EmptyState switch
    {
        EmptyReason.Search => false,
        EmptyReason.NoTodos => !TabbedListMode || IsAllListsSelected,
        _ => true,
    };

    /// <summary>清掉所有筛选条件，回到「全部」。</summary>
    public void ClearFilters()
    {
        SelectedTag = -1;
        SelectedSmartView = -1;
        SelectedDoneRange = 0;
        Filter = TodoFilter.All;
        ApplyFilter();
    }
    public bool HasCompleted => Items.Any(item => item.IsDone);

    public bool HasOverdue => Items.Any(item =>
        !item.IsDone &&
        (item.IsOverdue || item.Subtasks.Any(subtask => subtask.IsOverdue)));

    public int AllCount => _all.Count;

    public bool HasVisibleSubtasks => Items.Any(item => item.HasSubtasks);

    public bool AreAllVisibleSubtasksExpanded =>
        HasVisibleSubtasks && Items.Where(item => item.HasSubtasks).All(item => item.SubtasksExpanded);

    public string SubtasksToggleText => AreAllVisibleSubtasksExpanded ? "收起子任务" : "展开子任务";

    public event EventHandler? DataChanged;

    private void NotifyDataChanged() => DataChanged?.Invoke(this, EventArgs.Empty);

    public void RefreshForDayChange()
    {
        ApplyFilter();
        NotifyDataChanged();
    }

    /// <summary>让列表整体重建一次，用于卡片外部样式或显示设置变化后重新求值绑定。</summary>
    public void RefreshCardVisuals()
    {
        ApplyFilter();
    }

    public void NotifySubtaskExpansionChanged()
    {
        OnPropertyChanged(nameof(HasVisibleSubtasks));
        OnPropertyChanged(nameof(AreAllVisibleSubtasksExpanded));
        OnPropertyChanged(nameof(SubtasksToggleText));
    }

    public void Load()
    {
        CancelAllDelayedRemovals();
        _all.Clear();
        _all.AddRange(_repository.GetAll());
        ApplyFilter();
    }

    /// <summary>
    /// 云端或后台同步后的刷新：按 Id 复用现有条目，只更新变化的字段和顺序。
    /// 不调用 Reset，避免列表整片拆掉重建产生闪烁。
    /// </summary>
    public void ReloadInPlace()
    {
        var existing = _all.ToDictionary(item => item.Id);
        var refreshed = _repository.GetAll();
        var merged = new List<TodoItem>(refreshed.Count);
        foreach (var item in refreshed)
        {
            if (existing.Remove(item.Id, out var current))
            {
                current.SyncFrom(item);
                merged.Add(current);
            }
            else
            {
                merged.Add(item);
            }
        }

        _all.Clear();
        _all.AddRange(merged);
        ApplyFilter(incremental: true);
        NotifyDataChanged();
    }

    public void Add(string title)
    {
        title = title.Trim();
        if (title.Length == 0)
        {
            return;
        }

        AddItem(new TodoItem { Title = title });
    }

    public void ToggleSmartView(SmartView view)
    {
        // 再点一次同一视图即取消。
        SelectedSmartView = SelectedSmartView == (int)view ? -1 : (int)view;
        ApplyFilter();
    }

    public void ClearSmartView()
    {
        if (SelectedSmartView >= 0)
        {
            SelectedSmartView = -1;
            ApplyFilter();
        }
    }

    public void Snooze(TodoItem item, int minutes)
    {
        item.SnoozeUntil = DateTime.Now.AddMinutes(minutes);
        item.DueNotified = false;
        _repository.Update(item);
    }

    public void AddItem(TodoItem item) => AddItem(item, revealInList: true);

    /// <summary>
    /// 按幂等键找回已经存在的那条。命令行/agent 重试时先查这里，查到就直接回原来那条，
    /// 不再插一遍。内存里就是全量列表（启动时整表加载），不必再查库。
    /// </summary>
    public TodoItem? FindByDedupeKey(string key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return null;
        }

        return _all.FirstOrDefault(item => string.Equals(item.DedupeKey, key, StringComparison.Ordinal));
    }

    /// <summary>
    /// 新建待办。<paramref name="revealInList"/> 为 false 时不把视图切回「全部」——
    /// 命令行/集成调用不该打断用户正在看的筛选，新条目只在它符合当前条件时才出现在列表里。
    /// </summary>
    public void AddItem(TodoItem item, bool revealInList)
    {
        if (!QueueAddItem(item))
        {
            return;
        }

        CommitQueuedItem(item, revealInList);
    }

    public bool QueueAddItem(TodoItem item)
    {
        item.Title = item.Title.Trim();
        if (item.Title.Length == 0)
        {
            return false;
        }

        item.SortOrder = NextTopOrder();
        item.CreatedAt = DateTime.Now;
        _repository.Add(item);
        return true;
    }

    /// <summary>把已经写入仓库、但尚未显示的条目加入视图模型。</summary>
    public void CommitQueuedItem(TodoItem item, bool revealInList = true)
    {
        var existing = item.Id != 0
            ? _all.FirstOrDefault(candidate => candidate.Id == item.Id)
            : null;
        if (existing is null)
        {
            _all.Add(item);
        }
        else
        {
            existing.SyncFrom(item);
            item = existing;
        }

        if (revealInList && (Filter != TodoFilter.All || SelectedTag != -1 || SelectedSmartView != -1 || SelectedDoneRange != 0))
        {
            ClearFilters();
            NotifyDataChanged();
            return;
        }

        // 已经显示全部：把新条目按排序位置插进去就好。
        // 不要走 Clear + 重新填充——那会让 ListView 拆掉所有容器重建，列表闪一下、滚动位置也归零。
        SyncChangedItem(item);
    }

    public void SetDone(TodoItem item, bool done)
    {
        if (item.IsDone == done)
        {
            return;
        }

        var wasVisible = Items.Contains(item);
        CancelDelayedRemoval(item);
        item.IsDone = done;
        item.CompletedAt = done ? DateTime.Now : null;
        item.SnoozeUntil = null;
        _repository.Update(item);

        // 整条完成/取消完成时，子任务跟着同步，避免出现「父任务完成了子项还空着」。
        foreach (var subtask in item.Subtasks)
        {
            if (!_repository.CascadesCompletionToSubtasks || subtask.IsDone == done)
            {
                continue;
            }

            subtask.IsDone = done;
            if (subtask.Id > 0)
            {
                _repository.UpdateSubtask(subtask);
            }
        }

        item.RaiseSubtasksChanged();

        if (_repository.SupportsLocalRecurrence && done && item.Recurrence != TodoRecurrence.None)
        {
            var next = item.CreateNextOccurrence(AdvanceDue(item));
            _repository.Add(next);
            _all.Add(next);
            SyncVisible(next);
        }

        // 勾选后即将从当前视图消失时，先保留 3 秒，避免卡片突然闪没；
        // 这期间再次取消勾选会取消移除，卡片保持在原位。
        if (done && wasVisible && !Matches(item))
        {
            KeepCompletedVisibleBriefly(item);
            RefreshCounts();
            NotifyDataChanged();
            return;
        }

        // 位置没变时保持原卡片不动；确需换位置时用 Move，避免 Remove + Insert 销毁重建导致闪烁。
        var existingIndex = Items.IndexOf(item);
        if (existingIndex >= 0 && Matches(item))
        {
            MoveVisibleItem(item, existingIndex);
        }
        else
        {
            SyncVisible(item);
        }

        RefreshCounts();
        NotifyDataChanged();
    }

    /// <summary>主窗口双击标题就地改名；空内容视为放弃修改。</summary>
    public void Rename(TodoItem item, string title)
    {
        title = title.Trim();
        if (title.Length == 0 || title == item.Title)
        {
            return;
        }

        item.Title = title;
        _repository.Update(item);
        SyncChangedItem(item);
    }

    public void SetTag(TodoItem item, int tagIndex)
    {
        if (item.TagIndex == tagIndex)
        {
            return;
        }

        item.TagIndex = tagIndex;
        _repository.Update(item);
        SyncChangedItem(item);
    }

    public void ToggleImportant(TodoItem item)
    {
        item.IsImportant = !item.IsImportant;
        _repository.Update(item);

        // 只有「重要」视图里取消标记才会让条目离开列表，交给 SyncVisible 单独摘掉那一行，
        // 其余情况列表不动，避免重建把悬停状态一起冲掉。
        SyncChangedItem(item);
    }

    public TodoItem Delete(TodoItem item)
    {
        CancelDelayedRemoval(item);
        _repository.Delete(item.Id);
        _all.Remove(item);
        Items.Remove(item);
        RefreshCounts();
        NotifyDataChanged();
        return item;
    }

    /// <summary>清空已完成并返回被删的条目，供界面做「撤销」。</summary>
    public List<TodoItem> ClearCompleted(IReadOnlySet<long>? confirmedIds = null)
    {
        var removed = Items.Where(item => item.IsDone && (confirmedIds is null || confirmedIds.Contains(item.Id))).ToList();
        if (removed.Count == 0)
        {
            return removed;
        }

        var ids = removed.Select(item => item.Id).ToHashSet();
        _repository.DeleteCompleted(ids);
        foreach (var item in removed)
        {
            CancelDelayedRemoval(item);
        }
        _all.RemoveAll(item => ids.Contains(item.Id));
        ApplyFilter(incremental: true);
        NotifyDataChanged();
        return removed;
    }

    /// <summary>撤销删除：重新落库（分配新 Id），排序位置和其余字段原样保留。</summary>
    public void Restore(IEnumerable<TodoItem> items)
    {
        foreach (var item in items)
        {
            item.Id = 0;
            item.IsSelected = false;
            _repository.Add(item);
            _all.Add(item);
        }

        ApplyFilter();
        NotifyDataChanged();
    }

    public void ApplyEdit(
        TodoItem item,
        string title,
        DateTime? dueAt,
        TodoRecurrence recurrence,
        bool important,
        int tagIndex,
        string note = "",
        IReadOnlyList<string>? appleTags = null)
    {
        title = title.Trim();
        if (title.Length == 0)
        {
            title = item.Title;
        }

        if (item.DueAt != dueAt)
        {
            item.DueNotified = false;
            item.SnoozeUntil = null;
        }

        item.Title = title;
        item.Note = (note ?? string.Empty).Trim();
        item.DueAt = dueAt;
        item.Recurrence = recurrence;
        item.IsImportant = important;
        item.TagIndex = tagIndex;
        if (appleTags is not null)
        {
            item.SetAppleTags(appleTags);
        }
        _repository.Update(item);

        // 编辑只可能让这一条变显或变隐（标签/重要变化），按需增删一行，不重建列表。
        SyncChangedItem(item);
    }

    /// <summary>主窗口子任务就地改名；空内容视为放弃修改。</summary>
    public void RenameSubtask(TodoItem item, SubtaskItem subtask, string title)
    {
        title = title.Trim();
        if (title.Length == 0 || title == subtask.Title)
        {
            return;
        }

        subtask.Title = title;
        if (subtask.Id > 0)
        {
            _repository.UpdateSubtask(subtask);
        }

        // 搜索会匹配子任务标题，改完要重新判断这条主任务是否还该留在当前视图里。
        SyncChangedItem(item);
    }

    public void AddSubtask(TodoItem item, string title, IReadOnlyList<string>? appleTags = null)
    {
        title = title.Trim();
        if (title.Length == 0)
        {
            return;
        }

        DateTime? dueAt = null;
        if (ToDooo.Helpers.NaturalDateParser.TryParse(title, DateTime.Now, out var parsedDue, out var cleaned))
        {
            title = cleaned;
            dueAt = parsedDue;
        }

        var subtask = new SubtaskItem
        {
            Title = title,
            DueAt = dueAt,
            SortOrder = item.Subtasks.Count,
        };
        if (appleTags is { Count: > 0 })
        {
            subtask.SetAppleTags(appleTags);
        }

        if (item.Id > 0)
        {
            _repository.AddSubtask(item.Id, subtask);
        }

        item.Subtasks.Add(subtask);
        item.RaiseSubtasksChanged();
        SyncChangedItem(item);
    }

    public void SetSubtaskDone(TodoItem item, SubtaskItem subtask, bool done)
    {
        if (subtask.IsDone == done)
        {
            return;
        }

        subtask.IsDone = done;
        if (subtask.Id > 0)
        {
            _repository.UpdateSubtask(subtask);
        }

        item.RaiseSubtasksChanged();
        SyncChangedItem(item);
    }

    public void UpdateSubtask(
        TodoItem item,
        SubtaskItem subtask,
        string title,
        string note,
        DateTime? dueAt,
        bool isDone,
        IReadOnlyList<string>? appleTags = null)
    {
        title = title.Trim();
        if (title.Length > 0)
        {
            subtask.Title = title;
        }

        subtask.Note = (note ?? string.Empty).Trim();
        if (subtask.DueAt != dueAt)
        {
            subtask.DueNotified = false;
        }

        subtask.DueAt = dueAt;
        subtask.IsDone = isDone;
        if (appleTags is not null)
        {
            subtask.SetAppleTags(appleTags);
        }
        if (subtask.Id > 0)
        {
            _repository.UpdateSubtask(subtask);
        }

        item.RaiseSubtasksChanged();
        SyncChangedItem(item);
    }

    /// <summary>给子任务设置或清除截止时间。</summary>
    public void SetSubtaskDue(TodoItem item, SubtaskItem subtask, DateTime? dueAt)
    {
        if (subtask.DueAt != dueAt)
        {
            subtask.DueNotified = false;
        }

        subtask.DueAt = dueAt;
        if (subtask.Id > 0)
        {
            _repository.UpdateSubtask(subtask);
        }

        item.RaiseSubtasksChanged();
        SyncChangedItem(item);
    }

    public void DeleteSubtask(TodoItem item, SubtaskItem subtask)
    {
        if (subtask.Id > 0)
        {
            _repository.DeleteSubtask(subtask.Id);
        }

        item.Subtasks.Remove(subtask);
        if (item.Subtasks.Count == 0)
        {
            item.SubtasksExpanded = false;
            item.SubtaskAddActive = false;
        }

        item.RaiseSubtasksChanged();
        // 搜索命中子任务时，删掉这一条可能让整条待办不再匹配。
        SyncChangedItem(item);
    }

    /// <summary>改到另一天：保留原来的时分，清掉提醒/推迟状态，按需重新过滤。</summary>
    public void Reschedule(TodoItem item, DateTime date)
    {
        if (item.DueAt is not { } due)
        {
            return;
        }

        var next = date.Date + due.TimeOfDay;
        if (next == due)
        {
            return;
        }

        item.DueAt = next;
        item.DueNotified = false;
        item.SnoozeUntil = null;
        _repository.Update(item);
        SyncChangedItem(item);
    }

    /// <summary>给无截止日期的待办指定具体日期和时间。</summary>
    public void ScheduleAt(TodoItem item, DateTime dueAt)
    {
        item.DueAt = dueAt;
        item.DueNotified = false;
        item.SnoozeUntil = null;
        _repository.Update(item);
        SyncChangedItem(item);
    }

    /// <summary>把待办移回无截止日期。</summary>
    public void ClearDue(TodoItem item)
    {
        item.DueAt = null;
        item.DueNotified = false;
        item.SnoozeUntil = null;
        _repository.Update(item);
        SyncChangedItem(item);
    }

    public sealed record OverdueSnapshot(TodoItem Item, SubtaskItem? Subtask, DateTime? OldDueAt);

    public int RescheduleOverdueToToday(DateTime? nowOverride = null) =>
        RescheduleOverdueToToday(out _, nowOverride);

    public int RescheduleOverdueToToday(out List<OverdueSnapshot> snapshot, DateTime? nowOverride = null)
    {
        snapshot = new List<OverdueSnapshot>();
        var now = nowOverride ?? DateTime.Now;
        var today = now.Date;
        var remainder = now.AddHours(1).Minute % 5;
        var rounded = now.AddHours(1);
        if (remainder != 0)
        {
            rounded = rounded.AddMinutes(5 - remainder);
        }

        var fallbackToday = rounded.Date > today
            ? today.AddHours(23).AddMinutes(55)
            : new DateTime(today.Year, today.Month, today.Day, rounded.Hour, rounded.Minute, 0);

        DateTime NextDueFor(DateTime oldDue)
        {
            var sameTimeToday = today + oldDue.TimeOfDay;
            return sameTimeToday > now ? sameTimeToday : fallbackToday;
        }

        var count = 0;
        foreach (var item in Items)
        {
            if (item.IsDone)
            {
                continue;
            }

            if (item.DueAt is { } due && due < now)
            {
                snapshot.Add(new OverdueSnapshot(item, null, due));
                item.DueAt = NextDueFor(due);
                item.DueNotified = false;
                item.SnoozeUntil = null;
                _repository.Update(item);
                count++;
            }

            foreach (var subtask in item.Subtasks)
            {
                if (!subtask.IsDone && subtask.DueAt is { } subDue && subDue < now)
                {
                    snapshot.Add(new OverdueSnapshot(item, subtask, subDue));
                    subtask.DueAt = NextDueFor(subDue);
                    subtask.DueNotified = false;
                    if (subtask.Id > 0)
                    {
                        _repository.UpdateSubtask(subtask);
                    }

                    count++;
                }
            }
        }

        if (count > 0)
        {
            ApplyFilter();
            NotifyDataChanged();
        }

        return count;
    }

    public void RestoreDueDates(IReadOnlyList<OverdueSnapshot> snapshot)
    {
        if (snapshot.Count == 0)
        {
            return;
        }

        foreach (var entry in snapshot)
        {
            if (entry.Subtask is { } subtask)
            {
                subtask.DueAt = entry.OldDueAt;
                subtask.DueNotified = false;
                if (subtask.Id > 0)
                {
                    _repository.UpdateSubtask(subtask);
                }

                entry.Item.RaiseSubtasksChanged();
            }
            else
            {
                entry.Item.DueAt = entry.OldDueAt;
                entry.Item.DueNotified = false;
                _repository.Update(entry.Item);
            }
        }

        ApplyFilter();
        NotifyDataChanged();
    }

    public void MoveSubtaskTo(TodoItem item, SubtaskItem subtask, int index)
    {
        var from = item.Subtasks.IndexOf(subtask);
        if (from < 0)
        {
            return;
        }

        index = Math.Clamp(index, 0, item.Subtasks.Count - 1);
        if (from == index)
        {
            return;
        }

        item.Subtasks.Move(from, index);
        PersistSubtaskOrders(item);
        // 折叠已完成项时，绑定的是 LINQ 投影，收不到 Subtasks 的 Move 通知。
        if (item.IsCompletedSubtasksFolded)
        {
            item.OnVisibleSubtaskOrderChanged();
        }
    }

    private void PersistSubtaskOrders(TodoItem item)
    {
        for (var i = 0; i < item.Subtasks.Count; i++)
        {
            var current = item.Subtasks[i];
            if (Math.Abs(current.SortOrder - i) < 0.001)
            {
                continue;
            }

            current.SortOrder = i;
            if (current.Id > 0)
            {
                _repository.UpdateSubtask(current);
            }
        }
    }

    /// <summary>编辑保存时按草稿对齐子任务：已有的更新、新的补插、草稿里没有的删掉。</summary>
    public void ApplySubtasks(TodoItem item, IReadOnlyList<SubtaskDraft> drafts)
    {
        var existing = item.Subtasks.ToDictionary(subtask => subtask.Id);
        var ordered = new List<SubtaskItem>(drafts.Count);
        var index = 0;

        foreach (var draft in drafts)
        {
            var title = draft.Title.Trim();
            if (title.Length == 0)
            {
                continue;
            }

            if (draft.Id > 0 && existing.Remove(draft.Id, out var subtask))
            {
                if (subtask.DueAt != draft.DueAt)
                {
                    subtask.DueNotified = false;
                }

                subtask.Title = title;
                subtask.Note = (draft.Note ?? string.Empty).Trim();
                subtask.IsDone = draft.Done;
                subtask.DueAt = draft.DueAt;
                subtask.SetAppleTags(draft.AppleTags);
                subtask.SortOrder = index++;
                _repository.UpdateSubtask(subtask);
                ordered.Add(subtask);
                continue;
            }

            var created = new SubtaskItem
            {
                Title = title,
                Note = (draft.Note ?? string.Empty).Trim(),
                IsDone = draft.Done,
                DueAt = draft.DueAt,
                SortOrder = index++,
            };
            created.SetAppleTags(draft.AppleTags);
            _repository.AddSubtask(item.Id, created);
            ordered.Add(created);
        }

        foreach (var removed in existing.Values)
        {
            _repository.DeleteSubtask(removed.Id);
        }

        item.Subtasks.Clear();
        foreach (var subtask in ordered)
        {
            item.Subtasks.Add(subtask);
        }

        if (item.Subtasks.Count == 0)
        {
            item.SubtasksExpanded = false;
            item.SubtaskAddActive = false;
        }

        item.RaiseSubtasksChanged();
        SyncChangedItem(item);
    }

    public void SetSearch(string? query)
    {
        var next = (query ?? string.Empty).Trim();
        if (next == _searchQuery)
        {
            return;
        }

        _searchQuery = next;
        OnPropertyChanged(nameof(SearchQuery));
        ApplyFilter();
    }

    public void SetFilter(TodoFilter filter)
    {
        Filter = Filter == filter && filter != TodoFilter.All ? TodoFilter.All : filter;

        // 离开「已完成」时清掉时间范围，回来是全新的列表；进「已完成」也不沿用智能视图。
        if (Filter != TodoFilter.Done)
        {
            SelectedDoneRange = 0;
        }
        else if (SelectedSmartView != -1)
        {
            SelectedSmartView = -1;
        }

        ApplyFilter();
    }

    public void SetDoneRange(DoneRange range)
    {
        // 再点一次当前范围即取消，回到「全部」。
        var next = SelectedDoneRange == (int)range ? 0 : (int)range;
        if (next != SelectedDoneRange)
        {
            SelectedDoneRange = next;
            ApplyFilter();
        }
    }

    /// <summary>点颜色只选中，不再点掉；取消筛选走末尾的“清除颜色”按钮（传 -1）。</summary>
    public void SelectTag(int index)
    {
        SelectedTag = index;
        ApplyFilter();
    }

    public void PersistReorder(IReadOnlyList<TodoItem> ordered)
    {
        ApplyVisibleOrder(ordered);

        // 一次拖动只写一次库（单事务批量更新），条目多的时候也不会卡。
        _repository.UpdateOrders(_all);
        FinishReorder();
    }

    public async Task PersistReorderAsync(IReadOnlyList<TodoItem> ordered)
    {
        ApplyVisibleOrder(ordered);
        await _repository.UpdateOrdersAsync(_all);
        FinishReorder();
    }

    private void ApplyVisibleOrder(IReadOnlyList<TodoItem> ordered)
    {
        var visible = new HashSet<TodoItem>(ordered);
        var slots = new List<int>(ordered.Count);
        for (var i = 0; i < _all.Count; i++)
        {
            if (visible.Contains(_all[i]))
            {
                slots.Add(i);
            }
        }

        for (var i = 0; i < ordered.Count && i < slots.Count; i++)
        {
            _all[slots[i]] = ordered[i];
        }

        for (var i = 0; i < _all.Count; i++)
        {
            _all[i].SortOrder = i;
        }
    }

    private void FinishReorder()
    {
        if (GroupItemsByList)
        {
            ApplyFilter(incremental: true);
        }
    }

    /// <summary>
    /// 把任务真正迁移到目标列表，并放入目标卡片前/后。先迁移远端归属，成功后才改界面，
    /// 云端失败时任务仍留在原列表，不会出现“界面换了、同步后弹回去”。
    /// </summary>
    public bool MoveItemToList(TodoItem item, TodoItem target, bool after)
    {
        if (!CanMoveItemToList(item, target))
        {
            return false;
        }

        if (!_repository.MoveToList(item, target.CloudListId))
        {
            return false;
        }

        if (!TryBuildMovedOrder(item, target, after, out var ordered))
        {
            return false;
        }

        PersistReorder(ordered);
        return true;
    }

    public async Task<bool> MoveItemToListAsync(TodoItem item, TodoItem target, bool after)
    {
        if (!CanMoveItemToList(item, target))
        {
            return false;
        }

        if (!await _repository.MoveToListAsync(item, target.CloudListId))
        {
            return false;
        }

        if (!TryBuildMovedOrder(item, target, after, out var ordered))
        {
            return false;
        }

        await PersistReorderAsync(ordered);
        return true;
    }

    public async Task<bool> MoveItemToCloudListAsync(
        TodoItem item,
        string listId,
        string listTitle,
        string? listColor,
        int listRank)
    {
        if (listId.Length == 0 || item.CloudListId == listId || !_all.Contains(item))
        {
            return false;
        }

        if (!await _repository.MoveToListAsync(item, listId))
        {
            return false;
        }

        item.CloudListId = listId;
        item.CloudListTitle = listTitle;
        item.CloudListColor = listColor;
        item.CloudListRank = listRank;
        item.RefreshCloudListAppearance();
        var maxOrder = _all
            .Where(candidate => candidate.CloudListId == listId && !ReferenceEquals(candidate, item))
            .Select(candidate => candidate.SortOrder)
            .DefaultIfEmpty(-1)
            .Max();
        item.SortOrder = maxOrder >= double.MaxValue - 1 ? double.MaxValue : maxOrder + 1;
        _collapsedCloudListIds.Remove(listId);
        ApplyFilter(incremental: true);
        await _repository.UpdateOrdersAsync(_all);
        NotifyDataChanged();
        return true;
    }

    private bool CanMoveItemToList(TodoItem item, TodoItem target) =>
        !ReferenceEquals(item, target) && item.CloudListId.Length > 0 && target.CloudListId.Length > 0 &&
        item.CloudListId != target.CloudListId && Items.Contains(item) && Items.Contains(target);

    private bool TryBuildMovedOrder(TodoItem item, TodoItem target, bool after, out List<TodoItem> ordered)
    {
        item.CloudListId = target.CloudListId;
        item.CloudListTitle = target.CloudListTitle;
        item.CloudListColor = ResolveListColor(target.CloudListId, target.CloudListColor, item);
        item.CloudListRank = target.CloudListRank;
        item.RefreshCloudListAppearance();
        _collapsedCloudListIds.Remove(target.CloudListId);

        ordered = Items.ToList();
        ordered.Remove(item);
        var targetIndex = ordered.IndexOf(target);
        if (targetIndex < 0)
        {
            ordered = new List<TodoItem>();
            return false;
        }

        ordered.Insert(after ? targetIndex + 1 : targetIndex, item);
        return true;
    }

    private string? ResolveListColor(string listId, string? preferred, TodoItem moved)
    {
        if (!string.IsNullOrWhiteSpace(preferred))
        {
            return preferred;
        }

        return Items
            .Where(item => item.CloudListId == listId && !ReferenceEquals(item, moved))
            .Select(item => item.CloudListColor)
            .FirstOrDefault(color => !string.IsNullOrWhiteSpace(color))
            ?? preferred;
    }

    /// <summary>
    /// 撤销跨列表移动：把归属迁回原列表，并按拖动前的列表内位置插回。
    /// </summary>
    public bool RestoreListMove(
        TodoItem item,
        string listId,
        string listTitle,
        string? listColor,
        int listRank,
        IReadOnlyList<TodoItem> previousOrder)
    {
        if (item.CloudListId == listId || listId.Length == 0 || !_repository.MoveToList(item, listId))
        {
            return false;
        }

        if (!TryBuildRestoredOrder(item, listId, listTitle, listColor, listRank, previousOrder, out var ordered))
        {
            return false;
        }

        PersistReorder(ordered);
        return true;
    }

    public async Task<bool> RestoreListMoveAsync(
        TodoItem item,
        string listId,
        string listTitle,
        string? listColor,
        int listRank,
        IReadOnlyList<TodoItem> previousOrder)
    {
        if (item.CloudListId == listId || listId.Length == 0 || !await _repository.MoveToListAsync(item, listId))
        {
            return false;
        }

        if (!TryBuildRestoredOrder(item, listId, listTitle, listColor, listRank, previousOrder, out var ordered))
        {
            return false;
        }

        await PersistReorderAsync(ordered);
        return true;
    }

    private bool TryBuildRestoredOrder(
        TodoItem item,
        string listId,
        string listTitle,
        string? listColor,
        int listRank,
        IReadOnlyList<TodoItem> previousOrder,
        out List<TodoItem> ordered)
    {
        var groupIndex = 0;
        var flatIndex = -1;
        for (var index = 0; index < previousOrder.Count; index++)
        {
            var current = previousOrder[index];
            if (ReferenceEquals(current, item))
            {
                flatIndex = index;
                break;
            }

            if (current.CloudListId == listId)
            {
                groupIndex++;
            }
        }

        item.CloudListId = listId;
        item.CloudListTitle = listTitle;
        item.CloudListColor = listColor;
        item.CloudListRank = listRank;
        item.RefreshCloudListAppearance();

        ordered = Items.ToList();
        ordered.Remove(item);
        var group = ordered.Where(current => current.CloudListId == listId).ToList();
        TodoItem? anchor = null;
        var after = false;
        if (group.Count > 0)
        {
            if (groupIndex == 0)
            {
                anchor = group[0];
            }
            else
            {
                anchor = group[Math.Min(groupIndex - 1, group.Count - 1)];
                after = true;
            }
        }

        if (anchor is not null)
        {
            ordered.Insert(ordered.IndexOf(anchor) + (after ? 1 : 0), item);
        }
        else
        {
            ordered.Insert(Math.Clamp(flatIndex < 0 ? ordered.Count : flatIndex, 0, ordered.Count), item);
        }

        return true;
    }

    public void RestoreReorder(IReadOnlyList<TodoItem> ordered)
    {
        PersistReorder(ordered);
        ApplyFilter();
    }

    public async Task RestoreReorderAsync(IReadOnlyList<TodoItem> ordered)
    {
        await PersistReorderAsync(ordered);
        ApplyFilter();
    }

    public void RefreshTime()
    {
        foreach (var item in _all)
        {
            item.RaiseDerived();
            foreach (var subtask in item.Subtasks)
            {
                subtask.RaiseDerived();
            }
        }
    }

    private int CompareItems(TodoItem left, TodoItem right)
    {
        // 刚勾选、正在等待消失的卡片仍算「当前视图里的旧位置」：
        // 后台同步刷新不能把它当成已完成沉到底，否则会先跳到末尾再消失。
        if (left.IsDone != right.IsDone &&
            !_recentlyCompleted.Contains(left) &&
            !_recentlyCompleted.Contains(right))
        {
            return left.IsDone.CompareTo(right.IsDone);
        }

        return left.SortOrder != right.SortOrder
            ? left.SortOrder.CompareTo(right.SortOrder)
            : left.Id.CompareTo(right.Id);
    }

    private double NextTopOrder()
    {
        var min = double.MaxValue;
        foreach (var item in _all)
        {
            if (item.SortOrder < min)
            {
                min = item.SortOrder;
            }
        }

        return min == double.MaxValue ? 0 : min - 1;
    }

    private static DateTime AdvanceDue(TodoItem item)
    {
        var due = item.DueAt ?? DateTime.Now;
        var next = NextDue(due, item.Recurrence);
        while (next <= DateTime.Now)
        {
            next = NextDue(next, item.Recurrence);
        }

        return next;
    }

    private static DateTime NextDue(DateTime from, TodoRecurrence recurrence) => recurrence switch
    {
        TodoRecurrence.Daily => from.AddDays(1),
        TodoRecurrence.Weekly => from.AddDays(7),
        TodoRecurrence.Monthly => from.AddMonths(1),
        _ => from.AddDays(1),
    };

    private void ApplyFilter(bool incremental = false)
    {
        if (TabbedListMode && _selectedCloudListId.Length > 0)
        {
            // 标签页只显示一个列表：只重排当前列表，避免每次切页都对全部任务做一次排序。
            var selected = new List<TodoItem>();
            foreach (var item in _all)
            {
                if (item.CloudListId == _selectedCloudListId)
                {
                    selected.Add(item);
                }
            }

            selected.Sort(CompareItems);
            var selectedIndex = 0;
            for (var index = 0; index < _all.Count; index++)
            {
                if (_all[index].CloudListId == _selectedCloudListId)
                {
                    _all[index] = selected[selectedIndex++];
                }
            }
        }
        else
        {
            _all.Sort(GroupItemsByList ? CompareGroupedItems : CompareItems);
        }

        var now = Clock();
        var today = now.Date;
        var visible = new List<TodoItem>(_all.Count);
        foreach (var item in _all)
        {
            var matches = Matches(item);
            if (item.HasSubtasks)
            {
                var searching = matches && _searchQuery.Length > 0;
                var completedMatch = searching && item.Subtasks.Any(subtask => subtask.IsDone && MatchesSearch(subtask));
                var expand = completedMatch || (searching && item.Subtasks.Any(MatchesSearch)) ||
                    (matches && SelectedSmartView >= 0 && item.Subtasks.Any(subtask => !subtask.IsDone &&
                        MatchesSmartViewDate(subtask.DueAt, (SmartView)SelectedSmartView, now, today)));
                item.RevealSubtaskMatches(expand, completedMatch);
            }
            if (matches)
            {
                visible.Add(item);
            }
        }

        if (incremental)
        {
            ReconcileVisible(Items, visible);
        }
        else
        {
            // 一次性换掉整个可见集合：逐条 Add 会让列表控件为每条都插入一次并排队布局，
            // 切筛选、敲搜索字时这点开销是能感觉到的。
            ((BulkObservableCollection<TodoItem>)Items).ReplaceAll(visible);
        }

        RefreshCounts(rebuildRows: !incremental);
    }

    private int CompareGroupedItems(TodoItem left, TodoItem right)
    {
        if (!IsAllListsSelected)
        {
            var byRank = left.CloudListRank.CompareTo(right.CloudListRank);
            return byRank != 0 ? byRank : CompareItems(left, right);
        }

        if (left.CloudListId == right.CloudListId)
        {
            return CompareItems(left, right);
        }

        var byTab = _cloudTabPositions.GetValueOrDefault(left.CloudListId, int.MaxValue)
            .CompareTo(_cloudTabPositions.GetValueOrDefault(right.CloudListId, int.MaxValue));
        return byTab != 0 ? byTab : string.CompareOrdinal(left.CloudListId, right.CloudListId);
    }

    private void UpdateTodoRows(bool rebuildRows)
    {
        if (!GroupItemsByList || (TabbedListMode && !IsAllListsSelected))
        {
            foreach (var item in Items)
            {
                item.ShowListCard = true;
            }

            if (_showGroupedRows)
            {
                _showGroupedRows = false;
                OnPropertyChanged(nameof(TodoRows));
                _groupedRows.Clear();
            }
            return;
        }

        var previousHeaders = _groupedRows.OfType<CloudListGroupHeader>().ToDictionary(header => header.Id, StringComparer.Ordinal);
        var groups = Items.ToLookup(item => item.CloudListId, StringComparer.Ordinal);
        var rows = new List<object>(Items.Count + CloudTabs.Count);
        var rendered = new HashSet<string>(StringComparer.Ordinal);
        var searching = _searchQuery.Length > 0;

        void AddGroup(string id, string title, string? color, IEnumerable<TodoItem> tasks)
        {
            var items = tasks.ToList();
            var expanded = id.Length == 0 || searching || !_collapsedCloudListIds.Contains(id);
            if (id.Length > 0 && (items.Count != 0 || !searching))
            {
                var header = previousHeaders.GetValueOrDefault(id) ?? new CloudListGroupHeader(id);
                header.Title = title;
                header.Color = color;
                header.Count = items.Count;
                header.IsExpanded = expanded;
                rows.Add(header);
            }

            foreach (var item in items)
            {
                item.ShowListCard = expanded;
                rows.Add(item);
            }
        }

        if (IsAllListsSelected)
        {
            foreach (var tab in CloudTabs)
            {
                if (_hiddenCloudListIds.Contains(tab.Id) || !rendered.Add(tab.Id)) continue;
                AddGroup(tab.Id, tab.Title, tab.Color, groups[tab.Id]);
            }
        }

        foreach (var group in groups)
        {
            if (!rendered.Add(group.Key)) continue;
            var first = group.First();
            AddGroup(group.Key, first.CloudListTitle, first.CloudListColor, group);
        }

        if (rebuildRows && !_groupedRows.SequenceEqual(rows))
        {
            _groupedRows.ReplaceAll(rows);
        }
        else
        {
            ReconcileVisible(_groupedRows, rows);
        }

        if (!_showGroupedRows)
        {
            _showGroupedRows = true;
            OnPropertyChanged(nameof(TodoRows));
        }
    }

    private static void ReconcileVisible<T>(ObservableCollection<T> items, IReadOnlyList<T> visible) where T : class
    {
        var wanted = visible.ToHashSet();
        for (var index = items.Count - 1; index >= 0; index--)
        {
            if (!wanted.Contains(items[index]))
            {
                items.RemoveAt(index);
            }
        }

        for (var index = 0; index < visible.Count; index++)
        {
            if (index < items.Count && ReferenceEquals(items[index], visible[index]))
            {
                continue;
            }

            var oldIndex = items.IndexOf(visible[index]);
            if (oldIndex >= 0)
            {
                items.Move(oldIndex, index);
            }
            else
            {
                items.Insert(index, visible[index]);
            }
        }
    }

    private void SyncChangedItem(TodoItem item)
    {
        SyncVisible(item);
        RefreshCounts();
        NotifyDataChanged();
    }

    /// <summary>
    /// 只针对单个条目做增量更新：该显示的按顺序插进去，不该显示的就摘掉。
    /// 相比 ApplyFilter 的 Clear + 重新填充，列表不会整片重建，也就不会闪。
    /// </summary>
    private void SyncVisible(TodoItem item)
    {
        var index = Items.IndexOf(item);
        var shouldShow = Matches(item);

        if (shouldShow && index < 0)
        {
            Items.Insert(IndexFor(item), item);
        }
        else if (!shouldShow && index >= 0)
        {
            Items.RemoveAt(index);
        }
        else if (shouldShow)
        {
            MoveVisibleItem(item, index);
        }
    }

    private void MoveVisibleItem(TodoItem item, int currentIndex)
    {
        var targetIndex = IndexFor(item, currentIndex);
        if (targetIndex != currentIndex)
        {
            Items.Move(currentIndex, targetIndex);
        }
    }

    // 按 ApplyFilter 用的同一套排序键（未完成在前，其次 SortOrder，再其次 Id）算插入位置。
    private int IndexFor(TodoItem item, int? excludingIndex = null)
    {
        for (var i = 0; i < Items.Count; i++)
        {
            if (i == excludingIndex)
            {
                continue;
            }

            var comparison = GroupItemsByList
                ? CompareGroupedItems(item, Items[i])
                : CompareItems(item, Items[i]);
            if (comparison < 0)
            {
                return excludingIndex is { } excluded && i > excluded ? i - 1 : i;
            }
        }

        return excludingIndex is { } lastExcluded ? Items.Count - 1 : Items.Count;
    }

    private void RefreshCounts(bool rebuildRows = false)
    {
        UpdateTodoRows(rebuildRows);
        var active = 0;
        var important = 0;
        var now = Clock();
        var pendingByList = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in _all)
        {
            if (item.IsDone)
            {
                continue;
            }

            active++;
            if (item.IsImportant) important++;
            if (SelectedSmartView < 0 || MatchesSmartView(item, (SmartView)SelectedSmartView, now))
            {
                pendingByList[item.CloudListId] = pendingByList.GetValueOrDefault(item.CloudListId) + 1;
            }
        }
        ActiveCount = active;
        ImportantCount = important;
        DoneCount = _all.Count - active;
        foreach (var tab in CloudTabs)
        {
            tab.Count = pendingByList.GetValueOrDefault(tab.Id);
        }
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(ShowEmptyState));
        OnPropertyChanged(nameof(ShowFloatingAdd));
        OnPropertyChanged(nameof(ShowEmptyAction));
        OnPropertyChanged(nameof(EmptyActionText));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(HasCompleted));
        OnPropertyChanged(nameof(HasOverdue));
        OnPropertyChanged(nameof(AllCount));
        NotifySubtaskExpansionChanged();
    }

    private static bool MatchesSmartView(TodoItem item, SmartView view, DateTime now)
    {
        var today = now.Date;
        return MatchesSmartViewDate(item.DueAt, view, now, today) ||
            item.Subtasks.Any(subtask => !subtask.IsDone && MatchesSmartViewDate(subtask.DueAt, view, now, today));
    }

    public int CountSmartView(SmartView view)
    {
        var now = Clock();
        return _all.Count(item =>
            !item.IsDone &&
            MatchesSmartViewScope(item) &&
            MatchesSmartView(item, view, now));
    }

    private bool MatchesSmartViewScope(TodoItem item)
    {
        return !(GroupItemsByList && item.CloudListId.Length > 0 &&
            _hiddenCloudListIds.Contains(item.CloudListId));
    }

    private static bool MatchesSmartViewDate(DateTime? dueAt, SmartView view, DateTime now, DateTime today) => view switch
    {
        SmartView.Today => dueAt is { } due && due.Date == today,
        SmartView.Tomorrow => dueAt is { } due && due.Date == today.AddDays(1),
        SmartView.ThisWeek => dueAt is { } due &&
            due.Date >= today &&
            due.Date < WeekStart(today).AddDays(7),
        SmartView.Overdue => dueAt is { } due && due < now,
        _ => true,
    };

    // 周一为一周起点。
    private static DateTime WeekStart(DateTime day) =>
        day.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    private bool MatchesSearch(SubtaskItem subtask) =>
        MatchesSearch(subtask.Title, subtask.Note, subtask.AppleTags);

    private bool MatchesSearch(string title, string note, IReadOnlyList<string> tags)
    {
        if (title.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase) ||
            note.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var keyword = _searchQuery.TrimStart('#');
        return keyword.Length > 0 && tags.Any(tag => tag.Contains(keyword, StringComparison.OrdinalIgnoreCase));
    }

    private bool Matches(TodoItem item) =>
        Matches(item, _recentlyCompleted.Contains(item));

    private bool Matches(TodoItem item, bool allowCompleted)
    {
        if (TabbedListMode && _selectedCloudListId.Length > 0 &&
            item.CloudListId != _selectedCloudListId)
        {
            return false;
        }

        if (GroupItemsByList && item.CloudListId.Length > 0 &&
            _hiddenCloudListIds.Contains(item.CloudListId))
        {
            return false;
        }

        if (_hideCompleted && Filter != TodoFilter.Done && item.IsDone && !allowCompleted) return false;
        if (_searchQuery.Length > 0 && !MatchesSearch(item.Title, item.Note, item.AppleTags) &&
            !item.Subtasks.Any(MatchesSearch))
        {
            return false;
        }

        if (SelectedTag >= 0 && item.TagIndex != SelectedTag)
        {
            return false;
        }

        // 智能视图只在未完成类视图里生效；「已完成」里不参与筛选。
        if (Filter != TodoFilter.Done && SelectedSmartView >= 0 &&
            ((item.IsDone && !allowCompleted) || !MatchesSmartView(item, (SmartView)SelectedSmartView, Clock())))
        {
            return false;
        }

        return Filter switch
        {
            TodoFilter.Active => !item.IsDone || allowCompleted,
            TodoFilter.Important => item.IsImportant && (!item.IsDone || allowCompleted),
            TodoFilter.Done => item.IsDone && MatchesDoneRange(item),
            _ => true,
        };
    }

    private void KeepCompletedVisibleBriefly(TodoItem item)
    {
        _recentlyCompleted.Add(item);
        _delayedRemovals[item] = _scheduleRemoval(CompletedRemovalDelay, () =>
        {
            if (!_recentlyCompleted.Remove(item))
            {
                return;
            }

            if (_delayedRemovals.Remove(item, out var registration))
            {
                registration.Dispose();
            }

            if (item.IsDone)
            {
                SyncVisible(item);
                RefreshCounts();
            }
        });
    }

    private void CancelDelayedRemoval(TodoItem item)
    {
        _recentlyCompleted.Remove(item);
        if (_delayedRemovals.Remove(item, out var registration))
        {
            registration.Dispose();
        }
    }

    private void CancelAllDelayedRemovals()
    {
        _recentlyCompleted.Clear();
        foreach (var registration in _delayedRemovals.Values)
        {
            registration.Dispose();
        }

        _delayedRemovals.Clear();
    }

    private IDisposable ScheduleRemoval(TimeSpan delay, Action callback)
    {
        var cts = new CancellationTokenSource();
        _ = DispatchAfterDelayAsync(delay, callback, cts.Token);
        return new CancellationDisposable(cts);
    }

    private async Task DispatchAfterDelayAsync(TimeSpan delay, Action callback, CancellationToken token)
    {
        try
        {
            await Task.Delay(delay, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        _dispatch(callback);
    }

    private sealed class CancellationDisposable(CancellationTokenSource source) : IDisposable
    {
        public void Dispose()
        {
            source.Cancel();
            source.Dispose();
        }
    }

    /// <summary>「已完成」按完成时间筛选；没有完成时间的旧数据在「全部」里照样显示。</summary>
    private bool MatchesDoneRange(TodoItem item)
    {
        var range = (DoneRange)SelectedDoneRange;
        if (range == DoneRange.All)
        {
            return true;
        }

        if (item.CompletedAt is not { } completed)
        {
            return false;
        }

        var now = Clock();
        var today = now.Date;
        var completedDate = completed.Date;
        return range switch
        {
            DoneRange.Today => completedDate == today,
            DoneRange.Yesterday => completedDate == today.AddDays(-1),
            DoneRange.ThisWeek => completedDate >= WeekStart(today)
                && completedDate < WeekStart(today).AddDays(7),
            DoneRange.ThisMonth => completedDate.Year == today.Year
                && completedDate.Month == today.Month,
            _ => true,
        };
    }
}
