using WCS.Domain.Plc;

namespace WCS.Application.Plc;

/// <summary>
/// CR-044 (OW-2): one explicit declaration that a real PLC may be written at one point. All of PLC, station, signal and address must match the point; for a STRING the length in words
/// must match too, because it decides how far the write reaches. Nothing is a wildcard.
/// </summary>
public sealed class PlcWriteDeclaration
{
    public string PlcId { get; set; } = "";
    public string StationId { get; set; } = "";
    public string Signal { get; set; } = "";
    public string Address { get; set; } = "";
    public int? Words { get; set; }
}

/// <summary>
/// The last layer of a REAL write, on top of the mode, the write keys and the Admin write approval of a point (CR-044).
/// CR-125 (project owner 2026-12-03): the deployment declarations (<c>Plc:Write:AllowList</c>, <c>Plc:Write:ReservedAddresses</c> / released registers) are no longer needed and are ignored:
/// the Admin write approval in the UI decides which point is written. One fixed rule stays, computed from the IO configuration: WCS never writes a register that a PLC -> WCS point of the
/// same PLC uses (PLC_MissionRequest, PLC_ReaddyTranfer, PLC_MissionCompleted...), even when a point on it was approved by mistake. It never concerns reading or the simulator.
/// </summary>
public static class PlcWriteGuard
{
    public const string NotDeclared = "WRITE_NOT_DECLARED";
    public const string Reserved = "WRITE_ADDRESS_RESERVED";
    public const string ReservedConfigInvalid = "WRITE_RESERVED_CONFIG_INVALID";
    public const string AuditUnavailable = "WRITE_AUDIT_UNAVAILABLE";
    public const string UnknownPoint = "WRITE_POINT_UNKNOWN";
    /// <summary>CR-125: the address reaches a register the PLC writes (a PLC -> WCS point of the same PLC).</summary>
    public const string InputRegister = "WRITE_INPUT_REGISTER";

    private readonly record struct Range(PlcDevice Device, int From, int To);

    /// <summary>One entry is a single M or D address or an inclusive range of one device ("D1600", "D1600-D1601"). NULL = at least one entry cannot be read (nothing may be written then).</summary>
    private static List<Range>? ReservedRanges(IEnumerable<string> entries)
    {
        var result = new List<Range>();
        foreach (var entry in entries)
        {
            var parts = (entry ?? "").Split('-', StringSplitOptions.TrimEntries);
            if (parts.Length is < 1 or > 2 || !DeviceAddress.TryParse(parts[0], out var from) || !DeviceAddress.TryParse(parts[^1], out var to) || from.Device != to.Device || to.Number < from.Number) return null;
            result.Add(new Range(from.Device, from.Number, to.Number));
        }
        return result;
    }

    /// <summary>Whether the registers the point occupies include a reserved one. NULL = the reserved list is unreadable.</summary>
    public static bool? OverlapsReserved(PlcRuntimeOptions o, IoPointRef p)
    {
        var released = (o.Write.ReleasedAddressesText ?? "").Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (ReservedRanges(o.Write.ReservedAddresses.Where(x => !released.Contains((x ?? "").Trim()))) is not { } ranges) return null;
        var text = p.Address?.Trim().ToUpperInvariant() ?? "";
        if (!DeviceAddress.TryParse(text, out var a)) return text.StartsWith('M') || text.StartsWith('D') ? true : false;   // an M/D address that cannot be read is treated as reserved; reserved entries are M/D only
        var last = a.Number + Math.Max(1, p.DataType == PlcDataType.String ? p.WordLength ?? 1 : 1) - 1;
        return ranges.Any(r => r.Device == a.Device && a.Number <= r.To && last >= r.From);
    }

    /// <summary>CR-045: the declarations of <c>Plc:Write:AllowListText</c>. NULL = unreadable (nothing of it counts).</summary>
    public static IReadOnlyList<PlcWriteDeclaration>? ParseAllowList(string? text)
    {
        var result = new List<PlcWriteDeclaration>();
        foreach (var entry in (text ?? "").Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var f = entry.Split('|', StringSplitOptions.TrimEntries);
            int? words = null;
            if (f.Length is < 4 or > 5 || f.Take(4).Any(x => x.Length == 0 || x.Contains('*'))) return null;
            if (f.Length == 5) { if (!int.TryParse(f[4], out var w) || w <= 0) return null; words = w; }
            result.Add(new PlcWriteDeclaration { PlcId = f[0], StationId = f[1], Signal = f[2], Address = f[3], Words = words });
        }
        return result;
    }

    /// <summary>Every declaration in force: the list plus the text form. An unreadable text declares nothing at all (the list included): a half-understood configuration writes nothing.</summary>
    public static IReadOnlyList<PlcWriteDeclaration> Declarations(PlcRuntimeOptions o) =>
        ParseAllowList(o.Write.AllowListText) is { } text ? [.. o.Write.AllowList, .. text] : [];

    public static bool IsDeclared(PlcRuntimeOptions o, IoPointRef p)
    {
        if (string.IsNullOrWhiteSpace(p.Address)) return false;
        var address = DeviceAddress.Normalize(p.Address);
        return Declarations(o).Any(d => Same(d.PlcId, p.PlcId) && Same(d.StationId, p.StationId) && Same(d.Signal, p.SignalName)
            && !string.IsNullOrWhiteSpace(d.Address) && DeviceAddress.Normalize(d.Address) == address
            && (p.DataType != PlcDataType.String || (d.Words is { } w && w == p.WordLength)));
        static bool Same(string declared, string actual) => string.Equals(declared?.Trim(), actual, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// CR-125: the guard of a REAL write. NULL = passed. <paramref name="plcPoints"/> = the configured points of the PLC (every station); a PLC -> WCS point among them protects its register.
    /// An address that cannot be read is refused.
    /// </summary>
    public static (string Code, string Reason)? Check(IoPointRef p, IEnumerable<IoPointRef> plcPoints)
    {
        if (!DeviceAddress.TryParse(p.Address?.Trim().ToUpperInvariant() ?? "", out var a))
            return (InputRegister, $"Address {p.Address} cannot be read: writing is blocked.");
        var last = a.Number + Math.Max(1, p.DataType == PlcDataType.String ? p.WordLength ?? 1 : 1) - 1;
        foreach (var x in plcPoints)
        {
            if (x.Direction != PlcSignalDirection.PlcToSoftware || !string.Equals(x.PlcId, p.PlcId, StringComparison.OrdinalIgnoreCase)) continue;
            if (!DeviceAddress.TryParse(x.Address?.Trim().ToUpperInvariant() ?? "", out var b) || b.Device != a.Device) continue;
            var lastB = b.Number + Math.Max(1, x.DataType == PlcDataType.String ? x.WordLength ?? 1 : 1) - 1;
            if (a.Number <= lastB && last >= b.Number)
                return (InputRegister, $"Address {p.Address} is the register of {x.StationId}/{x.SignalName} (PLC -> WCS): WCS never writes it.");
        }
        return null;
    }
}

/// <summary>CR-044: the audit record of one write decision towards a PLC in a real mode.</summary>
/// <param name="Action">PLC_WRITE_DENIED, PLC_WRITE_AUTHORIZED (recorded BEFORE anything is sent) or PLC_WRITE_RESULT.</param>
public sealed record PlcWriteAuditRecord(string Action, bool Denied, bool Success, string Actor, string PlcId, string StationId, string Signal, string? Address, string Value, string Mode, string? Code, Guid? PointId);

public interface IPlcWriteAudit
{
    /// <summary>Stores the record durably. Throws when it cannot: an authorization that cannot be recorded means the write is not sent.</summary>
    Task RecordAsync(PlcWriteAuditRecord record, CancellationToken ct = default);
}
