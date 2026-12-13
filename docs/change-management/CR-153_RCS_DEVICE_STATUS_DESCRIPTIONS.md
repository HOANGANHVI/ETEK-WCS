# CR-153 – AMR status codes described from the RCS "Device status" table

- Status: APPROVED (owner, 2026-12-13) and IMPLEMENTED
- Source: `docs/03_RCS_Interface/Device+status20261212132152.xls` (SHA-256 `d31630356d70ca0cecfcdfa043a59f708ff8749786deefab0c1d59af18ad64ed`), the code table supplied by the project owner (RCS).
- Scope: frontend display only. No backend, API, database, PLC, RCS call, task creation or dispatch change.

## Owner decisions (2026-12-13)
1. Only the type **Agv Status** is used (the AMR `status` of `queryAgvStatus`). The types "Status" (31 codes) and "Wireless Charger Status" (10 codes) are not used and the charger is not shown.
2. No Chinese text anywhere: names and conditions are English and Vietnamese only. Code 36 (listed twice) uses the English entry "Check whether there is a rack".
3. The category (fault / working / ...) is the proposal below, applied now.

## Change
- `lib/rcsDeviceStatus.ts` (new): the 163 Agv Status codes with the English name, the English condition that raises the code and the category. `i18n/messages/devStatus.ts` (new): the Vietnamese name and condition (English UI: the English text).
- `lib/rcsStatus.ts`: `classifyStatus` reads the table (30 codes of the API guide keep their category); new `deviceStatus` and `describeStatus` ("16 · Lỗi nâng/hạ (Lifting exception)", tooltip = condition in Vietnamese and English).
- Shown on the AMR monitoring cards / list / drawer, the AMR map detail and the Vận hành RCS strip; the AMR search also finds the name of a status.
- Categories (not in the table; proposal): **Fault** – abnormal / failed / error / obstacle / mismatch codes (121 codes, including the codes that were "Unknown": 10, 19, 22, 32, 35, 37 ...); **Working** – 2, 6, 8, 36, 40, 46, 56, 61, 63, 70, 80, 89, 99, 110, 113, 115, 118, 120, 151, 160, 200-202, 240; **Done** – 1, 152, 162, 203; **Idle** – 4; **Charging** – 7, 9; **Stopped** – 5, 116; **Unknown (named, no category)** – 41, 130, 245-251. A code not in the table stays "Unknown" and is shown as "Chưa phân loại (code)".

## Effect to know
Display counts that use the category (fault / working / waiting on the AMR page) can change for an AMR whose code was "Unknown" and is now a Fault or Working. Dispatch (idle AMR choice) is not changed.

## Tests
`fleet:test` 60 passed (table agrees with the 30 codes of the API guide; 163 codes each with a Vietnamese and an English name; describeStatus; prototype names are not codes); `tsc`, `eslint` clean on the changed files; `i18n:check` unchanged at 190 (pre-existing). `ops:test` crashes before and after this change (`Modal` portal, pre-existing).

## Rollback
Revert the commit; the display returns to the 30 codes of the API guide.
