using System.Text.Json;
using ToDooo.Cli;
using ToDooo.Models;
using ToDooo.Services;
using ToDooo.Services.Cli;
using ToDooo.ViewModels;
using Xunit;

namespace ToDooo.Tests;

/// <summary>
/// td 的命令语义。管道和进程不好在单测里拉起来，但"一条命令到底做了什么"必须能回归——
/// 这里是 agent 唯一的写入口，写坏了不会有异常，只会安静地少一条待办。
/// </summary>
public sealed class CliCommandsTests : IDisposable
{
    private readonly string _dbPath =
        Path.Combine(Path.GetTempPath(), $"todooo-cli-test-{Guid.NewGuid():N}.db");

    private readonly TodoRepository _repository;
    private readonly MainViewModel _viewModel;
    private readonly CliCommands _cli;

    public CliCommandsTests()
    {
        _repository = new TodoRepository(_dbPath);
        _repository.Initialize();
        _viewModel = new MainViewModel(_repository);
        _viewModel.Load();
        _cli = new CliCommands(
            _viewModel,
            index => $"标签{index}",
            calendarSync: null,
            appVersion: "0.0.0-test");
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
    public void Add_ReturnsPersistedIdAndShowsUpInList()
    {
        var added = Add("交周报", ("due", "2026-12-12 09:00"));

        Assert.True(added.Id > 0);
        Assert.Equal("交周报", added.Title);
        Assert.StartsWith("2026-12-12T09:00", added.Due!);

        var list = Assert.IsType<TodoListDto>(Run(Request("todo.list")));
        var only = Assert.Single(list.Todos);
        Assert.Equal(added.Id, only.Id);
    }

    [Fact]
    public void Add_DoesNotYankTheUserBackToTheAllView()
    {
        _viewModel.SetFilter(TodoFilter.Important);

        Add("从命令行来的");

        // 命令行插入不该改变用户正在看的筛选。
        Assert.Equal(TodoFilter.Important, _viewModel.Filter);
        Assert.DoesNotContain(_viewModel.Items, item => item.Title == "从命令行来的");
        Assert.Contains(_viewModel.AllItems, item => item.Title == "从命令行来的");
    }

    [Fact]
    public void Update_ChangesOnlyTheGivenFields()
    {
        var added = Add("原标题", ("note", "原备注"));

        var updated = Assert.IsType<TodoResultDto>(Run(Request("todo.update", new Dictionary<string, object?>
        {
            ["id"] = added.Id,
            ["title"] = "新标题",
        }))).Todo;

        Assert.Equal("新标题", updated.Title);
        Assert.Equal("原备注", updated.Note);
    }

    [Fact]
    public void Tag_AcceptsNewNamesFiltersAndSupportsIncrementalEdits()
    {
        var added = Add("带新标签的任务", ("tag", "全新标签, #紧急"));
        Assert.Equal(new[] { "全新标签", "紧急" }, added.Tags);

        var filtered = Assert.IsType<TodoListDto>(Run(Request("todo.list", new Dictionary<string, object?>
        {
            ["tag"] = new object[] { "紧急", "全新标签" },
        })));
        Assert.Single(filtered.Todos);

        Assert.Empty(Assert.IsType<TodoListDto>(Run(Request("todo.list", new Dictionary<string, object?>
        {
            ["tag"] = "不存在的标签",
        }))).Todos);

        var updated = Assert.IsType<TodoResultDto>(Run(Request("todo.update", new Dictionary<string, object?>
        {
            ["id"] = added.Id,
            ["add-tag"] = "新追加",
            ["remove-tag"] = "#紧急",
        }))).Todo;
        Assert.Equal(new[] { "全新标签", "新追加" }, updated.Tags);

        var replaced = Assert.IsType<TodoResultDto>(Run(Request("todo.update", new Dictionary<string, object?>
        {
            ["id"] = added.Id,
            ["tag"] = "替换后",
        }))).Todo;
        Assert.Equal(new[] { "替换后" }, replaced.Tags);

        var cleared = Assert.IsType<TodoResultDto>(Run(Request("todo.update", new Dictionary<string, object?>
        {
            ["id"] = added.Id,
            ["tag"] = "",
        }))).Todo;
        Assert.Empty(cleared.Tags);
    }

    [Fact]
    public void Tag_RejectsInvalidCharactersAndBareSwitch()
    {
        var invalid = Assert.Throws<CliException>(() => Add("坏标签", ("tag", "bad/tag")));
        Assert.Equal(CliErrorCodes.InvalidInput, invalid.Code);

        var bare = Assert.Throws<CliException>(() => Add("裸开关", ("tag", true)));
        Assert.Equal(CliErrorCodes.Usage, bare.Code);
    }

    [Fact]
    public void ColorTag_RemainsAvailableSeparately()
    {
        var added = Add("颜色标签", ("color-tag", "2"));
        Assert.Equal(2, added.Tag);

        var filtered = Assert.IsType<TodoListDto>(Run(Request("todo.list", new Dictionary<string, object?>
        {
            ["color-tag"] = "2",
        })));
        Assert.Single(filtered.Todos);
    }

    [Fact]
    public void Subtask_SupportsAppleTags()
    {
        var parent = Add("父任务");
        var withSubtask = Assert.IsType<TodoResultDto>(Run(Request("todo.subtask.add", new Dictionary<string, object?>
        {
            ["todo"] = parent.Id,
            ["title"] = "子任务",
            ["tag"] = "子标签",
        }))).Todo;
        Assert.Equal(new[] { "子标签" }, Assert.Single(withSubtask.Subtasks).Tags);

        var updated = Assert.IsType<TodoResultDto>(Run(Request("todo.subtask.update", new Dictionary<string, object?>
        {
            ["todo"] = parent.Id,
            ["index"] = 1,
            ["tag"] = "新子标签",
        }))).Todo;
        Assert.Equal(new[] { "新子标签" }, Assert.Single(updated.Subtasks).Tags);
    }

    [Fact]
    public void Done_ThenUndone_TogglesTheSameItem()
    {
        var added = Add("打勾");

        var done = Assert.IsType<TodoResultDto>(Run(Request("todo.done", new Dictionary<string, object?>
        {
            ["id"] = added.Id,
        }))).Todo;
        Assert.True(done.Done);

        var undone = Assert.IsType<TodoResultDto>(Run(Request("todo.undone", new Dictionary<string, object?>
        {
            ["id"] = added.Id,
        }))).Todo;
        Assert.False(undone.Done);
    }

    [Fact]
    public void Delete_NeedsExplicitConfirmation()
    {
        var added = Add("别乱删");

        var exception = Assert.Throws<CliException>(() =>
            Run(Request("todo.delete", new Dictionary<string, object?> { ["id"] = added.Id })));
        Assert.Equal(CliErrorCodes.Confirm, exception.Code);
        Assert.Single(_viewModel.AllItems);

        Run(Request("todo.delete", new Dictionary<string, object?>
        {
            ["id"] = added.Id,
            ["force"] = true,
        }));
        Assert.Empty(_viewModel.AllItems);
    }

    [Fact]
    public void UnknownCommand_IsReportedInsteadOfIgnored()
    {
        var exception = Assert.Throws<CliException>(() => Run(Request("todo.explode")));
        Assert.Equal(CliErrorCodes.Unsupported, exception.Code);
    }

    [Fact]
    public void MissingTodo_IsNotFoundNotASilentSuccess()
    {
        var exception = Assert.Throws<CliException>(() =>
            Run(Request("todo.done", new Dictionary<string, object?> { ["id"] = 99999L })));
        Assert.Equal(CliErrorCodes.NotFound, exception.Code);
    }

    [Fact]
    public void Status_CountsOpenAndDoneItems()
    {
        Add("没做完的");
        var done = Add("做完的");
        Run(Request("todo.done", new Dictionary<string, object?> { ["id"] = done.Id }));

        var status = Assert.IsType<StatusDto>(Run(Request("status")));

        Assert.True(status.Running);
        Assert.Equal(2, status.TodoTotal);
        Assert.Equal(1, status.TodoOpen);
        Assert.Equal(1, status.TodoDone);
    }

    [Fact]
    public void SameDedupeKeyTwice_LeavesOneTodo()
    {
        var first = Assert.IsType<TodoResultDto>(Run(Request("todo.add", new Dictionary<string, object?>
        {
            ["title"] = "交周报",
            ["dedupe-key"] = "agent-42",
        })));
        Assert.False(first.Deduplicated);

        // agent 超时重试：同一把键再写一次，应该拿回原来那条，而不是多一条。
        var second = Assert.IsType<TodoResultDto>(Run(Request("todo.add", new Dictionary<string, object?>
        {
            ["title"] = "交周报",
            ["dedupe-key"] = "agent-42",
        })));

        Assert.True(second.Deduplicated);
        Assert.Equal(first.Todo.Id, second.Todo.Id);
        Assert.Single(_viewModel.AllItems);
    }

    [Fact]
    public void Subtask_AddThenDone_UsesOneBasedIndex()
    {
        var parent = Add("写周报");

        Run(Request("todo.subtask.add", new Dictionary<string, object?>
        {
            ["todo"] = parent.Id,
            ["title"] = "收集数据",
        }));
        Run(Request("todo.subtask.add", new Dictionary<string, object?>
        {
            ["todo"] = parent.Id,
            ["title"] = "写正文",
        }));

        var afterDone = Assert.IsType<TodoResultDto>(Run(Request("todo.subtask.done", new Dictionary<string, object?>
        {
            ["todo"] = parent.Id,
            ["index"] = 2L,
        })));

        Assert.Equal(2, afterDone.Todo.Subtasks.Count);
        Assert.False(afterDone.Todo.Subtasks[0].Done);
        Assert.True(afterDone.Todo.Subtasks[1].Done);
    }

    [Fact]
    public void Subtask_AddAndUpdate_SupportAllFields()
    {
        var parent = Add("项目发布");

        var afterAdd = Assert.IsType<TodoResultDto>(Run(Request("todo.subtask.add", new Dictionary<string, object?>
        {
            ["todo"] = parent.Id,
            ["title"] = "核对清单",
            ["due"] = "2026-12-12 10:00",
            ["note"] = "先核对版本号",
            ["done"] = true,
        })));

        var sub = Assert.Single(afterAdd.Todo.Subtasks);
        Assert.Equal("核对清单", sub.Title);
        Assert.Equal("先核对版本号", sub.Note);
        Assert.StartsWith("2026-12-12T10:00", sub.Due!);
        Assert.True(sub.Done);

        var afterUpdate = Assert.IsType<TodoResultDto>(Run(Request("todo.subtask.update", new Dictionary<string, object?>
        {
            ["todo"] = parent.Id,
            ["index"] = 1L,
            ["title"] = "最终核对",
            ["note"] = "已双人复核",
            ["clear-due"] = true,
            ["done"] = false,
        })));

        var updated = Assert.Single(afterUpdate.Todo.Subtasks);
        Assert.Equal("最终核对", updated.Title);
        Assert.Equal("已双人复核", updated.Note);
        Assert.Null(updated.Due);
        Assert.False(updated.Done);
    }

    [Fact]
    public void SubtaskIndexOutOfRange_IsNotFound()
    {
        var parent = Add("只有一条");
        Run(Request("todo.subtask.add", new Dictionary<string, object?>
        {
            ["todo"] = parent.Id,
            ["title"] = "唯一一条",
        }));

        var exception = Assert.Throws<CliException>(() =>
            Run(Request("todo.subtask.done", new Dictionary<string, object?>
            {
                ["todo"] = parent.Id,
                ["index"] = 5L,
            })));

        Assert.Equal(CliErrorCodes.NotFound, exception.Code);
    }

    [Fact]
    public void CalendarCommands_WithoutService_SaySoInsteadOfCrashing()
    {
        var exception = Assert.Throws<CliException>(() => Run(Request("cal.calendars")));
        Assert.Equal(CliErrorCodes.Unsupported, exception.Code);
    }

    [Fact]
    public void Schema_DescribesEveryCommandWithAUsageLine()
    {
        var schema = Assert.IsType<SchemaDto>(Run(Request("schema")));

        Assert.NotEmpty(schema.Commands);
        Assert.Equal("ToDooo2", schema.App);
        Assert.All(schema.Commands, command => Assert.False(string.IsNullOrWhiteSpace(command.Usage)));
        Assert.Contains(schema.Commands, command => command.Cmd == "cal.add");
    }

    [Fact]
    public async Task Lists_AreReturnedAndCanBeManaged()
    {
        var gateway = new FakeReminderListGateway();
        var changed = 0;
        string? deleted = null;
        var cli = new CliCommands(
            _viewModel,
            index => $"标签{index}",
            calendarSync: null,
            appVersion: "0.0.0-test",
            reminderLists: gateway,
            reminderListsChanged: () => changed++,
            reminderListDeleted: id => deleted = id);

        var listed = Assert.IsType<ReminderListCollectionDto>(
            await cli.HandleAsync(Request("lists"), CancellationToken.None));
        Assert.Equal(2, listed.Lists.Count);
        Assert.Equal("List/1", listed.DefaultList);
        Assert.True(listed.Lists[0].IsDefault);

        var created = Assert.IsType<ReminderListCollectionDto>(
            await cli.HandleAsync(Request("lists.add", new Dictionary<string, object?>
            {
                ["title"] = "学习",
                ["color"] = "green",
            }), CancellationToken.None));
        Assert.Contains(created.Lists, list => list.Title == "学习");
        Assert.True(changed > 0);

        var updated = Assert.IsType<ReminderListCollectionDto>(
            await cli.HandleAsync(Request("lists.update", new Dictionary<string, object?>
            {
                ["id"] = "工作",
                ["title"] = "工作2",
                ["color"] = "red",
            }), CancellationToken.None));
        Assert.Contains(updated.Lists, list => list.Title == "工作2" && list.ColorKey == "red");

        var confirm = await Assert.ThrowsAsync<CliException>(() =>
            cli.HandleAsync(Request("lists.delete", new Dictionary<string, object?>
            {
                ["id"] = "List/1",
            }), CancellationToken.None));
        Assert.Equal(CliErrorCodes.Confirm, confirm.Code);
        Assert.Null(deleted);

        var deletedResult = Assert.IsType<ReminderListDeleteDto>(
            await cli.HandleAsync(Request("lists.delete", new Dictionary<string, object?>
            {
                ["id"] = "List/1",
                ["force"] = true,
            }), CancellationToken.None));
        Assert.True(deletedResult.Deleted);
        Assert.Equal("List/1", deleted);
        Assert.DoesNotContain(gateway.Lists, list => list.Id == "List/1");
    }

    [Fact]
    public async Task AddTodo_WithListWritesTheListAndListFilterUsesIt()
    {
        var gateway = new FakeReminderListGateway();
        var cli = new CliCommands(
            _viewModel,
            index => $"标签{index}",
            calendarSync: null,
            appVersion: "0.0.0-test",
            reminderLists: gateway);

        var added = Assert.IsType<TodoResultDto>(await cli.HandleAsync(Request("todo.add", new Dictionary<string, object?>
        {
            ["title"] = "写周报",
            ["list"] = "生活",
        }), CancellationToken.None)).Todo;
        Assert.Equal("List/2", added.ListId);
        Assert.Equal("生活", added.ListTitle);
        Assert.Equal("List/2", _viewModel.AllItems.Single().CloudListId);

        await cli.HandleAsync(Request("todo.add", new Dictionary<string, object?>
        {
            ["title"] = "没有列表的",
        }), CancellationToken.None);

        var filtered = Assert.IsType<TodoListDto>(await cli.HandleAsync(Request("todo.list", new Dictionary<string, object?>
        {
            ["list"] = "生活",
        }), CancellationToken.None));
        var only = Assert.Single(filtered.Todos);
        Assert.Equal("写周报", only.Title);
    }

    [Fact]
    public async Task AddTodo_WithUnknownOrAmbiguousListFailsClearly()
    {
        var gateway = new FakeReminderListGateway();
        gateway.Lists.Add(new ReminderListDto
        {
            Id = "List/3",
            Title = "工作",
        });
        var cli = new CliCommands(
            _viewModel,
            index => $"标签{index}",
            calendarSync: null,
            appVersion: "0.0.0-test",
            reminderLists: gateway);

        var ambiguous = await Assert.ThrowsAsync<CliException>(() =>
            cli.HandleAsync(Request("todo.add", new Dictionary<string, object?>
            {
                ["title"] = "x",
                ["list"] = "工作",
            }), CancellationToken.None));
        Assert.Equal(CliErrorCodes.InvalidInput, ambiguous.Code);

        var missing = await Assert.ThrowsAsync<CliException>(() =>
            cli.HandleAsync(Request("todo.add", new Dictionary<string, object?>
            {
                ["title"] = "x",
                ["list"] = "不存在",
            }), CancellationToken.None));
        Assert.Equal(CliErrorCodes.NotFound, missing.Code);
    }

    [Fact]
    public async Task AddTodo_WithListWithoutGatewaySaysUnsupported()
    {
        var exception = await Assert.ThrowsAsync<CliException>(() =>
            _cli.HandleAsync(Request("todo.add", new Dictionary<string, object?>
            {
                ["title"] = "x",
                ["list"] = "工作",
            }), CancellationToken.None));
        Assert.Equal(CliErrorCodes.Unsupported, exception.Code);
    }

    [Fact]
    public async Task UpdateTodo_WithListMovesTheTodoToTheOtherList()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"todooo-cli-move-{Guid.NewGuid():N}.db");
        var repository = new MovableTodoRepository(dbPath);
        repository.Initialize();
        try
        {
            var viewModel = new MainViewModel(repository);
            viewModel.Load();
            var gateway = new FakeReminderListGateway();
            var cli = new CliCommands(
                viewModel,
                index => $"标签{index}",
                calendarSync: null,
                appVersion: "0.0.0-test",
                reminderLists: gateway);

            var added = Assert.IsType<TodoResultDto>(
                await cli.HandleAsync(Request("todo.add", new Dictionary<string, object?>
                {
                    ["title"] = "搬家",
                }), CancellationToken.None)).Todo;

            var moved = Assert.IsType<TodoResultDto>(
                await cli.HandleAsync(Request("todo.update", new Dictionary<string, object?>
                {
                    ["id"] = added.Id,
                    ["list"] = "生活",
                }), CancellationToken.None)).Todo;
            Assert.Equal("List/2", moved.ListId);
            Assert.Equal("生活", moved.ListTitle);
            Assert.Equal("List/2", viewModel.AllItems.Single().CloudListId);
            Assert.Equal("List/2", repository.LastMovedListId);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (var file in new[] { dbPath, dbPath + "-wal", dbPath + "-shm" })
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
    }

    private TodoDto Add(string title, params (string Key, object? Value)[] extra)
    {
        var args = new Dictionary<string, object?> { ["title"] = title };
        foreach (var (key, value) in extra)
        {
            args[key] = value;
        }

        return Assert.IsType<TodoResultDto>(Run(Request("todo.add", args))).Todo;
    }

    private object? Run(CliRequest request) =>
        _cli.HandleAsync(request, CancellationToken.None).GetAwaiter().GetResult();

    private static CliRequest Request(string cmd, Dictionary<string, object?>? args = null)
    {
        var values = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in args ?? new Dictionary<string, object?>())
        {
            values[key] = value is null
                ? JsonSerializer.SerializeToElement((object?)null, CliProtocol.Json)
                : JsonSerializer.SerializeToElement(value, value.GetType(), CliProtocol.Json);
        }

        return new CliRequest { Cmd = cmd, Args = values };
    }

    private sealed class MovableTodoRepository(string databasePath) : TodoRepository(databasePath)
    {
        public string? LastMovedListId { get; private set; }

        public override Task<bool> MoveToListAsync(
            TodoItem item,
            string targetListId,
            CancellationToken token = default)
        {
            LastMovedListId = targetListId;
            return Task.FromResult(true);
        }

        public override bool MoveToList(TodoItem item, string targetListId)
        {
            LastMovedListId = targetListId;
            return true;
        }
    }

    private sealed class FakeReminderListGateway : IReminderListGateway
    {
        public List<ReminderListDto> Lists { get; } = new()
        {
            new ReminderListDto
            {
                Id = "List/1",
                Title = "工作",
                Color = "#FF3B30",
                ColorKey = "red",
                ColorName = "红色",
                OpenCount = 2,
                TotalCount = 5,
                Position = 0,
                IsDefault = true,
            },
            new ReminderListDto
            {
                Id = "List/2",
                Title = "生活",
                Color = "#34C759",
                ColorKey = "green",
                ColorName = "绿色",
                OpenCount = 1,
                TotalCount = 3,
                Position = 1,
            },
        };

        public Task<ReminderListCollectionDto> GetListsAsync(CancellationToken token = default) =>
            Task.FromResult(Snapshot());

        public Task<ReminderListCollectionDto> CreateListAsync(
            string title,
            string? color,
            CancellationToken token = default)
        {
            Lists.Add(new ReminderListDto
            {
                Id = "List/" + (Lists.Count + 1),
                Title = title,
                ColorKey = string.IsNullOrWhiteSpace(color) ? "blue" : color,
                Position = Lists.Count,
            });
            return Task.FromResult(Snapshot());
        }

        public Task<ReminderListCollectionDto> UpdateListAsync(
            string id,
            string? title,
            string? color,
            CancellationToken token = default)
        {
            var list = Assert.Single(Lists, item => item.Id == id);
            if (title is not null)
            {
                list.Title = title;
            }

            if (color is not null)
            {
                list.ColorKey = color;
            }

            return Task.FromResult(Snapshot());
        }

        public Task<ReminderListCollectionDto> DeleteListAsync(string id, CancellationToken token = default)
        {
            Lists.RemoveAll(item => string.Equals(item.Id, id, StringComparison.Ordinal));
            return Task.FromResult(Snapshot());
        }

        private ReminderListCollectionDto Snapshot() => new()
        {
            Lists = Lists.ToList(),
            DefaultList = Lists.FirstOrDefault()?.Id,
        };
    }
}
