using Dynastream.Fit;
using Garmin.Api;
using ModelContextProtocol;

namespace Mcp;

/// <summary>Reads the samples of one activity from Garmin's original file. Position fields are never read.</summary>
public static class FitActivityReader
{
    private const double MillimetersPerMeter = 1000;

    public static FitActivity Read(byte[] download)
    {
        try
        {
            var file = FitDownload.FitFiles(download).FirstOrDefault();
            return file is not null && Decode(file) is FitActivity { Samples.Count: > 1 } activity
                ? activity
                : throw new McpException("The original file of this activity has no samples that can be read.");
        }
        catch (Exception ex) when (ex is not McpException)
        {
            // The parser's own message could quote file content, so it is left out.
            throw new McpException("The original file of this activity could not be read as a FIT file.");
        }
    }

    private static FitActivity? Decode(byte[] file)
    {
        var records = new List<RecordMesg>();
        var events = new List<EventMesg>();
        var laps = new List<LapMesg>();
        var sessions = new List<SessionMesg>();
        var messages = new MesgBroadcaster();
        messages.RecordMesgEvent += (_, e) => records.Add((RecordMesg)e.mesg);
        messages.EventMesgEvent += (_, e) => events.Add((EventMesg)e.mesg);
        messages.LapMesgEvent += (_, e) => laps.Add((LapMesg)e.mesg);
        messages.SessionMesgEvent += (_, e) => sessions.Add((SessionMesg)e.mesg);
        var decoder = new Decode();
        decoder.MesgEvent += messages.OnMesg;
        decoder.MesgDefinitionEvent += messages.OnMesgDefinition;

        using var stream = new MemoryStream(file);
        return decoder.IsFIT(stream) && decoder.Read(stream) ? Build(records, events, laps, sessions) : null;
    }

    private static FitActivity? Build(List<RecordMesg> records, List<EventMesg> events, List<LapMesg> laps, List<SessionMesg> sessions)
    {
        var timed = records.Where(record => record.GetTimestamp() is not null).OrderBy(record => Seconds(record.GetTimestamp())).ToList();
        if (timed.Count == 0)
        {
            return null;
        }
        var sport = sessions.FirstOrDefault()?.GetSport();
        var isOnFoot = sport is Sport.Running or Sport.Walking or Sport.Hiking;
        var clock = TimerClock.Create(
            events.Where(e => e.GetEvent() == Event.Timer && e.GetTimestamp() is not null)
                .Select(e => (Seconds(e.GetTimestamp()), e.GetEventType())),
            Seconds(timed[0].GetTimestamp()),
            Seconds(timed[^1].GetTimestamp()));

        return new FitActivity(
            timed.Select(record => Sample(record, clock, isOnFoot)).ToList(),
            clock.Pauses(),
            laps.Where(lap => lap.GetStartTime() is not null)
                .Select(lap => new FitLap(
                    clock.TimerTime(Seconds(lap.GetStartTime())),
                    lap.GetTotalTimerTime(),
                    lap.GetTotalDistance(),
                    Positive(lap.GetAvgHeartRate()),
                    Positive(lap.GetMaxHeartRate())))
                .OrderBy(lap => lap.Start)
                .ToList(),
            sport == Sport.Running,
            isOnFoot,
            sessions.Count > 0 ? sessions.Sum(session => session.GetTotalTimerTime()) : null);
    }

    private static FitSample Sample(RecordMesg record, TimerClock clock, bool isOnFoot)
    {
        // On foot FIT counts the steps of one leg.
        var cadence = (record.GetCadence() + (record.GetFractionalCadence() ?? 0)) * (isOnFoot ? 2 : 1);
        return new FitSample(
            clock.TimerTime(Seconds(record.GetTimestamp())),
            record.GetDistance(),
            record.GetEnhancedSpeed() ?? record.GetSpeed(),
            Positive(record.GetHeartRate()),
            cadence,
            record.GetStepLength() is > 0 and float step ? step / MillimetersPerMeter : null);
    }

    private static double Seconds(Dynastream.Fit.DateTime time) => time.GetTimeStamp();

    private static double? Positive(byte? value) => value > 0 ? value : null;

    /// <summary>Converts clock time to timer time from the timer's start and stop events.</summary>
    private sealed class TimerClock(List<(double Start, double Stop)> running)
    {
        public static TimerClock Create(IEnumerable<(double Time, EventType? Type)> events, double firstRecord, double lastRecord)
        {
            var running = new List<(double Start, double Stop)>();
            double? start = null;
            foreach (var (time, type) in events.OrderBy(e => e.Time))
            {
                if (type == EventType.Start)
                {
                    start ??= time;
                }
                else if (type is EventType.Stop or EventType.StopAll or EventType.StopDisable or EventType.StopDisableAll
                    && (start ?? (running.Count == 0 ? firstRecord : null)) is double started)
                {
                    running.Add((started, time));
                    start = null;
                }
            }
            if (start is double open)
            {
                running.Add((open, Math.Max(open, lastRecord)));
            }
            return new TimerClock(running.Count > 0 ? running : [(firstRecord, lastRecord)]);
        }

        public double TimerTime(double time) =>
            running.Where(part => part.Start < time).Sum(part => Math.Min(part.Stop, time) - part.Start);

        public List<FitPause> Pauses() =>
            running.Zip(running.Skip(1), (part, next) => new FitPause(TimerTime(part.Stop), next.Start - part.Stop))
                .Where(pause => pause.Duration > 0)
                .ToList();
    }
}
