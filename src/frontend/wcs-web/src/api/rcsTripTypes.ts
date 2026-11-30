// CR-082: hand-driven RCS test trips (Admin only). Start, approve, resend and cancel each send ONE request to the REAL RCS saved in the UI.
export interface TripPoint { positionCode: string; type: string }
export interface TripStepDefinition { label: string; taskSeq: string; waitPosition: string | null; checks: string[] }
export interface TripTemplateInput { name: string; taskTyp: string; agvCode: string | null; path: TripPoint[]; steps: TripStepDefinition[] }
export interface TripTemplate extends TripTemplateInput { id: string; updatedAt: string; updatedBy: string }
export type TripState = 'Creating' | 'CreateUnknown' | 'CreateRejected' | 'Running' | 'Closed'
export type TripStepState = 'Waiting' | 'Sending' | 'Accepted' | 'Rejected' | 'Unknown' | 'Confirmed'
export interface TripCallback { at: string; method: string | null; position: string | null; robotCode: string | null; reqCode: string | null; state: string; repeats: number; body: string | null }
export interface TripExchange { at: string; api: string; reqCode: string; outcome: string; rcsCode: string | null; rcsMessage: string | null; request: string | null; response: string | null; by: string }
export interface TripStep {
  id: string; order: number; label: string; taskSeq: string; waitPosition: string | null; checks: string[]; reqCode: string; state: TripStepState; callbackAtPosition: boolean; callbackSeenAtApproval: boolean
  approvedBy: string | null; approvedAt: string | null; attempts: number; responseCode: string | null; responseMessage: string | null; resolvedBy: string | null; resolutionNote: string | null
}
export interface Trip {
  id: string; templateName: string; taskTyp: string; agvCode: string | null; path: TripPoint[]; state: TripState; createReqCode: string; rcsTaskId: string | null; lastMessage: string | null; lastRcsStatus: string | null
  statusCheckedAt: string | null; reason: string; result: 'Passed' | 'Failed' | null; closeNote: string | null; closedBy: string | null; closedAt: string | null; createdBy: string; createdAt: string
  nextStepId: string | null; steps: TripStep[]; callbacks: TripCallback[]; exchanges: TripExchange[]
}
export interface TripSummary { id: string; templateName: string; state: TripState; result: 'Passed' | 'Failed' | null; rcsTaskId: string | null; createdBy: string; createdAt: string }
