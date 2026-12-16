# CR-164 – Mission_Feedback flipping 10 / 0, and the RCS answer of a refused task

- **Status:** APPROVED by the project owner (2026-12-16) and implemented.
- **Origin:** diagnostic package of 2026-12-16 (version 54e111e). After maintenance was switched off the RCS refused five tasks; station A2 then got `Mission_Feedback` 10 → 0 → 10 → 0 every cycle (708 writes until the end of the package). The answer of the RCS was not in any log.

## Cause
`FeedbackAsync` (CR-107) writes 10 while the order of the station is Failed. `DropFeedbackAsync` (CR-154) treated the station as having no order of its own once that order had ended, saw a non-zero value of an ended order and wrote 0. Each undid the other on the next cycle.

## Change
1. The "clear the station" rule of CR-154 no longer clears the value of the station's **own** order: the 10 of a failed order stays until the station makes a new request (CR-107).
2. When the station's own order has ended and **another** order is bringing a rack to it, that order alone decides the register (AMR number, CR-154). A latched PLC error (fault) stays.
3. A refused task now records the RCS answer: routing event `LEG_REJECTED` and warning `RCS_LEG_REFUSED`; an unclear answer logs `RCS_LEG_ANSWER_UNKNOWN` once per reason.

No migration, no change to when tasks are created, sent or cancelled. The retry limit after a refusal (AutoRecreateMax) is unchanged.

## Tests
`CR164_a_station_whose_order_the_RCS_refused_...` and `CR164_a_station_with_an_old_failed_order_...` fail without the fix (register 10, 0, 10) and pass with it.

## Rollback
Revert the commit.
