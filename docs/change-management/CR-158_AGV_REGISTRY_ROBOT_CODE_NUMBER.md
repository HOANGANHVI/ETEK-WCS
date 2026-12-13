# CR-158 – AGV registry: RCS robot code ↔ PLC number ↔ display name (replaces D-2 of CR-029; changes CR-098 / CR-126)

- Status: APPROVED (owner, 2026-12-13, with both proposals) and IMPLEMENTED – not deployed
- Replaces: decision D-2 of CR-029 / ADR-0011 ("Mission_Feedback does not represent a RobotCode; do not write 1–3 as an AMR identity").
- Changes: CR-086 / CR-098 (WCS numbers the AMRs itself in the order it meets them) and CR-126 (at most 9 numbered AMRs, 10 = error).
- Does not change: CR-143 (PER_AGV / RcsManaged), the RCS dispatch (RCS still chooses the AMR), CR-125 write guard, CR-154 early feedback timing, CR-107 clearing (0 / 0, 10 = fault latch).

## Owner decisions (2026-12-13)
1. Replace D-2: the number sent to the PLC identifies the AMR that took the order.
2. A **separate page in the RCS settings** lists the AGVs: an Admin adds an AGV and sets its **number** (sent to the PLC) and its **display name** (used inside WCS only).
3. `Mission_Feedback` = 1 / 2 / 3 means "which AGV received the order".
4. The table is configuration, not code.

Initial convention given by the owner:

| Display name | RobotCode (RCS) | Number to PLC |
|---|---|---|
| AGV1 | 22444 | 1 |
| AGV2 | 22445 | 2 |
| AGV3 | 34296 | 3 |

## Behavior
- **RCS → WCS:** every callback/status that carries a robot code is resolved through the table (e.g. 22444 receives the order = "AGV1 received").
- **WCS → PLC:** `Mission_Feedback` (with `AGV_RequestTranfer`, and early to the drop station per CR-154) = the **number** of the AGV in the table. Clearing (0), fault (10) and the guarded write path are unchanged.
- **Display:** every message, error, log line and screen that names a robot shows `<display name> (<robot code>)`, e.g. `AGV1 (22444)`. A code that is not in the table is shown as the bare code.
- **Unknown robot (proposal, to be confirmed):** a robot code that is not in the table is **not** numbered automatically any more; `Mission_Feedback = 10` (error, as CR-126) and a warning is logged and shown ("AMR 12345 is not registered in the AGV table"). The old auto-numbering (first met = next free number) is retired.
- **Rules of the table (proposal):** robot code unique; number unique, 1–9 (10 stays the error value, 0 = none); display name unique, not empty. Delete/disable only by an Admin; a number in use by an open order cannot change until the order ends.
- **Migration of the old numbers:** the numbers already saved in the RCS plans (`AmrNumbers` of CR-098) are copied into the new table once; the three owner rows above are seeded when the table is empty; on a conflict the owner rows win and the conflict is reported.

## Impact (to confirm at approval)
- **Database:** new table `RcsAgvs` (Id, RobotCode, Number, DisplayName, UpdatedAt, UpdatedBy; unique code and number; no Enabled flag – an AGV is deleted instead) + one EF migration (additive; nothing dropped or renamed). `AmrNumbers` in the plan JSON stays readable for the one-time copy, then is no longer used.
- **Backend:** `RcsPlanService.AmrNumberAsync` reads the new table instead of numbering by itself; new `RcsAgvService` + endpoints (list / add / edit / delete, Admin only, audited); a name lookup used by the log/message builders and DTOs (`RobotCode` stays the key, `AgvName` added to the DTOs that show a robot). Config transfer (`ConfigGroups`) does not carry the RCS plans or the map, so it does not carry this table either (unchanged). Callers: `RealPlcCycle`, `RcsPlanHandshake` (no change of the PLC protocol, only the source of the number).
- **Frontend:** new tab "AGV" in the RCS settings; a single helper `agvLabel(code)` used by the 39 files that show a robot code (Fleet panel, AMR map, task tables, order detail, logs); i18n vi + en.
- **PLC:** no new signal, no address change, no new write path. Values stay 0 / 1–9 / 10.
- **RCS:** no change of the integration; robot codes still come from the RCS.
- **Docs:** ADR-0011 D-2 marked superseded by CR-158; CR-154/CR-098/CR-126 notes; CLAUDE.md §7.8 D-2 line; CHANGELOG, Impact and Traceability matrices.

## Tests (to add / run)
Table CRUD and validation (duplicates, range, 10 reserved), number resolved from the table for requester and drop station, unknown robot → 10 + warning, old `AmrNumbers` migration, display label in DTOs/logs, regression: `Cr086RealPlcCycleTests`, `Cr080*`, `Cr031*`, full backend suite and frontend `tsc` / `fleet:test` / `i18n:check`.

## Risks
- The PLC engineer has not confirmed that 1–3 means "AGV that received the order" (CR-029 pending). Start with Shadow mode or an Admin-approved write.
- A robot code missing from the table now gets 10 (error) where it used to get an automatic number: the table must be complete before the cut-over (the three owner rows are seeded).
- Fleet growth beyond 9 AGVs is not possible (10 = error, CR-126).

## Rollback
Revert the commit; the migration is additive (the table can stay unused). The old auto-numbering returns with the revert.

## Implementation notes
- Seed: `Seed:RcsAgvs` in appsettings (data, not code) fills the table once while it is empty; then the numbers saved in the RCS plans (CR-098) are copied when they do not clash.
- Unknown robot: `Mission_Feedback = 10` and the event "RCS_PLAN_FEEDBACK" says "not in the AGV table".
- Display name: the helper `labelOfAgv` / `useAgvLabel` is applied on the fleet panel, work and request tables, task list and detail, task monitor; the AMR map keeps the bare code (not changed).
- Tests: `Cr158AgvTableTests` (CRUD, validation), `Cr086RealPlcCycleTests` (the AGV table feeds Mission_Feedback; unknown robot = 10).
