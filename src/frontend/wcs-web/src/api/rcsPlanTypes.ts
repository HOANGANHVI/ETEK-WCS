// CR-083: the RCS plan of a process and the progress of a planned leg (Admin only). continueTask is released by the PLC (simulated in this stage), never from these screens.
export interface RcsPlanPhase { positionCode: string; positionType: string; arriveMethod: string; arrivePosition: string; taskSeq: string; leftMethod: string; leftPosition: string }
export interface RcsPlanDefinition { taskTyp: string; pick: RcsPlanPhase; drop: RcsPlanPhase; skipReceiveRequest: boolean; allowSimulatedPlcInReal: boolean; sendAgvCode: boolean }
export interface RcsPlan { processCode: string; enabled: boolean; plan: RcsPlanDefinition; updatedAt: string; updatedBy: string }
export type PlanStage = 'AwaitArrival' | 'AwaitPermission' | 'Continuing' | 'AwaitCompletion' | 'Completed' | 'Failed'
export interface LegPlanPhase {
  phase: 'Pick' | 'Drop'; stage: PlanStage; station: string; arrivedAt: string | null; arrivedBy: string | null; permittedAt: string | null; permittedBy: string | null; leftAt: string | null; leftBy: string | null
  completedAt: string | null; note: string | null; taskSeq: string; continueState: string | null; continueId: string | null; continueMessage: string | null; continueBlocked: string | null
}
export interface LegPlan { legId: string; orderId: string; processCode: string; taskTyp: string; requestCode: string; rcsTaskId: string | null; phases: LegPlanPhase[] }
