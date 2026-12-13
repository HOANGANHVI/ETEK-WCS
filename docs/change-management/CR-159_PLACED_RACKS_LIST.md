# CR-159 – Stock screens list the racks that stand at a location (fix of CR-157 behaviour)

- Status: APPROVED (owner, 2026-12-13, after the diagnostic package of 13/12) and IMPLEMENTED – not deployed
- Type: defect fix (display). No business rule, task creation, PLC or RCS behaviour changes.

## Defect
The location screens (Vị trí & tồn kho, map point, AMR map, dashboard) loaded `GET /api/inventory/racks?take=500` – the list is oldest-first – and filtered by location in the browser. WCS keeps one rack record for every rack a PLC station asked to take away (CR-089; 784 in two days on the real system), so the racks that stand at a location (the newest) fell out of the 500: P1–P3 showed "a rack is there" (the stock count is server-side and right) but opening the location showed no rack to add or remove, and a closed reconciliation reopened 14 s later.

## Change
- `GET /api/inventory/racks` gets an optional `placed=true`: only racks with a current location. `IRackRepository.ListAsync(..., bool placedOnly = false)`, `WcsQueries.ListRacksAsync(..., placedOnly)`. Default unchanged.
- Frontend `api.placedRacks()` (placed, take 1000) used by the inventory page, map point, AMR map and dashboard.
- Test: `Cr159PlacedRacksTests` (520 old unplaced racks + one newer placed rack: the plain list cuts it off, the placed list has it).

## Not changed / open
Racks still accumulate (one per PLC request, CR-089). Cleaning them is a separate Change Request, not started.

## Rollback
Revert the commit (additive query parameter, no migration).
