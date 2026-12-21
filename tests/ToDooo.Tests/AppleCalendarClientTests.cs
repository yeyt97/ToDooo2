using System.Text.Json.Nodes;
using ToDooo.Services;
using Xunit;

namespace ToDooo.Tests;

public class AppleCalendarClientTests
{
    private const string Root = "https://p01-calendarws.icloud.com";

    private sealed record CapturedRequest(string Method, Uri Url, string? Body);

    private sealed class FakeTransport(Func<CapturedRequest, AppleCalendarResponse> respond)
    {
        public List<CapturedRequest> Requests { get; } = [];

        public Task<AppleCalendarResponse> SendAsync(
            string method, string url, string? body, string? contentType, string? accept,
            IReadOnlyDictionary<string, string> headers, CancellationToken token)
        {
            var request = new CapturedRequest(method, new Uri(url), body);
            Requests.Add(request);
            return Task.FromResult(respond(request));
        }
    }

    private static AppleCalendarClient CreateClient(FakeTransport transport) =>
        new(transport.SendAsync, _ => Task.FromResult(Root));

    [Fact]
    public async Task QueryEvents_ReadsAppleDatesAndRecurringInstancesAsIcs()
    {
        const string response = """
            {
              "Event": [
                {
                  "guid": "SERIES__20261225T060000Z",
                  "pGuid": "work",
                  "title": "发周报",
                  "startDate": [20261225,2026,12,25,14,0,840],
                  "endDate": [20261225,2026,12,25,15,0,900],
                  "allDay": false,
                  "tz": "Asia/Shanghai",
                  "etag": "tag-1",
                  "recurrence": "SERIES*MME-RID"
                },
                {
                  "guid": "ALLDAY",
                  "pGuid": "home",
                  "title": "元旦",
                  "startDate": [20270101,2027,1,1,0,0,0],
                  "endDate": [20270102,2027,1,2,0,0,0],
                  "allDay": true,
                  "etag": "tag-2"
                }
              ]
            }
            """;
        var transport = new FakeTransport(_ => new AppleCalendarResponse(200, response));
        using var client = CreateClient(transport);

        var workItems = await client.QueryEventsAsync(
            "work", new DateTime(2026, 12, 1), new DateTime(2027, 1, 31));
        var homeItems = await client.QueryEventsAsync(
            "home", new DateTime(2026, 12, 1), new DateTime(2027, 1, 31));

        var timed = Assert.Single(workItems);
        Assert.Equal("work/SERIES__20261225T060000Z.ics", timed.ResourceHref);
        Assert.Equal("tag-1", timed.ETag);
        Assert.Contains("UID:SERIES__20261225T060000Z", timed.Ics);
        Assert.Contains("DTSTART:20261225T060000Z", timed.Ics);
        Assert.Contains("DTEND:20261225T070000Z", timed.Ics);
        Assert.Contains("SUMMARY:发周报", timed.Ics);
        Assert.DoesNotContain("RRULE", timed.Ics);

        var allDay = Assert.Single(homeItems);
        Assert.Contains("DTSTART;VALUE=DATE:20270101", allDay.Ics);
        Assert.Contains("DTEND;VALUE=DATE:20270102", allDay.Ics);
    }

    [Fact]
    public async Task QueryEvents_SplitsAppleWindowAtTwentyEightDays()
    {
        var transport = new FakeTransport(_ =>
            new AppleCalendarResponse(200, """{"Event":[]}"""));
        using var client = CreateClient(transport);

        await client.QueryEventsAsync(
            "work", new DateTime(2026, 1, 1), new DateTime(2026, 3, 1));

        var queries = transport.Requests
            .Select(request =>
            {
                var query = System.Web.HttpUtility.ParseQueryString(request.Url.Query);
                return (Start: query["startDate"], End: query["endDate"]);
            })
            .ToArray();

        Assert.Equal(
            [
                ("2026-01-01", "2026-01-28"),
                ("2026-01-29", "2026-02-25"),
                ("2026-02-26", "2026-03-01"),
            ],
            queries);
    }

    [Fact]
    public async Task UpdateEvent_PreservesExistingTimezoneAndAppleObjects()
    {
        const string detail = """
            {
              "Event": [{
                "guid": "E1",
                "pGuid": "work",
                "title": "旧标题",
                "startDate": [20261222,2026,12,22,9,30,570],
                "endDate": [20261222,2026,12,22,10,30,630],
                "allDay": false,
                "tz": "America/New_York",
                "etag": "held-etag",
                "alarms": ["A1"],
                "invitees": ["I1"],
                "recurrence": null
              }],
              "Alarm": [{"guid":"A1","pGuid":"E1"}],
              "Invitee": [{"guid":"I1","pGuid":"E1"}]
            }
            """;
        var transport = new FakeTransport(request =>
            request.Method == "GET"
                ? new AppleCalendarResponse(200, detail)
                : new AppleCalendarResponse(200, "{}"));
        using var client = CreateClient(transport);

        const string ics = """
            BEGIN:VCALENDAR
            VERSION:2.0
            BEGIN:VEVENT
            UID:E1
            DTSTART:20261222T143000Z
            DTEND:20261222T153000Z
            SUMMARY:新标题
            END:VEVENT
            END:VCALENDAR
            """;
        await client.UpdateEventAsync("work/E1.ics", ics, "old-etag");

        var write = Assert.Single(transport.Requests, request => request.Method == "POST");
        var body = Assert.IsType<JsonObject>(JsonNode.Parse(write.Body!));
        var eventObject = Assert.IsType<JsonObject>(body["Event"]);
        Assert.Equal("America/New_York", eventObject["tz"]!.GetValue<string>());
        Assert.Equal(9, eventObject["startDate"]![4]!.GetValue<int>());
        Assert.Equal(30, eventObject["startDate"]![5]!.GetValue<int>());
        Assert.Equal(10, eventObject["endDate"]![4]!.GetValue<int>());
        Assert.Equal("新标题", eventObject["title"]!.GetValue<string>());
        Assert.Equal("I1", Assert.Single(eventObject["invitees"]!.AsArray())!.GetValue<string>());
        Assert.Equal("A1", Assert.Single(eventObject["alarms"]!.AsArray())!.GetValue<string>());
        Assert.Equal("A1", Assert.Single(body["Alarm"]!.AsArray())!["guid"]!.GetValue<string>());

        var query = System.Web.HttpUtility.ParseQueryString(write.Url.Query);
        Assert.Equal("2026-12-22", query["startDate"]);
        Assert.Equal("America/New_York", query["usertz"]);
    }

    [Fact]
    public async Task DeleteEvent_OnlyAcceptsNotFoundAfterAppleConfirmsItIsGone()
    {
        var transport = new FakeTransport(request =>
        {
            if (request.Method == "POST")
            {
                return new AppleCalendarResponse(404, string.Empty);
            }

            return request.Url.AbsolutePath.Contains("/ca/eventdetail/", StringComparison.Ordinal)
                ? new AppleCalendarResponse(404, string.Empty)
                : new AppleCalendarResponse(200, "{}");
        });
        using (var client = CreateClient(transport))
        {
            await client.DeleteEventAsync(
                "work/E1.ics", "etag", new DateTime(2026, 12, 22, 9, 30, 0));
        }

        Assert.Equal(2, transport.Requests.Count);

        var stillThere = new FakeTransport(request =>
        {
            if (request.Method == "POST")
            {
                return new AppleCalendarResponse(404, string.Empty);
            }

            return new AppleCalendarResponse(200, """
                {"Event":[{"guid":"E1","pGuid":"work","title":"仍在"}]}
                """);
        });
        using var second = CreateClient(stillThere);
        var error = await Assert.ThrowsAsync<CalDavException>(() =>
            second.DeleteEventAsync(
                "work/E1.ics", "etag", new DateTime(2026, 12, 22, 9, 30, 0)));
        Assert.Equal(404, error.StatusCode);
    }

    [Fact]
    public async Task UpdateEvent_ReportsDetailFailureInsteadOfOverwritingBlindly()
    {
        var transport = new FakeTransport(_ =>
            new AppleCalendarResponse(500, "server error"));
        using var client = CreateClient(transport);

        const string ics = """
            BEGIN:VCALENDAR
            VERSION:2.0
            BEGIN:VEVENT
            UID:E1
            DTSTART:20261222T143000Z
            DTEND:20261222T153000Z
            SUMMARY:新标题
            END:VEVENT
            END:VCALENDAR
            """;
        await Assert.ThrowsAsync<CalDavException>(() =>
            client.UpdateEventAsync("work/E1.ics", ics, "etag"));

        Assert.DoesNotContain(transport.Requests, request => request.Method == "POST");
    }
}
