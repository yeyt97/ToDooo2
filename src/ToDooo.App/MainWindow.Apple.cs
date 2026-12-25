using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using ToDooo.Models;
using ToDooo.Services.ICloud;
using Windows.UI;

namespace ToDooo;

public sealed partial class MainWindow
{
    private bool _appleShowCompleted;
    private bool _icloudSyncRunning;
    private bool _icloudSyncFailed;
    private string _icloudSyncFailureMessage = string.Empty;
    private bool _appleReloadDeferred;
    private bool _appleAutoSyncTickRunning;
    private DateTimeOffset? _lastAppleAutoSyncAttemptUtc;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _appleAutoSyncTimer;
    private bool _logoHovered;
    private AppleTodoRepository AppleRepository => (AppleTodoRepository)_repository;

    private const int AppleAutoSyncStartupDelaySeconds = 25;

    private void ConfigureAppleList()
    {
        ViewModel.SetHideCompleted(true);
        AppleRepository.SelectedList = null;
        ViewModel.GroupItemsByList = true;
        ViewModel.RestoreCollapsedCloudLists(_settings.Current.CollapsedTodoListIds);
        ViewModel.RestoreHiddenCloudLists(_settings.Current.HiddenTodoListIds);
        RefreshCloudTabs();
        ViewModel.SetTabbedListMode(true);
        // Keep the original list scroll and live input untouched when a periodic sync finds no change.
        AppleRepository.Service.EventReceived += (name, data) =>
        {
            if (name is not ("sync_started" or "sync_finished" or "sync_error" or "sync_warning")) return;
            var payload = data.Clone();
            _dispatcher.TryEnqueue(() => HandleAppleSyncEvent(name, payload));
        };

        Activated += MainWindow_AppleAutoSyncActivated;
        Helpers.InlineTitleEditor.EditingEnded += OnInlineTitleEditingEnded;
        ScheduleReminderAutoSync(immediate: true);
    }

    private void OnInlineTitleEditingEnded()
    {
        _dispatcher.TryEnqueue(FlushDeferredAppleReload);
    }

    /// <summary>
    /// 按设置间隔后台自动拉取 iCloud 提醒事项；0 表示不定时拉取（切回窗口时仍会按需补拉）。
    /// </summary>
    private void ScheduleReminderAutoSync(bool immediate = false)
    {
        _appleAutoSyncTimer ??= _dispatcher.CreateTimer();
        _appleAutoSyncTimer.Stop();

        var minutes = ReminderAutoSyncPolicy.NormalizeMinutes(_settings.Current.ReminderRefreshMinutes);
        if (minutes <= 0)
        {
            return;
        }

        _appleAutoSyncTimer.Interval = immediate
            ? TimeSpan.FromSeconds(AppleAutoSyncStartupDelaySeconds)
            : TimeSpan.FromMinutes(minutes);
        _appleAutoSyncTimer.IsRepeating = false;
        _appleAutoSyncTimer.Tick -= ReminderAutoSyncTimer_Tick;
        _appleAutoSyncTimer.Tick += ReminderAutoSyncTimer_Tick;
        _appleAutoSyncTimer.Start();
    }

    private async void ReminderAutoSyncTimer_Tick(
        Microsoft.UI.Dispatching.DispatcherQueueTimer sender,
        object args)
    {
        await RunAutomaticAppleSyncAsync();
        ScheduleReminderAutoSync();
    }

    private void MainWindow_AppleAutoSyncActivated(object sender, WindowActivatedEventArgs e)
    {
        if (e.WindowActivationState == WindowActivationState.Deactivated)
        {
            return;
        }

        if (!ReminderAutoSyncPolicy.ShouldSyncOnActivation(
                DateTimeOffset.UtcNow,
                _lastAppleAutoSyncAttemptUtc,
                ReminderAutoSyncPolicy.ActivationThrottle))
        {
            return;
        }

        _ = RunAutomaticAppleSyncAsync();
    }

    private async Task RunAutomaticAppleSyncAsync()
    {
        if (AppleRepository.Service.IsLocalDemo || _appleAutoSyncTickRunning)
        {
            return;
        }

        _appleAutoSyncTickRunning = true;
        _lastAppleAutoSyncAttemptUtc = DateTimeOffset.UtcNow;
        try
        {
            var auth = await AppleRepository.Service.GetAuthStateAsync();
            if (!ReminderAutoSyncPolicy.CanAutoSync(
                    AppleRepository.Service.IsLocalDemo,
                    auth.Authenticated,
                    auth.Restoring,
                    auth.SignedOut))
            {
                // 未登录、会话恢复中或需要重新验证时不强行触发；恢复后由下次定时或激活补拉。
                return;
            }

            await AppleRepository.Service.CallAsync("sync", new JsonObject
            {
                ["automatic"] = true,
            });
        }
        catch (Exception exception)
        {
            App.LogMessage($"reminder auto sync skipped: {exception.Message}");
        }
        finally
        {
            _appleAutoSyncTickRunning = false;
        }
    }

    private void HandleAppleSyncEvent(string name, JsonElement data)
    {
        if (name == "sync_started")
        {
            _icloudSyncRunning = true;
            _icloudSyncFailed = false;
            _icloudSyncFailureMessage = string.Empty;
            UpdateCloudSyncStatus();
            return;
        }

        _icloudSyncRunning = false;
        if (name is "sync_error" or "sync_warning")
        {
            _icloudSyncFailed = true;
            _icloudSyncFailureMessage = DescribeSyncFailure(data);
            App.LogMessage($"reminder sync {name}: {data.GetRawText()}");
            UpdateCloudSyncStatus();
            return;
        }

        if (name != "sync_finished")
        {
            return;
        }

        _icloudSyncFailed = false;
        _icloudSyncFailureMessage = string.Empty;
        UpdateCloudSyncStatus();
        if (_cloudReorderInProgress || ViewModel.TabComposerActive || _editor is not null)
        {
            _appleReloadDeferred = true;
            return;
        }

        if (HasTransientListEditing)
        {
            _appleReloadDeferred = true;
            return;
        }

        if (AppleRepository.HasChanges())
        {
            ReloadAppleList();
        }
    }

    private void FlushDeferredAppleReload()
    {
        if (!_appleReloadDeferred || _cloudReorderInProgress || ViewModel.TabComposerActive || _editor is not null)
        {
            return;
        }

        if (HasTransientListEditing)
        {
            return;
        }

        _appleReloadDeferred = false;
        if (AppleRepository.HasChanges())
        {
            ReloadAppleList();
        }
    }

    private bool HasTransientListEditing =>
        Helpers.InlineTitleEditor.ActiveTitle is not null ||
        _subtaskAddBox is not null ||
        _subtaskEditor is not null ||
        _contextMenuOpen;

    private void UpdateCloudSyncStatus()
    {
        var active = _icloudSyncRunning || _cloudReorderInProgress;
        var failed = !active && _icloudSyncFailed;
        var tooltip = active
            ? (_cloudReorderInProgress ? "正在同步列表…" : "正在同步…")
            : failed
                ? (_icloudSyncFailureMessage.Length > 0
                    ? $"同步失败：{_icloudSyncFailureMessage}\n点击重试"
                    : "同步失败，点击重试")
                : "同步提醒事项";
        AutomationProperties.SetName(SyncStatusButton,
            active ? "正在同步提醒事项" : failed ? "同步失败，点击重试" : "同步提醒事项");
        ToolTipService.SetToolTip(SyncStatusButton, tooltip);
        UpdateLogoSyncVisual(active);

        var visual = ElementCompositionPreview.GetElementVisual(SyncStatusSpinnerHost);
        if (!active || !Helpers.Motion.Enabled)
        {
            visual.StopAnimation("RotationAngleInDegrees");
            visual.RotationAngleInDegrees = 0f;
            return;
        }

        visual.CenterPoint = new Vector3(8f, 8f, 0);
        var spin = visual.Compositor.CreateScalarKeyFrameAnimation();
        spin.Duration = TimeSpan.FromMilliseconds(900);
        spin.InsertKeyFrame(0f, 0f);
        spin.InsertKeyFrame(1f, 360f);
        spin.IterationBehavior = Microsoft.UI.Composition.AnimationIterationBehavior.Forever;
        visual.StartAnimation("RotationAngleInDegrees", spin);
    }

    private void SyncLogo_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _logoHovered = true;
        UpdateLogoSyncVisual(_icloudSyncRunning || _cloudReorderInProgress);
    }

    private void SyncLogo_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        _logoHovered = false;
        UpdateLogoSyncVisual(_icloudSyncRunning || _cloudReorderInProgress);
    }

    private void UpdateLogoSyncVisual(bool active)
    {
        var failed = !active && _icloudSyncFailed;
        var showSpinner = active || (!failed && _logoHovered);
        LogoMark.Visibility = showSpinner || failed ? Visibility.Collapsed : Visibility.Visible;
        SyncStatusSpinnerHost.Visibility = showSpinner ? Visibility.Visible : Visibility.Collapsed;
        SyncFailureIcon.Visibility = failed ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string DescribeSyncFailure(JsonElement data)
    {
        try
        {
            if (data.ValueKind == JsonValueKind.Object)
            {
                foreach (var key in new[] { "message", "detail", "error" })
                {
                    if (data.TryGetProperty(key, out var value) &&
                        value.ValueKind == JsonValueKind.String &&
                        value.GetString()?.Trim() is { Length: > 0 } text)
                    {
                        return text.Length > 160 ? text[..160] + "…" : text;
                    }
                }
            }
        }
        catch (Exception)
        {
            // 事件数据异常时仍显示通用失败提示。
        }

        return string.Empty;
    }

    private void ReloadAppleList()
    {
        ViewModel.GroupItemsByList = true;
        ViewModel.ReloadInPlace();
        RefreshCloudTabs();
        RestoreExpandedSubtasks();
        UpdateFilterVisuals();
    }

    private void RefreshTodoListsFromSettings()
    {
        _dispatcher.TryEnqueue(() =>
        {
            ReloadAppleList();
            _settingsWindow?.RefreshTodoListOptions();
        });
    }

    /// <summary>CLI 删除提醒列表后，把只属于这个列表的本地界面状态一起清掉。</summary>
    private void HandleReminderListDeleted(string listId)
    {
        _settings.Current.HiddenTodoListIds?.RemoveAll(id =>
            string.Equals(id, listId, StringComparison.Ordinal));
        _settings.Current.CollapsedTodoListIds?.RemoveAll(id =>
            string.Equals(id, listId, StringComparison.Ordinal));
        _settings.Current.TodoTabOrder?.RemoveAll(id =>
            string.Equals(id, listId, StringComparison.Ordinal));
        _settings.Current.CalendarHiddenTodoListIds?.RemoveAll(id =>
            string.Equals(id, listId, StringComparison.Ordinal));
        _settings.Save();
        RefreshTodoListsFromSettings();
    }

    private IReadOnlyList<Views.TodoListOption> GetTodoListOptions()
    {
        var options = new List<Views.TodoListOption>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var list in AppleRepository.Lists.OfType<JsonObject>())
        {
            if (list["is_group"]?.GetValue<bool>() == true)
            {
                continue;
            }

            var id = AppleTodoRepository.Text(list, "id");
            if (id.Length == 0 || !seen.Add(id))
            {
                continue;
            }

            var title = AppleTodoRepository.Text(list, "title");
            options.Add(new Views.TodoListOption(id, title.Length == 0 ? "未命名列表" : title));
        }

        return options;
    }

    internal static Brush? ParseAppleBrush(string? hex)
    {
        var value = hex?.TrimStart('#');
        if (value is null || value.Length is not (6 or 8) || !uint.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var n)) return null;
        return new SolidColorBrush(value.Length == 6 ? Color.FromArgb(255, (byte)(n >> 16), (byte)(n >> 8), (byte)n)
            : Color.FromArgb((byte)n, (byte)(n >> 24), (byte)(n >> 16), (byte)(n >> 8)));
    }

    private void BackgroundMenu_Opening(object sender, object e)
    {
        _contextMenuOpen = true;
        CancelDockRetract();
        BackgroundCompletedMenuItem.Visibility = Helpers.Bind.VisibleWhen(ViewModel.Filter == ViewModels.TodoFilter.All);
        BackgroundCompletedMenuItem.Text = _appleShowCompleted ? "隐藏已完成" : "显示已完成";
        BackgroundSubtasksMenuItem.Text = ViewModel.SubtasksToggleText;
        BackgroundSubtasksMenuItem.Visibility = ViewModel.HasVisibleSubtasks
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void BackgroundMenu_Closed(object sender, object e)
    {
        _contextMenuOpen = false;
        DispatcherQueue.TryEnqueue(FlushDeferredAppleReload);
    }

    private void BackgroundCompleted_Click(object sender, RoutedEventArgs e)
    {
        ClearMultiSelection();
        _appleShowCompleted = !_appleShowCompleted;
        ViewModel.SetHideCompleted(!_appleShowCompleted);
        UpdateListActions();
        Helpers.Motion.Enter(TodoContentHost, vertical: 4);
    }

    private void BackgroundSubtasks_Click(object sender, RoutedEventArgs e)
    {
        var expand = !ViewModel.AreAllVisibleSubtasksExpanded;
        if (!expand)
        {
            CommitSubtaskAddDraft();
        }

        foreach (var item in ViewModel.Items.Where(item => item.HasSubtasks).ToArray())
        {
            item.SubtasksExpanded = expand;
            CloseSubtaskComposerIfCollapsed(item);
        }

        ViewModel.NotifySubtaskExpansionChanged();
        SaveExpandedSubtasks();
    }

    private async void AppleSync_Click(object sender, RoutedEventArgs e)
    {
        if (_icloudSyncRunning || _cloudReorderInProgress)
        {
            return;
        }

        try { await AppleRepository.Service.CallAsync("sync"); }
        catch (Exception exception) { ShowToast("同步失败：" + exception.Message); }
    }

    private void AppleSubtaskChevron_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TodoItem todo }) ToggleSubtaskExpansion(todo);
    }

    private void OpenReminderSettings()
    {
        var settings = EnsureSettingsWindow();
        settings.ShowRemindersPage();
        settings.Activate();
    }
}
