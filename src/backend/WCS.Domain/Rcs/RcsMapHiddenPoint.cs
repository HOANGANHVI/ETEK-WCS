namespace WCS.Domain.Rcs;

/// <summary>
/// CR-128: a point an Admin hid on the WCS map. Kind "Point" = a point of the RCS XML (Key = its id, X / Y = where it was);
/// Kind "Data" = a position the Excel map data names without a road point (Key = its Map Data ID). Only the drawing of WCS changes: the imported files,
/// the RCS and the simulator are not touched. Deleting the record shows the point again.
/// </summary>
public class RcsMapHiddenPoint
{
    public const string PointKind = "Point";
    public const string DataKind = "Data";

    private RcsMapHiddenPoint() { }
    public RcsMapHiddenPoint(string mapId, string kind, string key, double x, double y, string? label, string? by, DateTimeOffset now)
    {
        MapId = mapId; Kind = kind; Key = key; X = x; Y = y; Label = label; HiddenBy = by; HiddenAt = now;
    }

    public string MapId { get; private set; } = "";
    public string Kind { get; private set; } = "";
    public string Key { get; private set; } = "";
    public double X { get; private set; }
    public double Y { get; private set; }
    public string? Label { get; private set; }
    public DateTimeOffset HiddenAt { get; private set; }
    public string? HiddenBy { get; private set; }
}
