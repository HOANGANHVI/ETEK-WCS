# CR-163 – Diagnostic logging for steps that stall after continueTask

- **Status:** APPROVED by the project owner (2026-12-15) and implemented.
- **Origin:** diagnostic packages of 2026-12-14 (V1, v2): 13 steps where the AMR did not leave after an accepted `continueTask`; WCS waited 35–47 min in silence and the RCS status during the wait was not in any log.
- **Type:** observability only. No business rule, no order, task, dispatch, cancel or PLC behaviour changes. No migration.

## Scope
1. **Escalating warning after continueTask** (`WAIT_AFTER_CONTINUE_WARNING` after 180 s, `WAIT_AFTER_CONTINUE_CRITICAL` after 600 s): a routing event and a log line (warning / error) with the AMR's last fleet state (status, stop, exclType, battery, position, pod, last seen) and the last PLC signals of the station. Once per step and level. The step is not touched.
2. **RCS task status probe** (`RCS_TASK_STATUS_OBSERVED`): while a step waits for "left", `queryTaskStatus` is read every `StatusProbeSeconds` (30 s) for Pick and Drop steps; the answer (status, AMR, RCS task) is logged at once when it changes and again every `StatusLogRepeatSeconds` (300 s). The existing exit-by-status query (Drop) logs its answer the same way. Read only: no decision uses the probe.
3. **AMR state changes** (`RCS_AMR_STATE_CHANGED`): the fleet poll logs one line when an AMR's status, stop, exclType or pod changes (old → new, battery, position, map, speed).

New options in `RouteEngineOptions`: `ContinueWaitWarningSeconds` 180, `ContinueWaitCriticalSeconds` 600, `StatusProbeSeconds` 30 (0 = probe off), `StatusLogRepeatSeconds` 300.

## Not in scope (already logged, found when checking the code)
Inbound callbacks with their full body (`RCS_CALLBACK_HTTP`, `RCS_CALLBACK`) and the dispatch / continue / cancel calls with timing (`RCS_CALL`, `RCS_CALL_FAILED`) were already logged.
Not done here: changing `WAIT_TIMEOUT_WARNING` (still 30 s, noisy), a "stuck steps" table in the diagnostic package, any fallback that ends a stalled step by itself (needs its own CR), CR-162.

## Impact
- Files: RcsPlanHandshake.cs, PlanRuntimeMemory.cs, RoutingAbstractions.cs, RealPlcCycle.cs, FleetService.cs.
- Load: one extra `queryTaskStatus` per waiting step per 30 s (RCS API); one extra DB read of fleet / PLC signals only when a warning is raised.
- Tests: `CR163_...warning_then_an_error...`, `CR163_the_runtime_memory...`; Cr086RealPlcCycleTests + Fleet tests 121/121.
- Rollback: set `StatusProbeSeconds` 0 and the two wait limits 0, or revert the commit.
