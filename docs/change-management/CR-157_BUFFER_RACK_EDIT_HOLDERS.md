# CR-157 – Buffer: the operator can add / remove a rack and see (and cancel) what holds the location

- Status: APPROVED (owner, 2026-12-13) and IMPLEMENTED (not deployed). Owner decision on C: an Admin closes the request with the Admin role alone; no reason is required (the note is optional) and the sensor need not agree.
- Trigger: after a WCS-versus-sensor mismatch on a Buffer, the operator cannot add or remove a rack; the location is reported as holding a rack but clicking it shows none.

## Findings (code read, no change)
1. Before CR-147 (not deployed) a Buffer flagged `ReconciliationRequired` rejects add / edit / remove with `LOCATION_RECONCILIATION_REQUIRED`. CR-147 lifts this for Buffers.
2. Adding a rack: `RackAdminService.FreeSlotAsync` counts racks **plus active destination reservations**; a stuck reservation on the Buffer gives `CAPACITY_EXCEEDED` although no rack is there. The operator sees only the error text, not which order holds the slot.
3. Auto-close of the mismatch (`BufferSensorService.EvaluateAsync`): a Buffer with an active reservation or an active leg (Ready / InProgress / Waiting) is "busy" -> `Skipped` -> never `Match`. A stuck order therefore keeps the flag open for ever.
4. Removing a rack: `EditableAsync` rejects a rack held by a reservation, an order, manual handling or an unknown state. The rack dialog already lists the holding orders (CR-047), but only for an existing rack; an **empty** location blocked by a reservation has no rack to click, so nothing is shown.
5. The list of "occupied" versus "reserved" is already shown separately (owner: nothing to do).

## Proposed scope (to approve)
A. **Holders of a location.** New read-only endpoint (Admin) returning, for a Buffer location, the active reservations and open orders / legs that use it as source or destination (same `RackBlockerDto` shape as CR-047: reference, state, process, `CanCancel`, `RacksHeld`). The location detail (Inventory page, map point `PointRacks`, OP "Vị trí & tồn kho" tab) shows them even when the location has no rack, each linking to the order and with the existing cancel / release action (same rules as today: no cancel while a leg is in motion or the rack is on the AMR).
B. **Clear message on add.** When adding a rack fails for `CAPACITY_EXCEEDED` because of reservations, the dialog names the holding orders (from A) instead of only the counts.
C. **Close the mismatch by an Admin decision.** For a Buffer busy only because of a stuck order, an Admin may close the reconciliation request manually (reason required, audited) even though the order is still open; the automatic close stays unchanged. Closing does not cancel the order and does not change inventory.
D. Not changed: rack rules for non-Buffer locations and stations; PER_AGV; PLC and RCS communication; task creation; dispatch; real PLC writes. No migration (no schema change).

## Impact
- Backend: `RackAdminService` (holders query, message), `BufferSensorService.ResolveAsync` (manual close when busy), `Endpoints.cs` (one GET). No change to `EvaluateAsync`, scheduler, orders or PLC code.
- Frontend: `PointRacks.tsx`, `InventoryPage.tsx` (location detail), `RackDialog.tsx`, i18n vi + en, `api/client.ts`.
- Database: none. API: one new endpoint, existing ones unchanged (additive).
- Tests: `RackAdminService` (capacity with reservation names the order; Buffer holders), `BufferSensorService.ResolveAsync` (busy Buffer closed with reason, audit), regression of CR-142 / CR-147 suites and the cancel rules.
- Risks: closing a flag while an order is stuck lets the Buffer be used again; the order stays visible and must still be cancelled or released. Rollback: revert the commit (no data change).

## Implemented
- Backend: `IReservationRepository.ListActiveForLocationAsync`, `IRoutingRepository.ListOpenOrderIdsAtLocationAsync` (read only); `RackAdminService.LocationHoldersAsync` + the `CAPACITY_EXCEEDED` message names the holding orders; `GET /api/inventory/locations/{code}/holders` (Admin); `BufferSensorService.ResolveAsync` no longer refuses with `BUFFER_MISMATCH_STILL_OPEN` (code removed; the note stays optional). A difference that lasts is recorded again by the next comparison once the Buffer is not busy.
- Frontend: new `components/LocationHolders.tsx` (orders holding the location, link, cancel button where the server rule allows it, "Đóng đối soát" for an open request), used in the location detail of the Inventory page and in `PointRacks` (map point); i18n `linked.holders*` vi + en.
- Tests: Cr142 (close while still different, stock untouched), Cr040 (holders list and message name the order); Cr040 / Cr042 / Cr047 / Cr142 / Cr147 suites green (29).
