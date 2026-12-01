using System.Collections.Concurrent;

namespace WCS.Application.Routing;

/// <summary>CR-101: when the request of each physical station was last counted. Kept in memory: after a restart the first activation is counted.</summary>
public sealed class PlcActivationState
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _counted = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>True = count this activation. False = it comes within <paramref name="window"/> of the last counted one.</summary>
    public bool Count(string station, DateTimeOffset at, TimeSpan window)
    {
        if (_counted.TryGetValue(station, out var last) && at > last && at - last < window) return false;
        _counted[station] = at;
        return true;
    }
}
