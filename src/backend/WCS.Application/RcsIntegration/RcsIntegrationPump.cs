using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WCS.Application.Abstractions;
using WCS.Application.RealDispatch;
using WCS.Domain.Rcs;

namespace WCS.Application.RcsIntegration;

/// <summary>
/// CR-080: the periodic work of the integration, run by the task scheduler and ONLY with the real adapter enabled (the Simulator is not touched): stored callbacks that could not be handled yet,
/// never-sent continueTask requests of routing legs, queryTaskStatus of the open sessions and the closing of completed ones. It never sends a continueTask a second time.
/// </summary>
public sealed class RcsIntegrationPump(IOptions<RealDispatchOptions> options, RcsIntegrationService integration, RealDispatch.RcsCallbackService callbacks, IRcsClient rcs, IRcsDispatchGuard guard,
    Routing.IRcsSequenceContinue sequences, ILogger<RcsIntegrationPump> logger)
{
    public async Task RunOnceAsync(CancellationToken ct = default)
    {
        var o = options.Value;
        var every = TimeSpan.FromSeconds(Math.Max(1, o.StatusCheckSeconds));
        var pause = TimeSpan.FromSeconds(2);

        await integration.ExpireSendingAsync(TimeSpan.FromSeconds(Math.Max(1, o.TimeoutSeconds) + 30), ct);

        foreach (var row in await integration.CallbacksToReplayAsync(TimeSpan.FromHours(Math.Max(1, o.CallbackReplayHours)), pause, ct))
            await Safe($"callback {row.Id}", () => callbacks.ReplayAsync(row, ct));

        if (guard.Check().Allowed)
            foreach (var c in await integration.DueLegContinuesAsync(pause, every, ct))
                await Safe($"continue {c.RequestCode}", () => c.TriggerKey.StartsWith(Routing.RcsPlanHandshake.TriggerPrefix, StringComparison.Ordinal)
                    ? sequences.ContinueSequenceAsync(c.RequestCode, c.TriggerKey[Routing.RcsPlanHandshake.TriggerPrefix.Length..], c.DestinationCode, ct)   // CR-083
                    : rcs.ContinueTaskAsync(c.RequestCode, c.RcsTaskId, c.DestinationCode, ct));

        foreach (var s in await Sessions([RcsSessionState.CreateUnknown, RcsSessionState.Active], every, ct))
            await Safe($"status {s.RequestCode}", async () =>
            {
                var info = await rcs.QueryTaskAsync(s.RequestCode, ct);   // a read; the adapter confirms the task id when the RCS lists the task
                await integration.RecordStatusAsync(s.Id, info.Status, ct);
            });

        foreach (var s in await Sessions([RcsSessionState.RcsCompleted], TimeSpan.Zero, ct))
            await Safe($"close {s.RequestCode}", () => integration.TryCloseAsync(s.Id, ct));

        async Task Safe(string what, Func<Task> action)
        {
            try { await action(); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogError(ex, "RCS integration step failed: {Step}. {EventCode}", what, "RCS_INTEGRATION_STEP_FAILED"); }
        }
    }

    private Task<IReadOnlyList<RcsTaskSession>> Sessions(RcsSessionState[] states, TimeSpan notCheckedFor, CancellationToken ct) => integration.SessionsDueAsync(states, notCheckedFor, ct);
}
