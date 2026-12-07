using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WCS.Application.Plc;
using WCS.Domain.Common;
using WCS.Domain.Plc;
using WCS.Domain.Routing;
using WCS.Infrastructure.Persistence;

namespace WCS.Infrastructure.Plc;

internal sealed class BufferSensorConfiguration : IEntityTypeConfiguration<BufferSensor>
{
    public void Configure(EntityTypeBuilder<BufferSensor> b)
    {
        b.ToTable("buffer_sensors");
        b.HasKey(x => x.LocationCode);
        b.Property(x => x.LocationCode).HasMaxLength(50);
        b.Property(x => x.PlcId).HasMaxLength(20);
        b.Property(x => x.Address).HasMaxLength(20);
        b.Property(x => x.UpdatedBy).HasMaxLength(100);
        b.Ignore(x => x.IsReadable);
    }
}

internal sealed class BufferMismatchConfiguration : IEntityTypeConfiguration<BufferMismatch>
{
    public void Configure(EntityTypeBuilder<BufferMismatch> b)
    {
        b.ToTable("buffer_mismatches");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.LocationCode).HasMaxLength(50).IsRequired();
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.ResolvedBy).HasMaxLength(100);
        b.Property(x => x.Note).HasMaxLength(300);
        b.HasIndex(x => new { x.LocationCode, x.Status });
        b.HasIndex(x => x.DetectedAt);
    }
}

/// <summary>CR-142. Runs inside the unit of work of the caller. It reads the stock; the only thing it changes outside its own tables is the "needs reconciliation" flag of a Buffer location.</summary>
internal sealed class BufferSensorStore(WcsDbContext db) : IBufferSensorStore
{
    // legs that are moving (or about to move) a rack: a pending leg far in the future does not make a Buffer busy
    private static readonly LegState[] ActiveLeg = [LegState.Ready, LegState.InProgress, LegState.Waiting];

    public async Task<IReadOnlyList<BufferSensor>> ListAsync(CancellationToken ct = default) => await db.BufferSensors.OrderBy(s => s.LocationCode).ToListAsync(ct);

    public Task<BufferSensor?> GetAsync(string locationCode, CancellationToken ct = default) => db.BufferSensors.FirstOrDefaultAsync(s => s.LocationCode == locationCode, ct);

    public void Add(BufferSensor sensor) => db.BufferSensors.Add(sensor);

    public async Task<IReadOnlyList<BufferState>> StatesAsync(CancellationToken ct = default)
    {
        var buffers = await db.Locations.AsNoTracking().Where(l => l.Type == LocationType.Buffer && l.RemovedAt == null).ToListAsync(ct);
        if (buffers.Count == 0) return [];
        var codes = buffers.Select(b => b.Code).ToList();
        var ids = buffers.Select(b => b.Id).ToList();
        var racks = await db.Racks.AsNoTracking().Where(r => r.CurrentLocationId != null && ids.Contains(r.CurrentLocationId.Value))
            .GroupBy(r => r.CurrentLocationId!.Value).Select(g => new { Id = g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Id, x => x.N, ct);
        var reserved = await db.Reservations.AsNoTracking().Where(r => r.Status == ReservationStatus.Active && r.LocationId != null && ids.Contains(r.LocationId.Value))
            .Select(r => r.LocationId!.Value).Distinct().ToListAsync(ct);
        var legs = await db.TransportLegs.AsNoTracking().Where(l => ActiveLeg.Contains(l.State) &&
            ((l.SourceLocationCode != null && codes.Contains(l.SourceLocationCode)) || (l.DestinationLocationCode != null && codes.Contains(l.DestinationLocationCode))))
            .Select(l => new { l.SourceLocationCode, l.DestinationLocationCode }).ToListAsync(ct);
        var legCodes = legs.SelectMany(l => new[] { l.SourceLocationCode, l.DestinationLocationCode }).Where(c => c != null).Select(c => c!).ToHashSet();
        return buffers.Select(b => new BufferState(b.Code, b.Id, b.Name, racks.GetValueOrDefault(b.Id), reserved.Contains(b.Id) || legCodes.Contains(b.Code), b.ReconciliationRequired)).ToList();
    }

    public async Task<IReadOnlyList<BufferMismatch>> MismatchesAsync(int take, CancellationToken ct = default) =>
        await db.BufferMismatches.AsNoTracking().OrderByDescending(m => m.DetectedAt).Take(take).ToListAsync(ct);

    public Task<BufferMismatch?> OpenMismatchAsync(string locationCode, CancellationToken ct = default) =>
        db.BufferMismatches.FirstOrDefaultAsync(m => m.LocationCode == locationCode && m.Status == BufferMismatchStatus.Open, ct);

    public Task<BufferMismatch?> GetMismatchAsync(Guid id, CancellationToken ct = default) => db.BufferMismatches.FirstOrDefaultAsync(m => m.Id == id, ct);

    public void Add(BufferMismatch mismatch) => db.BufferMismatches.Add(mismatch);

    public async Task SetReconciliationAsync(string locationCode, bool required, DateTimeOffset now, CancellationToken ct = default)
    {
        var loc = await db.Locations.FirstOrDefaultAsync(l => l.Code == locationCode && l.RemovedAt == null, ct);
        if (loc is not null && loc.ReconciliationRequired != required) loc.SetReconciliationRequired(required, now);
    }
}
