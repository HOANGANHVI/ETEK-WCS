using System.Collections.Concurrent;

namespace WCS.Application.Routing;

/// <summary>
/// CR-107: what the plan cycle remembers between passes, in memory: the paused steps an operator let go on (they are not paused again for the same loss), the waiting warnings already given,
/// and when the RCS was last asked about a leg. After a restart a warning may be given once more; nothing is sent because of this memory.
/// </summary>
public sealed class PlanRuntimeMemory
{
    private readonly ConcurrentDictionary<Guid, byte> _lossAccepted = new();
    private readonly ConcurrentDictionary<string, byte> _warned = new();
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _asked = new();

    public void AcceptLoss(Guid stateId) => _lossAccepted[stateId] = 1;
    public bool LossAccepted(Guid stateId) => _lossAccepted.ContainsKey(stateId);
    /// <summary>True the first time for this step and stage.</summary>
    public bool Warn(Guid legId, string phase, string stage) => _warned.TryAdd($"{legId}:{phase}:{stage}", 1);
    /// <summary>True when the RCS may be asked about the leg again.</summary>
    public bool Ask(Guid legId, DateTimeOffset now, TimeSpan every)
    {
        if (_asked.TryGetValue(legId, out var last) && now - last < every) return false;
        _asked[legId] = now;
        return true;
    }
}
