// CR-081: the switches an Admin changes in the UI (formerly the deployment .env file). Admin only; the callback secret is never returned.
export interface LocationMapping { positionCode: string; type: string }
export interface ProcessMapping { taskTyp: string; positionPath: string[]; podDir?: string | null; podTyp?: string | null; priority?: string | null; taskMode?: string | null }
export interface RealRcsSettings {
  servicePath: string; clientCode: string; timeoutSeconds: number; port: number; cancelMode: string; statusCheckSeconds: number
  locations: Record<string, LocationMapping>; processes: Record<string, ProcessMapping>; legTemplate: ProcessMapping | null
}
export interface NetworkSettings { allowNetworkProbe: boolean; fleetSource: 'Simulator' | 'Real' }
export type PlcModeName = 'Simulator' | 'RealReadOnly' | 'RealReadWrite'
export interface PlcSwitchSettings { mode: PlcModeName; allowLiveConnection: boolean; writeEnabled: boolean }
export type DispatchModeName = 'Legacy' | 'RcsManaged'
export interface DispatchSettings { mode: DispatchModeName; maxInFlightTasks: number }   // CR-143
export interface SettingsGroup<T> { values: T; saved: boolean; updatedAt: string | null; updatedBy: string | null }
export interface RuntimeSettingsView {
  realRcs: SettingsGroup<RealRcsSettings>; callbackPath: string; problems: string[]
  network: SettingsGroup<NetworkSettings>; plc: SettingsGroup<PlcSwitchSettings>; plcWriteDeclarations: number; plcReservedAddresses: string[]; flowLocations: string[]
  dispatch?: SettingsGroup<DispatchSettings> | null
}
