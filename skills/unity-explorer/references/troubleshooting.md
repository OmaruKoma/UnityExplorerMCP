# Recovery

| Signal | Action |
|---|---|
| No bridge | Verify the loader log and game process. List bridges after startup. Check explicit PID and URL settings if the expected game is absent. |
| Listening port but no response when unfocused | Bring the game to the foreground. Check `unity_diagnostics.is_focused`, `background_requested` and `run_in_background`. Bridge 1.5+ enables background execution by default. Game-specific pauses and OS suspension can still apply. |
| WATCH_LIMIT or WATCH_NOT_FOUND | Check PID, bridge identity and `active_watch_ids`. Stop only watches you own. Older completed jobs may be evicted. Recheck the session before starting again. |
| TARGET_CHANGED | List targets, identify the intended player, select it and refresh capabilities. Discard old handles, scans and snapshots. |
| STALE_HANDLE or missing object | Resolve the known hierarchy path again and verify the component type. Never strip the session prefix to force a read or write. |
| REQUEST_EXPIRED or QUEUE_FULL | The bridge did not start the request. Check diagnostics and wait for loading to settle before a bounded retry. |
| OUTCOME_UNKNOWN, transport loss or cancellation | Check the actual value and activity log, matching the request ID when available. Do not automatically repeat a mutation. |
| WAIT_TIMEOUT | No sample matched in the window. Check scene, active state, interval and exact JSON type. |
| PERMISSION_DENIED | Respect the configured permissions. Report the unavailable capability and continue with allowed observations. |
| STALE_UNDO or UNDO_FAILED | Inspect applied count and individual results. Stop and re-read state. A failed entry stays on the stack. |

Avoid undoing another client's write. A snapshot records evidence and does not itself restore state. With a shared HTTP server, bridge selection is process-wide. Use a dedicated server per target for concurrent debugging.
