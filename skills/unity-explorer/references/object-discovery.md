# Locating an object

- Known visible text — search `unity_search_values` with a short distinctive substring, then narrow by scene or component type. A localized string may have several inactive copies. Check the hierarchy path and active state.
- Known path — use `unity_resolve_path`. For partial names use `unity_query` with `name_contains`, `path_contains` and optionally the exact `component_type`. Narrow the name or path before filtering components in large scenes.
- Known type — use `unity_find_objects_of_type`. For an unknown type, search members and inspect the type before finding instances. Use `unity_get_components` on a GameObject, then inspect the returned component handle.

## Two related reads in one turn

```json
{
  "calls": [
    { "tool": "unity_query", "arguments": { "path_contains": "Canvas/Shop", "name_contains": "Buy", "include_inactive": false, "limit": 5 } },
    { "tool": "unity_get_components", "handle_from": 0 }
  ]
}
```

Pass this to `unity_batch`. Indexes start at zero. A direct handle or one unambiguous row is required. A single row from a larger paged result is ambiguous. If the reference fails, inspect the candidates and use an explicit handle. Batch is sequential, so reads can span frames. Check each row's `ok`.

## Watching a transition

For async sampling (bridge 1.5+), use a known scalar instance field when possible. A getter may execute game logic repeatedly. Start with `unity_start_watch` and the current handle, member, `interval_ms: 250` and `timeout_ms: 60000`. Save the initial value and `watch_id`. Trigger the event, allow at least one interval before reversing it and check `unity_get_watch`. Pass the previous `next_cursor` as `cursor` to skip already seen changes. Read pages until `next_cursor >= total`. Keep the same PID and bridge identity.

Call `unity_stop_watch` for your own ID during cleanup. It takes a final sample if still running. Reads and repeated stops preserve the history. Inspect `status` and `error` for expiry, session changes or read failures. Each player allows 8 active jobs, up to 100 changes per job and retains at most 16 jobs. Timeouts are 1–300 seconds, longer than the 100–5000 ms interval.

For blocking calls, use a handle copied from the current result. For example, supply `member: "_isReady"`, `interval_ms: 500` and `timeout_ms: 5000` to `unity_watch`. To wait for readiness, pass the same handle and member plus `equals: true` to `unity_wait_for`. Preserve the JSON type. Alternatively, wait for an active scene by exact `scene` name or an active GameObject by `name_contains` alone.
