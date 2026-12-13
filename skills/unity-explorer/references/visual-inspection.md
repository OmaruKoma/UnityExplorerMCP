# Choosing a view

For an isolated object, start with `unity_render_object`. Check proxy mesh counts, pose and material overrides before drawing conclusions. UI meshes, skinned animation and MaterialPropertyBlock changes can be absent. Use `unity_dump_material` for shader and texture metadata.

For the player's actual composition use `unity_capture_screenshot`. Inspect `source` and `flat_color`. Camera rendering can omit overlay UI. Omit `output_path` unless a file is requested.

For an authorized temporary camera move, check `unity_diagnostics` for existing framing and avoid disturbing someone else's setup. Pass the object's `target_handle` to `unity_frame_camera`. Save the returned `camera_handle` separately. If the subject faces away, try `reverse: true` on the same camera. In cleanup call `unity_restore_camera` with the saved camera handle as `handle`. Verify `restored` and the driver list. Version 1.4 retains the first pose across repeated frames. Avoid depending on cross-call restoration with older bridges.

With `features.camera_lock` (bridge 1.4.1+), framing defaults to a fixed world pose and lens. A moving subject can leave the frame. Reframe the same camera to update the view. Check `camera_locked` and `unity_diagnostics.locked_camera_handles` before a sequence of captures. Use `lock_camera: false` only for a one-time move. Both modes suspend active Cinemachine drivers until restored. After cleanup, confirm the handle has disappeared from the lock list. Client disconnect alone leaves the camera framed.
