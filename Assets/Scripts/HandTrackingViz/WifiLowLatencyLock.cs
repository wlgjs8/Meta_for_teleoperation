using System;
using UnityEngine;

namespace HandTrackingViz
{
    // ====================================================================
    // WifiLowLatencyLock
    // --------------------------------------------------------------------
    // Holds an Android WifiLock in WIFI_MODE_FULL_LOW_LATENCY while the app is
    // in the foreground, so the headset's Wi-Fi stops trading latency for
    // power. Measured without it on Quest 3: the pose lines arrive in bursts,
    // with constant 40-80 ms gaps (power save) and, every 20 s, runs of
    // 130-150 ms gaps (the OS's periodic scan). Streaming apps for Quest
    // (ALVR, WiVRn) take this same lock for the same reason.
    //
    // What Android documents for this mode (WifiManager, API 29+): it is only
    // ACTIVE while the device is connected to an access point, the screen is
    // on, and the acquiring app is in the foreground; it optimises for packet
    // latency at the cost of battery and throughput, and "frequency of Wi-Fi
    // scanning may be reduced". It does not promise to stop the periodic scan
    // — whether the 20 s gaps go away has to be measured. On API < 29 the
    // older WIFI_MODE_FULL_HIGH_PERF ("Wi-Fi will not go to power save") is
    // used instead; from API 34 that mode is itself mapped to LOW_LATENCY.
    //
    // Needs android.permission.WAKE_LOCK (a normal permission: no dialog),
    // which HandTrackingHandPermissionPostprocessor adds to the manifest.
    //
    // Non-reference-counted: Acquire/Release may be called any number of
    // times. PoseFramePublisher acquires on enable / resume and releases on
    // pause / disable / quit. Over USB (adb forward) the lock is simply idle.
    //
    // Plain JNI through AndroidJavaObject — no Java plugin. In the editor and
    // on other platforms every call is a no-op and the state stays Off.
    // ====================================================================
    public sealed class WifiLowLatencyLock
    {
        const int WIFI_MODE_FULL_HIGH_PERF = 3;     // API 12+, deprecated in 34
        const int WIFI_MODE_FULL_LOW_LATENCY = 4;   // API 29+
        const string LockTag = "Meta_for_teleoperation:pose-stream";

        public enum State
        {
            Off,          // not held (never acquired, released, or not Android)
            LowLatency,   // WIFI_MODE_FULL_LOW_LATENCY held
            HighPerf,     // WIFI_MODE_FULL_HIGH_PERF held (Android < 10)
            Failed,       // creating or acquiring the lock threw; not retried
        }

        public State Current { get; private set; } = State.Off;

        /// <summary>Wire value of <c>system.wifi_lock</c>.</summary>
        public string WireName
        {
            get
            {
                switch (Current)
                {
                    case State.LowLatency: return "low_latency";
                    case State.HighPerf: return "high_perf";
                    case State.Failed: return "failed";
                    default: return "off";
                }
            }
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        AndroidJavaObject m_Lock;
        State m_HeldState;
#endif

        public void Acquire()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (Current == State.Failed)
                return;
            try
            {
                if (m_Lock == null)
                {
                    int sdk;
                    using (var version = new AndroidJavaClass("android.os.Build$VERSION"))
                        sdk = version.GetStatic<int>("SDK_INT");
                    int mode = sdk >= 29 ? WIFI_MODE_FULL_LOW_LATENCY : WIFI_MODE_FULL_HIGH_PERF;

                    using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                    using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                    using (var context = activity.Call<AndroidJavaObject>("getApplicationContext"))
                    using (var wifi = context.Call<AndroidJavaObject>("getSystemService", "wifi"))
                    {
                        if (wifi == null)
                            throw new InvalidOperationException("no WifiManager (getSystemService(\"wifi\") returned null)");
                        m_Lock = wifi.Call<AndroidJavaObject>("createWifiLock", mode, LockTag);
                    }
                    m_Lock.Call("setReferenceCounted", false);
                    m_HeldState = mode == WIFI_MODE_FULL_LOW_LATENCY ? State.LowLatency : State.HighPerf;
                }

                m_Lock.Call("acquire");
                Current = m_Lock.Call<bool>("isHeld") ? m_HeldState : State.Off;
                Debug.Log($"[WifiLowLatencyLock] acquire -> {WireName}.");
            }
            catch (Exception e)
            {
                Current = State.Failed;
                Debug.LogError($"[WifiLowLatencyLock] could not take the Wi-Fi lock; the stream keeps running " +
                               $"with default Wi-Fi power management. Is WAKE_LOCK in the manifest? {e}");
            }
#endif
        }

        public void Release()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (m_Lock == null || Current == State.Failed)
                return;
            try
            {
                m_Lock.Call("release");   // not reference-counted: a no-op when not held
                Current = State.Off;
                Debug.Log("[WifiLowLatencyLock] released.");
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[WifiLowLatencyLock] release failed: {e.Message}");
            }
#endif
        }
    }
}
