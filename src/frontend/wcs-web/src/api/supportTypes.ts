/** CR-139: the read-only diagnosis of the operator support page. */
export type SupportSeverity = 'Ok' | 'Warning' | 'Error'

export interface SupportFinding { code: string; severity: SupportSeverity; area: string; subject: string | null; evidence: Record<string, string> }
export interface SupportCheck { area: string; title: string; status: SupportSeverity; findings: number }
export interface SupportReport { at: string; overall: SupportSeverity; checks: SupportCheck[]; findings: SupportFinding[] }
