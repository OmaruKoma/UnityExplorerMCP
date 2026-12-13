using System;
using System.Text.Json;
using System.Threading;
using UnityExplorer.MCPBridge;

// Compile the production queue and policy without loading Unity or a game.
Environment.SetEnvironmentVariable("MCP_PERMISSION_PRESET", "read-only");
Environment.SetEnvironmentVariable("MCP_ALLOW_INVOKE_READONLY", "true");
void Check(bool ok, string name)
{
    if (!ok) throw new Exception(name);
    Console.WriteLine("PASS " + name);
}

var request = new MCPRequest { Params = JsonSerializer.SerializeToElement(new { method = "GetItem" }) };
foreach (var name in new[] { "invoke_method", "invoke_static", "frame_camera", "restore_camera", "set_static", "undo_write", "execute_csharp", "start_method_trace" })
    Check(BridgePermissions.Capability(name, request) != null && BridgePermissions.IsMutating(name, request), name);
Check(BridgePermissions.Capability("capture_screenshot", request) == null, "inline image allowed");
request.Params = JsonSerializer.SerializeToElement(new { output_path = "demo.png" });
Check(BridgePermissions.Capability("capture_screenshot", request) == "write", "file write denied");
Check(Handle.Validate("Old#0:42") != null && Handle.Validate(Handle.Format(42)) == null, "session check");

var queue = new RequestQueue();
var expired = new QueuedRequest("late", 2);
queue.TryEnqueue(expired);
expired.Wait(out string code);
Check(code == "REQUEST_EXPIRED", "queued request expires");
int calls = 0;
string Process(string body, string id) { calls++; return body; }
queue.Drain(Process, 2, 10);
Check(calls == 0, "expired request cannot run later");
var running = new QueuedRequest("running", 100);
Check(running.TryStart(), "start queued request");
running.Wait(out code);
Check(code == "OUTCOME_UNKNOWN", "in-flight timeout");
running.Finish("completed");
Check(!running.TryStart(), "no double execution");

var first = new QueuedRequest("one", 5000);
queue.TryEnqueue(first);
queue.TryEnqueue(new QueuedRequest("two", 5000));
queue.Drain(Process, 1, 1000);
Check(first.Wait(out code) == "one" && code == null && queue.Count == 1, "per-frame count and result");
queue.TryEnqueue(new QueuedRequest("three", 5000));
queue.Drain((body, id) => { Thread.Sleep(10); return body; }, 10, 1);
Check(queue.Count == 1, "frame time budget");
while (queue.Count < RequestQueue.Capacity) queue.TryEnqueue(new QueuedRequest("full", 5000));
Check(!queue.TryEnqueue(first), "queue capacity");
var entry = new UndoEntry { Member = "x" };
UndoStore.Record(entry);
UndoStore.Commit(new UndoEntry());
Check(UndoStore.Peek() == entry, "failed undo preserves history");
UndoStore.Commit(entry);
Check(UndoStore.Count == 0, "successful undo commits");

var primary = new UnityEngine.Camera(1);
var secondary = new UnityEngine.Camera(2);
var active = new UnityEngine.CinemachineDriver { enabled = true };
var disabled = new UnityEngine.CinemachineDriver();
primary.gameObject.Components = new UnityEngine.Component[] { active, disabled };
primary.transform.position = new UnityEngine.Vector3 { x = 3 };
ScreenshotCapture.SaveAndPause(primary);
primary.transform.position = new UnityEngine.Vector3 { x = 7 };
ScreenshotCapture.SaveAndPause(primary);
primary.nearClipPlane = 10;
ScreenshotCapture.SaveAndPause(secondary);
Check(!active.enabled && ScreenshotCapture.FrameCount == 2, "independent camera frames");
ScreenshotCapture.RestoreCamera(secondary);
Check(!active.enabled && ScreenshotCapture.FrameCount == 1, "restore only selected camera");
ScreenshotCapture.RestoreCamera(primary);
Check(primary.transform.position.x == 3 && primary.nearClipPlane == 0, "restore initial pose after repeated moves");
Check(active.enabled && !disabled.enabled, "preserve disabled drivers");
ScreenshotCapture.SaveAndPause(primary);
ScreenshotCapture.CleanupCameras("Other#1");
Check(active.enabled && !ScreenshotCapture.HasFrames, "session cleanup");

// Simulate an animated parent and a second lens controller after LateUpdate.
primary.fieldOfView = 40;
primary.nearClipPlane = 0.1f;
primary.farClipPlane = 5000;
ScreenshotCapture.SaveAndPause(primary);
primary.transform.position = new UnityEngine.Vector3 { x = 11 };
primary.transform.rotation = new UnityEngine.Quaternion { w = 1 };
primary.nearClipPlane = 2;
primary.farClipPlane = 50;
ScreenshotCapture.SetCameraLock(primary, true);
void Drift()
{
    primary.transform.position = new UnityEngine.Vector3 { x = 20 };
    primary.transform.rotation = new UnityEngine.Quaternion { w = 0 };
    primary.fieldOfView = 60;
    primary.nearClipPlane = 0.5f;
    primary.farClipPlane = 100;
}
Drift();
ScreenshotCapture.EnforceCameraLocks();
Check(primary.transform.position.x == 11 && primary.transform.rotation.w == 1, "world pose survives parent motion");
Check(primary.fieldOfView == 40 && primary.nearClipPlane == 2 && primary.farClipPlane == 50, "restore lens before capture");
Drift();
UnityEngine.Camera.onPreCull(secondary);
Check(primary.transform.position.x == 20, "ignore other camera render");
UnityEngine.Camera.onPreCull(primary);
Check(primary.transform.position.x == 11, "built-in pre-cull correction");
Drift();
UnityEngine.Rendering.RenderPipelineManager.Render(primary);
Check(primary.transform.position.x == 11 && primary.fieldOfView == 40, "SRP pre-render correction");
ScreenshotCapture.SaveAndPause(primary);
primary.transform.position = new UnityEngine.Vector3 { x = 13 };
ScreenshotCapture.SetCameraLock(primary, true);
Drift();
ScreenshotCapture.EnforceCameraLocks();
Check(primary.transform.position.x == 13 && ScreenshotCapture.LockedHandles().Count == 1, "replace lock without duplicating it");
Check(UnityEngine.Camera.onPreCull.GetInvocationList().Length == 1, "one render listener");
ScreenshotCapture.RestoreCamera(primary);
Check(primary.transform.position.x == 3 && primary.nearClipPlane == 0.1f && primary.farClipPlane == 5000, "restore original after relock");
Check(UnityEngine.Camera.onPreCull == null && !UnityEngine.Rendering.RenderPipelineManager.Subscribed, "unsubscribe both render hooks");
ScreenshotCapture.SaveAndPause(primary);
ScreenshotCapture.SetCameraLock(primary, false);
Drift();
ScreenshotCapture.EnforceCameraLocks();
Check(primary.transform.position.x == 20 && ScreenshotCapture.LockedHandles().Count == 0, "opt-out allows drift");
ScreenshotCapture.RestoreCamera(primary);
primary.orthographic = true;
primary.orthographicSize = 8;
ScreenshotCapture.SaveAndPause(primary);
ScreenshotCapture.SetCameraLock(primary, true);
ScreenshotCapture.SaveAndPause(secondary);
ScreenshotCapture.SetCameraLock(secondary, true);
ScreenshotCapture.RestoreCamera(secondary);
primary.orthographicSize = 12;
UnityEngine.Camera.onPreCull(primary);
Check(primary.orthographicSize == 8, "orthographic size and independent locks");
ScreenshotCapture.CleanupCameras("Next#2");
Check(!ScreenshotCapture.HasFrames && active.enabled && UnityEngine.Camera.onPreCull == null &&
    !UnityEngine.Rendering.RenderPipelineManager.Subscribed, "scene cleanup releases hooks and drivers");

BackgroundExecution.Apply(false);
Check(!UnityEngine.Application.runInBackground && !BackgroundExecution.Changed, "background opt-out");
BackgroundExecution.Apply(true);
BackgroundExecution.Apply(true);
Check(UnityEngine.Application.runInBackground && BackgroundExecution.Changed, "enable background during startup");
BackgroundExecution.Restore();
BackgroundExecution.Restore();
Check(!UnityEngine.Application.runInBackground && !BackgroundExecution.Changed, "restore background once");
UnityEngine.Application.runInBackground = true;
BackgroundExecution.Apply(true);
BackgroundExecution.Restore();
Check(UnityEngine.Application.runInBackground && !BackgroundExecution.Changed, "preserve existing background setting");

var watches = new WatchJobs();
const string scene = MCPBridge.SessionId;
string StartWatch(Func<object> read, int timeout = 60000) =>
    (string)watches.Start(scene, Handle.Format(1), "score", read, 100, timeout, 0)["watch_id"];
System.Collections.Generic.Dictionary<string, object> Page(string id, long now, bool stop = false, int cursor = 0) =>
    watches.Get(id, scene, now, stop, cursor, 1);
bool Throws<T>(Action run) where T : Exception
{
    try { run(); return false; } catch (T) { return true; }
}
int reads = 0, score = 1;
string watch = StartWatch(() => { reads++; return score; });
score++;
watches.Tick(scene, 99);
Check(reads == 1 && (int)Page(watch, 99)["initial"] == 1, "instant initial sample");
watches.Tick(scene, 100);
watches.Tick(scene, 1400);
Check(reads == 3 && (int)Page(watch, 1400)["total"] == 1, "skip missed ticks and unchanged values");
score--;
var stopped = Page(watch, 1401, true);
Check((int)stopped["next_cursor"] == 1 && (int)stopped["total"] == 2 && !watches.HasActive, "final sample on stop");
var again = Page(watch, 1500, true, 1);
Check(reads == 4 && (long)again["elapsed_ms"] == 1401 && (int)again["next_cursor"] == 2, "stable stop and paging");
Check((int)Page(watch, 2000, false, 2)["total"] == 2 && Page("missing", 5) == null, "empty tail and missing watch");
Check(Throws<ArgumentException>(() => Page(watch, 1, false, 3)), "invalid cursor");
Check(Throws<ArgumentException>(() => StartWatch(() => 1, 999)), "invalid timeout");
Check(Throws<NotSupportedException>(() => StartWatch(() => double.NaN)) &&
      Throws<NotSupportedException>(() => StartWatch(() => new string('x', 1025))) && !watches.HasActive, "reject invalid scalars");
string expiring = StartWatch(() => ++reads, 1000);
watches.Tick(scene, 1000);
Check((string)Page(expiring, 1100)["status"] == "expired" && reads == 5, "expire without late reads");
string stale = StartWatch(() => ++reads);
watches.Tick("Other", 50);
Check((string)Page(stale, 200)["status"] == "session_changed" && reads == 6, "cancel before stale read");
bool destroyed = false;
string failed = StartWatch(() => destroyed ? throw new Exception("destroyed") : 1);
destroyed = true;
watches.Tick(scene, 100);
Check((string)Page(failed, 100)["status"] == "failed" && !watches.HasActive, "failed getter isolated");
string bounded = StartWatch(() => ++reads);
for (int i = 1; i <= 101; i++) watches.Tick(scene, i * 100);
Check((string)Page(bounded, 10100)["status"] == "limit_reached" && !watches.HasActive, "change cap");
string keep = StartWatch(() => null);
for (int i = 0; i < WatchJobs.MaxStored; i++) Page(StartWatch(() => 1), 1, true);
Check(Page(watch, 2) == null && Page(keep, 2) != null, "evict only finished jobs");
while (watches.ActiveIds().Count < WatchJobs.MaxActive) StartWatch(() => 1);
Check(Throws<InvalidOperationException>(() => StartWatch(() => 1)), "active watch limit");
watches.StopAll(300);
Check(!watches.HasActive && watches.ActiveIds().Count == 0, "release on shutdown");

namespace UnityEngine.Rendering
{
    public struct RenderContext { }
    public static class RenderPipelineManager
    {
        public static event Action<RenderContext, UnityEngine.Camera> beginCameraRendering;
        public static bool Subscribed => beginCameraRendering != null;
        public static void Render(UnityEngine.Camera camera) => beginCameraRendering?.Invoke(default, camera);
    }
}

namespace UnityEngine
{
    public static class Debug { public static void LogWarning(string message) => throw new Exception(message); }
    public struct Quaternion { public float w; }
    public class Component { }
    public class CinemachineDriver : Component { public bool enabled { get; set; } }
    public class GameObject
    {
        public Component[] Components = Array.Empty<Component>();
        public T[] GetComponents<T>() => (T[])(object)Components;
    }
    public class Transform { public Vector3 position; public Quaternion rotation; }
    public class Camera(int id)
    {
        public int GetInstanceID() => id;
        public static Action<Camera> onPreCull;
        public bool orthographic;
        public float fieldOfView, nearClipPlane, farClipPlane, orthographicSize;
        public Transform transform = new Transform();
        public GameObject gameObject = new GameObject();
    }
    public struct Vector3 { public float x, y, z; }
    public static class Application { public static string dataPath => ""; public static bool runInBackground { get; set; } }
}
namespace UnityExplorer.MCPBridge
{
    public static class MCPBridge { public const string SessionId = "Menu#0-x"; }
}
