# CR-160 – Admin force-removal of a stuck rack record

- Status: APPROVED (owner, 2026-12-14) and IMPLEMENTED – not deployed
- Trigger: buffer P1 could not be put back in order from the UI: its rack record could not be removed (the normal removal refuses a rack in an unknown state, in manual handling, with a task id, reserved or held by an order).
- Does not change: task creation, dispatch, PLC, RCS, the normal rack add/edit/remove rules (CR-040/CR-147/CR-157).

## Change
- `RackAdminService.ForceRemoveAsync` + `DELETE /api/inventory/racks/{id}/force?reason=` (Admin only, audited as RACK_FORCE_REMOVE). A reason is required.
- Takes a rack the normal removal refuses because of: status unknown / in transit, manual handling, a task id that no task runs any more, active reservations nobody uses (they are released), or a FINISHED order that still holds the rack (RacksHeld).
- Still REFUSED while something real holds the rack: an open transport order (`RACK_FORCE_ORDER_OPEN`) or a running Phase 1 task (`RACK_FORCE_TASK_OPEN`) – cancel it first (the dialog already offers that); a rack with no location (`RACK_NO_LOCATION`); a location other than a Buffer that is under reconciliation. An open order with the rack on an AMR is covered by the first rule.
- An inventory transaction "FORCE-removed ..." with the reason is written in the same unit of work; the history of the rack stays.
- UI: in the delete dialog of a locked rack the Admin sees "Gỡ cưỡng bức rack kẹt" (reason required) next to the explanation of what holds the rack.
- No migration; no change to the normal removal.

## Tests
`Cr160StuckRackTests` (unknown state and dead task id: normal removal refuses, forced one removes, reason required, transaction written); `Cr042RackOwnershipTests` (open order refuses the forced removal; finished order holding the rack is taken). Related Cr040/Cr042/Cr157 pass.

## Risks / rollback
A forced removal changes what WCS believes: the Admin must have checked the rack on site (the dialog says so and asks for a reason). Rollback: revert the commit.
