using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WCS.Domain.Agvs;
using WCS.Domain.Common;
using WCS.Domain.Inventory;
using WCS.Domain.Locations;
using WCS.Domain.Tasks;

namespace WCS.Infrastructure.Persistence.Configurations;

internal sealed class AgvConfiguration : IEntityTypeConfiguration<Agv>
{
    public void Configure(EntityTypeBuilder<Agv> b)
    {
        b.ToTable("agvs");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever(); // ids are assigned by the application; without this EF treats a new child with a preset Guid as Modified (UPDATE hits 0 rows)
        b.Property(x => x.Code).HasMaxLength(50).IsRequired();
        b.Property(x => x.RcsRobotCode).HasMaxLength(100);
        b.Property(x => x.StatusDetail).HasMaxLength(500);
        b.Property(x => x.DispatchHold).HasDefaultValue(false);   // CR-008B-5 (additive)
        b.Property(x => x.DispatchHoldReason).HasMaxLength(200);
        b.Property(x => x.Version).IsRowVersion(); // PostgreSQL xmin
        b.Ignore(x => x.CarriedRackKind);
        b.HasIndex(x => x.Code).IsUnique();
        // One AGV per business role (AGV1 = full racks, AGV2 = empty racks).
        b.HasIndex(x => x.Role).IsUnique();
        // A robot code identifies one AGV in RCS.
        b.HasIndex(x => x.RcsRobotCode).IsUnique().HasFilter("\"RcsRobotCode\" IS NOT NULL");
    }
}

internal sealed class LocationConfiguration : IEntityTypeConfiguration<Location>
{
    public void Configure(EntityTypeBuilder<Location> b)
    {
        b.ToTable("locations", t => t.HasCheckConstraint("ck_locations_capacity", "\"RackCapacity\" >= 0"));
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever(); // ids are assigned by the application; without this EF treats a new child with a preset Guid as Modified (UPDATE hits 0 rows)
        b.Property(x => x.Code).HasMaxLength(50).IsRequired();
        b.Property(x => x.Name).HasMaxLength(200).IsRequired();
        b.Property(x => x.Version).IsRowVersion();
        b.HasIndex(x => x.Code).IsUnique().HasFilter("\"RemovedAt\" IS NULL");   // CR-057: a removed location frees its code
        // CR-036 (additive, nullable): model and role of a location. NULL for every existing location.
        b.HasOne<ProductModel>().WithMany().HasForeignKey(x => x.ProductModelId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.ProductModelId);
    }
}

internal sealed class ProductModelConfiguration : IEntityTypeConfiguration<ProductModel>
{
    public void Configure(EntityTypeBuilder<ProductModel> b)
    {
        b.ToTable("product_models");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Code).HasMaxLength(40).IsRequired();
        b.Property(x => x.Name).HasMaxLength(200).IsRequired();
        b.HasIndex(x => x.Code).IsUnique();
    }
}

internal sealed class RackConfiguration : IEntityTypeConfiguration<Rack>
{
    public void Configure(EntityTypeBuilder<Rack> b)
    {
        // IN_TRANSIT racks have no location (a rack has at most one current location, inventory-management.md 4.4).
        b.ToTable("racks", t => t.HasCheckConstraint("ck_racks_transit_no_location",
            "\"Status\" <> 'InTransit' OR \"CurrentLocationId\" IS NULL"));
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever(); // ids are assigned by the application; without this EF treats a new child with a preset Guid as Modified (UPDATE hits 0 rows)
        b.Property(x => x.ExternalRackId).HasMaxLength(100);
        b.Property(x => x.RackType).HasMaxLength(100);
        b.Property(x => x.Version).IsRowVersion();
        b.HasOne<Location>().WithMany().HasForeignKey(x => x.CurrentLocationId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.CurrentLocationId);
        // CR-036 (additive): the model is NULL for every existing rack (never inferred); the disposition of every existing rack is 'Auto'.
        b.HasOne<ProductModel>().WithMany().HasForeignKey(x => x.ProductModelId).OnDelete(DeleteBehavior.Restrict);
        b.Property(x => x.Disposition).HasDefaultValue(RackDisposition.Auto);
        b.HasIndex(x => new { x.CurrentLocationId, x.Disposition });
        // A rack id, when known, identifies exactly one rack (NEEDS_CONFIRMATION: rack id model).
        b.HasIndex(x => x.ExternalRackId).IsUnique().HasFilter("\"ExternalRackId\" IS NOT NULL");
    }
}

internal sealed class ReservationConfiguration : IEntityTypeConfiguration<Reservation>
{
    public void Configure(EntityTypeBuilder<Reservation> b)
    {
        b.ToTable("reservations");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever(); // ids are assigned by the application; without this EF treats a new child with a preset Guid as Modified (UPDATE hits 0 rows)
        b.HasIndex(x => x.TaskId);
        b.HasIndex(x => new { x.LocationId, x.Status });
        // Two tasks can never hold the same rack: unique while the source-rack reservation is ACTIVE.
        b.HasIndex(x => x.RackId).IsUnique()
            .HasFilter("\"Status\" = 'Active' AND \"Kind\" = 'SourceRack' AND \"RackId\" IS NOT NULL");
    }
}

internal sealed class InventoryTransactionConfiguration : IEntityTypeConfiguration<InventoryTransaction>
{
    public void Configure(EntityTypeBuilder<InventoryTransaction> b)
    {
        b.ToTable("inventory_transactions");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever(); // ids are assigned by the application; without this EF treats a new child with a preset Guid as Modified (UPDATE hits 0 rows)
        b.Property(x => x.UserName).HasMaxLength(100);
        b.Property(x => x.Note).HasMaxLength(1000);
        b.HasIndex(x => x.TaskId);
        b.HasIndex(x => x.FromLocationId);
        b.HasIndex(x => x.ToLocationId);
        b.HasIndex(x => x.OccurredAt);
    }
}

internal sealed class StationRequestConfiguration : IEntityTypeConfiguration<WCS.Domain.Intake.StationRequestRecord>
{
    public void Configure(EntityTypeBuilder<WCS.Domain.Intake.StationRequestRecord> b)
    {
        b.ToTable("station_requests");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.RequestKey).HasMaxLength(300).IsRequired();
        b.Property(x => x.StationCode).HasMaxLength(50).IsRequired();
        b.Property(x => x.Flow).HasMaxLength(50).IsRequired();
        b.Property(x => x.LastError).HasMaxLength(500);
        b.Property(x => x.Version).IsRowVersion();
        b.Ignore(x => x.IsPending);
        b.HasIndex(x => x.RequestKey).IsUnique();            // request idempotency: one record per PlcId:Station:Request_ID
        b.HasIndex(x => new { x.Status, x.FirstSeenAt });
    }
}

internal sealed class ProcessedEventConfiguration : IEntityTypeConfiguration<ProcessedEvent>
{
    public void Configure(EntityTypeBuilder<ProcessedEvent> b)
    {
        b.ToTable("processed_events");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever(); // ids are assigned by the application; without this EF treats a new child with a preset Guid as Modified (UPDATE hits 0 rows)
        b.Property(x => x.Source).HasMaxLength(50).IsRequired();
        b.Property(x => x.EventKey).HasMaxLength(200).IsRequired();
        b.HasIndex(x => new { x.Source, x.EventKey }).IsUnique(); // callback idempotency
    }
}

internal sealed class TransportTaskConfiguration : IEntityTypeConfiguration<TransportTask>
{
    public void Configure(EntityTypeBuilder<TransportTask> b)
    {
        b.ToTable("transport_tasks");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever(); // ids are assigned by the application; without this EF treats a new child with a preset Guid as Modified (UPDATE hits 0 rows)
        b.Property(x => x.RequestKey).HasMaxLength(200).IsRequired();
        b.Property(x => x.RcsRequestCode).HasMaxLength(100).IsRequired();
        b.Property(x => x.CorrelationId).HasMaxLength(100);   // CR-021
        b.HasIndex(x => x.CorrelationId);
        b.Property(x => x.RcsTaskCode).HasMaxLength(100);
        b.Property(x => x.RobotCode).HasMaxLength(64);   // CR-028
        b.HasIndex(x => x.RobotCode);
        b.Ignore(x => x.IsRcsManaged);
        b.Property(x => x.StateReason).HasMaxLength(1000);
        b.Property(x => x.StateReasonCode).HasMaxLength(100);
        b.Property(x => x.StateReasonArgsJson).HasColumnType("text");
        b.Property(x => x.RequestedBy).HasMaxLength(100);
        b.Property(x => x.Version).IsRowVersion();
        b.Ignore(x => x.IsTerminal);
        b.Ignore(x => x.OccupiesAgv);

        b.HasOne<Agv>().WithMany().HasForeignKey(x => x.AgvId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Location>().WithMany().HasForeignKey(x => x.RequestLocationId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Location>().WithMany().HasForeignKey(x => x.SourceLocationId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Location>().WithMany().HasForeignKey(x => x.DestinationLocationId).OnDelete(DeleteBehavior.Restrict);

        b.HasMany(x => x.History).WithOne().HasForeignKey(h => h.TaskId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.History).HasField("_history").UsePropertyAccessMode(PropertyAccessMode.Field);

        b.HasIndex(x => x.RequestKey).IsUnique();   // request idempotency
        b.HasIndex(x => x.RcsRequestCode).IsUnique();
        b.HasIndex(x => x.RcsTaskCode).IsUnique().HasFilter("\"RcsTaskCode\" IS NOT NULL");
        b.HasIndex(x => new { x.AgvId, x.State, x.CreatedAt });
        b.HasIndex(x => x.State);

        // PER_AGV (BR-01): at most ONE AGV-occupying task per AGV, enforced by the database itself.
        // CR-028: this rule belongs to the Legacy dispatch (WCS chooses the AGV). A task of the RcsManaged dispatch (RcsDispatchState not null) is chosen by the RCS, which may queue
        // several tasks on one robot, so it is outside the rule; every task created before CR-028 has RcsDispatchState NULL and stays under it exactly as before.
        var occupying = string.Join(", ", TaskStateMachine.AgvOccupyingStates.Select(s => $"'{s}'"));
        b.HasIndex(x => x.AgvId).IsUnique().HasDatabaseName("ux_transport_tasks_one_active_per_agv")
            .HasFilter($"\"AgvId\" IS NOT NULL AND \"RcsDispatchState\" IS NULL AND \"State\" IN ({occupying})");
    }
}

internal sealed class TaskHistoryConfiguration : IEntityTypeConfiguration<TaskHistoryEntry>
{
    public void Configure(EntityTypeBuilder<TaskHistoryEntry> b)
    {
        b.ToTable("task_history");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever(); // ids are assigned by the application; without this EF treats a new child with a preset Guid as Modified (UPDATE hits 0 rows)
        b.Property(x => x.EventName).HasMaxLength(100).IsRequired();
        b.Property(x => x.Detail).HasMaxLength(2000);
        b.Property(x => x.DetailCode).HasMaxLength(100);
        b.Property(x => x.DetailArgsJson).HasColumnType("text");
        b.Property(x => x.Source).HasMaxLength(50).IsRequired();
        b.HasIndex(x => new { x.TaskId, x.OccurredAt });
    }
}

internal sealed class ConnectionSettingConfiguration : IEntityTypeConfiguration<ConnectionSetting>
{
    public void Configure(EntityTypeBuilder<ConnectionSetting> b)
    {
        b.ToTable("connection_settings");
        b.HasKey(x => x.Kind);
        b.Property(x => x.SettingsJson).HasColumnType("text").IsRequired();
        b.Property(x => x.ProtectedSecrets).HasColumnType("text"); // encrypted blob, never plaintext
        b.Property(x => x.LastTestMode).HasMaxLength(40);
        b.Property(x => x.LastTestMessage).HasMaxLength(1000);
        b.Property(x => x.LastError).HasMaxLength(1000);
        b.Property(x => x.UpdatedBy).HasMaxLength(100);
        b.Property(x => x.Version).IsRowVersion();
    }
}

internal sealed class AppUserConfiguration : IEntityTypeConfiguration<WCS.Domain.Users.AppUser>
{
    public void Configure(EntityTypeBuilder<WCS.Domain.Users.AppUser> b)
    {
        b.ToTable("app_users");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Username).HasMaxLength(50).IsRequired();
        b.Property(x => x.DisplayName).HasMaxLength(100).IsRequired();
        b.Property(x => x.Theme).HasMaxLength(10).IsRequired().HasDefaultValue(WCS.Domain.Users.UserPreferences.DefaultTheme);
        b.Property(x => x.SidebarCollapsed).HasDefaultValue(false);
        b.Property(x => x.Email).HasMaxLength(WCS.Domain.Users.AppUser.EmailMax);
        b.Property(x => x.Position).HasMaxLength(WCS.Domain.Users.AppUser.OrganizationMax);
        b.Property(x => x.Department).HasMaxLength(WCS.Domain.Users.AppUser.OrganizationMax);
        b.Property(x => x.PasswordHash).HasMaxLength(500).IsRequired(); // salted hash only, never the password
        b.HasIndex(x => x.Username).IsUnique();
        b.Property(x => x.Version).IsRowVersion();
    }
}

internal sealed class UserAvatarConfiguration : IEntityTypeConfiguration<WCS.Domain.Users.UserAvatar>
{
    public void Configure(EntityTypeBuilder<WCS.Domain.Users.UserAvatar> b)
    {
        b.ToTable("user_avatars");
        b.HasKey(x => x.UserId);
        b.Property(x => x.UserId).ValueGeneratedNever();
        b.Property(x => x.ContentType).HasMaxLength(30).IsRequired();
        b.Property(x => x.Data).IsRequired();
        // The avatar belongs to the account and goes with it; the account is never touched when the image changes.
        b.HasOne<WCS.Domain.Users.AppUser>().WithOne().HasForeignKey<WCS.Domain.Users.UserAvatar>(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class AuditEntryConfiguration : IEntityTypeConfiguration<WCS.Domain.Users.AuditEntry>
{
    public void Configure(EntityTypeBuilder<WCS.Domain.Users.AuditEntry> b)
    {
        b.ToTable("audit_log");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Actor).HasMaxLength(100);
        b.Property(x => x.ActorRole).HasMaxLength(40);
        b.Property(x => x.Action).HasMaxLength(100).IsRequired();
        b.Property(x => x.TargetType).HasMaxLength(50);
        b.Property(x => x.TargetId).HasMaxLength(100);
        b.Property(x => x.Detail).HasMaxLength(1000);
        b.Property(x => x.BeforeJson).HasColumnType("text");
        b.Property(x => x.AfterJson).HasColumnType("text");
        b.Property(x => x.IpAddress).HasMaxLength(64);
        b.HasIndex(x => x.OccurredAt);
        b.HasIndex(x => new { x.Actor, x.OccurredAt });
        b.HasIndex(x => x.Action);
    }
}

internal sealed class SystemMaintenanceConfiguration : IEntityTypeConfiguration<SystemMaintenance>
{
    public void Configure(EntityTypeBuilder<SystemMaintenance> b)
    {
        b.ToTable("system_maintenance", t => t.HasCheckConstraint("ck_system_maintenance_singleton", "\"Id\" = 1"));   // CR-026: exactly one row
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Reason).HasMaxLength(300);
        b.Property(x => x.ChangedBy).HasMaxLength(100);
        b.Property(x => x.Version).IsRowVersion();
        b.HasData(new { Id = SystemMaintenance.SingletonId, Enabled = false, UpdatedAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero) });   // off by default
    }
}

internal sealed class ConfigTransferSessionConfiguration : IEntityTypeConfiguration<ConfigTransferSession>
{
    public void Configure(EntityTypeBuilder<ConfigTransferSession> b)
    {
        b.ToTable("config_transfer_sessions");   // CR-026: bookkeeping only (hashes, token, counts, file names) - never the content of a package
        b.HasKey(x => x.Id);
        b.Property(x => x.PackageSha256).HasMaxLength(64).IsRequired();
        b.Property(x => x.PackageFile).HasMaxLength(200).IsRequired();
        b.Property(x => x.Actor).HasMaxLength(100).IsRequired();
        b.Property(x => x.SelectionJson).HasColumnType("text");
        b.Property(x => x.PlanHash).HasMaxLength(64);
        b.Property(x => x.PreviewToken).HasMaxLength(64);
        b.Property(x => x.ResultJson).HasColumnType("text");
        b.Property(x => x.BackupFile).HasMaxLength(200);
        b.Property(x => x.ErrorCode).HasMaxLength(100);
        b.Property(x => x.Version).IsRowVersion();
        b.HasIndex(x => x.CreatedAt);
    }
}

internal sealed class RcsAmrSnapshotConfiguration : IEntityTypeConfiguration<WCS.Domain.Fleet.RcsAmrSnapshot>
{
    public void Configure(EntityTypeBuilder<WCS.Domain.Fleet.RcsAmrSnapshot> b)
    {
        b.ToTable("rcs_amr_snapshots");   // CR-027: read model of the RCS fleet; never replaces the agvs table
        b.HasKey(x => new { x.Source, x.RobotCode });
        b.Property(x => x.RobotCode).HasMaxLength(64);
        foreach (var p in new[] { nameof(WCS.Domain.Fleet.RcsAmrSnapshot.RobotDir), nameof(WCS.Domain.Fleet.RcsAmrSnapshot.Battery), nameof(WCS.Domain.Fleet.RcsAmrSnapshot.PosX), nameof(WCS.Domain.Fleet.RcsAmrSnapshot.PosY),
                     nameof(WCS.Domain.Fleet.RcsAmrSnapshot.Speed), nameof(WCS.Domain.Fleet.RcsAmrSnapshot.Status), nameof(WCS.Domain.Fleet.RcsAmrSnapshot.ExclType), nameof(WCS.Domain.Fleet.RcsAmrSnapshot.Stop),
                     nameof(WCS.Domain.Fleet.RcsAmrSnapshot.PodDir) })
            b.Property(p).HasMaxLength(32);
        b.Property(x => x.RobotIp).HasMaxLength(64);
        b.Property(x => x.MapCode).HasMaxLength(64);
        b.Property(x => x.PodCode).HasMaxLength(64);
        b.Property(x => x.PathJson).HasColumnType("text");
        b.HasIndex(x => new { x.Source, x.LastSeenAt });
    }
}

internal sealed class RcsFleetStateConfiguration : IEntityTypeConfiguration<WCS.Domain.Fleet.RcsFleetState>
{
    public void Configure(EntityTypeBuilder<WCS.Domain.Fleet.RcsFleetState> b)
    {
        b.ToTable("rcs_fleet_state");
        b.HasKey(x => x.Source);
        b.Property(x => x.LastErrorCode).HasMaxLength(100);
        b.Property(x => x.LastErrorMessage).HasMaxLength(300);
    }
}

internal sealed class RcsApiTestConfiguration : IEntityTypeConfiguration<WCS.Domain.RcsDiagnostics.RcsApiTest>
{
    public void Configure(EntityTypeBuilder<WCS.Domain.RcsDiagnostics.RcsApiTest> b)
    {
        b.ToTable("rcs_api_tests");   // CR-032: diagnostic history of manual RCS API calls (masked request / response); never read by dispatch, inventory or the fleet monitor
        b.HasKey(x => x.Id);
        b.Property(x => x.Username).HasMaxLength(100); b.Property(x => x.UserRole).HasMaxLength(30);
        b.Property(x => x.Api).HasMaxLength(60); b.Property(x => x.Group).HasMaxLength(30); b.Property(x => x.RequestId).HasMaxLength(100); b.Property(x => x.Endpoint).HasMaxLength(300);
        b.Property(x => x.RcsCode).HasMaxLength(20); b.Property(x => x.RcsMessage).HasMaxLength(300); b.Property(x => x.Outcome).HasMaxLength(40); b.Property(x => x.ErrorMessage).HasMaxLength(500);
        b.HasIndex(x => x.ExecutedAt); b.HasIndex(x => new { x.Api, x.ExecutedAt });
    }
}

internal sealed class RcsCallbackLogConfiguration : IEntityTypeConfiguration<WCS.Domain.RcsDiagnostics.RcsCallbackLogEntry>
{
    public void Configure(EntityTypeBuilder<WCS.Domain.RcsDiagnostics.RcsCallbackLogEntry> b)
    {
        b.ToTable("rcs_callback_log");   // CR-032: callbacks RECEIVED from the RCS (empty while WCS has no receiver; nothing is fabricated)
        b.HasKey(x => x.Id);
        b.Property(x => x.Callback).HasMaxLength(40); b.Property(x => x.Path).HasMaxLength(200); b.Property(x => x.SourceAddress).HasMaxLength(60); b.Property(x => x.ErrorMessage).HasMaxLength(500);
        b.HasIndex(x => x.ReceivedAt);
        // CR-080
        b.Property(x => x.ReqCode).HasMaxLength(64); b.Property(x => x.Method).HasMaxLength(64); b.Property(x => x.TaskCode).HasMaxLength(64); b.Property(x => x.RobotCode).HasMaxLength(64); b.Property(x => x.PositionCode).HasMaxLength(64); b.Property(x => x.BodyHash).HasMaxLength(64);
        b.HasIndex(x => new { x.ReqCode, x.TaskCode, x.BodyHash }).IsUnique();   // rows without these values (older rows, unreadable bodies) do not collide: NULLs are distinct
        b.HasIndex(x => new { x.State, x.ReceivedAt });
        b.HasIndex(x => x.SessionId); b.HasIndex(x => x.TaskCode);
    }
}

internal sealed class DataChangeConfiguration : IEntityTypeConfiguration<WCS.Domain.Logging.DataChange>
{
    public void Configure(EntityTypeBuilder<WCS.Domain.Logging.DataChange> b)
    {
        b.ToTable("data_changes");   // CR-080: before / after of business records, append-only
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Seq).UseIdentityAlwaysColumn();
        b.Property(x => x.EntityType).HasMaxLength(60).IsRequired(); b.Property(x => x.ChangeType).HasMaxLength(20).IsRequired(); b.Property(x => x.ChangesJson).IsRequired();
        b.Property(x => x.Source).HasMaxLength(40).IsRequired(); b.Property(x => x.Actor).HasMaxLength(100); b.Property(x => x.Reason).HasMaxLength(500); b.Property(x => x.CorrelationId).HasMaxLength(100);
        b.HasIndex(x => new { x.OwnerId, x.Seq }); b.HasIndex(x => x.EntityId); b.HasIndex(x => x.OccurredAt);
    }
}

internal sealed class RcsTaskSessionConfiguration : IEntityTypeConfiguration<WCS.Domain.Rcs.RcsTaskSession>
{
    public void Configure(EntityTypeBuilder<WCS.Domain.Rcs.RcsTaskSession> b)
    {
        b.ToTable("rcs_task_sessions");   // CR-080
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.RequestCode).HasMaxLength(64).IsRequired(); b.Property(x => x.CreateReqCode).HasMaxLength(32).IsRequired(); b.Property(x => x.RcsTaskId).HasMaxLength(64);
        b.Property(x => x.TaskTyp).HasMaxLength(16); b.Property(x => x.AgvCode).HasMaxLength(16); b.Property(x => x.LastRcsStatus).HasMaxLength(30); b.Property(x => x.Note).HasMaxLength(500); b.Property(x => x.ClosedBy).HasMaxLength(100);
        b.Property(x => x.Version).IsRowVersion();
        b.HasIndex(x => x.RequestCode).IsUnique();
        b.HasIndex(x => x.RcsTaskId).IsUnique();
        b.HasIndex(x => x.State);
    }
}

internal sealed class ProcessRcsPlanConfiguration : IEntityTypeConfiguration<WCS.Domain.Routing.ProcessRcsPlan>
{
    public void Configure(EntityTypeBuilder<WCS.Domain.Routing.ProcessRcsPlan> b)
    {
        b.ToTable("process_rcs_plans");
        b.HasKey(x => x.ProcessCode);
        b.Property(x => x.ProcessCode).HasMaxLength(40);
        b.Property(x => x.PlanJson).HasColumnType("jsonb");
        b.Property(x => x.UpdatedBy).HasMaxLength(100);
    }
}

internal sealed class PlcSignalMemoryConfiguration : IEntityTypeConfiguration<WCS.Domain.Routing.PlcSignalMemory>
{
    public void Configure(EntityTypeBuilder<WCS.Domain.Routing.PlcSignalMemory> b)
    {
        b.ToTable("plc_signal_memory");
        b.HasKey(x => new { x.Station, x.Signal });
        b.Property(x => x.Station).HasMaxLength(20);
        b.Property(x => x.Signal).HasMaxLength(60);
        b.Property(x => x.Note).HasMaxLength(500);
        b.Property(x => x.Version).IsRowVersion();
    }
}

internal sealed class PlcWriteRecordConfiguration : IEntityTypeConfiguration<WCS.Domain.Routing.PlcWriteRecord>
{
    public void Configure(EntityTypeBuilder<WCS.Domain.Routing.PlcWriteRecord> b)
    {
        b.ToTable("plc_write_records");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Station).HasMaxLength(20);
        b.Property(x => x.Signal).HasMaxLength(60);
        b.Property(x => x.State).HasConversion<string>().HasMaxLength(12);
        b.Property(x => x.Detail).HasMaxLength(500);
        b.Property(x => x.Version).IsRowVersion();
        b.HasIndex(x => x.State);
        b.HasIndex(x => new { x.Station, x.Signal, x.CreatedAt });
        b.HasIndex(x => x.OrderId);
    }
}

internal sealed class LegTriggerStateConfiguration : IEntityTypeConfiguration<WCS.Domain.Routing.LegTriggerState>
{
    public void Configure(EntityTypeBuilder<WCS.Domain.Routing.LegTriggerState> b)
    {
        b.ToTable("leg_trigger_states");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Phase).HasConversion<string>().HasMaxLength(10);
        b.Property(x => x.Stage).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.ArrivedBy).HasMaxLength(120);
        b.Property(x => x.PermittedBy).HasMaxLength(120);
        b.Property(x => x.LeftBy).HasMaxLength(120);
        b.Property(x => x.Note).HasMaxLength(600);
        b.Property(x => x.Version).IsRowVersion();
        b.HasIndex(x => new { x.LegId, x.Phase }).IsUnique();
        b.HasIndex(x => x.Stage);
    }
}

internal sealed class RcsTripTemplateConfiguration : IEntityTypeConfiguration<WCS.Domain.Rcs.RcsTripTemplate>
{
    public void Configure(EntityTypeBuilder<WCS.Domain.Rcs.RcsTripTemplate> b)
    {
        b.ToTable("rcs_trip_templates");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Name).HasMaxLength(80);
        b.Property(x => x.TaskTyp).HasMaxLength(16);
        b.Property(x => x.AgvCode).HasMaxLength(5);
        b.Property(x => x.PathJson).HasColumnType("jsonb");
        b.Property(x => x.StepsJson).HasColumnType("jsonb");
        b.Property(x => x.UpdatedBy).HasMaxLength(100);
        b.HasIndex(x => x.Name).IsUnique();
    }
}

internal sealed class RcsTripConfiguration : IEntityTypeConfiguration<WCS.Domain.Rcs.RcsTrip>
{
    public void Configure(EntityTypeBuilder<WCS.Domain.Rcs.RcsTrip> b)
    {
        b.ToTable("rcs_trips");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.TemplateName).HasMaxLength(80);
        b.Property(x => x.TaskTyp).HasMaxLength(16);
        b.Property(x => x.AgvCode).HasMaxLength(5);
        b.Property(x => x.PathJson).HasColumnType("jsonb");
        b.Property(x => x.CreateReqCode).HasMaxLength(32);
        b.Property(x => x.RcsTaskId).HasMaxLength(64);
        b.Property(x => x.State).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Result).HasConversion<string>().HasMaxLength(10);
        b.Property(x => x.LastMessage).HasMaxLength(500);
        b.Property(x => x.LastRcsStatus).HasMaxLength(40);
        b.Property(x => x.Reason).HasMaxLength(500);
        b.Property(x => x.CloseNote).HasMaxLength(1000);
        b.Property(x => x.ClosedBy).HasMaxLength(100);
        b.Property(x => x.CreatedBy).HasMaxLength(100);
        b.Property(x => x.Version).IsRowVersion();
        b.HasIndex(x => x.RcsTaskId);
        b.HasIndex(x => x.CreatedAt);
        // only one trip can be open at a time, whatever happens concurrently
        b.HasIndex(x => x.ClosedAt, "ux_rcs_trips_open").IsUnique().AreNullsDistinct(false).HasFilter("\"ClosedAt\" IS NULL");
    }
}

internal sealed class RcsTripStepConfiguration : IEntityTypeConfiguration<WCS.Domain.Rcs.RcsTripStep>
{
    public void Configure(EntityTypeBuilder<WCS.Domain.Rcs.RcsTripStep> b)
    {
        b.ToTable("rcs_trip_steps");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Order).HasColumnName("StepOrder");
        b.Property(x => x.Label).HasMaxLength(120);
        b.Property(x => x.TaskSeq).HasMaxLength(32);
        b.Property(x => x.WaitPosition).HasMaxLength(64);
        b.Property(x => x.ChecksJson).HasColumnType("jsonb");
        b.Property(x => x.ReqCode).HasMaxLength(32);
        b.Property(x => x.State).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.ApprovedBy).HasMaxLength(100);
        b.Property(x => x.ResponseCode).HasMaxLength(60);
        b.Property(x => x.ResponseMessage).HasMaxLength(500);
        b.Property(x => x.ResolvedBy).HasMaxLength(100);
        b.Property(x => x.ResolutionNote).HasMaxLength(500);
        b.Property(x => x.Version).IsRowVersion();
        b.HasIndex(x => new { x.TripId, x.Order }).IsUnique();
        b.HasOne<WCS.Domain.Rcs.RcsTrip>().WithMany().HasForeignKey(x => x.TripId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class RuntimeSettingConfiguration : IEntityTypeConfiguration<WCS.Domain.Config.RuntimeSetting>
{
    public void Configure(EntityTypeBuilder<WCS.Domain.Config.RuntimeSetting> b)
    {
        b.ToTable("runtime_settings");
        b.HasKey(x => x.Kind);
        b.Property(x => x.Kind).HasMaxLength(40);
        b.Property(x => x.SettingsJson).HasColumnType("jsonb");
        b.Property(x => x.UpdatedBy).HasMaxLength(100);
    }
}

internal sealed class RcsContinueRequestConfiguration : IEntityTypeConfiguration<WCS.Domain.Rcs.RcsContinueRequest>
{
    public void Configure(EntityTypeBuilder<WCS.Domain.Rcs.RcsContinueRequest> b)
    {
        b.ToTable("rcs_continue_requests");   // CR-080
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.RequestCode).HasMaxLength(64).IsRequired(); b.Property(x => x.TriggerKey).HasMaxLength(100).IsRequired(); b.Property(x => x.DestinationCode).HasMaxLength(64).IsRequired();
        b.Property(x => x.ReqCode).HasMaxLength(32); b.Property(x => x.RcsTaskId).HasMaxLength(64); b.Property(x => x.BlockReason).HasMaxLength(500); b.Property(x => x.ResponseCode).HasMaxLength(20); b.Property(x => x.ResponseMessage).HasMaxLength(500);
        b.Property(x => x.ResolvedBy).HasMaxLength(100); b.Property(x => x.ResolutionNote).HasMaxLength(500);
        b.Property(x => x.Version).IsRowVersion();
        b.HasIndex(x => new { x.RequestCode, x.TriggerKey }).IsUnique();
        b.HasIndex(x => x.ReqCode).IsUnique();
        b.HasIndex(x => x.State);
    }
}

internal sealed class RcsDiagParamConfiguration : IEntityTypeConfiguration<WCS.Domain.RcsDiagnostics.RcsDiagParam>
{
    public void Configure(EntityTypeBuilder<WCS.Domain.RcsDiagnostics.RcsDiagParam> b)
    {
        b.ToTable("rcs_diag_params");   // CR-032: Admin-saved defaults of the RCS diagnostics parameters (map alias, client code ...); pre-fill only
        b.HasKey(x => x.Key);
        b.Property(x => x.Key).HasMaxLength(40); b.Property(x => x.Value).HasMaxLength(64); b.Property(x => x.UpdatedBy).HasMaxLength(100);
    }
}
