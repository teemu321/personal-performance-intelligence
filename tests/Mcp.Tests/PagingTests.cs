using System.Net;
using System.Text;
using System.Text.Json;
using System.Web;
using Garmin.Api;
using Microsoft.Extensions.Configuration;

namespace Mcp.Tests;

public class PagingTests
{
    private static readonly DateOnly From = new(2031, 1, 1);
    private static readonly DateOnly To = new(2031, 12, 31);

    [Theory]
    [InlineData(0, 1)]
    [InlineData(98, 1)]
    [InlineData(99, 2)] // A full page may have a successor.
    [InlineData(250, 3)]
    public async Task All_pages_are_fetched(int count, int expectedRequests)
    {
        var garmin = new PagedGarmin(count);

        var (activities, isCut) = await garmin.Data().PeriodAsync(From, To, null, CancellationToken.None);

        Assert.Equal(Enumerable.Range(0, count).Select(id => (long?)id), activities.Select(activity => activity.ActivityId));
        Assert.False(isCut);
        Assert.Equal(expectedRequests, garmin.Searches.Count);
        Assert.All(garmin.Searches, query => Assert.Contains("startDate=2031-01-01&endDate=2031-12-31", query));
    }

    [Theory]
    [InlineData(GarminData.MaxPeriodActivities, false)]
    [InlineData(GarminData.MaxPeriodActivities + 1, true)]
    public async Task Too_many_activities_are_cut_and_reported(int count, bool expectedCut)
    {
        var (activities, isCut) = await new PagedGarmin(count).Data().PeriodAsync(From, To, null, CancellationToken.None);

        Assert.Equal(GarminData.MaxPeriodActivities, activities.Count);
        Assert.Equal(expectedCut, isCut);
    }

    [Fact]
    public async Task An_activity_that_appears_on_two_pages_is_counted_once()
    {
        var garmin = new PagedGarmin(150) { AddedDuringPaging = 1 };

        var (activities, _) = await garmin.Data().PeriodAsync(From, To, null, CancellationToken.None);

        Assert.Equal(150, activities.Count);
    }

    [Fact]
    public async Task The_type_filter_is_sent_on_every_page()
    {
        var garmin = new PagedGarmin(120);

        await garmin.Data().PeriodAsync(From, To, "trail_running", CancellationToken.None);

        Assert.Equal(2, garmin.Searches.Count);
        Assert.All(garmin.Searches, query => Assert.Contains("activitySubType=trail_running", query));
    }

    /// <summary>Serves invented activities with ids 0, 1, 2... page by page.</summary>
    private sealed class PagedGarmin(int count) : HttpMessageHandler
    {
        public List<string> Searches { get; } = [];
        public int AddedDuringPaging { get; init; }

        public GarminData Data()
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Garmin:ApiKey"] = "fake" })
                .Build();
            var http = new HttpClient(this) { BaseAddress = new Uri("https://garmin.example") };
            var tokens = new GarminTokenProvider(http, configuration);
            return new GarminData(new GarminApiClient(http, tokens), tokens);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Body(request), Encoding.UTF8, "application/json") });

        private string Body(HttpRequestMessage request)
        {
            if (request.Method == HttpMethod.Post)
            {
                return "fake-token";
            }
            if (request.RequestUri!.AbsolutePath.EndsWith("/simple"))
            {
                return """[{"key":"running"},{"key":"trail_running","parent":"running"}]""";
            }
            Searches.Add(request.RequestUri.Query);
            var query = HttpUtility.ParseQueryString(request.RequestUri.Query);
            var start = int.Parse(query["start"]!);
            var first = start == 0 ? 0 : start - AddedDuringPaging;
            return JsonSerializer.Serialize(Enumerable.Range(0, count).Skip(first).Take(int.Parse(query["limit"]!)).Select(id => new { activityId = id }));
        }
    }
}
