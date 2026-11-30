// CR-035 – Admin manual PLC simulation (PLC only; the RCS is always the real one).
export interface SimStatus {
  active: boolean
  activatedBy: string | null
  activatedAt: string | null
  executionMode: 'Simulator' | 'Real'
  /** CR-083: the simulated signals may move real AMRs (processes whose RCS plan allows it) */
  realAmrConfirmed?: boolean
  realRcsDispatchEnabled: boolean
  enforceReadiness: boolean
  banner: string
  mappingSource: string
  notes: string[]
}

/** CR-040: one station with its PLC → WCS signals and their simulated values */
export interface SimSignal { signal: string; dataType: string; description: string; value: string | null; changedAt: string | null; readByIntake: boolean; address?: string | null }
export interface SimStation {
  engine?: 'Unassigned' | 'Task' | 'TransportOrder' | 'Invalid'
  stationId: string; plcId: string; locationCode: string; plcOnline: boolean | null; portMappingApproved: boolean
  /** CR-050: a physical PLC of the port is connected: the station is not simulated. A simulated PLC does not block. */
  blocked?: boolean
  activeTransaction: { id: string; state: string; handshakeStep: number; requestId: string | null; operation: string } | null
  signals: SimSignal[]
  /** CR-077: WCS → PLC signals of the station, and what WCS did with the value just sent */
  outputs?: { signal: string; dataType: string; description: string; address: string | null }[] | null
  received?: SimSignalEntry | null
}

/** CR-077: the WCS side of the signal-level simulation */
export interface SimSignalEntry { id: number; at: string; station: string; signal: string; value: string; direction: 'PlcToWcs' | 'WcsToPlc'; result: string; code: string; detail: string; expected: string | null; orderId: string | null; requestId: string | null; step: string | null }
export interface SimSession { legId: string; orderId: string; operation: 'Pick' | 'Drop'; stage: string; waitingSignal: string | null; expected: number | null; since: string; problem: string | null }
export interface SimOrderState { orderId: string; requestId: string; processCode: string; state: string; stateReason: string | null; robotCode: string | null; rackCode: string | null; rackOnAmr: boolean; source: string | null; destination: string | null }
export interface SimHandshakeStation { stationId: string; register: number; requestTransfer: number; transferCompleted: number; session: SimSession | null; order: SimOrderState | null }
export interface SimMonitor { stations: SimHandshakeStation[]; history: SimSignalEntry[] }

export interface SimTrigger {
  locationCode: string
  portId: string | null
  plcId: string | null
  portMappingApproved: boolean
  plcOnline: boolean | null
  portBusy: boolean
  blocked?: boolean
}

export interface SimFlow {
  code: string
  name: string
  requestType: string
  rackKind: string
  publicationState: string
  readiness: string | null
  publishedVersion: number | null
  triggers: SimTrigger[]
  startableNow: boolean
  notStartableReason: string | null
}

export interface SimStartResult {
  outcome: string
  code: string
  message: string
  requestId: string
}

/** CR-050: the AMR simulation behind the simulated RCS. */
export type AmrFault = 'RejectDispatch' | 'DispatchTimeout' | 'MoveFailure' | 'PickFailure' | 'DropFailure' | 'ExecutionStall' | 'ResponseDelay' | 'DuplicateResponse' | 'ExitStall'
export interface AmrRobot { robotCode: string; x: number; y: number; battery: number; state: string; requestCode: string | null; dir?: number }
/** CR-069: the simulation as the map monitor draws it. Positions in millimetres. */
export interface AmrLiveRun {
  requestCode: string; kind: 'Leg' | 'Task'; orderId: string | null; order: string; processCode: string | null; legSequence: number | null; stepKey: string | null; robotCode: string | null
  rackId: string | null; rackKind: string | null; carrying: boolean; pick: string | null; drop: string | null; phase: string; action: string; stalled: boolean; failure: string | null; progress: number
  path: number[][]; travelled: number; nextPath: number[][]; createdAt: string | null; pickedAt: string | null; droppedAt: string | null
  /** CR-071: simulation time (ms) at which travelled was reached. */
  at?: number
}
export interface AmrLive { active: boolean; paused: boolean; speedMultiplier: number; connected: boolean; mapId: string | null; mapCode: string | null; robots: AmrRobot[]; runs: AmrLiveRun[]; time?: number }
export interface AmrRun { requestCode: string; kind: 'Leg' | 'Task'; parentTask: string; robotCode: string | null; source: string | null; destination: string | null; phase: string; stalled: boolean; failure: string | null; events: string[] }
export interface AmrSimulation { enabled: boolean; speedMultiplier: number; connected: boolean; responseDelaySeconds: number; armedFaults: Record<string, number>; robots: AmrRobot[]; runs: AmrRun[] }
