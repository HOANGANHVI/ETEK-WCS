// DTOs of the PLC monitoring / configuration API (CR-002).

export type EndpointState = 'Disconnected' | 'Connecting' | 'Connected' | 'Faulted' | 'NeedsConfiguration' | 'Disabled'

export interface PlcDiagnostics {
  requests: number; failures: number; timeouts: number; reconnects: number
  lastEndCode: number | null; lastError: string | null; lastLatencyMs: number | null
  lastSuccessAt: string | null; lastErrorAt: string | null; bytesSent: number; bytesReceived: number
  lastExchange: PlcExchange | null; lastFailedExchange: PlcExchange | null
}

/** Admin-only technical record of one request/response pair (protocol data, never secrets). */
export interface PlcExchange {
  at: string; plcId: string; operation: 'READ' | 'WRITE'; command: string; device: string; startAddress: number; points: number; durationMs: number
  endCode: number | null; outcome: 'OK' | 'END_CODE' | 'TIMEOUT' | 'FAILED' | 'AMBIGUOUS' | 'CANCELLED'; error: string | null
  requestHex: string; responseHex: string | null; isAmbiguous: boolean
}

export interface PlcWorkerStatus {
  plcId: string; name: string; state: EndpointState; mode: string; reason: string | null; missingParameters: string[]
  lastPollAt: string | null; lastSuccessAt: string | null; cycles: number; reconnects: number; consecutiveFailures: number
  stations: number; totalPoints: number; configuredPoints: number; goodPoints: number
  ipAddress: string | null; lastError: string | null; diagnostics: PlcDiagnostics | null
  /** CR-136: the HeartBit toggled by WCS (a PLC-level signal of the IO map). */
  heartbeat?: PlcHeartbeatStatus | null
}

export type HeartbeatState = 'Off' | 'Waiting' | 'Running' | 'Simulated' | 'Blocked' | 'Failing'
export interface PlcHeartbeatStatus {
  enabled: boolean; address: string | null; state: HeartbeatState; reason: string | null; value: boolean
  lastWriteAt: string | null; writes: number; failures: number; lastError: string | null
}

export interface PlcRuntimeInfo {
  mode: string; effectiveMode: string; allowLiveConnection: boolean; writeEnabled: boolean; writeKeysComplete: boolean; running: boolean; notes: string[]
  /** CR-016: which write conditions are met (booleans and the NAMES of what is missing; the approval reference itself is never sent). */
  missingWriteKeys?: string[]
}

export interface PlcStationSummary {
  stationId: string; plcId: string; order: number; role: string; locationCode: string | null
  total: number; configured: number; good: number; approved: number | null
}

export interface PlcOverview { runtime: PlcRuntimeInfo; plcs: PlcWorkerStatus[]; stations: PlcStationSummary[] }

export interface IoPointState {
  id: string; plcId: string; stationId: string; seq: number; group: string; signalName: string
  direction: 'PlcToSoftware' | 'SoftwareToPlc'; dataType: 'Bool' | 'Int' | 'String'; configStatus: string
  value: boolean | number | string | null; quality: string; lastUpdated: string | null; address: string | null; error: string | null; hasAddress?: boolean
}

/** CR-020: communication status of one IO value. Good = last read OK and fresh; Stale = Good but not refreshed in time; Bad = last read failed; Offline = PLC link down; Unknown = never read; NotConfigured = no valid address; Simulated = simulator data. */
export type MonitorStatus = 'Good' | 'Stale' | 'Bad' | 'Offline' | 'Unknown' | 'NotConfigured' | 'Simulated'

/** One row of the PLC Monitoring list. address / writeApproval / wordLength / encoding are Admin-only (null for an Operator). */
export interface MonitorPoint {
  id: string; plcId: string; stationId: string; seq: number; group: string; signalName: string; description: string
  direction: 'PlcToSoftware' | 'SoftwareToPlc'; dataType: 'Bool' | 'Int' | 'String'
  confirmed?: boolean; ioMapAddress?: string | null; hasAddress?: boolean
  /** CR-048, Admin only: ioMapAddress is the default address of the IO map; addressOrigin says where `address` comes from. */
  addressOrigin?: AddressOrigin | null
  value: boolean | number | string | null; quality: string; status: MonitorStatus; lastUpdated: string | null; address: string | null; error: string | null
  writeApproval: 'NOT_APPROVED' | 'APPROVED' | 'REJECTED' | null; writeSupported: boolean | null; writeBlocked: boolean; wordLength: number | null; encoding: string | null
}
export interface MonitorList { serverTime: string; staleAfterSeconds: number; points: MonitorPoint[] }

/** Result of an immediate read. A failed read is a normal answer (success=false + code), not an HTTP error. */
export interface ReadNowResult { success: boolean; code: string | null; message: string | null; value: boolean | number | string | null; quality: string | null; lastUpdated: string | null }

/** CR-020: VERIFIED = the PLC returned the written value; MISMATCH = it returned something else; UNAVAILABLE = the read-back itself failed (no evidence either way). */
export interface ReadBack { status: 'VERIFIED' | 'MISMATCH' | 'UNAVAILABLE'; value: boolean | number | string | null; code: string | null; message: string | null }
export interface TestWriteResult { success: boolean; code?: string | null; message?: string | null; isAmbiguous?: boolean; readBack?: ReadBack | null }

export interface StationSnapshot { plcId: string; stationId: string; total: number; configured: number; good: number; points: IoPointState[] }

export interface HandshakeState {
  plcId: string; stationId: string; approval: string; phase: string; phaseSince: string; reason: string | null
  approvedRules: number; signalsAwaitingConfirmation: number; active: { signal: string; since: string; timedOut: boolean }[]
  lastAction: string | null; lastError: string | null
}

export interface PlcConnection {
  plcId: string; name: string; ipAddress: string; port: number | null; protocol: string | null; networkNumber: number | null; pcNumber: number | null
  moduleIoNumber: number | null; plcStationNumber: number | null; monitoringTimer: number | null; timeoutMs: number | null; pollingIntervalMs: number | null
  connectTimeoutMs: number | null; readTimeoutMs: number | null; writeTimeoutMs: number | null; xyAddressBase: number | null; wAddressBase: number | null
  /** CR-136 */
  heartbeatEnabled?: boolean; heartbeatAddress?: string | null
  enabled: boolean; configStatus: string; missingParameters: string[]; stations: string[]; updatedAt: string; updatedBy: string | null
}

export interface SavePlcConnectionBody {
  name?: string | null; ipAddress: string; port: number | null; protocol: string | null; networkNumber: number | null; pcNumber: number | null
  moduleIoNumber: number | null; plcStationNumber: number | null; monitoringTimer: number | null; timeoutMs: number | null; pollingIntervalMs: number | null; enabled: boolean
  connectTimeoutMs?: number | null; readTimeoutMs?: number | null; writeTimeoutMs?: number | null; xyAddressBase?: number | null; wAddressBase?: number | null
}

export interface PlcLogRow {
  id: string; occurredAt: string; plcId: string | null; stationId: string | null; level: 'Info' | 'Warning' | 'Error'; event: string; message: string; detailsJson?: string | null
}

export interface AddressIssue { pointId: string; stationId: string; signal: string; code: string; message: string; args?: Record<string, unknown> | null }

export interface ProbeResultView { outcome: string; mode: string; message: string; error: string | null; latencyMs: number | null }

/** CR-004: one row of the IO-mapping table (Admin-only API). `pollable` = approved AND address present - the only points ever read from a real PLC. */
export interface IoPointConfig {
  id: string; plcId: string; stationId: string; seq: number; group: string; signalName: string; direction: 'PlcToSoftware' | 'SoftwareToPlc'
  dataType: 'Bool' | 'Int' | 'String'; description: string; configStatus: string; templateAddressReference: string | null; actualAddress: string | null
  wordLength: number | null; encoding: string | null; writeAllowed: boolean | null; approvedBy: string | null; approvedAt: string | null; pollable: boolean | null
  /** CR-014: the Admin decision on WRITING (independent of reading): NOT_APPROVED (awaiting) | APPROVED | REJECTED. */
  writeApproval: 'NOT_APPROVED' | 'APPROVED' | 'REJECTED'; writeDecidedBy: string | null; writeDecidedAt: string | null; writeDecisionNote: string | null
  /** false when the driver cannot write this data type / encoding. */
  writeSupported: boolean | null
  /** CR-046: what the IO map in use says. false = a row of an earlier map (kept in the database, never read or written). */
  inIoMap?: boolean | null; values?: string | null; sharedRegisterWith?: string[] | null; confirmed?: boolean | null
  /** CR-048: the address written in the IO map for this point, and where actualAddress comes from. */
  defaultAddress?: string | null; addressOrigin?: AddressOrigin | null
}
export type AddressOrigin = 'None' | 'WorkbookDefault' | 'Custom'

/** CR-046: the IO map in use, as written. The addresses in use are those of the IO points. */
export interface IoMapInfo {
  sourceFile: string; sourceSha256: string; confirmed: boolean
  plcs: { plcId: string; documentLabel: string | null; ipAddress: string; stations: string[] }[]
  /** The IO Matrix sheet as written: columns A..K, one entry per row, merged = column letter -> first cell of its merged range. */
  sheet: { name: string; title: string; columns: string[]; rows: { row: number; cells: string[]; merged: Record<string, string> }[] } | null
  sequence: { name: string; rows: { row: number; cells: Record<string, string>; arrow: 'toPlc' | 'toAgv' | null }[] } | null
}

/** Bulk READ approval of a commissioning PLC (Admin). Outcome: ELIGIBLE (preview only) | APPROVED | ALREADY_APPROVED | NOT_ELIGIBLE | FAILED. */
export interface BulkApprovalItem { pointId: string; stationId: string; signalName: string; dataType: string; address: string | null; outcome: string; code: string | null; reason: string | null }
export interface BulkApprovalPreview { plcId: string; total: number; withAddress: number; eligible: number; notEligible: number; alreadyApproved: number; items: BulkApprovalItem[] }
export interface BulkApprovalResult { plcId: string; total: number; approved: number; alreadyApproved: number; notEligible: number; failed: number; verifiedPollable: number; items: BulkApprovalItem[] }
