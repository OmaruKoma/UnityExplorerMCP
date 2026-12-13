# Backend differences

Check `backend` and `features.method_trace` in `unity_capabilities`.

- IL2CPP may expose a native field as a managed property. Inspect the concrete component and its base types. The bridge's `unity_get_field` can fall back to a readable property. Snapshots omit properties by default. Enable `include_properties` only when needed and narrow with `member_contains`.
- For many instances, use `unity_start_instance_scan` once, then poll `unity_get_instance_scan` with the returned scan ID and a page limit. Stop on completion, session change or an error. Avoid repeating full-scene searches.
- On Mono, a permitted managed trace can distinguish a missed handler from a later state change. Resolve the declaring type and overload first. Capture only the relevant interaction, stop the trace by ID, then read its records. Stop only traces you started. On IL2CPP use before/after snapshots, logs and hook inventory.
