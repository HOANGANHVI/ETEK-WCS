using Microsoft.Extensions.Logging;
using WCS.Application.Abstractions;
using WCS.Application.Common;
using WCS.Application.Routing;

namespace WCS.Application.Startup;

/// <summary>CR-141: what the system still holds from an earlier run.</summary>
public sealed record StartupCounts(int OpenOrders, int OpenTransactions, int OpenLegacyTasks, int ActiveReservations, int Racks)
{
    /// <summary>Old data = something is still running or held (stock alone is not asked about: a warehouse always has stock).</summary>
    public bool HasOldData => OpenOrders + OpenTransactions + OpenLegacyTasks + ActiveReservations > 0;
}

public sealed record StartupStateView(bool HasOldData, StartupCounts Counts, string ConfirmText);

public sealed record StartupResetResult(StartupCounts Before, StartupCounts After, int OrdersCancelled, IReadOnlyList<string> Notes);

/// <summary>Reads and clears what the earlier run left. The store runs inside the caller's unit of work.</summary>
public interface IStartupResetStore
{
    Task<StartupCounts> CountAsync(CancellationToken ct = default);
    Task<IReadOnlyList<Guid>> OpenOrderIdsAsync(CancellationToken ct = default);
    /// <summary>Cancels what is still open (orders, legs, legacy tasks), fails open station transactions, releases reservations, removes every rack and clears the reconciliation flag of the locations. History, audit and configuration are kept.</summary>
    Task<IReadOnlyList<string>> WipeAsync(DateTimeOffset now, CancellationToken ct = default);
}

/// <summary>
/// CR-141: "keep or start fresh" when the system starts with data of an earlier run. Keeping changes nothing. Starting fresh (Admin, typed confirmation) first cancels
/// every open order through the normal cancel (the RCS is told for what was sent; a failure is recorded, not hidden), then clears what is left and the whole stock.
/// Nothing is written to a PLC.
/// </summary>
public sealed class StartupResetService(IStartupResetStore store, IUnitOfWork uow, RcsPlanHandshake handshake, IClock clock, ILogger<StartupResetService> logger)
{
    /// <summary>The word the Admin types to confirm (second layer).</summary>
    public const string ConfirmText = "RESET";

    public async Task<StartupStateView> StateAsync(CancellationToken ct = default)
    {
        var counts = await uow.ExecuteAsync(t => store.CountAsync(t), ct);
        return new(counts.HasOldData, counts, ConfirmText);
    }

    public async Task<StartupResetResult> ResetAsync(string user, string? confirm, CancellationToken ct = default)
    {
        if (!string.Equals(confirm?.Trim(), ConfirmText, StringComparison.Ordinal))
            throw AppException.Rejected("STARTUP_RESET_NOT_CONFIRMED", $"Type {ConfirmText} to confirm. Nothing was changed.");
        var before = await uow.ExecuteAsync(t => store.CountAsync(t), ct);
        var notes = new List<string>();
        var cancelled = 0;
        foreach (var id in await uow.ExecuteAsync(t => store.OpenOrderIdsAsync(t), ct))
        {
            try { await handshake.CancelOrderAsync(id, "Start-up reset", user, ct, force: true); cancelled++; }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {   // one order that cannot be cancelled through the RCS does not stop the others; the wipe below closes it in WCS and the note tells the Admin to check the RCS
                notes.Add($"order {id.ToString()[..8]}: {(ex is AppException a ? a.Code : ex.GetType().Name)}");
                logger.LogWarning(ex, "Start-up reset: order {OrderId} was not cancelled through the RCS. {EventCode}", id, "STARTUP_RESET_CANCEL_FAILED");
            }
        }
        notes.AddRange(await uow.ExecuteAsync(t => store.WipeAsync(clock.UtcNow, t), ct));
        var after = await uow.ExecuteAsync(t => store.CountAsync(t), ct);
        logger.LogWarning("Start-up reset by {User}: {Before} -> {After}. {EventCode}", user, before, after, "STARTUP_RESET");
        return new(before, after, cancelled, notes);
    }
}
