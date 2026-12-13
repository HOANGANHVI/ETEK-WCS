using Microsoft.EntityFrameworkCore;
using WCS.Domain.Agvs;
using WCS.Domain.Common;
using WCS.Domain.Inventory;
using WCS.Domain.Locations;
using WCS.Domain.Tasks;

namespace WCS.Infrastructure.Persistence;

public class WcsDbContext(DbContextOptions<WcsDbContext> options) : DbContext(options)
{
    public DbSet<Agv> Agvs => Set<Agv>();
    public DbSet<Location> Locations => Set<Location>();
    public DbSet<ProductModel> ProductModels => Set<ProductModel>();   // CR-036
    public DbSet<WCS.Domain.Rcs.ExecutionModeState> ExecutionModeStates => Set<WCS.Domain.Rcs.ExecutionModeState>();   // CR-038
    public DbSet<WCS.Domain.Rcs.ExecutionModeTransition> ExecutionModeTransitions => Set<WCS.Domain.Rcs.ExecutionModeTransition>();
    public DbSet<WCS.Domain.Rcs.RcsMessage> RcsMessages => Set<WCS.Domain.Rcs.RcsMessage>();
    public DbSet<WCS.Domain.Rcs.RcsTaskSession> RcsTaskSessions => Set<WCS.Domain.Rcs.RcsTaskSession>();   // CR-080
    public DbSet<WCS.Domain.Rcs.RcsContinueRequest> RcsContinueRequests => Set<WCS.Domain.Rcs.RcsContinueRequest>();
    public DbSet<WCS.Domain.Logging.DataChange> DataChanges => Set<WCS.Domain.Logging.DataChange>();
    public DbSet<WCS.Domain.Routing.ProcessRcsPlan> ProcessRcsPlans => Set<WCS.Domain.Routing.ProcessRcsPlan>();   // CR-083
    public DbSet<WCS.Domain.Routing.LegTriggerState> LegTriggerStates => Set<WCS.Domain.Routing.LegTriggerState>();
    public DbSet<WCS.Domain.Rcs.RcsTripTemplate> RcsTripTemplates => Set<WCS.Domain.Rcs.RcsTripTemplate>();   // CR-082
    public DbSet<WCS.Domain.Rcs.RcsTrip> RcsTrips => Set<WCS.Domain.Rcs.RcsTrip>();
    public DbSet<WCS.Domain.Rcs.RcsTripStep> RcsTripSteps => Set<WCS.Domain.Rcs.RcsTripStep>();
    public DbSet<WCS.Domain.Config.RuntimeSetting> RuntimeSettings => Set<WCS.Domain.Config.RuntimeSetting>();   // CR-081
    public DbSet<Rack> Racks => Set<Rack>();
    public DbSet<Reservation> Reservations => Set<Reservation>();
    public DbSet<InventoryTransaction> InventoryTransactions => Set<InventoryTransaction>();
    public DbSet<TransportTask> Tasks => Set<TransportTask>();
    public DbSet<TaskHistoryEntry> TaskHistory => Set<TaskHistoryEntry>();
    public DbSet<ProcessedEvent> ProcessedEvents => Set<ProcessedEvent>();
    public DbSet<WCS.Domain.Intake.StationRequestRecord> StationRequests => Set<WCS.Domain.Intake.StationRequestRecord>();
    public DbSet<ConnectionSetting> ConnectionSettings => Set<ConnectionSetting>();
    /// <summary>CR-026: the single system-wide Maintenance flag.</summary>
    public DbSet<SystemMaintenance> SystemMaintenance => Set<SystemMaintenance>();
    /// <summary>CR-026: bookkeeping of configuration imports.</summary>
    public DbSet<ConfigTransferSession> ConfigTransferSessions => Set<ConfigTransferSession>();
    /// <summary>CR-027: AMRs reported by the RCS (read model) and the health of the fleet query.</summary>
    public DbSet<WCS.Domain.Fleet.RcsAmrSnapshot> RcsAmrSnapshots => Set<WCS.Domain.Fleet.RcsAmrSnapshot>();
    public DbSet<WCS.Domain.Fleet.RcsFleetState> RcsFleetStates => Set<WCS.Domain.Fleet.RcsFleetState>();
    public DbSet<WCS.Domain.Rcs.RcsMap> RcsMaps => Set<WCS.Domain.Rcs.RcsMap>();   // CR-065
    public DbSet<WCS.Domain.Rcs.RcsMapPoint> RcsMapPoints => Set<WCS.Domain.Rcs.RcsMapPoint>();   // CR-066
    public DbSet<WCS.Domain.Rcs.RcsMapHiddenPoint> RcsMapHiddenPoints => Set<WCS.Domain.Rcs.RcsMapHiddenPoint>();   // CR-128
    public DbSet<WCS.Domain.Rcs.RcsAgv> RcsAgvs => Set<WCS.Domain.Rcs.RcsAgv>();   // CR-158
    /// <summary>CR-032: manual RCS API calls made from the Admin-only diagnostics module (diagnostic records, never operational state) and the callbacks received from the RCS.</summary>
    public DbSet<WCS.Domain.RcsDiagnostics.RcsApiTest> RcsApiTests => Set<WCS.Domain.RcsDiagnostics.RcsApiTest>();
    public DbSet<WCS.Domain.RcsDiagnostics.RcsDiagParam> RcsDiagParams => Set<WCS.Domain.RcsDiagnostics.RcsDiagParam>();
    public DbSet<WCS.Domain.RcsDiagnostics.RcsCallbackLogEntry> RcsCallbackLog => Set<WCS.Domain.RcsDiagnostics.RcsCallbackLogEntry>();
    public DbSet<WCS.Domain.Users.AppUser> Users => Set<WCS.Domain.Users.AppUser>();
    public DbSet<WCS.Domain.Users.UserAvatar> UserAvatars => Set<WCS.Domain.Users.UserAvatar>();
    public DbSet<WCS.Domain.Users.AuditEntry> AuditLog => Set<WCS.Domain.Users.AuditEntry>();
    public DbSet<WCS.Domain.Plc.PlcConnection> PlcConnections => Set<WCS.Domain.Plc.PlcConnection>();
    public DbSet<WCS.Domain.Plc.PlcStation> PlcStations => Set<WCS.Domain.Plc.PlcStation>();
    public DbSet<WCS.Domain.Plc.StationIoPoint> StationIoPoints => Set<WCS.Domain.Plc.StationIoPoint>();
    public DbSet<WCS.Domain.Plc.BufferSensor> BufferSensors => Set<WCS.Domain.Plc.BufferSensor>();   // CR-142
    public DbSet<WCS.Domain.Plc.BufferMismatch> BufferMismatches => Set<WCS.Domain.Plc.BufferMismatch>();
    public DbSet<WCS.Domain.Plc.PlcCommLogEntry> PlcCommLog => Set<WCS.Domain.Plc.PlcCommLogEntry>();
    /// <summary>PLC diagnostics: latest MC request/response pairs per PLC.</summary>
    public DbSet<WCS.Domain.Plc.PlcExchangeLogEntry> PlcExchangeLog => Set<WCS.Domain.Plc.PlcExchangeLogEntry>();
    public DbSet<WCS.Domain.Logging.SystemLogEntry> SystemLog => Set<WCS.Domain.Logging.SystemLogEntry>();
    // CR-010: configurable Business Process, multi-leg Transport Task and per-port Station Transaction (additive).
    public DbSet<WCS.Domain.Routing.BusinessProcess> BusinessProcesses => Set<WCS.Domain.Routing.BusinessProcess>();
    public DbSet<WCS.Domain.Routing.BusinessProcessVersion> BusinessProcessVersions => Set<WCS.Domain.Routing.BusinessProcessVersion>();
    public DbSet<WCS.Domain.Routing.RouteStep> RouteSteps => Set<WCS.Domain.Routing.RouteStep>();
    public DbSet<WCS.Domain.Routing.RouteCandidate> RouteCandidates => Set<WCS.Domain.Routing.RouteCandidate>();
    public DbSet<WCS.Domain.Routing.PlcSignalMemory> PlcSignalMemory => Set<WCS.Domain.Routing.PlcSignalMemory>();   // CR-086
    public DbSet<WCS.Domain.Routing.PlcWriteRecord> PlcWriteRecords => Set<WCS.Domain.Routing.PlcWriteRecord>();   // CR-086
    public DbSet<WCS.Domain.Routing.StationReceiveRequest> StationReceiveRequests => Set<WCS.Domain.Routing.StationReceiveRequest>();   // CR-079
    public DbSet<WCS.Domain.Routing.TransportOrder> TransportOrders => Set<WCS.Domain.Routing.TransportOrder>();
    public DbSet<WCS.Domain.Routing.TransportLeg> TransportLegs => Set<WCS.Domain.Routing.TransportLeg>();
    public DbSet<WCS.Domain.Routing.StationTransaction> StationTransactions => Set<WCS.Domain.Routing.StationTransaction>();
    public DbSet<WCS.Domain.Routing.RoutingEvent> RoutingEvents => Set<WCS.Domain.Routing.RoutingEvent>();
    /// <summary>CR-007: read-only unified view over system_log, plc_comm_log and audit_log.</summary>
    public DbSet<WCS.Infrastructure.Logging.LogRow> LogRows => Set<WCS.Infrastructure.Logging.LogRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(WcsDbContext).Assembly);
        modelBuilder.HasSequence<long>("transport_queue_seq");   // CR-040: queue positions
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // Enums are stored as readable strings so partial-index filters and ad-hoc SQL stay self-explanatory.
        configurationBuilder.Properties<Enum>().HaveConversion<string>().HaveMaxLength(40);
    }
}
