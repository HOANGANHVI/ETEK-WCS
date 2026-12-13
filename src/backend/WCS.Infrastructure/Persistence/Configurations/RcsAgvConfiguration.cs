using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WCS.Application.RcsAgvs;
using WCS.Domain.Rcs;

namespace WCS.Infrastructure.Persistence.Configurations;

/// <summary>CR-158: one new table (the AGV table); nothing existing changes.</summary>
internal sealed class RcsAgvConfiguration : IEntityTypeConfiguration<RcsAgv>
{
    public void Configure(EntityTypeBuilder<RcsAgv> b)
    {
        b.ToTable("rcs_agvs");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.RobotCode).HasMaxLength(64);
        b.Property(x => x.DisplayName).HasMaxLength(64);
        b.Property(x => x.UpdatedBy).HasMaxLength(100);
        b.Ignore(x => x.Label);
        b.HasIndex(x => x.RobotCode).IsUnique();
        b.HasIndex(x => x.Number).IsUnique();
    }
}

internal sealed class RcsAgvRepository(WcsDbContext db) : IRcsAgvRepository
{
    public Task<List<RcsAgv>> ListAsync(CancellationToken ct) => db.Set<RcsAgv>().ToListAsync(ct);
    public Task<RcsAgv?> GetAsync(Guid id, CancellationToken ct) => db.Set<RcsAgv>().FirstOrDefaultAsync(x => x.Id == id, ct);
    public void Add(RcsAgv agv) => db.Set<RcsAgv>().Add(agv);
    public void Remove(RcsAgv agv) => db.Set<RcsAgv>().Remove(agv);
}
