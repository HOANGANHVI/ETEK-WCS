# CR-161 – What holds a location, visible to every role, with the reconciliation detail

- Status: APPROVED (owner, 2026-12-14) and IMPLEMENTED – not deployed
- Trigger: the owner asked whether clicking a buffer shows the order that holds it or the one that needs reconciling. CR-157 already showed it, but only to an Admin, and the reconciliation notice named no cause.
- Does not change: task creation, dispatch, PLC, RCS, inventory rules, the cancel and close actions (still Admin).

## Change
1. `GET /api/inventory/locations/{code}/holders` is read only and open to every signed-in role (was Admin only). Nothing it returns is new.
2. `LocationHolders` shows the list of orders/tasks holding a location to every role. The "Hủy lệnh" button and the "Đóng đối soát" button stay for an Admin only (the server still refuses anyone else).
3. A Buffer with an open reconciliation request now shows its detail: stock (racks), sensor value, the time it was detected, and a plain statement that it comes from stock differing from the sensor, not from one order; the orders holding the location are the list above it.
4. The component is shown to everyone on the Inventory page (which the OP work screen embeds) and in the rack block of a map point.

## Not done (needs data that does not exist)
A reconciliation request of a Buffer is not linked to an order in the database, so no single "causing order" can be named. If the owner wants that link, it needs a new field written at the moment the mismatch is created (separate CR).

## Tests
`AuthApiTests.CR161_...` (an operator is not refused the holders read, still gets 403 on the forced removal); AuthApiTests and Cr040 pass (63). tsc, eslint clean; i18n:check stays at 189.

## Risks / rollback
Low: read only. Rollback: revert the commit (the endpoint returns to Admin only).
