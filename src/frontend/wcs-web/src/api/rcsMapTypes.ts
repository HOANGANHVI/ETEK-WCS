/** CR-065: the imported RCS map. Positions are the numbers of the file; the settings say how they relate to the RCS posX / posY (millimetres). */
export interface MapPoint { id: number; x: number; y: number; value: string | null; storageType: string | null }
export interface MapEdge { from: number; to: number; distance: number | null; ctrl: number[][] }
export interface RcsMapInfo {
  mapId: string; mapName: string; mapQrCode: string | null; mapType: string | null; row: string | null; col: string | null; width: string | null; height: string | null
  fileName: string; sha256: string; pointCount: number; edgeCount: number; importedAt: string; importedBy: string | null
  mmPerUnit: number; yAxisUp: boolean; headingOffsetDeg: number; headingClockwise: boolean; rcsMapCodes: string[]; confirmedAt: string | null; confirmedBy: string | null
}
/** CR-066: what WCS adds to a point. current = false: the record no longer matches the imported map and is shown on no point. */
export interface MapPointNote { pointId: number; x: number; y: number; name: string | null; locationCode: string | null; locationRemoved: boolean; current: boolean; updatedAt: string; updatedBy: string | null }
/** CR-067: one row of the RCS map data Excel, as the file states it, and how it matched the XML. */
export type MapDataStatus = 'Matched' | 'OtherMap' | 'NoPoint' | 'Duplicate' | 'Ambiguous' | 'Invalid'
export interface MapDataRow {
  rowNumber: number; mapDataId: string | null; callCode: string | null; dataType: string | null; linkedLocation: string | null; linkedArea: string | null; linkedRackType: string | null
  linkedDeviceType: string | null; rackNo: string | null; fixRackNo: string | null; machineDataNumber: string | null; status: MapDataStatus; pointId: number | null; conflictPointId?: number | null
}
export interface MapDataSet { fileName: string; sha256: string; sheet: string; rows: MapDataRow[] }
export interface RcsMapFiles { fileName: string; content: string; mapDataFileName: string | null; mapDataBase64: string | null }
export interface RcsMapPreview {
  mapId: string; mapName: string; mapQrCode: string | null; pointCount: number; edgeCount: number; unknownNeighbours: number; mapData: MapDataSet | null; pointsWithoutRow: number[]
  currentMapId: string | null; namedPointsKept: number; namedPointsForReview: number
}
/** CR-128: a point an Admin hid on the WCS map. Point = XML point id; Data = Map Data ID of a position without a road. current = false: no longer there on the map shown. */
export interface MapHiddenPoint { kind: 'Point' | 'Data'; key: string; x: number; y: number; label: string | null; current: boolean; hiddenAt: string; hiddenBy: string | null }
export interface MapHideRefusal { kind: 'Point' | 'Data'; key: string; reason: 'LINKED' | 'NOT_FOUND' | 'HAS_ROAD'; locationCode: string | null }
export interface MapHideResult { hidden: number; refused: MapHideRefusal[]; hiddenPoints: MapHiddenPoint[] }
export interface MapShowResult { shown: number; hiddenPoints: MapHiddenPoint[] }
export interface RcsMapView { info: RcsMapInfo; geometry: { points: MapPoint[]; edges: MapEdge[]; mapData?: MapDataSet | null }; points?: MapPointNote[]; hidden?: MapHiddenPoint[] | null }
export interface RcsMapImportResult { info: RcsMapInfo; replaced: boolean; unknownNeighbours: number }
export interface RcsMapSettings { mmPerUnit: number; yAxisUp: boolean; headingOffsetDeg: number; headingClockwise: boolean; rcsMapCodes: string[]; confirmed: boolean }
