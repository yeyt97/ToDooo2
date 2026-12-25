using ToDooo.Services;
using ToDooo.Services.ICloud;
using Xunit;

namespace ToDooo.Tests;

public sealed class ReminderAutoSyncTests
{
    [Fact]
    public void DefaultInterval_IsOneMinute_AndPersistsAcrossSave()
    {
        var path = Path.Combine(Path.GetTempPath(), $"settings-{Guid.NewGuid():N}.json");
        try
        {
            var settings = new SettingsService(path);
            Assert.Equal(1, settings.Current.ReminderRefreshMinutes);

            settings.Current.ReminderRefreshMinutes = 5;
            settings.Save();
            Assert.Equal(5, new SettingsService(path).Current.ReminderRefreshMinutes);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(5, 5)]
    [InlineData(15, 15)]
    [InlineData(30, 1)]
    public void NormalizeMinutes_FallsBackToOneMinuteForUnknownValues(int input, int expected)
    {
        Assert.Equal(expected, ReminderAutoSyncPolicy.NormalizeMinutes(input));
    }

    [Theory]
    [InlineData(false, true, false, false, true)]
    [InlineData(true, true, false, false, false)]
    [InlineData(false, false, false, false, false)]
    [InlineData(false, true, true, false, false)]
    [InlineData(false, true, false, true, false)]
    public void CanAutoSync_RequiresLiveICloudSession(
        bool localDemo, bool authenticated, bool restoring, bool signedOut, bool expected)
    {
        Assert.Equal(
            expected,
            ReminderAutoSyncPolicy.CanAutoSync(localDemo, authenticated, restoring, signedOut));
    }

    [Fact]
    public void ActivationSync_IsThrottledForThirtySeconds()
    {
        var now = new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
        Assert.True(ReminderAutoSyncPolicy.ShouldSyncOnActivation(now, null, ReminderAutoSyncPolicy.ActivationThrottle));
        Assert.False(ReminderAutoSyncPolicy.ShouldSyncOnActivation(
            now, now.AddSeconds(-29), ReminderAutoSyncPolicy.ActivationThrottle));
        Assert.True(ReminderAutoSyncPolicy.ShouldSyncOnActivation(
            now, now.AddSeconds(-30), ReminderAutoSyncPolicy.ActivationThrottle));
    }
}
