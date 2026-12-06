using System.Collections.Concurrent;

namespace WCS.Application.Routing;

/// <summary>CR-101: when the request of each physical station was last counted. Kept in memory: after a restart the first activation is counted.</summary>
public sealed class PlcActivationState
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _counted = new(StringComparer.OrdinalIgnoreCase);

    private readonly ConcurrentDictionary<string, bool> _seen = new(StringComparer.OrdinalIgnoreCase);   // CR-135: true = the station was read well and its outputs were looked at

    /// <summary>CR-135: true once for a station that was not read well (WCS start, or the link came back): its stale outputs are looked at.</summary>
    public bool NeedsSweep(string station) => !_seen.GetValueOrDefault(station);
    public void Swept(string station) => _seen[station] = true;
    /// <summary>CR-135: the station could not be read: when it can be read again, its outputs are looked at again.</summary>
    public void Lost(string station) => _seen[station] = false;

    private readonly ConcurrentDictionary<string, int> _recreated = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>CR-135: how many times the order of this station's standing request was created again by WCS itself (in memory: a restart gives a new allowance).</summary>
    public bool CanRecreate(string station, int max) => _recreated.GetValueOrDefault(station) < max;
    public void NoteRecreated(string station) => _recreated.AddOrUpdate(station, 1, (_, n) => n + 1);
    public bool HasRecreated(string station) => _recreated.ContainsKey(station);
    public void ResetRecreated(string station) => _recreated.TryRemove(station, out _);

    /// <summary>True = count this activation. False = it comes within <paramref name="window"/> of the last counted one.</summary>
    public bool Count(string station, DateTimeOffset at, TimeSpan window)
    {
        if (_counted.TryGetValue(station, out var last) && at > last && at - last < window) return false;
        _counted[station] = at;
        return true;
    }
}
