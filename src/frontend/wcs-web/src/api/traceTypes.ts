// CR-080: execution timeline (GET /api/trace/...)
export interface TraceEvent {
  id: string; at: string; category: string; source: string; direction?: string | null; type: string; summary: string; result?: string | null; level: 'info' | 'warning' | 'error'
  legId?: string | null; sessionId?: string | null; transactionId?: string | null; correlation: 'exact' | 'station-time'
}
export interface Timeline { ownerType: 'Order' | 'Task'; ownerId: string; identifiers: Record<string, string[]>; events: TraceEvent[]; truncated: boolean }
export interface TraceDetail { id: string; fields: Record<string, string>; blocks: { label: string; text: string }[] }
export interface TraceHit { ownerType: 'Order' | 'Task' | 'Callback' | 'Message'; ownerId?: string | null; label: string; matchedBy: string; eventId?: string | null; at?: string | null }
