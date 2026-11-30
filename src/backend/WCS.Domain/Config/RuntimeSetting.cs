namespace WCS.Domain.Config;

/// <summary>
/// CR-081: one group of switches that an Admin changes in the UI and that takes effect without a restart. While a group has no row, the deployment configuration supplies its values;
/// once saved, the row decides. A secret is kept only in protected form.
/// </summary>
public sealed class RuntimeSetting
{
    private RuntimeSetting() { }

    public RuntimeSetting(string kind) => Kind = kind;

    public string Kind { get; private set; } = "";
    public string SettingsJson { get; private set; } = "{}";
    public string? ProtectedSecret { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public string UpdatedBy { get; private set; } = "";

    public void Save(string settingsJson, string? protectedSecret, string actor, DateTimeOffset now)
    {
        SettingsJson = settingsJson;
        ProtectedSecret = protectedSecret;
        UpdatedBy = actor;
        UpdatedAt = now;
    }
}
