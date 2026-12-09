# CR-152 – Operations console (Vận hành RCS) page layout

- Status: APPROVED and IMPLEMENTED (owner, 2026-12-09: "chỉ sắp xếp lại layout và bố cục, không thay đổi gì tới backend")
- Scope: UI composition of `pages/OperationsConsolePage.tsx` only. No backend, API, database, PLC, RCS, task creation or business-rule change.

## Change
The nine stacked blocks are grouped into a connection strip (always visible) and three tabs. The tab is kept in the `tab` query parameter; `?task=` still opens a task.

| Tab | Content |
|---|---|
| Theo dõi (default) | Station board, task monitor, detail of the selected task (directly below the monitor) |
| Tạo yêu cầu | Create-request form, request overview |
| Hệ thống | Execution mode panel, "stop accepting requests" switch (Admin), unlinked RCS messages (Admin) |

Selecting a task, or creating a request, opens the Theo dõi tab on that task. Component contents, panel names (used by the Support page text) and data calls are unchanged.

## Inside the tabs (2026-12-09, owner: the data inside the page was untidy)

- Connection strip: the ten label/value rows become a responsive grid of cells (link, guard, source, dispatch mode, AMR count, times, errors); AMRs are chips in one row.
- Task monitor: the filters sit in an aligned grid with labelled date fields.
- Task detail: general and dispatch data use the same grid, side by side on a wide screen; the stages run in one row.
- Only JSX structure and `styles/ops.css` changed; same fields, same data calls, no backend change.

## AMR monitoring page (2026-12-09, owner)

- "Recent tasks by AMR" (and the other recent-work panels) of the AMR monitoring page show 10 rows a page with Previous / Next buttons (shown only above 10 rows) instead of a fixed cut of 8 or 30 rows. Each panel pages on its own. `AgvPage.tsx` only.

## Inventory page (2026-12-09, owner)

- "Lịch sử giao dịch tồn kho" of Vị trí và tồn kho shows 10 rows a page with Previous / Next (shown only above 10 rows); choosing another location starts at page 1. The request still asks for the latest 50 transactions; `InventoryPage.tsx` only.

## Tests
`tsc -b` and `eslint` clean on the changed files; `i18n:check` shows no new issue (3 `ops.role*` entries are pre-existing).

## Rollback
Revert the two changed files (`OperationsConsolePage.tsx`, `i18n/messages/ops.ts`).
