using System;
using UnityEngine;

namespace HandTrackingViz
{
    // ====================================================================
    // HeadsetVitals
    // --------------------------------------------------------------------
    // Thermal state and battery, polled every PollSeconds on the main thread
    // and published under "system" so a recording carries the conditions it
    // was made in (the frame-rate step-down seen on 2026-12-07 came with
    // thermal status 3 = SEVERE).
    //
    //   thermal_status   PowerManager.getCurrentThermalStatus() (API 29+):
    //                    0 NONE, 1 LIGHT, 2 MODERATE, 3 SEVERE, 4 CRITICAL,
    //                    5 EMERGENCY, 6 SHUTDOWN — the same number
    //                    `dumpsys thermalservice` shows.
    //   thermal_headroom PowerManager.getThermalHeadroom(0) (API 30+): how much
    //                    of the thermal envelope is in use now, 1.0 = the SEVERE
    //                    threshold. NaN (omitted) when the device does not
    //                    support it; Android documents NaN as well for calls
    //                    much more often than once a second, hence the poll.
    //   battery          SystemInfo.batteryLevel, 0..1.
    //   battery_status   SystemInfo.batteryStatus.
    //
    // No permission is needed for any of these. JNI only on the device; in the
    // editor thermal stays unknown and battery is whatever Unity reports.
    // ====================================================================
    public sealed class HeadsetVitals
    {
        const float PollSeconds = 2f;

        float m_NextPoll;

        /// <summary>Android thermal status 0..6, or -1 when unknown.</summary>
        public int ThermalStatus { get; private set; } = -1;

        /// <summary>Android thermal headroom (1.0 = SEVERE threshold), NaN when unknown.</summary>
        public float ThermalHeadroom { get; private set; } = float.NaN;

        /// <summary>0..1, or a negative value when unknown.</summary>
        public float BatteryLevel { get; private set; } = -1f;

        public BatteryStatus BatteryStatus { get; private set; } = BatteryStatus.Unknown;

#if UNITY_ANDROID && !UNITY_EDITOR
        AndroidJavaObject m_Power;
        int m_Sdk;
        bool m_ThermalFailed;
#endif

        /// <summary>Call once per frame on the main thread; polls every PollSeconds.</summary>
        public void Update()
        {
            if (Time.unscaledTime < m_NextPoll)
                return;
            m_NextPoll = Time.unscaledTime + PollSeconds;

            BatteryLevel = SystemInfo.batteryLevel;
            BatteryStatus = SystemInfo.batteryStatus;
#if UNITY_ANDROID && !UNITY_EDITOR
            PollThermal();
#endif
        }

        public static string BatteryStatusWireName(BatteryStatus status)
        {
            switch (status)
            {
                case BatteryStatus.Charging: return "charging";
                case BatteryStatus.Discharging: return "discharging";
                case BatteryStatus.NotCharging: return "not_charging";
                case BatteryStatus.Full: return "full";
                default: return "unknown";
            }
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        void PollThermal()
        {
            if (m_ThermalFailed)
                return;
            try
            {
                if (m_Power == null)
                {
                    using (var version = new AndroidJavaClass("android.os.Build$VERSION"))
                        m_Sdk = version.GetStatic<int>("SDK_INT");
                    if (m_Sdk < 29)
                    {
                        m_ThermalFailed = true;
                        Debug.LogWarning($"[HeadsetVitals] Android API {m_Sdk} < 29: no thermal status.");
                        return;
                    }
                    using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                    using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                    using (var context = activity.Call<AndroidJavaObject>("getApplicationContext"))
                        m_Power = context.Call<AndroidJavaObject>("getSystemService", "power");
                    if (m_Power == null)
                        throw new InvalidOperationException("getSystemService(\"power\") returned null");
                }

                ThermalStatus = m_Power.Call<int>("getCurrentThermalStatus");
                if (m_Sdk >= 30)
                    ThermalHeadroom = m_Power.Call<float>("getThermalHeadroom", 0);
            }
            catch (Exception e)
            {
                m_ThermalFailed = true;
                ThermalStatus = -1;
                ThermalHeadroom = float.NaN;
                Debug.LogWarning($"[HeadsetVitals] thermal state unavailable, publishing without it: {e.Message}");
            }
        }
#endif
    }
}
