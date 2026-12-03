// CR-083: the RCS plan of a process and the progress of a planned leg (Admin only). continueTask is released by the PLC (simulated in this stage), never from these screens.
export interface RcsPlanPhase { positionCode: string; positionType: string; arriveMethod: string; arrivePosition: string; taskSeq: string; leftMethod: string; leftPosition: string }
export interface RcsPlanLocation { positionCode: string; positionType: string; waitPosition: string }
export type RealPlcMode = 'Off' | 'Shadow' | 'Live'
export interface RcsPlanDefinition { taskTyp: string; pick: RcsPlanPhase; drop: RcsPlanPhase; skipReceiveRequest: boolean; allowSimulatedPlcInReal: boolean; agvCode?: string | null
  locations?: Record<string, RcsPlanLocation> | null; realPlc?: RealPlcMode; amrNumbers?: Record<string, number> | null
  useCommon?: boolean; manualTrigger?: boolean }
export interface PendingPlcRequest { station: string; value: number; orderId: string; requestKey: string; processCode: string; state: string; reason: string | null; at: string }
export interface PlcSignalSeen { station: string; signal: string; value: number; changedAt: string; handled: boolean; note: string | null; orderId: string | null }
export interface PlcPlanWrite { id: string; station: string; signal: string; value: number; state: 'Pending' | 'Sent' | 'Shadow' | 'Failed' | 'Unknown' | 'Cancelled'; attempts: number; detail: string | null; orderId: string; createdAt: string; updatedAt: string }
export interface PlcPlanLog { pending?: PendingPlcRequest[]; signals: PlcSignalSeen[]; writes: PlcPlanWrite[] }
export interface RcsPlan { processCode: string; enabled: boolean; plan: RcsPlanDefinition; updatedAt: string; updatedBy: string }
export type PlanStage = 'AwaitArrival' | 'AwaitPermission' | 'Continuing' | 'AwaitCompletion' | 'Completed' | 'Failed' | 'AwaitManualTrigger' | 'Paused'
export interface LegPlanPhase {
  phase: 'Pick' | 'Drop'; stage: PlanStage; station: string; arrivedAt: string | null; arrivedBy: string | null; permittedAt: string | null; permittedBy: string | null; leftAt: string | null; leftBy: string | null
  completedAt: string | null; note: string | null; taskSeq: string; continueState: string | null; continueId: string | null; continueMessage: string | null; continueBlocked: string | null
  waitSeconds?: number | null; overdue?: boolean
}
/** CR-107: a step an operator should look at. */
export type AttentionKind = 'ManualTrigger' | 'RequestLost' | 'Fault' | 'Failed' | 'Overdue'
export interface PlanAttention { legId: string; orderId: string; requestKey: string; processCode: string; phase: 'Pick' | 'Drop'; station: string; kind: AttentionKind; stage: PlanStage; note: string | null; waitSeconds: number | null; safety: boolean }
export interface LegPlan { legId: string; orderId: string; processCode: string; taskTyp: string; requestCode: string; rcsTaskId: string | null; phases: LegPlanPhase[] }
