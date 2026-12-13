using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using UnityEngine;
#if CPP
using Il2CppInterop.Runtime;
#endif

namespace UnityExplorer.MCPBridge
{
    public static partial class ScreenshotCapture
    {
        // Capture world space: restoring local coordinates would leave the view
        // following a moving parent rig even with Cinemachine disabled.
        private struct CameraPose
        {
            private Vector3 position;
            private Quaternion rotation;
            private float fov, near, far, size;
            private bool orthographic;

            internal CameraPose(Camera camera)
            {
                Transform transform = camera.transform;
                position = transform.position;
                rotation = transform.rotation;
                fov = camera.fieldOfView;
                near = camera.nearClipPlane;
                far = camera.farClipPlane;
                orthographic = camera.orthographic;
                size = camera.orthographicSize;
            }

            internal void Apply(Camera camera)
            {
                Transform transform = camera.transform;
                transform.position = position;
                transform.rotation = rotation;
                if (camera.fieldOfView != fov) camera.fieldOfView = fov;
                if (orthographic && camera.orthographicSize != size) camera.orthographicSize = size;
                if (camera.nearClipPlane != near) camera.nearClipPlane = near;
                if (camera.farClipPlane != far) camera.farClipPlane = far;
            }
        }

        private sealed class CameraState
        {
            internal Camera Camera;
            internal string Session;
            internal CameraPose Original, Framed;
            internal bool Locked;
            internal readonly List<Component> Drivers = new List<Component>();

            internal void Enforce()
            {
                if (!Locked || Camera == null) return;
                try { Framed.Apply(Camera); }
                catch (Exception ex)
                {
                    // Stop a failing per-frame callback. Keep the original for restore.
                    Locked = false;
                    Debug.LogWarning("[MCPBridge] Camera lock stopped: " + ex.Message);
                }
            }

            internal List<string> Restore()
            {
                Locked = false;
                try
                {
                    if (Camera != null) Original.Apply(Camera);
                }
                finally { ResumeCameraDrivers(Drivers); }
                if (Drivers.Count > 0) throw new Exception("Some camera drivers could not be resumed.");
                return Resumed;
            }

            internal readonly List<string> Resumed = new List<string>();
            private void ResumeCameraDrivers(List<Component> drivers)
            {
                for (int i = drivers.Count - 1; i >= 0; --i)
                {
                    Component driver = drivers[i];
                    if (driver != null)
                    {
                        if (!SetEnabled(driver, true)) continue;
                        Resumed.Add(ComponentTypeName(driver));
                    }
                    drivers.RemoveAt(i);
                }
            }
        }

        private static readonly Dictionary<int, CameraState> Frames = new Dictionary<int, CameraState>();
        internal static int FrameCount { get { return Frames.Count; } }
        internal static bool HasFrames { get { return Frames.Count != 0; } }

        internal static void SetCameraLock(Camera camera, bool enabled)
        {
            CameraState state = Frames[camera.GetInstanceID()];
            if (enabled) state.Framed = new CameraPose(camera);
            state.Locked = enabled;
            UpdateRenderHooks();
        }

        internal static List<string> LockedHandles()
        {
            var handles = new List<string>();
            foreach (var pair in Frames)
                if (pair.Value.Locked && pair.Value.Camera != null)
                    handles.Add(Handle.Format(pair.Key));
            return handles;
        }

        internal static void EnforceCameraLocks()
        {
            if (!HasFrames) return;
            foreach (var pair in Frames) pair.Value.Enforce();
        }

        // LateUpdate handles ordinary movement. The render callback also catches
        // scripts which run later than the bridge in the same frame.
        private static bool hooksActive;
#if CPP
        private static UnityEngine.Events.UnityAction beforeRender;
#else
        private static EventInfo beginRendering;
        private static Delegate beginHandler;

        private static void BeforeCull(Camera camera)
        {
            CameraState state;
            if (camera != null && Frames.TryGetValue(camera.GetInstanceID(), out state)
                && state.Camera == camera) state.Enforce();
        }

        private static void BeforePipelineCamera<TContext>(TContext context, Camera camera)
        {
            BeforeCull(camera);
        }
#endif

        private static void UpdateRenderHooks()
        {
            bool needed = false;
            foreach (var pair in Frames)
                if (pair.Value.Locked) { needed = true; break; }
            if (needed == hooksActive) return;
            hooksActive = needed;
            try
            {
#if CPP
                // Keep the same interop delegate instance for unsubscribe.
                if (needed)
                {
                    beforeRender = (Action)EnforceCameraLocks;
                    Application.add_onBeforeRender(beforeRender);
                }
                else if (beforeRender != null)
                {
                    Application.remove_onBeforeRender(beforeRender);
                    beforeRender = null;
                }
#else
                if (needed)
                {
                    Camera.onPreCull += BeforeCull;
                    // Unity 5.x reference assemblies predate SRP. Resolve its
                    // context type only when the running player provides it.
                    Type manager = typeof(Camera).Assembly.GetType("UnityEngine.Rendering.RenderPipelineManager");
                    if (manager == null) return;
                    beginRendering = manager.GetEvent("beginCameraRendering", BindingFlags.Static | BindingFlags.Public);
                    if (beginRendering == null) return;
                    Type handler = beginRendering.EventHandlerType;
                    Type context = handler.GetMethod("Invoke").GetParameters()[0].ParameterType;
                    var method = typeof(ScreenshotCapture).GetMethod("BeforePipelineCamera",
                        BindingFlags.NonPublic | BindingFlags.Static).MakeGenericMethod(context);
                    beginHandler = Delegate.CreateDelegate(handler, method);
                    beginRendering.AddEventHandler(null, beginHandler);
                }
                else
                {
                    Camera.onPreCull -= BeforeCull;
                    if (beginHandler != null) beginRendering.RemoveEventHandler(null, beginHandler);
                    beginHandler = null;
                    beginRendering = null;
                }
#endif
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[MCPBridge] Camera render callback unavailable: " + ex.Message);
            }
        }

        internal static void CleanupCameras(string session)
        {
            if (!HasFrames) return;
            List<int> expired = null;
            foreach (var pair in Frames)
            {
                if (pair.Value.Camera != null && pair.Value.Session == session) continue;
                if (expired == null) expired = new List<int>();
                expired.Add(pair.Key);
            }
            if (expired == null) return;
            foreach (int id in expired)
            {
                try { Frames[id].Restore(); }
                catch (Exception ex) { Debug.LogWarning("[MCPBridge] Camera cleanup: " + ex.Message); }
                Frames.Remove(id);
            }
            UpdateRenderHooks();
        }

        internal static Dictionary<string, object> RestoreCamera(Camera camera)
        {
            int id = camera.GetInstanceID();
            CameraState saved;
            if (!Frames.TryGetValue(id, out saved) || saved.Camera != camera || saved.Session != MCPBridge.SessionId)
                throw new Exception("No saved framing for this camera in the current session.");
            List<string> resumed;
            try { resumed = saved.Restore(); }
            finally { UpdateRenderHooks(); }
            Frames.Remove(id);
            return new Dictionary<string, object>
            {
                { "camera_handle", Handle.Format(id) }, { "restored", true },
                { "camera_position", Vec(camera.transform.position) },
                { "camera_locked", false },
                { "field_of_view", camera.fieldOfView },
                { "near_clip", camera.nearClipPlane }, { "far_clip", camera.farClipPlane },
                { "camera_drivers_resumed", resumed }
            };
        }

        internal static List<string> SaveAndPause(Camera camera)
        {
            int id = camera.GetInstanceID();
            CameraState saved;
            if (!Frames.TryGetValue(id, out saved))
            {
                saved = new CameraState
                {
                    Camera = camera, Session = MCPBridge.SessionId,
                    Original = new CameraPose(camera)
                };
                Frames.Add(id, saved);
            }
            // A second framing replaces just the lock, never the restore point.
            saved.Locked = false;
            PauseCameraDrivers(camera, saved.Drivers);
            return DriverNames(saved.Drivers);
        }

        /// <summary>
        /// Disables Cinemachine-style behaviours on the camera so a written
        /// transform survives past LateUpdate. Enumerated as Component (generic
        /// Behaviour enumeration returns nothing under IL2CPP) with enabled read
        /// through reflection.
        /// </summary>
        private static void PauseCameraDrivers(Camera camera, List<Component> paused)
        {
            try
            {
                foreach (Component component in camera.gameObject.GetComponents<Component>())
                {
                    if (component == null) continue;
                    string typeName = ComponentTypeName(component);
                    if (typeName.IndexOf("Cinemachine", StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    if (!SetEnabled(component, false)) continue;
                    if (!paused.Contains(component)) paused.Add(component);
                }
            }
            catch { }
        }

        /// <summary>
        /// IL2CPP hands back base-typed wrappers from GetComponents<Component>(),
        /// so GetType() reports "Component" and reflection finds no `enabled`.
        /// Read the native class name and cast through the interop wrapper instead.
        /// </summary>
        private static string ComponentTypeName(Component component)
        {
#if CPP
            try
            {
                IntPtr klass = IL2CPP.il2cpp_object_get_class(component.Pointer);
                return Marshal.PtrToStringAnsi(IL2CPP.il2cpp_class_get_name(klass));
            }
            catch { }
#endif
            try { return component.GetType().Name; }
            catch { return "?"; }
        }

        private static bool SetEnabled(Component component, bool enabled)
        {
#if CPP
            try
            {
                Behaviour behaviour = component.TryCast<Behaviour>();
                if (behaviour != null)
                {
                    if (behaviour.enabled == enabled) return enabled;
                    behaviour.enabled = enabled;
                    return true;
                }
            }
            catch { }
#endif
            try
            {
                PropertyInfo property = component.GetType().GetProperty("enabled",
                    BindingFlags.Public | BindingFlags.Instance);
                if (property == null || !property.CanWrite || !property.CanRead) return false;
                if ((bool)property.GetValue(component, null) == enabled) return enabled;
                property.SetValue(component, enabled, null);
                return true;
            }
            catch { return false; }
        }

        private static List<string> DriverNames(List<Component> components)
        {
            var names = new List<string>();
            foreach (var component in components)
            {
                try { names.Add(ComponentTypeName(component)); }
                catch { names.Add("?"); }
            }
            return names;
        }

        private static Dictionary<string, object> Vec(Vector3 v)
        {
            return new Dictionary<string, object>
            {
                { "x", v.x }, { "y", v.y }, { "z", v.z }
            };
        }
    }
}
