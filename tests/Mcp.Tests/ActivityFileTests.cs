using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Dynastream.Fit;
using Garmin.Api;
using Microsoft.Extensions.Configuration;
using ModelContextProtocol;

namespace Mcp.Tests;

/// <summary>From an invented FIT file to the JSON of the tool, without network access.</summary>
public class ActivityFileTests
{
    private const long ActivityId = 5551234;
    private const string Place = "Exampletown";
    private const int Latitude = 123456789;
    private const int Longitude = 234567891;
    private const uint Start = 1_300_000_000;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_file_is_read_with_or_without_a_zip(bool isZip)
    {
        var report = await Tools(new FileGarmin(isZip ? Zip(FitFile()) : FitFile())).GetActivityDetails(ActivityId);

        Assert.Equal("0:10:00", report.Total.DurationHms);
        Assert.Equal(1.5, report.Total.DistanceKm);
        Assert.Equal(168, report.Total.AverageCadence);
        Assert.Equal(0.9, Assert.Single(report.Segments!).AverageStepLengthMeters);
        Assert.Equal((0, "0:10:00", 1.5), (report.WatchLaps![0].StartSeconds, report.WatchLaps[0].DurationHms, report.WatchLaps[0].DistanceKm!.Value));
        Assert.Equal(("2031-05-06 07:08:09", "Running", "running"), (report.StartTimeLocal, report.Name, report.Type));
    }

    [Fact]
    public async Task A_pause_is_excluded_from_the_time_and_listed()
    {
        var report = await Tools(new FileGarmin(Zip(FitFile(pauseAfter: 300, pauseSeconds: 90)))).GetActivityDetails(ActivityId);

        Assert.Equal("0:10:00", report.Total.DurationHms);
        Assert.Equal("6:40 min/km", report.Total.AveragePace);
        Assert.Equal(new PauseInfo(300, "0:05:00", "0:01:30"), Assert.Single(report.Pauses));
        Assert.Single(report.Segments!);
    }

    [Fact]
    public async Task No_position_or_place_appears_in_the_output_or_the_cache()
    {
        var cache = new ActivityCache(TimeProvider.System);
        var report = await Tools(new FileGarmin(Zip(FitFile())), cache).GetActivityDetails(ActivityId);

        foreach (var json in new[] { JsonSerializer.Serialize(report), JsonSerializer.Serialize(cache.Find(ActivityId)) })
        {
            Assert.Contains("0.9", json); // The step length: the samples were read.
            var degrees = new[] { Latitude, Longitude }.Select(value => (value * 180.0 / int.MaxValue).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
            Assert.All(
                degrees.Concat([Latitude.ToString(), Longitude.ToString(), Place, "position", "latitude", "longitude", "semicircle"]),
                text => Assert.DoesNotContain(text, json, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public async Task A_second_call_uses_the_cache()
    {
        var garmin = new FileGarmin(Zip(FitFile()));
        var tools = Tools(garmin);

        var first = await tools.GetActivityDetails(ActivityId);
        var second = await tools.GetActivityDetails(ActivityId, 100, 200);

        Assert.Equal(1, garmin.Downloads);
        Assert.Equal(first.FetchedAt, second.FetchedAt);
        Assert.Equal(100, second.Total.FromSeconds);
    }

    [Fact]
    public async Task A_wrong_range_fails_before_the_download()
    {
        var garmin = new FileGarmin(Zip(FitFile()));

        await Assert.ThrowsAsync<McpException>(() => Tools(garmin).GetActivityDetails(ActivityId, 200, 100));

        Assert.Equal(0, garmin.Downloads);
    }

    [Fact]
    public async Task Broken_files_get_an_error_without_file_content()
    {
        var cut = FitFile()[..500];
        foreach (var file in new[] { Encoding.UTF8.GetBytes($"not a FIT file {Place}"), Zip(Encoding.UTF8.GetBytes(Place)), cut, "PK\u0003\u0004broken"u8.ToArray() })
        {
            var error = await Assert.ThrowsAsync<McpException>(() => Tools(new FileGarmin(file)).GetActivityDetails(ActivityId));

            Assert.StartsWith("The original file of this activity", error.Message);
            Assert.DoesNotContain(Place, error.ToString());
            Assert.Null(error.InnerException);
        }
    }

    private static GarminTools Tools(FileGarmin garmin, ActivityCache? cache = null) =>
        new(garmin.Data(), cache ?? new ActivityCache(TimeProvider.System));

    private static byte[] Zip(byte[] fit)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create))
        {
            using var entry = zip.CreateEntry("invented.fit").Open();
            entry.Write(fit);
        }
        return output.ToArray();
    }

    /// <summary>Ten minutes of running at 2.5 m/s with a position in every sample.</summary>
    private static byte[] FitFile(int pauseAfter = 600, uint pauseSeconds = 0)
    {
        using var stream = new MemoryStream();
        var encoder = new Encode(ProtocolVersion.V20);
        encoder.Open(stream);
        var file = new FileIdMesg();
        file.SetType(Dynastream.Fit.File.Activity);
        encoder.Write(file);
        encoder.Write(Timer(EventType.Start, 0));
        for (uint second = 0; second <= 600; second++)
        {
            var clock = second > pauseAfter ? second + pauseSeconds : second;
            if (pauseSeconds > 0 && second == pauseAfter)
            {
                encoder.Write(Timer(EventType.StopAll, clock));
                encoder.Write(Timer(EventType.Start, clock + pauseSeconds));
            }
            var record = new RecordMesg();
            record.SetTimestamp(new Dynastream.Fit.DateTime(Start + clock));
            record.SetPositionLat(Latitude);
            record.SetPositionLong(Longitude);
            record.SetDistance(second * 2.5f);
            record.SetEnhancedSpeed(2.5f);
            record.SetHeartRate(140);
            record.SetCadence(84);
            record.SetStepLength(900);
            encoder.Write(record);
        }
        encoder.Write(Timer(EventType.StopAll, 600 + pauseSeconds));
        var lap = new LapMesg();
        lap.SetStartTime(new Dynastream.Fit.DateTime(Start));
        lap.SetStartPositionLat(Latitude);
        lap.SetStartPositionLong(Longitude);
        lap.SetTotalTimerTime(600);
        lap.SetTotalDistance(1500);
        encoder.Write(lap);
        var session = new SessionMesg();
        session.SetSport(Sport.Running);
        session.SetTotalTimerTime(600);
        session.SetStartPositionLat(Latitude);
        encoder.Write(session);
        encoder.Close();
        return stream.ToArray();
    }

    private static EventMesg Timer(EventType type, uint second)
    {
        var message = new EventMesg();
        message.SetTimestamp(new Dynastream.Fit.DateTime(Start + second));
        message.SetEvent(Event.Timer);
        message.SetEventType(type);
        return message;
    }

    private sealed class FileGarmin(byte[] file) : HttpMessageHandler
    {
        public int Downloads { get; private set; }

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
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = Content(request) });

        private HttpContent Content(HttpRequestMessage request)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == $"/download-service/files/activity/{ActivityId}")
            {
                Downloads++;
                return new ByteArrayContent(file);
            }
            return new StringContent(request.Method == HttpMethod.Post
                ? "fake-token"
                : $$$"""{"activityId":{{{ActivityId}}},"activityName":"{{{Place}}} Running","locationName":"{{{Place}}}","activityTypeDTO":{"typeKey":"running"},"summaryDTO":{"startTimeLocal":"2031-05-06T07:08:09.0"}}""");
        }
    }
}
