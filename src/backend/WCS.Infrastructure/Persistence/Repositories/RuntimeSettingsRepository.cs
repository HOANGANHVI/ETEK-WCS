using Microsoft.EntityFrameworkCore;
using WCS.Application.RuntimeSettings;
using WCS.Domain.Config;

namespace WCS.Infrastructure.Persistence.Repositories;

internal sealed class RuntimeSettingsRepository(WcsDbContext db) : IRuntimeSettingsRepository
{
    public async Task<IReadOnlyList<RuntimeSetting>> ListAsync(CancellationToken ct = default) => await db.RuntimeSettings.AsNoTracking().ToListAsync(ct);
    public Task<RuntimeSetting?> GetAsync(string kind, CancellationToken ct = default) => db.RuntimeSettings.FirstOrDefaultAsync(x => x.Kind == kind, ct);
    public void Add(RuntimeSetting row) => db.RuntimeSettings.Add(row);
}
