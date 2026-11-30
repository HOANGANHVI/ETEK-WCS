namespace WCS.Api.Api;

/// <summary>
/// CR-006 start-up check. In the Production environment a start on the in-memory PLC simulator is reported as a warning (CR-081: no longer refused, the mode is chosen in the UI). The PLC
/// handshake/integration must stay off on the simulator, so no automatic write path exists on simulated data.
/// </summary>
public static class ProductionSafety
{
    public const string AllowKey = "Plc:AllowSimulatorInProduction";

    public const string FleetAllowKey = "Rcs:Fleet:AllowSimulatorInProduction";

    /// <summary>
    /// CR-031 / CR-081: true when Production starts with a simulated AMR list (labelled as simulated). It no longer blocks the start: an Admin chooses the fleet source in the UI, and Real mode always uses
    /// the real RCS. <c>Rcs:Fleet:AllowSimulatorInProduction=true</c> only silences the warning.
    /// </summary>
    public static bool ValidateFleet(IConfiguration config, IHostEnvironment env) =>
        env.IsProduction() && !string.Equals(config["Rcs:Fleet:Source"], "Real", StringComparison.OrdinalIgnoreCase) && !config.GetValue(FleetAllowKey, false);

    /// <summary>True when Production starts on the PLC simulator (caller logs a warning). It no longer blocks the start (CR-081: an Admin changes the PLC mode in the UI), except for the automatic handshake on simulated data.</summary>
    public static bool Validate(IConfiguration config, IHostEnvironment env)
    {
        if (!env.IsProduction()) return false;
        var mode = config["Plc:Mode"];
        var simulator = string.IsNullOrWhiteSpace(mode) || mode.Trim().Equals("Simulator", StringComparison.OrdinalIgnoreCase);
        if (!simulator) return false;
        if (config.GetValue("Plc:Integration:Enabled", false))
            throw new InvalidOperationException("Plc:Integration:Enabled=true is not allowed together with the simulator in Production (no automatic handshake on simulated data).");
        return true;
    }
}
