# CR-156 – "OP vận hành": one screen for the floor operator

- Status: APPROVED (owner, 2026-12-13: approach A) and IMPLEMENTED
- Scope: frontend only. No backend, API, database, PLC, RCS, dispatch or task-creation change. The existing pages (Giám sát AGV, Nhiệm vụ & lệnh, Vị trí và tồn kho, Vận hành RCS) are unchanged.

## What it is
A new menu entry **OP vận hành** (`/op`, below "Tổng quan"; not shown in demo mode) with a strip of counters and five tabs. Each tab is an existing page at its own URL (same component, same API, same role rules):

| Tab | URL | Content |
|---|---|---|
| Bản đồ & AMR | `/op/map` | the Giám sát AGV page: map with the moving AMRs, route, AMR list with the status and error description (CR-153), recent tasks (CR-149/150/152) |
| Lệnh | `/op/orders` | the task and order list, detail, cancel, history (CR-155) |
| Đối soát | `/op/recon` | the same list opened on the items that need reconciliation (`initialReconOnly`); the reconciliation actions of the detail keep their Admin-only rule |
| Trạm | `/op/stations` | the PLC station tiles with their one reset / cancel button (CR-127) and the queue alerts |
| Vị trí & tồn kho | `/op/inventory` | the Vị trí và tồn kho page (location map, racks, inventory transaction history) |

Counter strip (above the tabs, each counter opens its tab): running, waiting, needs reconciliation, stations to handle, AMRs with a fault. It reads the data the pages already read (tasks and orders, station board, fleet) and starts nothing. The counters of tasks and orders count the newest 200 items, as the summary of the task page does.

Not brought in (owner): configuration, simulation, map import, processes and RCS plans, PLC IO mapping, users, logs and diagnostics, start-up reset.

## Update 2026-12-13 (owner): map and orders on one tab

The tabs "Bản đồ & AMR" and "Lệnh" are one tab **Vận hành** (`/op/work`; `/op/map` and `/op/orders` redirect to it). Two columns from 1500 px width (map and AMR list on the left, order list with the detail of the chosen order below it on the right), stacked on a narrower screen. In this tab the "recent tasks by AMR" panels of the AMR page, the summary of the task page and its flow column are left out (`compact`, default off: the existing pages are unchanged). Tabs now: Vận hành, Đối soát, Trạm, Vị trí & tồn kho.

## Update 2026-12-13 (owner): no "create task" button

The operator screen has no "create task" button: the two buttons (map page, order page) are hidden here by the new option `noCreate` (default off, the existing pages keep them). The create dialogs are not reachable from the OP screen.

## Update 2026-12-13 (owner): the AMR fleet block is replaced by Vị trí & tồn kho

On the operator screen (`/op/work`) the block "Đội AMR do RCS báo" is not shown; the Vị trí và tồn kho page stands in its place under the map (`AgvPage` option `below`, used with `compact`). The page Giám sát AGV itself is unchanged. UI only.

## Update 2026-12-13 (owner): layout of the Vận hành tab, seen on the real screen

From 1280 px two columns: the map with the Vị trí & tồn kho page under it on the left (the floor plan as wide as the map, no sideways scroll), the order list on the right from the top to the bottom and, with `compact`, leaves out its page title, the rack count panel and the transaction history (still on the Vị trí & tồn kho tab). The page titles of the three embedded pages are hidden (`compact`); the map canvas is 360 px high; the empty location detail needs no minimum height; the floor plan keeps the whole width of the left column and the detail of a location opens under it only after a click (no empty detail panel). UI only.

## Files
New: `pages/op/OpLayout.tsx`, `pages/op/OpStationsPage.tsx`, `i18n/messages/op.ts`, `lib/stationBoard.ts` (the station tone rule moved out of `StationBoard.tsx`, same code). Changed (additive): `App.tsx` (routes), `components/Layout.tsx` (menu entry), `pages/TasksPage.tsx` (optional `initialReconOnly`, default false), `pages/ops/StationBoard.tsx` (imports the moved rule), `i18n/index.ts`, `i18n/messages/nav.ts`, `styles/ops.css`.

## Not decided here (left as they are)
Operator keeps the permissions it has today; no landing-page change for any role; the "create task" button of the map tab is the one of the Giám sát AGV page.

## Tests
`tsc`, `eslint` clean on the changed files; `fleet:test` 63 passed; `i18n:check` unchanged at 190 (pre-existing). Not yet seen in a browser.

## Rollback
Revert the commit: the existing pages do not depend on the new screen.
