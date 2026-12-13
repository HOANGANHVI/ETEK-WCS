// CR-158: the AGV table - RCS robot code, the number sent to the PLC (Mission_Feedback, 1-9) and the display name used inside WCS.
export interface RcsAgv { id: string; robotCode: string; number: number; displayName: string; label: string; updatedAt: string; updatedBy: string | null }
export interface RcsAgvInput { robotCode: string; number: number; displayName: string }
