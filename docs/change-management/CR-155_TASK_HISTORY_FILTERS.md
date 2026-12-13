# CR-155 – Task and order history: filters returned an empty list

- Status: APPROVED (owner, 2026-12-13: "sửa cả 4 lỗi lịch sử") and IMPLEMENTED
- Scope: frontend only (`TasksPage.tsx`, `lib/work.ts`, i18n). No backend, API, database, PLC, RCS or task-creation change; the existing `skip` / `take` / `archived` parameters are used.

## Faults found and fixed
1. **Search and AGV filters saw only the newest 200 items.** The history was read once (`skip` 0, `take` 200) and the filters ran in the browser, so an older item was "not found". Now the history is read page by page (200 each, up to 2000 items) and shown 20 rows a page with Previous / Next; a note says when the cap cut the history ("Chỉ nạp x / y mục").
2. **AGV filter returned nothing when the RCS manages the fleet.** The filter listed the WCS AGVs, but RCS-managed work carries no WCS AGV, only the robot code the RCS reported. The filter now also offers the robot codes seen in the work shown and matches them (`WorkFilter.robotCode`).
3. **"Needs reconciliation" in the history** always gave an empty list (an archived item is never one that needs reconciliation): the box is no longer offered in the history and is ignored there.
4. **Redirected orders were hidden in the history** although counted in the total: the history shows them (the active list still hides them unless the state is chosen).
- Also: the filters (search, AGV, kind, state, reconciliation) start again when the view changes between the list and the history, so a filter of one view no longer empties the other.

## Tests
`fleet:test` 63 passed (3 new: robot-code filter, no filter, Redirected rule); `tsc`, `eslint` clean; `i18n:check` unchanged (190, pre-existing). `ops:test` crashes before and after (pre-existing `Modal` portal).

## Rollback
Revert the commit.
