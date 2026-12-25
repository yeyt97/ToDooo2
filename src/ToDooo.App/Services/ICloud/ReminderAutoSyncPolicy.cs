namespace ToDooo.Services.ICloud;

/// <summary>
/// 提醒事项自动拉取的节流与间隔规则（纯逻辑，不依赖 UI，方便单测）。
/// </summary>
public static class ReminderAutoSyncPolicy
{
    public static readonly int[] IntervalOptions = { 0, 1, 5, 15 };

    public static readonly TimeSpan ActivationThrottle = TimeSpan.FromSeconds(30);

    public static int NormalizeMinutes(int minutes) =>
        IntervalOptions.Contains(minutes) ? minutes : IntervalOptions[1];

    public static bool CanAutoSync(bool isLocalDemo, bool authenticated, bool restoring, bool signedOut) =>
        !isLocalDemo && authenticated && !restoring && !signedOut;

    public static bool ShouldSyncOnActivation(
        DateTimeOffset nowUtc,
        DateTimeOffset? lastAutomaticAttemptUtc,
        TimeSpan throttle)
    {
        return lastAutomaticAttemptUtc is not { } last || nowUtc - last >= throttle;
    }
}
