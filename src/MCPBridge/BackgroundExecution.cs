using System;
using UnityEngine;

namespace UnityExplorer.MCPBridge
{
    // Unity can stop calling Update before the bridge can service even a ping.
    // Apply during loader startup and keep ownership through the delayed Setup.
    internal static class BackgroundExecution
    {
        internal static bool Changed { get; private set; }

        internal static void Apply(bool enabled)
        {
            if (!enabled) return;
            try
            {
                if (Application.runInBackground) return;
                Application.runInBackground = true;
                Changed = true;
            }
            catch (Exception ex) { Debug.LogWarning("[MCPBridge] Background execution unavailable: " + ex.Message); }
        }

        internal static void Restore()
        {
            if (!Changed) return;
            try
            {
                Application.runInBackground = false;
                Changed = false;
            }
            catch (Exception ex) { Debug.LogWarning("[MCPBridge] Background restore failed: " + ex.Message); }
        }
    }
}
