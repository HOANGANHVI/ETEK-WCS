namespace WCS.Application.ConfigTransfer;

/// <summary>CR-026. The module is ON by default for Administrators (no setting needs to be changed); <see cref="Enabled"/> = false is only an emergency switch. The Docker deployment sets <see cref="BackupPath"/> to its volume (/config-backups). CR-076: outside a container an unset path means the folder of <see cref="DefaultBackupFolder"/>; inside a container there is no default, because files written there are lost with the container: Apply is refused until a volume is configured.</summary>
public sealed class ConfigTransferOptions
{
    public const string SectionName = "ConfigTransfer";
    public bool Enabled { get; set; } = true;
    /// <summary>Absolute path of a PERSISTENT folder (a Docker volume, never a temporary directory). Backups and uploaded packages are stored below it.</summary>
    public string? BackupPath { get; set; }
    /// <summary>CR-076: false = an unset <see cref="BackupPath"/> stays unset (and Apply is refused), as before CR-076.</summary>
    public bool UseDefaultBackupFolder { get; set; } = true;
    /// <summary>CR-076: true when <see cref="BackupPath"/> was filled with the default folder, which the system creates itself.</summary>
    public bool BackupPathIsDefault { get; private set; }

    public void ApplyDefaultBackupFolder(string? folder)
    {
        BackupPathIsDefault = false;
        if (!UseDefaultBackupFolder || !string.IsNullOrWhiteSpace(BackupPath) || string.IsNullOrWhiteSpace(folder)) return;
        BackupPath = folder; BackupPathIsDefault = true;
    }

    /// <summary>"ETEK-WCS/config-backups" in the local application data of the account that runs WCS; NULL in a container or when the account has no such folder.</summary>
    public static string? DefaultBackupFolder(bool inContainer, string? localApplicationData) =>
        inContainer || string.IsNullOrWhiteSpace(localApplicationData) ? null : Path.Combine(localApplicationData, "ETEK-WCS", "config-backups");
    public int MaxPackageMb { get; set; } = 20;
    public int MaxUncompressedMb { get; set; } = 50;
    public int PreviewMinutes { get; set; } = 30;
    public int MinFreeMb { get; set; } = 50;
    public string SourceSite { get; set; } = "";
}
