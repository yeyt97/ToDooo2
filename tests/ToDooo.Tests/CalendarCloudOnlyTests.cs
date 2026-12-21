using ToDooo.Services;
using Xunit;

namespace ToDooo.Tests;

public sealed class CalendarCloudOnlyTests : IDisposable
{
    private readonly string _databasePath =
        Path.Combine(Path.GetTempPath(), $"todooo-calendar-cloud-{Guid.NewGuid():N}.db");
    private readonly string _settingsPath =
        Path.Combine(Path.GetTempPath(), $"todooo-calendar-cloud-{Guid.NewGuid():N}.json");

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var path in new[] { _databasePath, _databasePath + "-wal", _databasePath + "-shm", _settingsPath })
        {
            try
            {
                File.Delete(path);
            }
            catch
            {
            }
        }
    }

    [Fact]
    public void SharedICloudSession_StaysConfiguredEvenWithLegacyOffSetting()
    {
        var settings = new SettingsService(_settingsPath);
        settings.Current.CalendarSyncEnabled = false;
        var repository = new CalendarRepository(_databasePath);
        repository.Initialize();

        var sync = new CalendarSyncService(
            repository,
            settings,
            (_, _, _, _, _, _, _) => Task.FromResult(new AppleCalendarResponse(200, "{}")),
            _ => Task.FromResult("https://p01-calendarws.icloud.com"),
            "person@example.com");

        Assert.True(sync.IsConfigured);
    }

    [Fact]
    public void LegacyLocalCalendarEvents_AreNotShownAnymore()
    {
        var settings = new SettingsService(_settingsPath);
        var repository = new CalendarRepository(_databasePath);
        repository.Initialize();
        var href = repository.AddLocalSource("旧本地日历", "#4D8FE3");
        repository.UpsertMaster(new RawCalendarItem
        {
            CalendarHref = href,
            ResourceHref = href + "/legacy.ics",
            Ics = """
                BEGIN:VCALENDAR
                VERSION:2.0
                BEGIN:VEVENT
                UID:legacy
                DTSTART:20261222T090000Z
                DTEND:20261222T100000Z
                SUMMARY:旧日程
                END:VEVENT
                END:VCALENDAR
                """,
        });
        var sync = new CalendarSyncService(repository, settings);

        var events = sync.LoadEvents(
            new DateTime(2026, 12, 1), new DateTime(2027, 1, 1));

        Assert.Empty(events);
    }
}
