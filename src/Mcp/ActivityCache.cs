namespace Mcp;

/// <summary>One activity as get_activity_details needs it. The name is without the place.</summary>
public sealed record CachedActivity(DateTimeOffset FetchedAt, GarminActivity Activity, FitActivity File);

/// <summary>Keeps the latest parsed activities in memory for a short time, so that zooming does not download the file again.</summary>
public sealed class ActivityCache(TimeProvider time)
{
    public const int MaxActivities = 5;
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    private readonly Lock _gate = new();
    private readonly Dictionary<long, CachedActivity> _activities = [];

    public DateTimeOffset Now => time.GetLocalNow();

    public CachedActivity? Find(long activityId)
    {
        lock (_gate)
        {
            RemoveExpired();
            return _activities.GetValueOrDefault(activityId);
        }
    }

    public void Add(long activityId, CachedActivity activity)
    {
        lock (_gate)
        {
            RemoveExpired();
            _activities[activityId] = activity;
            if (_activities.Count > MaxActivities)
            {
                _activities.Remove(_activities.MinBy(item => item.Value.FetchedAt).Key);
            }
        }
    }

    private void RemoveExpired()
    {
        var oldest = Now - Lifetime;
        foreach (var id in _activities.Where(item => item.Value.FetchedAt <= oldest).Select(item => item.Key).ToList())
        {
            _activities.Remove(id);
        }
    }
}
