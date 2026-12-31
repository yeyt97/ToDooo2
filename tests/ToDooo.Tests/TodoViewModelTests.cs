using ToDooo.Models;
using ToDooo.Services;
using ToDooo.ViewModels;
using Xunit;
using System.Collections.Specialized;

namespace ToDooo.Tests;

public sealed class TodoViewModelTests : IDisposable
{
    private readonly string _dbPath =
        Path.Combine(Path.GetTempPath(), $"todooo-test-{Guid.NewGuid():N}.db");

    private readonly ListMoveRepository _repository;
    private readonly MainViewModel _viewModel;

    public TodoViewModelTests()
    {
        _repository = new ListMoveRepository(_dbPath);
        _repository.Initialize();
        _viewModel = new MainViewModel(_repository);
        _viewModel.Load();
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _dbPath, _dbPath + "-wal", _dbPath + "-shm" })
        {
            try
            {
                if (File.Exists(file))
                {
                    File.Delete(file);
                }
            }
            catch
            {
                // 测试清理失败不影响结果
            }
        }
    }

    [Fact]
    public void Add_PutsNewItemOnTop()
    {
        _viewModel.Add("第一条");
        _viewModel.Add("第二条");

        Assert.Equal(new[] { "第二条", "第一条" }, _viewModel.Items.Select(x => x.Title));
        Assert.Equal(2, _viewModel.AllCount);
    }

    [Fact]
    public void QueueAdd_StaysHiddenUntilCommitted()
    {
        var item = new TodoItem { Title = "等待同步" };

        Assert.True(_viewModel.QueueAddItem(item));
        Assert.True(item.Id > 0);
        Assert.Empty(_viewModel.Items);
        Assert.Equal(0, _viewModel.AllCount);

        _viewModel.CommitQueuedItem(item);

        Assert.Single(_viewModel.Items);
        Assert.Equal("等待同步", _viewModel.Items[0].Title);
        Assert.Equal(1, _viewModel.AllCount);
    }

    [Fact]
    public void QueueAdd_PersistsOnceWhenCommitted()
    {
        var item = new TodoItem { Title = "只保存一次" };
        Assert.True(_viewModel.QueueAddItem(item));
        _viewModel.CommitQueuedItem(item);

        var reloaded = new MainViewModel(new TodoRepository(_dbPath));
        reloaded.Load();

        Assert.Single(reloaded.Items);
        Assert.Equal("只保存一次", reloaded.Items[0].Title);
    }

    [Fact]
    public void Search_FiltersByTitle()
    {
        _viewModel.Add("买牛奶");
        _viewModel.Add("交周报");

        _viewModel.SetSearch("牛奶");

        Assert.Single(_viewModel.Items);
        Assert.Equal("买牛奶", _viewModel.Items[0].Title);
        Assert.Equal("没有找到匹配的待办", _viewModel.EmptyTitle);
    }

    [Fact]
    public void Search_Empty_HidesNewTodoActions()
    {
        _viewModel.Add("买牛奶");
        _viewModel.SetSearch("不存在的关键词");

        Assert.True(_viewModel.IsEmpty);
        Assert.Equal(MainViewModel.EmptyReason.Search, _viewModel.EmptyState);
        Assert.False(_viewModel.ShowFloatingAdd);
        Assert.False(_viewModel.ShowEmptyAction);
        Assert.Equal("清空搜索", _viewModel.EmptyActionText);

        _viewModel.SetSearch(string.Empty);

        Assert.True(_viewModel.ShowEmptyAction);
    }

    [Fact]
    public void Search_MatchesTagsAndRevealsSubtaskNotes()
    {
        var item = new TodoItem { Title = "行程" };
        item.SetAppleTags(new[] { "Trip" });
        var subtask = new SubtaskItem { Title = "订票", Note = "靠窗" };
        subtask.SetAppleTags(new[] { "交通" });
        item.Subtasks.Add(subtask);
        _viewModel.AddItem(item);
        _viewModel.Add("购物");

        _viewModel.SetSearch("#trip");
        Assert.Same(item, Assert.Single(_viewModel.Items));
        _viewModel.SetSearch("交通");
        Assert.Same(item, Assert.Single(_viewModel.Items));
        Assert.True(item.SubtasksExpanded);
        item.SubtasksExpanded = false;
        _viewModel.SetSearch("靠窗");
        Assert.True(item.SubtasksExpanded);
    }

    [Fact]
    public void Search_RevealsFoldedMatchesWithoutChangingExpansionPreferences()
    {
        var collapsed = new TodoItem { Title = "准备", CompletedSubtasksFoldOverride = true };
        var ticket = new SubtaskItem { Title = "购买车票", IsDone = true };
        collapsed.Subtasks.Add(ticket);
        var expanded = new TodoItem { Title = "出发", SubtasksExpanded = true };
        expanded.Subtasks.Add(new SubtaskItem { Title = "领取车票" });
        _viewModel.AddItem(collapsed);
        _viewModel.AddItem(expanded);

        _viewModel.SetSearch("车票");
        Assert.True(collapsed.SubtasksExpanded);
        Assert.Same(ticket, Assert.Single(collapsed.VisibleSubtasks));
        Assert.False(collapsed.ShowCompletedSubtaskFoldBar);

        _viewModel.SetSearch("准备");
        Assert.False(collapsed.SubtasksExpanded);
        Assert.Empty(collapsed.VisibleSubtasks);
        Assert.True(collapsed.ShowCompletedSubtaskFoldBar);

        _viewModel.SetSearch("车票");
        _viewModel.SetSearch(null);
        Assert.False(collapsed.SubtasksExpanded);
        Assert.True(expanded.SubtasksExpanded);
    }

    [Fact]
    public void AddDuringSmartView_RefreshesVisibleItemsOnce()
    {
        _viewModel.Add("出行");
        _viewModel.ToggleSmartView(SmartView.Today);
        var changes = 0;
        _viewModel.Items.CollectionChanged += (_, _) => changes++;

        _viewModel.Add("购物");

        Assert.Equal(1, changes);
        Assert.Equal(2, _viewModel.Items.Count);
        Assert.Equal(-1, _viewModel.SelectedSmartView);
    }

    [Fact]
    public void EmptyTabs_OffersListManagementUntilAListIsAvailable()
    {
        _viewModel.SetTabbedListMode(true);
        Assert.Equal(MainViewModel.EmptyReason.NoLists, _viewModel.EmptyState);
        Assert.True(_viewModel.ShowEmptyAction);
        Assert.False(_viewModel.ShowFloatingAdd);

        _viewModel.ReplaceCloudTabs(new[] { new CloudListTabInfo("work", "工作", null, 0) }, null);
        Assert.False(_viewModel.ShowEmptyAction);
        Assert.True(_viewModel.ShowFloatingAdd);
        _viewModel.ToggleSmartView(SmartView.Today);
        Assert.True(_viewModel.ShowEmptyAction);
    }

    [Fact]
    public void CompletedView_OverridesHidingAndOnlyClearsVisibleConfirmedItems()
    {
        var target = new TodoItem { Title = "工作清单", CloudListId = "work", IsDone = true };
        var other = new TodoItem { Title = "采购清单", CloudListId = "home", IsDone = true };
        var excluded = new TodoItem { Title = "邮件", CloudListId = "work", IsDone = true };
        var added = new TodoItem { Title = "新增清单", CloudListId = "work", IsDone = true };
        foreach (var item in new[] { target, other, excluded, added })
        {
            _viewModel.AddItem(item);
        }
        _viewModel.ReplaceCloudTabs(new[]
        {
            new CloudListTabInfo("work", "工作", null, 0),
            new CloudListTabInfo("home", "生活", null, 1),
        }, null);
        _viewModel.SetTabbedListMode(true);
        _viewModel.SetHideCompleted(true);
        Assert.Empty(_viewModel.Items);
        _viewModel.SetFilter(TodoFilter.Done);
        _viewModel.SetSearch("清单");
        Assert.Equal(2, _viewModel.Items.Count);

        var removed = _viewModel.ClearCompleted(new HashSet<long> { target.Id, other.Id, excluded.Id });
        Assert.Same(target, Assert.Single(removed));
        Assert.Same(added, Assert.Single(_viewModel.Items));
        Assert.Equal(3, _repository.GetAll().Count);
        Assert.DoesNotContain(_repository.GetAll(), item => item.Id == target.Id);
    }

    [Fact]
    public void Postpone_OnlyChangesMatchingTasks()
    {
        var past = DateTime.Today.AddDays(-1);
        var work = new TodoItem { Title = "工作", DueAt = past };
        var travel = new TodoItem { Title = "旅行", DueAt = past };
        _viewModel.AddItem(work);
        _viewModel.AddItem(travel);
        _viewModel.SetSearch("旅行");

        Assert.Equal(1, _viewModel.RescheduleOverdueToToday(DateTime.Today));
        Assert.Equal(past, work.DueAt);
        Assert.Equal(DateTime.Today, travel.DueAt?.Date);
    }

    [Fact]
    public void TagAndFilter_Combine()
    {
        var a = new TodoItem { Title = "重要红色", IsImportant = true, TagIndex = 0 };
        var b = new TodoItem { Title = "普通红色", TagIndex = 0 };
        var c = new TodoItem { Title = "重要蓝色", IsImportant = true, TagIndex = 1 };
        _viewModel.AddItem(a);
        _viewModel.AddItem(b);
        _viewModel.AddItem(c);

        _viewModel.SelectTag(0);
        _viewModel.SetFilter(TodoFilter.Important);

        Assert.Single(_viewModel.Items);
        Assert.Equal("重要红色", _viewModel.Items[0].Title);
    }

    [Fact]
    public void DoneRange_FiltersByCompletedAt()
    {
        var now = _viewModel.Clock();
        var today = now.Date;

        var doneToday = new TodoItem { Title = "今天完成", IsDone = true, CompletedAt = now };
        var doneYesterday = new TodoItem { Title = "昨天完成", IsDone = true, CompletedAt = today.AddDays(-1).AddHours(10) };
        var doneOld = new TodoItem { Title = "上个月完成", IsDone = true, CompletedAt = today.AddDays(-40) };
        _viewModel.AddItem(doneToday);
        _viewModel.AddItem(doneYesterday);
        _viewModel.AddItem(doneOld);

        _viewModel.SetFilter(TodoFilter.Done);
        Assert.Equal(3, _viewModel.Items.Count);

        _viewModel.SetDoneRange(DoneRange.Today);
        Assert.Single(_viewModel.Items);
        Assert.Equal("今天完成", _viewModel.Items[0].Title);

        _viewModel.SetDoneRange(DoneRange.Yesterday);
        Assert.Single(_viewModel.Items);
        Assert.Equal("昨天完成", _viewModel.Items[0].Title);

        _viewModel.SetDoneRange(DoneRange.All);
        Assert.Equal(3, _viewModel.Items.Count);
    }

    [Fact]
    public void DoneRange_IgnoresSmartView()
    {
        var now = _viewModel.Clock();
        var item = new TodoItem { Title = "完成但今天到期", IsDone = true, CompletedAt = now, DueAt = now };
        _viewModel.AddItem(item);

        // 先选智能视图「今天」，再切到已完成：智能视图不应再影响结果。
        _viewModel.ToggleSmartView(SmartView.Today);
        _viewModel.SetFilter(TodoFilter.Done);

        Assert.Equal(-1, _viewModel.SelectedSmartView);
        Assert.Single(_viewModel.Items);
    }

    [Fact]
    public void DoneRange_ResetsWhenLeavingDoneView()
    {
        var now = _viewModel.Clock();
        _viewModel.AddItem(new TodoItem { Title = "今天完成", IsDone = true, CompletedAt = now });

        _viewModel.SetFilter(TodoFilter.Done);
        _viewModel.SetDoneRange(DoneRange.Today);
        Assert.Equal((int)DoneRange.Today, _viewModel.SelectedDoneRange);

        _viewModel.SetFilter(TodoFilter.All);
        Assert.Equal(0, _viewModel.SelectedDoneRange);
    }

    [Fact]
    public void CompletingRecurring_CreatesNextOccurrence()
    {
        var item = new TodoItem
        {
            Title = "每天喝水",
            Recurrence = TodoRecurrence.Daily,
            DueAt = DateTime.Now.AddHours(-2),
        };
        _viewModel.AddItem(item);

        _viewModel.SetDone(item, true);

        Assert.Equal(2, _viewModel.AllCount);
        var next = _viewModel.AllItems.Single(x => x.Id != item.Id);
        Assert.False(next.IsDone);
        Assert.True(next.DueAt > DateTime.Now);
    }

    [Fact]
    public void Reorder_PersistsAcrossReload()
    {
        _viewModel.Add("A");
        _viewModel.Add("B");
        _viewModel.Add("C");

        var reordered = _viewModel.Items.ToList();
        reordered.Reverse();
        _viewModel.PersistReorder(reordered);

        var reloaded = new MainViewModel(_repository);
        reloaded.Load();
        Assert.Equal(new[] { "A", "B", "C" }, reloaded.Items.Select(x => x.Title));
    }

    [Fact]
    public void Delete_ThenRestore_BringsItemBack()
    {
        _viewModel.Add("临时任务");
        var item = _viewModel.Items[0];
        item.IsSelected = true;

        var removed = _viewModel.Delete(item);
        Assert.Empty(_viewModel.Items);

        _viewModel.Restore(new[] { removed });
        Assert.Single(_viewModel.Items);
        Assert.False(_viewModel.Items[0].IsSelected);
        Assert.Equal("临时任务", _viewModel.Items[0].Title);
    }

    [Fact]
    public void ClearCompleted_ReturnsRemovedItems()
    {
        _viewModel.Add("一");
        _viewModel.Add("二");
        var first = _viewModel.AllItems.Single(x => x.Title == "一");
        _viewModel.SetDone(first, true);

        var removed = _viewModel.ClearCompleted();

        Assert.Single(removed);
        Assert.Equal("一", removed[0].Title);
        Assert.Single(_viewModel.AllItems);
        Assert.Equal(0, _viewModel.DoneCount);
    }

    [Fact]
    public void CompletingHiddenItem_DelaysRemovalByThreeSeconds()
    {
        var scheduler = new ManualRemovalScheduler();
        var viewModel = new MainViewModel(_repository, scheduleRemoval: scheduler.Schedule);
        viewModel.Load();
        viewModel.SetHideCompleted(true);
        viewModel.Add("完成后稍后消失");
        var item = viewModel.Items.Single();

        viewModel.SetDone(item, true);

        Assert.True(item.IsDone);
        Assert.Contains(item, viewModel.Items);
        Assert.Equal(TimeSpan.FromSeconds(3), scheduler.LastDelay);
        Assert.False(scheduler.Fired);

        scheduler.FirePending();

        Assert.DoesNotContain(item, viewModel.Items);
        Assert.True(viewModel.IsEmpty);
    }

    [Fact]
    public void UncheckingDuringCompletionDelay_CancelsRemoval()
    {
        var scheduler = new ManualRemovalScheduler();
        var viewModel = new MainViewModel(_repository, scheduleRemoval: scheduler.Schedule);
        viewModel.Load();
        viewModel.SetHideCompleted(true);
        viewModel.Add("取消勾选保留");
        var item = viewModel.Items.Single();

        viewModel.SetDone(item, true);
        viewModel.SetDone(item, false);
        scheduler.FirePending();

        Assert.False(item.IsDone);
        Assert.Contains(item, viewModel.Items);
    }

    [Fact]
    public void UncheckingDuringCompletionDelay_DoesNotRemoveOrReinsertVisibleItem()
    {
        var scheduler = new ManualRemovalScheduler();
        var viewModel = new MainViewModel(_repository, scheduleRemoval: scheduler.Schedule);
        viewModel.Load();
        viewModel.SetHideCompleted(true);
        viewModel.Add("前一条");
        viewModel.Add("选中项");
        viewModel.Add("后一条");
        var item = viewModel.Items[1];
        var originalOrder = viewModel.Items.ToArray();
        var changes = new List<NotifyCollectionChangedEventArgs>();
        viewModel.Items.CollectionChanged += (_, args) => changes.Add(args);

        viewModel.SetDone(item, true);
        viewModel.SetDone(item, false);
        scheduler.FirePending();

        Assert.False(item.IsDone);
        Assert.Equal(originalOrder, viewModel.Items);
        Assert.DoesNotContain(changes, args => args.Action is NotifyCollectionChangedAction.Remove or NotifyCollectionChangedAction.Reset);
        Assert.Empty(changes);
    }

    [Fact]
    public void UncheckingAfterCompletionDelay_RestoresPositionWithoutRemoveOrReset()
    {
        var scheduler = new ManualRemovalScheduler();
        var viewModel = new MainViewModel(_repository, scheduleRemoval: scheduler.Schedule);
        viewModel.Load();
        viewModel.SetHideCompleted(true);
        viewModel.Add("第一条");
        viewModel.Add("第二条");
        viewModel.Add("第三条");
        var originalOrder = viewModel.Items.ToArray();
        var middle = originalOrder[1];

        viewModel.SetDone(middle, true);
        scheduler.FirePending();
        Assert.DoesNotContain(middle, viewModel.Items);

        var changes = new List<NotifyCollectionChangedEventArgs>();
        viewModel.Items.CollectionChanged += (_, args) => changes.Add(args);
        viewModel.SetDone(middle, false);

        Assert.Equal(originalOrder, viewModel.Items);
        Assert.DoesNotContain(changes, args => args.Action is NotifyCollectionChangedAction.Remove or NotifyCollectionChangedAction.Reset);
        Assert.Single(changes);
        Assert.Equal(NotifyCollectionChangedAction.Add, changes[0].Action);
    }

    [Fact]
    public void SyncReloadDuringCompletionDelay_KeepsItemInPlace()
    {
        var scheduler = new ManualRemovalScheduler();
        var viewModel = new MainViewModel(_repository, scheduleRemoval: scheduler.Schedule);
        viewModel.Load();
        viewModel.SetHideCompleted(true);
        viewModel.Add("前一条");
        viewModel.Add("选中的");
        viewModel.Add("后一条");
        var originalOrder = viewModel.Items.Select(item => item.Title).ToArray();
        var middle = viewModel.Items[1];

        viewModel.SetDone(middle, true);
        Assert.Equal(originalOrder, viewModel.Items.Select(item => item.Title));

        // 后台同步完成的刷新会重新过滤和排序；等待消失期间卡片不能跳到末尾。
        viewModel.ReloadInPlace();
        Assert.Equal(originalOrder, viewModel.Items.Select(item => item.Title));

        scheduler.FirePending();
        Assert.Equal(
            originalOrder.Where(title => title != "选中的"),
            viewModel.Items.Select(item => item.Title));
    }

    [Fact]
    public void DueText_LeavesOverdueToColour()
    {
        var item = new TodoItem { Title = "逾期任务", DueAt = DateTime.Now.AddHours(-1) };

        // 逾期只靠颜色区分，文字里不再出现「截止」「已逾期」。
        Assert.True(item.IsOverdue);
        Assert.DoesNotContain("已逾期", item.DueText);
        Assert.DoesNotContain("截止", item.DueText);
        Assert.Equal(item.DueAt!.Value.ToString("yyyy/M/d HH:mm"), item.DueText);
    }

    [Fact]
    public void Repository_RoundTripsAllFields()
    {
        var item = new TodoItem
        {
            Title = "完整字段",
            IsImportant = true,
            TagIndex = 3,
            Recurrence = TodoRecurrence.Weekly,
            DueAt = new DateTime(2026, 12, 1, 9, 30, 0),
        };
        _repository.Add(item);

        var loaded = _repository.GetAll().Single();

        Assert.Equal(item.Title, loaded.Title);
        Assert.True(loaded.IsImportant);
        Assert.Equal(3, loaded.TagIndex);
        Assert.Equal(TodoRecurrence.Weekly, loaded.Recurrence);
        Assert.Equal(item.DueAt, loaded.DueAt);
    }

    [Fact]
    public void Subtasks_PersistWithProgress()
    {
        var item = new TodoItem { Title = "搬家" };
        item.Subtasks.Add(new SubtaskItem { Title = "打包", SortOrder = 0 });
        item.Subtasks.Add(new SubtaskItem { Title = "叫车", SortOrder = 1 });
        _viewModel.AddItem(item);

        Assert.True(item.HasSubtasks);
        Assert.Equal("0/2", item.SubtaskProgressText);

        _viewModel.SetSubtaskDone(item, item.Subtasks[0], true);

        var reloaded = new MainViewModel(_repository);
        reloaded.Load();
        var loaded = reloaded.AllItems.Single();
        Assert.Equal(new[] { "打包", "叫车" }, loaded.Subtasks.Select(x => x.Title));
        Assert.True(loaded.Subtasks[0].IsDone);
        Assert.Equal("1/2", loaded.SubtaskProgressText);
    }

    [Fact]
    public void CompletingParent_CompletesSubtasks()
    {
        var item = new TodoItem { Title = "周报" };
        item.Subtasks.Add(new SubtaskItem { Title = "写正文", SortOrder = 0 });
        item.Subtasks.Add(new SubtaskItem { Title = "配图", SortOrder = 1 });
        _viewModel.AddItem(item);

        _viewModel.SetDone(item, true);
        Assert.All(item.Subtasks, subtask => Assert.True(subtask.IsDone));
        Assert.Equal("2/2", item.SubtaskProgressText);

        _viewModel.SetDone(item, false);
        Assert.All(item.Subtasks, subtask => Assert.False(subtask.IsDone));
    }

    [Fact]
    public void CanExpandSubtasks_TracksRealSubtasksAndDraft()
    {
        var item = new TodoItem { Title = "无子任务" };

        // 没子任务时点空白处不该展开，否则只会得到一条空的添加行。
        Assert.False(item.CanExpandSubtasks);

        item.Subtasks.Add(new SubtaskItem { Title = "子任务", SortOrder = 0 });
        Assert.True(item.CanExpandSubtasks);

        // 撤销后槽位已在场，此时仍可展开，否则刚撤掉的草稿就再也点不回来。
        item.SubtaskAddActive = true;
        Assert.True(item.CanExpandSubtasks);

        item.SubtaskAddActive = false;
        item.Subtasks.Clear();
        Assert.False(item.CanExpandSubtasks);
    }

    [Fact]
    public void CanExpandSubtasks_RaisesPropertyChanged()
    {
        var item = new TodoItem { Title = "观察通知" };
        var names = new List<string?>();
        item.PropertyChanged += (_, e) => names.Add(e.PropertyName);

        item.SubtaskAddActive = true;
        Assert.Contains(nameof(TodoItem.CanExpandSubtasks), names);

        names.Clear();
        item.RaiseSubtasksChanged();
        Assert.Contains(nameof(TodoItem.CanExpandSubtasks), names);
    }

    [Fact]
    public void ApplySubtasks_UpdatesAddsAndRemoves()
    {
        var item = new TodoItem { Title = "购物" };
        item.Subtasks.Add(new SubtaskItem { Title = "牛奶", SortOrder = 0 });
        item.Subtasks.Add(new SubtaskItem { Title = "面包", SortOrder = 1 });
        _viewModel.AddItem(item);

        var milk = item.Subtasks[0];
        _viewModel.ApplySubtasks(item, new List<SubtaskDraft>
        {
            new(milk.Id, "低脂牛奶", true),
            new(0, "鸡蛋", false),
        });

        Assert.Equal(new[] { "低脂牛奶", "鸡蛋" }, item.Subtasks.Select(x => x.Title));
        Assert.True(item.Subtasks[0].IsDone);
        Assert.Equal("1/2", item.SubtaskProgressText);

        var reloaded = new MainViewModel(_repository);
        reloaded.Load();
        var loaded = reloaded.AllItems.Single();
        Assert.Equal(new[] { "低脂牛奶", "鸡蛋" }, loaded.Subtasks.Select(x => x.Title));
        Assert.Equal(1, loaded.SubtaskDoneCount);
    }

    [Fact]
    public void Search_MatchesSubtaskTitle()
    {
        var item = new TodoItem { Title = "准备出差" };
        item.Subtasks.Add(new SubtaskItem { Title = "订高铁票" });
        _viewModel.AddItem(item);
        _viewModel.Add("其他任务");

        _viewModel.SetSearch("高铁");

        Assert.Single(_viewModel.Items);
        Assert.Equal("准备出差", _viewModel.Items[0].Title);
    }

    [Fact]
    public void AddSubtask_PersistsToExistingItem()
    {
        var item = new TodoItem { Title = "装修" };
        _viewModel.AddItem(item);

        _viewModel.AddSubtask(item, "量尺寸");
        _viewModel.AddSubtask(item, "  ");

        Assert.Single(item.Subtasks);
        Assert.Equal("1", item.SubtaskProgressText[^1..]);

        var reloaded = new MainViewModel(_repository);
        reloaded.Load();
        Assert.Equal(new[] { "量尺寸" }, reloaded.AllItems.Single().Subtasks.Select(x => x.Title));
    }

    [Fact]
    public void MoveSubtaskTo_ReordersAndPersists()
    {
        var item = new TodoItem { Title = "排序" };
        item.Subtasks.Add(new SubtaskItem { Title = "甲", SortOrder = 0 });
        item.Subtasks.Add(new SubtaskItem { Title = "乙", SortOrder = 1 });
        item.Subtasks.Add(new SubtaskItem { Title = "丙", SortOrder = 2 });
        _viewModel.AddItem(item);

        _viewModel.MoveSubtaskTo(item, item.Subtasks[0], 2);

        Assert.Equal(new[] { "乙", "丙", "甲" }, item.Subtasks.Select(x => x.Title));

        var reloaded = new MainViewModel(_repository);
        reloaded.Load();
        Assert.Equal(new[] { "乙", "丙", "甲" }, reloaded.AllItems.Single().Subtasks.Select(x => x.Title));
    }

    [Fact]
    public void Search_SubtaskMatch_ExpandsItem()
    {
        var item = new TodoItem { Title = "准备出差" };
        item.Subtasks.Add(new SubtaskItem { Title = "订高铁票", SortOrder = 0 });
        _viewModel.AddItem(item);

        _viewModel.SetSearch("高铁");

        Assert.Single(_viewModel.Items);
        Assert.True(item.SubtasksExpanded);
    }

    [Fact]
    public void SubtaskCount_StaysVisibleWhenExpanded()
    {
        var item = new TodoItem { Title = "准备出差" };
        item.Subtasks.Add(new SubtaskItem { Title = "订票" });
        item.Subtasks.Add(new SubtaskItem { Title = "订酒店" });

        item.SubtasksExpanded = true;

        Assert.Equal("2", item.SubtaskCountText);
    }

    [Fact]
    public void ReloadInPlace_ReusesExistingItemsWithoutResettingList()
    {
        _viewModel.Add("已有事项");
        var original = _viewModel.Items.Single();
        _repository.Add(new TodoItem { Title = "别处新增" });
        var reset = false;
        _viewModel.Items.CollectionChanged += (_, args) =>
        {
            if (args.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
            {
                reset = true;
            }
        };

        _viewModel.ReloadInPlace();

        Assert.False(reset);
        Assert.Same(original, _viewModel.Items.Single(item => item.Title == "已有事项"));
        Assert.Contains(_viewModel.Items, item => item.Title == "别处新增");
    }

    [Fact]
    public void ReloadInPlace_NotifiesCalendarOfTaskChangesWithoutChangingVisibleCollection()
    {
        var original = new TodoItem { Title = "云端事项", DueAt = new DateTime(2026, 12, 21, 10, 0, 0) };
        _viewModel.AddItem(original);
        var updated = _repository.GetAll().Single();
        updated.DueAt = original.DueAt!.Value.AddDays(1);
        _repository.Update(updated);

        var collectionChanges = 0;
        var dataChanges = 0;
        _viewModel.Items.CollectionChanged += (_, _) => collectionChanges++;
        _viewModel.DataChanged += (_, _) => dataChanges++;

        _viewModel.ReloadInPlace();

        Assert.Equal(0, collectionChanges);
        Assert.Equal(1, dataChanges);
        Assert.Same(original, _viewModel.Items.Single());
        Assert.Equal(updated.DueAt, original.DueAt);
    }

    [Fact]
    public void GroupedItems_ShowOneHeaderAndVisibleCountPerList()
    {
        _viewModel.AddItem(new TodoItem
        {
            Title = "工作一",
            CloudListId = "work",
            CloudListTitle = "工作",
            CloudListRank = 0,
        });
        _viewModel.AddItem(new TodoItem
        {
            Title = "工作二",
            CloudListId = "work",
            CloudListTitle = "工作",
            CloudListRank = 0,
        });
        _viewModel.AddItem(new TodoItem
        {
            Title = "生活一",
            CloudListId = "life",
            CloudListTitle = "生活",
            CloudListRank = 1,
        });

        _viewModel.GroupItemsByList = true;
        _viewModel.RefreshCardVisuals();

        var headers = _viewModel.TodoRows.OfType<CloudListGroupHeader>();
        Assert.Collection(headers,
            work => Assert.Equal(("work", "2 项"), (work.Id, work.CountText)),
            life => Assert.Equal(("life", "1 项"), (life.Id, life.CountText)));
        Assert.All(_viewModel.Items, item => Assert.True(item.ShowListCard));
    }

    [Fact]
    public void ToggleCloudListCollapsed_HidesCardsWithoutRebuildingTheList()
    {
        _viewModel.AddItem(new TodoItem
        {
            Title = "工作",
            CloudListId = "work",
            CloudListTitle = "工作",
        });
        _viewModel.AddItem(new TodoItem
        {
            Title = "生活",
            CloudListId = "life",
            CloudListTitle = "生活",
            CloudListRank = 1,
        });
        _viewModel.GroupItemsByList = true;
        _viewModel.RefreshCardVisuals();
        var changes = 0;
        Assert.IsAssignableFrom<INotifyCollectionChanged>(_viewModel.TodoRows).CollectionChanged += (_, _) => changes++;

        Assert.True(_viewModel.ToggleCloudListCollapsed("work"));

        var work = _viewModel.Items.Single(item => item.CloudListId == "work");
        var life = _viewModel.Items.Single(item => item.CloudListId == "life");
        var workHeader = _viewModel.TodoRows.OfType<CloudListGroupHeader>().Single(header => header.Id == "work");
        Assert.Equal(0, changes);
        Assert.False(work.ShowListCard);
        Assert.False(workHeader.IsExpanded);
        Assert.True(life.ShowListCard);
        Assert.Equal(new[] { "work" }, _viewModel.CollapsedCloudListIds);

        _viewModel.AddItem(new TodoItem
        {
            Title = "工作新增",
            CloudListId = "work",
            CloudListTitle = "工作",
        });

        var workItems = _viewModel.Items.Where(item => item.CloudListId == "work").ToList();
        Assert.All(workItems, item => Assert.False(item.ShowListCard));
        Assert.Equal("2 项", workHeader.CountText);

        Assert.False(_viewModel.ToggleCloudListCollapsed("work"));
        Assert.True(workHeader.IsExpanded);
        Assert.All(workItems, item => Assert.True(item.ShowListCard));
    }

    [Fact]
    public void TabbedListMode_ShowsOnlySelectedListWithoutGroupHeaders()
    {
        var work = new TodoItem { Title = "工作", CloudListId = "work", CloudListTitle = "工作", CloudListRank = 0 };
        var life = new TodoItem { Title = "生活", CloudListId = "life", CloudListTitle = "生活", CloudListRank = 1 };
        _viewModel.AddItem(work);
        _viewModel.AddItem(life);
        _viewModel.GroupItemsByList = true;
        _viewModel.RefreshCardVisuals();
        _viewModel.ReplaceCloudTabs(
            new[]
            {
                new CloudListTabInfo("work", "工作", null, 0),
                new CloudListTabInfo("life", "生活", null, 1),
            },
            new[] { "life", "work" });

        _viewModel.SetTabbedListMode(true);
        _viewModel.SelectCloudList("life");

        Assert.Equal(new[] { "life", "work" }, _viewModel.CloudTabs.Select(tab => tab.Id));
        Assert.Equal(new[] { life }, _viewModel.Items);
        Assert.Same(_viewModel.Items, _viewModel.TodoRows);
        Assert.All(_viewModel.Items, item => Assert.True(item.ShowListCard));

        _viewModel.SelectCloudList("work");

        Assert.Equal(new[] { work }, _viewModel.Items);
        Assert.True(_viewModel.CloudTabs.Single(tab => tab.Id == "work").IsSelected);
        Assert.False(_viewModel.CloudTabs.Single(tab => tab.Id == "life").IsSelected);
    }

    [Fact]
    public void AllCloudLists_FollowsTabOrderAndKeepsSelectionAcrossReload()
    {
        _viewModel.GroupItemsByList = true;
        _viewModel.SetTabbedListMode(true);
        var tabs = new[]
        {
            new CloudListTabInfo("work", "工作", null, 0),
            new CloudListTabInfo("life", "生活", null, 1),
        };
        _viewModel.ReplaceCloudTabs(tabs, new[] { "life", "work" });
        var work = new TodoItem { Title = "工作", CloudListId = "work", CloudListTitle = "工作" };
        var life = new TodoItem { Title = "生活", CloudListId = "life", CloudListTitle = "生活", CloudListRank = 1 };
        _viewModel.AddItem(work);
        _viewModel.AddItem(life);

        _viewModel.SelectAllCloudLists();
        Assert.Equal(new[] { life, work }, _viewModel.Items);
        Assert.Equal(new[] { "life", "work" }, _viewModel.TodoRows.OfType<CloudListGroupHeader>().Select(header => header.Id));
        Assert.All(_viewModel.CloudTabs, tab => Assert.False(tab.IsSelected));

        Assert.True(_viewModel.MoveCloudTab("work", "life", after: false));
        Assert.Equal(new[] { work, life }, _viewModel.Items);
        Assert.Equal(new[] { "work", "life" }, _viewModel.TodoRows.OfType<CloudListGroupHeader>().Select(header => header.Id));
        _viewModel.RestoreHiddenCloudLists(new[] { "life" });
        _viewModel.ReplaceCloudTabs(new[] { tabs[0] }, null);
        Assert.True(_viewModel.IsAllListsSelected);
        Assert.Equal(new[] { work }, _viewModel.Items);
        Assert.Equal("work", Assert.Single(_viewModel.TodoRows.OfType<CloudListGroupHeader>()).Id);
    }

    [Fact]
    public void AllCloudLists_ShowsEmptyListInTabOrder()
    {
        _viewModel.GroupItemsByList = true;
        _viewModel.SetTabbedListMode(true);
        _viewModel.ReplaceCloudTabs(
        [
            new("work", "工作", "#FFCC00", 0),
            new("personal", "个人", "#FF2D55", 1),
            new("ai", "AI添加", "#5856D6", 2),
        ], ["work", "ai", "personal"]);
        var work = new TodoItem { Title = "写周报", CloudListId = "work" };
        var personal = new TodoItem { Title = "买牛奶", CloudListId = "personal" };
        _viewModel.AddItem(work);
        _viewModel.AddItem(personal);

        _viewModel.SelectAllCloudLists();

        Assert.Collection(_viewModel.TodoRows,
            row => Assert.Equal("工作", Assert.IsType<CloudListGroupHeader>(row).Title),
            row => Assert.Same(work, row),
            row =>
            {
                var header = Assert.IsType<CloudListGroupHeader>(row);
                Assert.Equal(("AI添加", "0 项", "#5856D6"), (header.Title, header.CountText, header.Color));
            },
            row => Assert.Equal("个人", Assert.IsType<CloudListGroupHeader>(row).Title),
            row => Assert.Same(personal, row));

        _viewModel.SetSearch("买牛奶");
        Assert.Equal("personal", Assert.Single(_viewModel.TodoRows.OfType<CloudListGroupHeader>()).Id);
        _viewModel.SetSearch(null);

        _viewModel.RestoreHiddenCloudLists(["ai"]);
        Assert.Equal(new[] { "work", "personal" }, _viewModel.TodoRows.OfType<CloudListGroupHeader>().Select(header => header.Id));

        _viewModel.RestoreHiddenCloudLists(null);
        Assert.Equal(new[] { "work", "ai", "personal" }, _viewModel.TodoRows.OfType<CloudListGroupHeader>().Select(header => header.Id));
    }

    [Fact]
    public void AllCloudLists_KeepsHeaderWhenFirstTaskIsAddedOrLastTaskDeleted()
    {
        _viewModel.GroupItemsByList = true;
        _viewModel.SetTabbedListMode(true);
        _viewModel.ReplaceCloudTabs([new("ai", "AI添加", "#5856D6", 0)], null);
        _viewModel.SelectAllCloudLists();

        var header = Assert.IsType<CloudListGroupHeader>(Assert.Single(_viewModel.TodoRows));
        Assert.False(header.HasItems);
        Assert.False(_viewModel.ShowEmptyState);

        var item = new TodoItem { Title = "测试任务", CloudListId = "ai" };
        _viewModel.AddItem(item);
        Assert.Equal<object>([header, item], _viewModel.TodoRows);
        Assert.True(header.HasItems);
        Assert.Equal("1 项", header.CountText);

        _viewModel.Delete(item);
        Assert.Same(header, Assert.Single(_viewModel.TodoRows));
        Assert.False(header.HasItems);
        Assert.Equal("0 项", header.CountText);

        _viewModel.SetSearch("找不到的待办");
        Assert.Empty(_viewModel.TodoRows);
        Assert.True(_viewModel.ShowEmptyState);
    }

    [Fact]
    public void CloudLists_IncludeEmptyAndMainWindowHiddenLists()
    {
        CloudListTabInfo[] directory =
        [
            new("work", "工作", "#FFCC00", 0),
            new("empty", "AI添加", "#5856D6", 1),
            new("personal", "个人", "#FF2D55", 2),
        ];
        _viewModel.AddItem(new TodoItem { Title = "会议", CloudListId = "work" });
        _viewModel.AddItem(new TodoItem { Title = "购物", CloudListId = "personal" });
        _viewModel.RestoreHiddenCloudLists(["work"]);

        _viewModel.ReplaceCloudTabs(directory, ["personal", "empty"]);

        Assert.DoesNotContain(_viewModel.AllItems, item => item.CloudListId == "empty");
        Assert.Equal(directory, _viewModel.CloudLists);
        Assert.Equal(new[] { "personal", "empty" }, _viewModel.CloudTabs.Select(tab => tab.Id));
    }

    [Fact]
    public void CloudLists_NotifyOnlyWhenDirectoryChanges()
    {
        var work = new CloudListTabInfo("work", "工作", null, 0);
        var empty = new CloudListTabInfo("empty", "AI添加", "#5856D6", 1);
        var renamed = empty with { Title = "收件箱" };
        var recolored = renamed with { Color = "#34C759" };
        var next = new CloudListTabInfo("personal", "个人", "#FF2D55", 1);
        var snapshots = new List<IReadOnlyList<CloudListTabInfo>>();
        _viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MainViewModel.CloudLists))
            {
                snapshots.Add(_viewModel.CloudLists);
            }
        };

        _viewModel.ReplaceCloudTabs([work, empty], null);
        _viewModel.RestoreHiddenCloudLists(["work"]);
        _viewModel.ReplaceCloudTabs([work, empty], ["empty", "work"]);
        _viewModel.ReplaceCloudTabs([work, renamed], null);
        _viewModel.ReplaceCloudTabs([work, recolored], null);
        _viewModel.ReplaceCloudTabs([recolored with { Rank = 0 }, next], null);

        Assert.Empty(_viewModel.AllItems);
        Assert.Collection(snapshots,
            snapshot => Assert.Equal(new[] { work, empty }, snapshot),
            snapshot => Assert.Equal(new[] { work, renamed }, snapshot),
            snapshot => Assert.Equal(new[] { work, recolored }, snapshot),
            snapshot => Assert.Equal(new[] { recolored with { Rank = 0 }, next }, snapshot));
    }

    [Fact]
    public void AllCloudLists_SearchTemporarilyRevealsCollapsedCards()
    {
        _viewModel.GroupItemsByList = true;
        _viewModel.SetTabbedListMode(true);
        _viewModel.ReplaceCloudTabs(new[] { new CloudListTabInfo("life", "生活", null, 0) }, null);
        var item = new TodoItem { Title = "牛奶", CloudListId = "life", CloudListTitle = "生活" };
        _viewModel.AddItem(item);
        _viewModel.SelectAllCloudLists();
        _viewModel.ToggleCloudListCollapsed("life");
        Assert.False(item.ShowListCard);

        _viewModel.SetSearch("牛奶");
        Assert.True(item.ShowListCard);
        _viewModel.SetSearch(null);
        Assert.False(item.ShowListCard);

        _viewModel.SelectCloudList("life");
        Assert.True(item.ShowListCard);
        Assert.Same(_viewModel.Items, _viewModel.TodoRows);
        _viewModel.SelectAllCloudLists();
        Assert.False(item.ShowListCard);
    }

    [Fact]
    public void SelectCloudList_ReplacesVisibleItemsInOneReset()
    {
        for (var index = 0; index < 40; index++)
        {
            _viewModel.AddItem(new TodoItem
            {
                Title = $"工作 {index}",
                CloudListId = "work",
                CloudListTitle = "工作",
                CloudListRank = 0,
            });
            _viewModel.AddItem(new TodoItem
            {
                Title = $"生活 {index}",
                CloudListId = "life",
                CloudListTitle = "生活",
                CloudListRank = 1,
            });
        }

        _viewModel.ReplaceCloudTabs(
            new[]
            {
                new CloudListTabInfo("work", "工作", "#FF9500", 0),
                new CloudListTabInfo("life", "生活", "#34C759", 1),
            },
            Array.Empty<string>());
        _viewModel.SetTabbedListMode(true);

        var actions = new List<System.Collections.Specialized.NotifyCollectionChangedAction>();
        _viewModel.Items.CollectionChanged += (_, args) => actions.Add(args.Action);

        _viewModel.SelectCloudList("life");

        Assert.Equal(new[] { System.Collections.Specialized.NotifyCollectionChangedAction.Reset }, actions);
        Assert.Equal(40, _viewModel.Items.Count);
        Assert.All(_viewModel.Items, item => Assert.Equal("life", item.CloudListId));
        Assert.Equal("#34C759", _viewModel.SelectedCloudListColor);
    }

    [Fact]
    public void MoveCloudTab_ReordersTabsBeforeOrAfterTarget()
    {
        _viewModel.ReplaceCloudTabs(
            new[]
            {
                new CloudListTabInfo("a", "A", null, 0),
                new CloudListTabInfo("b", "B", null, 1),
                new CloudListTabInfo("c", "C", null, 2),
            },
            Array.Empty<string>());

        Assert.True(_viewModel.MoveCloudTab("a", "c", after: true));
        Assert.Equal(new[] { "b", "c", "a" }, _viewModel.CloudTabs.Select(tab => tab.Id));

        Assert.True(_viewModel.MoveCloudTab("a", "b", after: false));
        Assert.Equal(new[] { "a", "b", "c" }, _viewModel.CloudTabs.Select(tab => tab.Id));
    }

    [Fact]
    public void HiddenCloudList_HidesAndRestoresItemsWithoutDeletingThem()
    {
        var work = new TodoItem
        {
            Title = "工作",
            CloudListId = "work",
            CloudListTitle = "工作",
            CloudListRank = 0,
        };
        var life = new TodoItem
        {
            Title = "生活",
            CloudListId = "life",
            CloudListTitle = "生活",
            CloudListRank = 1,
        };
        _viewModel.AddItem(work);
        _viewModel.AddItem(life);
        _viewModel.GroupItemsByList = true;
        _viewModel.RefreshCardVisuals();

        Assert.True(_viewModel.SetCloudListVisible("work", false));

        Assert.DoesNotContain(work, _viewModel.Items);
        Assert.Contains(life, _viewModel.Items);
        Assert.Contains(work, _viewModel.AllItems);
        Assert.Equal(new[] { "work" }, _viewModel.HiddenCloudListIds);

        _viewModel.RestoreHiddenCloudLists(Array.Empty<string>());

        Assert.Contains(work, _viewModel.Items);
        Assert.Empty(_viewModel.HiddenCloudListIds);
    }

    [Fact]
    public void MoveItemToList_ChangesMembershipAndInsertsAtTargetPosition()
    {
        var workA = new TodoItem { Title = "工作 A", CloudListId = "work", CloudListTitle = "工作", CloudListRank = 0 };
        var workB = new TodoItem
        {
            Title = "工作 B", CloudListId = "work", CloudListTitle = "工作", CloudListRank = 0,
            CloudListColor = "#E34D4D",
        };
        var lifeA = new TodoItem
        {
            Title = "生活 A", CloudListId = "life", CloudListTitle = "生活", CloudListRank = 1,
            CloudListColor = "#F2C94C",
        };
        var lifeB = new TodoItem
        {
            Title = "生活 B", CloudListId = "life", CloudListTitle = "生活", CloudListRank = 1,
            CloudListColor = "#F2C94C",
        };
        foreach (var item in new[] { workA, workB, lifeA, lifeB })
        {
            _viewModel.AddItem(item);
        }

        _viewModel.GroupItemsByList = true;
        _viewModel.RefreshCardVisuals();
        var lifeBefore = _viewModel.Items.Where(item => item.CloudListId == "life").ToList();

        Assert.True(_viewModel.MoveItemToList(workB, lifeBefore[0], after: true));

        Assert.Equal("life", workB.CloudListId);
        Assert.Equal("生活", workB.CloudListTitle);
        Assert.Equal("#F2C94C", workB.CloudListColor);
        Assert.Equal(1, workB.CloudListRank);
        Assert.Contains((workB.Id, "life"), _repository.Moves);
        Assert.Equal(
            new[] { lifeBefore[0], workB, lifeBefore[1] },
            _viewModel.Items.Where(item => item.CloudListId == "life"));
        Assert.Equal(new[] { workA }, _viewModel.Items.Where(item => item.CloudListId == "work"));
    }

    [Fact]
    public async Task MoveItemToListAsync_UpdatesListMembershipAndColor()
    {
        var source = new TodoItem
        {
            Title = "工作", CloudListId = "work", CloudListTitle = "工作", CloudListColor = "#E34D4D",
        };
        var target = new TodoItem
        {
            Title = "生活", CloudListId = "life", CloudListTitle = "生活", CloudListColor = "#F2C94C",
        };
        _viewModel.AddItem(source);
        _viewModel.AddItem(target);
        _viewModel.GroupItemsByList = true;
        _viewModel.RefreshCardVisuals();

        Assert.True(await _viewModel.MoveItemToListAsync(source, target, after: true));

        Assert.Equal("life", source.CloudListId);
        Assert.Equal("#F2C94C", source.CloudListColor);
        Assert.Contains((source.Id, "life"), _repository.Moves);
    }

    [Fact]
    public void RestoreListMove_PutsTaskBackInOriginalListAndPosition()
    {
        var workA = new TodoItem { Title = "工作 A", CloudListId = "work", CloudListTitle = "工作", CloudListRank = 0 };
        var workB = new TodoItem { Title = "工作 B", CloudListId = "work", CloudListTitle = "工作", CloudListRank = 0 };
        var workC = new TodoItem { Title = "工作 C", CloudListId = "work", CloudListTitle = "工作", CloudListRank = 0 };
        var life = new TodoItem { Title = "生活", CloudListId = "life", CloudListTitle = "生活", CloudListRank = 1 };
        foreach (var item in new[] { workA, workB, workC, life })
        {
            _viewModel.AddItem(item);
        }

        _viewModel.GroupItemsByList = true;
        _viewModel.RefreshCardVisuals();
        var previous = _viewModel.Items.ToList();
        var workBefore = previous.Where(item => item.CloudListId == "work").ToList();
        var moved = workBefore[1];

        Assert.True(_viewModel.MoveItemToList(moved, life, after: false));
        Assert.True(_viewModel.RestoreListMove(
            moved, "work", "工作", null, 0, previous));

        Assert.Equal("work", moved.CloudListId);
        Assert.Equal(workBefore, _viewModel.Items.Where(item => item.CloudListId == "work"));
        Assert.Equal(new[] { life }, _viewModel.Items.Where(item => item.CloudListId == "life"));
    }

    [Fact]
    public void CloudListOrder_RemovesMovedRootAndKeepsUnknownEntries()
    {
        var next = CloudListOrder.Compose(
            new[] { "removed", "kept", "unknown", "target" },
            new[] { "target", "kept" },
            new HashSet<string> { "removed", "kept", "target" });

        Assert.Equal(new[] { "target", "kept", "unknown" }, next);
    }

    [Fact]
    public void CollapsedTodoLists_PersistInSettings()
    {
        var path = Path.Combine(Path.GetTempPath(), $"todooo-settings-{Guid.NewGuid():N}.json");
        try
        {
            var settings = new SettingsService(path);
            settings.Current.CollapsedTodoListIds = new List<string> { "work", "life" };
            settings.Save();

            var reloaded = new SettingsService(path);

            Assert.Equal(new[] { "work", "life" }, reloaded.Current.CollapsedTodoListIds);
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public void HiddenTodoLists_PersistInSettings()
    {
        var path = Path.Combine(Path.GetTempPath(), $"todooo-settings-{Guid.NewGuid():N}.json");
        try
        {
            var settings = new SettingsService(path);
            settings.Current.HiddenTodoListIds = new List<string> { "work", "life" };
            settings.Save();

            var reloaded = new SettingsService(path);

            Assert.Equal(new[] { "work", "life" }, reloaded.Current.HiddenTodoListIds);
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public void Rename_TrimsAndPersists()
    {
        var item = new TodoItem { Title = "旧标题" };
        _viewModel.AddItem(item);

        _viewModel.Rename(item, "  新标题  ");

        Assert.Equal("新标题", item.Title);
        var reloaded = new MainViewModel(new TodoRepository(_dbPath));
        reloaded.Load();
        Assert.Contains(reloaded.AllItems, x => x.Title == "新标题");
    }

    [Fact]
    public void SetTag_Persists()
    {
        var item = new TodoItem { Title = "上色" };
        _viewModel.AddItem(item);

        _viewModel.SetTag(item, 3);

        Assert.Equal(3, item.TagIndex);
        var reloaded = new MainViewModel(new TodoRepository(_dbPath));
        reloaded.Load();
        Assert.Contains(reloaded.AllItems, x => x.Title == "上色" && x.TagIndex == 3);
    }

    [Fact]
    public void RenameSubtask_TrimsAndPersists()
    {
        var item = new TodoItem { Title = "父任务" };
        _viewModel.AddItem(item);
        _viewModel.AddSubtask(item, "旧子任务");

        var subtask = item.Subtasks[0];
        _viewModel.RenameSubtask(item, subtask, "  新子任务  ");

        Assert.Equal("新子任务", subtask.Title);
        var reloaded = new MainViewModel(new TodoRepository(_dbPath));
        reloaded.Load();
        Assert.Contains(reloaded.AllItems, x => x.Subtasks.Any(s => s.Title == "新子任务"));
    }

    [Fact]
    public void Rename_IgnoresEmptyTitle()
    {
        var item = new TodoItem { Title = "保留" };
        _viewModel.AddItem(item);

        _viewModel.Rename(item, "   ");

        Assert.Equal("保留", item.Title);
    }

    [Fact]
    public void Reschedule_KeepsTimeAndPersists()
    {
        var item = new TodoItem { Title = "周会", DueAt = new DateTime(2026, 1, 5, 14, 30, 0) };
        _viewModel.AddItem(item);

        _viewModel.Reschedule(item, new DateTime(2026, 1, 8));

        Assert.Equal(new DateTime(2026, 1, 8, 14, 30, 0), item.DueAt);
        Assert.False(item.DueNotified);

        var reloaded = new MainViewModel(_repository);
        reloaded.Load();
        Assert.Equal(new DateTime(2026, 1, 8, 14, 30, 0), reloaded.AllItems.Single().DueAt);
    }

    [Fact]
    public void SmartView_TabCountsFollowTheDateAcrossListsAndResetWithoutClearingSearch()
    {
        var now = new DateTime(2026, 12, 23, 10, 0, 0);
        _viewModel.Clock = () => now;
        _viewModel.GroupItemsByList = true;
        var tabs = new[]
        {
            new CloudListTabInfo("work", "工作", null, 0),
            new CloudListTabInfo("home", "个人", null, 1),
        };
        _viewModel.ReplaceCloudTabs(tabs, null);
        _viewModel.SetTabbedListMode(true);
        var review = new TodoItem { Title = "评审", CloudListId = "work", DueAt = now.AddHours(2) };
        review.Subtasks.Add(new SubtaskItem { Title = "核对资料", DueAt = now });
        _viewModel.AddItem(review);
        _viewModel.AddItem(new TodoItem { Title = "归档", CloudListId = "work" });
        _viewModel.AddItem(new TodoItem { Title = "采购", CloudListId = "home", DueAt = now.AddDays(1) });
        _viewModel.AddItem(new TodoItem { Title = "快递", CloudListId = "home", DueAt = now.AddDays(-1) });
        _viewModel.AddItem(new TodoItem { Title = "已完成", CloudListId = "home", DueAt = now, IsDone = true });

        Assert.Equal(new[] { 2, 2 }, _viewModel.CloudTabs.Select(tab => tab.Count));
        _viewModel.ToggleSmartView(SmartView.Today);
        Assert.Equal(new[] { 1, 0 }, _viewModel.CloudTabs.Select(tab => tab.Count));
        Assert.Equal(1, _viewModel.CountSmartView(SmartView.Today));
        _viewModel.SelectCloudList("home");
        Assert.Empty(_viewModel.Items);
        Assert.Equal(new[] { 1, 0 }, _viewModel.CloudTabs.Select(tab => tab.Count));
        _viewModel.ToggleSmartView(SmartView.ThisWeek);
        Assert.Equal(new[] { 1, 1 }, _viewModel.CloudTabs.Select(tab => tab.Count));
        _viewModel.ToggleSmartView(SmartView.Overdue);
        _viewModel.ReplaceCloudTabs(tabs, new[] { "home", "work" });
        Assert.Equal(new[] { 1, 0 }, _viewModel.CloudTabs.Select(tab => tab.Count));
        _viewModel.SetSearch("采购");
        _viewModel.ClearSmartView();
        Assert.Equal("home", _viewModel.SelectedCloudListId);
        Assert.Equal("采购", Assert.Single(_viewModel.Items).Title);
        Assert.Equal(new[] { 2, 2 }, _viewModel.CloudTabs.Select(tab => tab.Count));
    }

    [Fact]
    public void SmartView_TabCountsTrackChangingParentAndSubtaskDates()
    {
        var now = new DateTime(2026, 12, 23, 10, 0, 0);
        _viewModel.Clock = () => now;
        _viewModel.ReplaceCloudTabs(new[] { new CloudListTabInfo("work", "工作", null, 0) }, null);
        _viewModel.SetTabbedListMode(true);
        var tab = Assert.Single(_viewModel.CloudTabs);
        var item = new TodoItem { Title = "出行", CloudListId = tab.Id };
        var ticket = new SubtaskItem { Title = "车票", DueAt = now };
        item.Subtasks.Add(ticket);
        _viewModel.AddItem(item);
        _viewModel.ToggleSmartView(SmartView.Today);

        Assert.Equal(1, tab.Count);
        _viewModel.SetSubtaskDone(item, ticket, true);
        Assert.Equal(0, tab.Count);
        Assert.Empty(_viewModel.Items);
        _viewModel.SetSubtaskDone(item, ticket, false);
        Assert.Equal(1, tab.Count);
        _viewModel.SetSubtaskDue(item, ticket, now.AddDays(1));
        Assert.Equal(0, tab.Count);
        _viewModel.ScheduleAt(item, now);
        Assert.Equal(1, tab.Count);
        _viewModel.ClearDue(item);
        Assert.Equal(0, tab.Count);
        _viewModel.ToggleSmartView(SmartView.Tomorrow);
        Assert.Equal(1, tab.Count);
        _viewModel.DeleteSubtask(item, ticket);
        Assert.Equal(0, tab.Count);
        Assert.Equal(1, _viewModel.ActiveCount);
    }

    [Fact]
    public void NewTodo_UsesOriginalTabAndSavesSubtaskDraftsOnce()
    {
        _viewModel.ReplaceCloudTabs(new[]
        {
            new CloudListTabInfo("work", "工作", "#FF9500", 0),
            new CloudListTabInfo("home", "个人", "#34C759", 1),
        }, null);
        _viewModel.SetTabbedListMode(true);
        _viewModel.SelectCloudList("home");
        var originalTab = _viewModel.SelectedCloudTab!;
        _viewModel.SelectCloudList("work");
        var due = new DateTime(2026, 12, 23, 10, 0, 0);
        var item = originalTab.CreateItem("买菜", due, TodoRecurrence.Weekly, true);
        item.Note = "清单";
        item.SetAppleTags(new[] { "采购" });
        _viewModel.AddItem(item, revealInList: false);
        _viewModel.ApplySubtasks(item, new[] { new SubtaskDraft(0, "牛奶", true), new SubtaskDraft(0, "面包", false) });

        Assert.Empty(_viewModel.Items);
        Assert.Equal("个人", item.CloudListTitle);
        Assert.Equal("#34C759", item.CloudListColor);
        Assert.Equal(1, item.CloudListRank);
        Assert.Equal(1, originalTab.Count);
        Assert.Equal("采购", Assert.Single(item.AppleTags));
        var stored = Assert.Single(_repository.GetAll());
        Assert.Equal("清单", stored.Note);
        Assert.Equal(due, stored.DueAt);
        Assert.Equal(TodoRecurrence.Weekly, stored.Recurrence);
        Assert.True(stored.IsImportant);
        Assert.Equal(new[] { "牛奶", "面包" }, stored.Subtasks.Select(subtask => subtask.Title));
        Assert.All(stored.Subtasks, subtask => Assert.True(subtask.Id > 0));
    }

    [Fact]
    public void SmartView_FiltersByDueDate()
    {
        var clock = new DateTime(2026, 11, 20, 10, 0, 0);
        _viewModel.Clock = () => clock;

        var today = new TodoItem { Title = "今天事", DueAt = clock.Date.AddHours(23) };
        var tomorrow = new TodoItem { Title = "明天事", DueAt = clock.Date.AddDays(1).AddHours(9) };
        var overdue = new TodoItem { Title = "昨天事", DueAt = clock.Date.AddDays(-1).AddHours(9) };
        var noDue = new TodoItem { Title = "无期限" };
        var done = new TodoItem { Title = "完成在今天", DueAt = clock.Date.AddHours(9) };
        _viewModel.AddItem(today);
        _viewModel.AddItem(tomorrow);
        _viewModel.AddItem(overdue);
        _viewModel.AddItem(noDue);
        _viewModel.AddItem(done);
        _viewModel.SetDone(done, true);

        _viewModel.ToggleSmartView(SmartView.Today);
        Assert.Equal(new[] { "今天事" }, _viewModel.Items.Select(x => x.Title));

        _viewModel.ToggleSmartView(SmartView.Tomorrow);
        Assert.Equal(new[] { "明天事" }, _viewModel.Items.Select(x => x.Title));

        _viewModel.ToggleSmartView(SmartView.Overdue);
        Assert.Equal(new[] { "昨天事" }, _viewModel.Items.Select(x => x.Title));

        // 再点一次同一个视图取消筛选。
        _viewModel.ToggleSmartView(SmartView.Overdue);
        Assert.Equal(-1, _viewModel.SelectedSmartView);
        Assert.Equal(5, _viewModel.Items.Count);
    }

    [Fact]
    public void Snooze_ResetsNotificationAndPersists()
    {
        var item = new TodoItem { Title = "开会", DueAt = DateTime.Now.AddMinutes(-1), DueNotified = true };
        _viewModel.AddItem(item);

        _viewModel.Snooze(item, 10);

        Assert.False(item.DueNotified);
        Assert.True(item.SnoozeUntil > DateTime.Now.AddMinutes(9));

        var reloaded = new MainViewModel(_repository);
        reloaded.Load();
        var loaded = reloaded.AllItems.Single();
        Assert.False(loaded.DueNotified);
        Assert.True(loaded.SnoozeUntil > DateTime.Now.AddMinutes(9));
    }

    [Fact]
    public void UpdateSubtask_PersistsNoteAndSearchMatchesNote()
    {
        var item = new TodoItem { Title = "设备报销" };
        _viewModel.AddItem(item);
        _viewModel.AddSubtask(item, "预约会议室");
        var subtask = item.Subtasks[0];

        _viewModel.UpdateSubtask(item, subtask, "预约教室", "13周 周六 100-150人", new DateTime(2026, 11, 20, 13, 0, 0), false);

        var reloaded = new MainViewModel(_repository);
        reloaded.Load();
        var loadedSub = reloaded.AllItems.Single().Subtasks.Single();
        Assert.Equal("预约教室", loadedSub.Title);
        Assert.Equal("13周 周六 100-150人", loadedSub.Note);
        Assert.Equal(new DateTime(2026, 11, 20, 13, 0, 0), loadedSub.DueAt);

        reloaded.SetSearch("100-150");
        Assert.Single(reloaded.Items);
    }

    [Fact]
    public void AddSubtask_ParsesNaturalDueDate()
    {
        var item = new TodoItem { Title = "出差准备" };
        _viewModel.AddItem(item);

        _viewModel.AddSubtask(item, "明天 10:30 买车票");

        var sub = item.Subtasks.Single();
        Assert.Equal("买车票", sub.Title);
        Assert.NotNull(sub.DueAt);
        Assert.Equal(DateTime.Today.AddDays(1).AddHours(10).AddMinutes(30), sub.DueAt);
    }

    [Fact]
    public void RescheduleOverdueToToday_MovesOverdueItemsAndSubtasks()
    {
        var now = new DateTime(2026, 11, 20, 10, 12, 0);
        var pastSameDayFutureTime = new TodoItem
        {
            Title = "逾期但时刻未过",
            DueAt = new DateTime(2026, 11, 18, 15, 0, 0),
        };
        var pastPassedTime = new TodoItem
        {
            Title = "逾期且时刻已过",
            DueAt = new DateTime(2026, 11, 19, 8, 0, 0),
        };
        pastPassedTime.Subtasks.Add(new SubtaskItem
        {
            Title = "逾期子任务",
            DueAt = new DateTime(2026, 11, 19, 9, 0, 0),
        });
        var future = new TodoItem
        {
            Title = "未来任务",
            DueAt = new DateTime(2026, 11, 22, 11, 0, 0),
        };

        _viewModel.AddItem(pastSameDayFutureTime);
        _viewModel.AddItem(pastPassedTime);
        _viewModel.AddItem(future);

        var moved = _viewModel.RescheduleOverdueToToday(now);

        Assert.Equal(3, moved);
        Assert.Equal(new DateTime(2026, 11, 20, 15, 0, 0), pastSameDayFutureTime.DueAt);
        Assert.Equal(new DateTime(2026, 11, 20, 11, 15, 0), pastPassedTime.DueAt);
        Assert.Equal(new DateTime(2026, 11, 20, 11, 15, 0), pastPassedTime.Subtasks[0].DueAt);
        Assert.Equal(new DateTime(2026, 11, 22, 11, 0, 0), future.DueAt);
    }

    [Fact]
    public void RescheduleOverdueToToday_WithSnapshot_CanRestore()
    {
        var now = new DateTime(2026, 11, 20, 10, 0, 0);
        var oldDue = new DateTime(2026, 11, 18, 9, 0, 0);
        var item = new TodoItem { Title = "待还原", DueAt = oldDue };
        _viewModel.AddItem(item);

        var moved = _viewModel.RescheduleOverdueToToday(out var snapshot, now);
        Assert.Equal(1, moved);
        Assert.NotEqual(oldDue, item.DueAt);

        _viewModel.RestoreDueDates(snapshot);
        Assert.Equal(oldDue, item.DueAt);
    }

    [Fact]
    public void Repository_EnsureDailyBackup_CreatesAndRotatesBackups()
    {
        var backupDir = Path.Combine(Path.GetTempPath(), $"todooo-bak-{Guid.NewGuid():N}");
        try
        {
            var repo = new TodoRepository(_dbPath, backupDir);
            repo.Initialize();
            repo.Add(new TodoItem { Title = "备份验证" });

            for (var d = 1; d <= 9; d++)
            {
                repo.EnsureDailyBackup(DateTime.Today.AddDays(d), keepCount: 7);
            }

            var files = Directory.GetFiles(backupDir, "todo-*.db").Select(Path.GetFileName).OrderBy(x => x).ToList();
            Assert.Equal(7, files.Count);
            Assert.Equal($"todo-{DateTime.Today.AddDays(3):yyyyMMdd}.db", files[0]);
            Assert.Equal($"todo-{DateTime.Today.AddDays(9):yyyyMMdd}.db", files[^1]);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(backupDir))
            {
                Directory.Delete(backupDir, recursive: true);
            }
        }
    }

    [Fact]
    public void Mutations_RaiseDataChangedForCalendarSync()
    {
        var item = new TodoItem { Title = "同步事件" };
        _viewModel.AddItem(item);

        var count = 0;
        _viewModel.DataChanged += (_, _) => count++;
        _viewModel.SetDone(item, true);
        _viewModel.Rename(item, "新名称");

        Assert.Equal(2, count);
    }
}

internal sealed class ListMoveRepository(string databasePath) : TodoRepository(databasePath)
{
    public List<(long Id, string TargetListId)> Moves { get; } = new();

    public override bool MoveToList(TodoItem item, string targetListId)
    {
        Moves.Add((item.Id, targetListId));
        return true;
    }
}

internal sealed class ManualRemovalScheduler
{
    private readonly List<Entry> _entries = new();

    public TimeSpan? LastDelay { get; private set; }

    public bool Fired { get; private set; }

    public IDisposable Schedule(TimeSpan delay, Action action)
    {
        LastDelay = delay;
        var entry = new Entry(action);
        _entries.Add(entry);
        return new Registration(entry);
    }

    public void FirePending()
    {
        var pending = _entries.ToArray();
        _entries.Clear();
        foreach (var entry in pending)
        {
            if (!entry.Cancelled)
            {
                Fired = true;
                entry.Action();
            }
        }
    }

    private sealed class Entry(Action action)
    {
        public Action Action { get; } = action;

        public bool Cancelled { get; set; }
    }

    private sealed class Registration(Entry entry) : IDisposable
    {
        public void Dispose() => entry.Cancelled = true;
    }
}
