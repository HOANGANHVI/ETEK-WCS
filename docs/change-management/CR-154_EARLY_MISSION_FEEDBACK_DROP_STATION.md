# CR-154 – Mission_Feedback to the drop station as soon as the RCS names the AMR (changes CR-122)

- Status: APPROVED (owner, 2026-12-13) and IMPLEMENTED
- Changes: CR-122 ("Mission_Feedback at every station": the receiving station was told only when the AMR reached its door). CR-098 (the requesting station is told as soon as the AMR is known) is the model.
- Owner decision: send at once, when WCS has created the order and the RCS has answered which AMR carries the task; no new ON/OFF switch.

## Change (backend, Real mode with the physical PLC cycle only)
- `RealPlcCycle.DropFeedbackAsync` (new, after the existing feedback of the requesting station): for each open Real order whose last leg has an AMR (`RobotCode`) and a destination station of the cycle, WCS writes `Mission_Feedback` = the AMR number (the CR-098 numbering, same value as the requesting station) to the **drop station**, once per order (no repeat while the value is the same).
- `AGV_RequestTranfer` / `AGV_TranferCompleted` of the drop station are **unchanged**: still written when the AMR reaches the door (CR-122 arrival). The arrival does not write `Mission_Feedback` a second time when the station already holds the same value of the same order (`RcsPlanHandshake.ArrivalFeedbackAsync`).
- The end of the step still writes 0 / 0 (CR-107). New: a drop station told early whose order ends before the AMR reaches it (cancelled, failed) gets `Mission_Feedback = 0` (cleared); a station already cleared is not written again.
- A station that has an order of its own open (it made a request, for example the direct exchange A3/A4 <-> D1/D2, where each station is the requester of one order and the drop of the other) keeps the value of its own order; the arrival at its door writes as before. **Proposal, to be confirmed by the owner** (question 2 of the impact report was not answered).
- No new switch, no migration, no API change. The write still goes through the guarded write path (CR-125: write keys, IO address, Admin approval of the point; Shadow mode records without sending).

## Tests
`Cr086RealPlcCycleTests` 55 passed: the CR-122 test now asserts E2 holds the AMR number before the AMR reaches it and that no `AGV_` is written there before the door; new test: a station told early is cleared when the order ends before the AMR comes. Full backend suite: 1626 passed, 0 failed.

## Risks
- The PLC may treat `Mission_Feedback` != 0 as "an AMR is coming" earlier than before; the PLC engineer has not confirmed this (CR-029 pending). Start with Shadow mode or an Admin-approved write.
- Exchange: the receiving station that is also a requester is not given the early value of the other order (see above).

## Rollback
Revert the commit (the arrival write of CR-122 is kept in the code).
