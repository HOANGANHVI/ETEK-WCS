using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WCS.Domain.Routing;
using WCS.Domain.Tasks;

namespace WCS.Infrastructure.History;

/// <summary>CR-114: the history columns (additive, nullable). An index on ArchivedAt keeps the default lists (ArchivedAt IS NULL) and the history view fast.</summary>
internal sealed class TaskHistoryArchiveConfiguration : IEntityTypeConfiguration<TransportTask>
{
    public void Configure(EntityTypeBuilder<TransportTask> b)
    {
        b.Property(x => x.ArchivedBy).HasMaxLength(100);
        b.Property(x => x.ArchiveReason).HasMaxLength(500);
        b.HasIndex(x => x.ArchivedAt);
    }
}

internal sealed class OrderHistoryArchiveConfiguration : IEntityTypeConfiguration<TransportOrder>
{
    public void Configure(EntityTypeBuilder<TransportOrder> b)
    {
        b.Property(x => x.ArchivedBy).HasMaxLength(100);
        b.Property(x => x.ArchiveReason).HasMaxLength(500);
        b.HasIndex(x => x.ArchivedAt);
    }
}
