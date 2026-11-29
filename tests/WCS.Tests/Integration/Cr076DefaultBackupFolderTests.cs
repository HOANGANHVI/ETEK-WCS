using Microsoft.Extensions.Options;
using WCS.Application.ConfigTransfer;

namespace WCS.Tests.Integration;

/// <summary>CR-076: outside a container an unset backup folder means a persistent folder of the account that runs WCS; the system creates it.</summary>
public class Cr076DefaultBackupFolderTests
{
    [Fact]
    public void There_is_a_default_folder_only_outside_a_container()
    {
        Assert.Equal(Path.Combine("base", "ETEK-WCS", "config-backups"), ConfigTransferOptions.DefaultBackupFolder(false, "base"));
        Assert.Null(ConfigTransferOptions.DefaultBackupFolder(true, "base"));
        Assert.Null(ConfigTransferOptions.DefaultBackupFolder(false, ""));
    }

    [Fact]
    public void A_configured_folder_is_never_replaced_and_the_switch_keeps_the_earlier_behaviour()
    {
        var configured = new ConfigTransferOptions { BackupPath = "/config-backups" };
        configured.ApplyDefaultBackupFolder("other");
        Assert.Equal("/config-backups", configured.BackupPath); Assert.False(configured.BackupPathIsDefault);
        var off = new ConfigTransferOptions { UseDefaultBackupFolder = false };
        off.ApplyDefaultBackupFolder("other");
        Assert.Null(off.BackupPath);
        Assert.Contains("not configured", new ConfigBackupService(Options.Create(off)).Problem());
    }

    [Fact]
    public void An_unset_folder_becomes_the_default_which_is_created_and_usable()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "cr076-" + Guid.NewGuid().ToString("N"));   // not under the temporary folder, which is refused
        try
        {
            var o = new ConfigTransferOptions { BackupPath = "  ", MinFreeMb = 1 };
            o.ApplyDefaultBackupFolder(ConfigTransferOptions.DefaultBackupFolder(false, root));
            Assert.True(o.BackupPathIsDefault);
            Assert.Null(new ConfigBackupService(Options.Create(o)).Problem());
            Assert.True(Directory.Exists(Path.Combine(root, "ETEK-WCS", "config-backups", "backups")));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
