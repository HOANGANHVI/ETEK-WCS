using WCS.Application.Abstractions;
using WCS.Application.Common;
using WCS.Application.Routing;
using WCS.Domain.Rcs;

namespace WCS.Application.RcsAgvs;

public interface IRcsAgvRepository
{
    Task<List<RcsAgv>> ListAsync(CancellationToken ct = default);
    Task<RcsAgv?> GetAsync(Guid id, CancellationToken ct = default);
    void Add(RcsAgv agv);
    void Remove(RcsAgv agv);
}

public sealed record RcsAgvView(Guid Id, string RobotCode, int Number, string DisplayName, string Label, DateTimeOffset UpdatedAt, string? UpdatedBy);
public sealed record RcsAgvInput(string? RobotCode, int Number, string? DisplayName);

/// <summary>
/// CR-158: the AGV table (robot code ↔ number sent to the PLC ↔ display name). Read by every signed-in user (screens show "AGV1 (22444)"); changed by an Admin only.
/// The number is the PLC value of Mission_Feedback; a robot that is not in the table is reported as 10 (error) and is never numbered by WCS itself.
/// </summary>
public sealed class RcsAgvService(IUnitOfWork uow, IRcsAgvRepository repo, IRoutingRepository routing, IClock clock)
{
    public Task<IReadOnlyList<RcsAgvView>> ListAsync(CancellationToken ct = default) => uow.ExecuteAsync<IReadOnlyList<RcsAgvView>>(async t => (await repo.ListAsync(t)).OrderBy(x => x.Number).Select(View).ToList(), ct);

    private static RcsAgvView View(RcsAgv a) => new(a.Id, a.RobotCode, a.Number, a.DisplayName, a.Label, a.UpdatedAt, a.UpdatedBy);

    /// <summary>The number written to Mission_Feedback for a robot code: the table's number, 10 when the robot is not listed. Inside the caller's unit of work.</summary>
    public async Task<int> NumberOfAsync(string? robotCode, CancellationToken t)
    {
        var code = (robotCode ?? "").Trim();
        if (code.Length == 0) return RcsAgv.ErrorNumber;
        var row = (await repo.ListAsync(t)).FirstOrDefault(x => string.Equals(x.RobotCode, code, StringComparison.OrdinalIgnoreCase));
        return row is { Number: > 0 and <= RcsAgv.MaxNumber } ? row.Number : RcsAgv.ErrorNumber;
    }

    /// <summary>"AGV1 (22444)" for a listed robot, the bare code for an unlisted one. Inside the caller's unit of work.</summary>
    public async Task<string> LabelOfAsync(string? robotCode, CancellationToken t)
    {
        var code = (robotCode ?? "").Trim();
        if (code.Length == 0) return code;
        var row = (await repo.ListAsync(t)).FirstOrDefault(x => string.Equals(x.RobotCode, code, StringComparison.OrdinalIgnoreCase));
        return row?.Label ?? code;
    }

    public Task<RcsAgvView> AddAsync(RcsAgvInput input, string? user, CancellationToken ct = default) => uow.ExecuteAsync(async t =>
    {
        var (code, name) = Check(input);
        var all = await repo.ListAsync(t);
        Unique(all, null, code, input.Number, name);
        var agv = new RcsAgv(code, input.Number, name, user, clock.UtcNow);
        repo.Add(agv);
        return View(agv);
    }, ct);

    public Task<RcsAgvView> UpdateAsync(Guid id, RcsAgvInput input, string? user, CancellationToken ct = default) => uow.ExecuteAsync(async t =>
    {
        var agv = await repo.GetAsync(id, t) ?? throw AppException.NotFound("AGV_NOT_FOUND", "AGV not found.");
        var (code, name) = Check(input);
        Unique(await repo.ListAsync(t), agv.Id, code, input.Number, name);
        // the code and the number are what an open order and the PLC rely on: they stay while an order of this AGV is open (the display name may change)
        if ((!string.Equals(agv.RobotCode, code, StringComparison.OrdinalIgnoreCase) || agv.Number != input.Number) && await routing.HasOpenLegWithRobotAsync(agv.RobotCode, t))
            throw AppException.Conflict("AGV_IN_USE", $"{agv.Label} has an open order: its robot code and number can change when the order ends.");
        agv.Update(code, input.Number, name, user, clock.UtcNow);
        return View(agv);
    }, ct);

    public Task DeleteAsync(Guid id, CancellationToken ct = default) => uow.ExecuteAsync(async t =>
    {
        var agv = await repo.GetAsync(id, t) ?? throw AppException.NotFound("AGV_NOT_FOUND", "AGV not found.");
        if (await routing.HasOpenLegWithRobotAsync(agv.RobotCode, t)) throw AppException.Conflict("AGV_IN_USE", $"{agv.Label} has an open order: delete it when the order ends.");
        repo.Remove(agv);
        return 0;
    }, ct);

    private static (string Code, string Name) Check(RcsAgvInput input)
    {
        var code = (input.RobotCode ?? "").Trim();
        var name = (input.DisplayName ?? "").Trim();
        if (code.Length == 0 || code.Length > 64) throw AppException.Validation("AGV_ROBOT_CODE_REQUIRED", "The robot code (from the RCS) is required, at most 64 characters.");
        if (name.Length == 0 || name.Length > 64) throw AppException.Validation("AGV_NAME_REQUIRED", "The display name is required, at most 64 characters.");
        if (input.Number < 1 || input.Number > RcsAgv.MaxNumber) throw AppException.Validation("AGV_NUMBER_RANGE", $"The number sent to the PLC is 1 to {RcsAgv.MaxNumber} (10 means an error).");
        return (code, name);
    }

    private static void Unique(List<RcsAgv> all, Guid? self, string code, int number, string name)
    {
        var others = all.Where(x => x.Id != self).ToList();
        if (others.Any(x => string.Equals(x.RobotCode, code, StringComparison.OrdinalIgnoreCase))) throw AppException.Conflict("AGV_CODE_DUPLICATE", $"Robot code {code} is already in the table.");
        if (others.Any(x => x.Number == number)) throw AppException.Conflict("AGV_NUMBER_DUPLICATE", $"Number {number} is already used by another AGV.");
        if (others.Any(x => string.Equals(x.DisplayName, name, StringComparison.OrdinalIgnoreCase))) throw AppException.Conflict("AGV_NAME_DUPLICATE", $"The name {name} is already used by another AGV.");
    }
}
