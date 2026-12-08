using System.Collections.Generic;
using System.Text;
using System.Threading;
using UnityEngine;
using UnityEngine.XR;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features.Extensions.PerformanceSettings;
#if UNITY_ANDROID && !UNITY_EDITOR
using Unity.Collections;
using UnityEngine.XR.OpenXR.Features.Meta;
#endif

namespace HandTrackingViz
{
    // ====================================================================
    // FramePacing
    // --------------------------------------------------------------------
    // What the app can do, from inside, to keep its frame rate steady — and
    // to see when it is not. Measured with an earlier build: the stream
    // started at 72 Hz and stepped down to 45 and then 36 Hz after about ten
    // minutes, with the headset's thermal status at 3 (SEVERE) afterwards,
    // while nothing in the app set a frame rate or a performance level.
    //
    //   1. Display refresh rate — requested explicitly (72 Hz by default)
    //      through the Meta Quest: Display Utilities feature
    //      (XR_FB_display_refresh_rate), once the display subsystem runs, and
    //      only if the runtime lists that rate as supported. Retried once a
    //      second, at most MaxAttempts times, and again after a resume.
    //
    //   2. CPU / GPU performance level hints — XR_EXT_performance_settings
    //      through Unity's XR Performance Settings feature. SustainedHigh by
    //      default: "performance prioritized within sustainable thermal
    //      ranges" (the spec's wording); Boost is meant for < 30 s and is not
    //      used. These are HINTS: the runtime decides the clocks.
    //
    //   3. Performance notifications from the same extension (per domain CPU /
    //      GPU and sub-domain compositing / rendering / thermal: normal,
    //      warning, impaired). Published as system.perf — the runtime's own
    //      early warning, ahead of the frame rate dropping.
    //
    //   4. Meta's frame statistics (XR_META_performance_metrics, which Unity's
    //      OpenXR plugin turns on for Quest and exposes as XR stats on the
    //      display subsystem): app CPU / GPU frame time, CPU / GPU utilisation
    //      and the compositor's dropped-frame counter. They tell "the app was
    //      too slow" apart from "the runtime throttled it". Read every frame;
    //      a stat the runtime does not provide is simply not published.
    //
    // What the app CANNOT do: stop Horizon OS from throttling clocks or
    // lowering the frame rate when the device is hot, set clocks directly,
    // read sensor temperatures (HeadsetVitals reports Android's thermal
    // status / headroom instead), or keep the runtime from pacing it slower
    // when it misses frames. A hint can make the headset warmer, not cooler —
    // which is why the published thermal state matters more than the hint.
    // ====================================================================
    public sealed class FramePacing
    {
        const int MaxAttempts = 10;            // once a second
        const string PerfExtension = "XR_EXT_performance_settings";

        readonly float m_TargetRefreshHz;      // <= 0: leave the runtime default
        readonly bool m_SetPerformanceHints;
        readonly PerformanceLevelHint m_Hint;

        bool m_RefreshDone;
        float m_NextRefreshAttempt;
#if UNITY_ANDROID && !UNITY_EDITOR
        int m_RefreshAttempts;
#endif

        bool m_HintsDone;
        int m_HintAttempts;
        float m_NextHintAttempt;

        XRDisplaySubsystem m_Display;
        readonly List<XRDisplaySubsystem> m_Displays = new List<XRDisplaySubsystem>();

        /// <summary>App CPU frame time (ms), NaN when unknown. Unity stat "perfmetrics.appcputime".</summary>
        public float AppCpuMs { get; private set; } = float.NaN;
        /// <summary>App GPU frame time (ms), NaN when unknown. Unity stat "perfmetrics.appgputime".</summary>
        public float AppGpuMs { get; private set; } = float.NaN;
        /// <summary>Average CPU utilisation (%), NaN when unknown. Unity stat "perfmetrics.cpuutilavg".</summary>
        public float CpuUtilization { get; private set; } = float.NaN;
        /// <summary>GPU utilisation (%), NaN when unknown. Unity stat "perfmetrics.gpuutil".</summary>
        public float GpuUtilization { get; private set; } = float.NaN;
        /// <summary>Compositor dropped-frame counter, NaN when unknown. Unity stat "appstats.compositordroppedframes".</summary>
        public float CompositorDroppedFrames { get; private set; } = float.NaN;

        // Latest notified level per (domain, sub-domain): index (domain-1)*3 + (sub-1).
        // Written from the OpenXR event callback, read on the main thread.
        readonly int[] m_Levels = new int[6];
        bool m_Subscribed;
        int m_PerfExtensionEnabled = -1;   // -1 not asked yet, 0 no, 1 yes (fixed per OpenXR instance)

        public FramePacing(float targetRefreshHz, bool setPerformanceHints, PerformanceLevelHint hint)
        {
            m_TargetRefreshHz = targetRefreshHz;
            m_SetPerformanceHints = setPerformanceHints;
            m_Hint = hint;
        }

        public void Enable()
        {
            if (m_Subscribed) return;
            XrPerformanceSettingsFeature.OnXrPerformanceChangeNotification += OnPerformanceChange;
            m_Subscribed = true;
        }

        public void Disable()
        {
            if (!m_Subscribed) return;
            XrPerformanceSettingsFeature.OnXrPerformanceChangeNotification -= OnPerformanceChange;
            m_Subscribed = false;
        }

        /// <summary>Ask again (after a resume): the runtime may have reset either.</summary>
        public void Reapply()
        {
            m_RefreshDone = false;
#if UNITY_ANDROID && !UNITY_EDITOR
            m_RefreshAttempts = 0;
#endif
            m_HintsDone = false;
            m_HintAttempts = 0;
            m_PerfExtensionEnabled = -1;
        }

        /// <summary>Call once per frame on the main thread.</summary>
        public void Update()
        {
            if (!DisplayRunning())
            {
                AppCpuMs = AppGpuMs = CpuUtilization = GpuUtilization = CompositorDroppedFrames = float.NaN;
                return;   // no session yet: nothing to ask, and no attempt spent
            }
            SampleStats();
            if (m_PerfExtensionEnabled < 0)
                m_PerfExtensionEnabled = OpenXRRuntime.IsExtensionEnabled(PerfExtension) ? 1 : 0;
            TryRequestRefreshRate();
            TryApplyHints();
        }

        /// <summary>True when the runtime enabled XR_EXT_performance_settings, i.e. system.perf means something.</summary>
        public bool PerformanceNotificationsAvailable => m_PerfExtensionEnabled == 1;

        /// <summary>Wire value of system.perf.cpu / .gpu: the worst level over that domain's sub-domains.</summary>
        public string LevelWireName(PerformanceDomain domain)
        {
            int worst = 0;
            int base_ = ((int)domain - 1) * 3;
            for (int i = 0; i < 3; i++)
                worst = Mathf.Max(worst, Volatile.Read(ref m_Levels[base_ + i]));
            if (worst >= (int)PerformanceNotificationLevel.Impaired) return "impaired";
            if (worst >= (int)PerformanceNotificationLevel.Warning) return "warning";
            return "normal";
        }

        void SampleStats()
        {
            AppCpuMs = Stat("perfmetrics.appcputime");
            AppGpuMs = Stat("perfmetrics.appgputime");
            CpuUtilization = Stat("perfmetrics.cpuutilavg");
            GpuUtilization = Stat("perfmetrics.gpuutil");
            CompositorDroppedFrames = Stat("appstats.compositordroppedframes");
        }

        // Unity reports -1 for a stat that has no sample yet; that and a
        // missing stat both read as unknown.
        float Stat(string tag)
        {
            return UnityEngine.XR.Provider.XRStats.TryGetStat(m_Display, tag, out float value) &&
                   value >= 0f && !float.IsNaN(value) && !float.IsInfinity(value)
                ? value : float.NaN;
        }

        void OnPerformanceChange(PerformanceChangeNotification n)
        {
            int d = (int)n.domain, s = (int)n.subDomain;
            if (d < 1 || d > 2 || s < 1 || s > 3)
                return;
            Volatile.Write(ref m_Levels[(d - 1) * 3 + (s - 1)], (int)n.toLevel);
            Debug.Log($"[FramePacing] performance notification: {n.domain}/{n.subDomain} {n.fromLevel} -> {n.toLevel}");
        }

        bool DisplayRunning()
        {
            if (m_Display != null && m_Display.running)
                return true;
            m_Display = null;
            SubsystemManager.GetSubsystems(m_Displays);
            foreach (var d in m_Displays)
                if (d.running) { m_Display = d; return true; }
            return false;
        }

        void TryRequestRefreshRate()
        {
            if (m_RefreshDone || m_TargetRefreshHz <= 0f || Time.unscaledTime < m_NextRefreshAttempt)
                return;
            m_NextRefreshAttempt = Time.unscaledTime + 1f;
#if UNITY_ANDROID && !UNITY_EDITOR
            var feature = OpenXRSettings.Instance != null
                ? OpenXRSettings.Instance.GetFeature<DisplayUtilitiesFeature>() : null;
            if (feature == null || !feature.enabled)
            {
                m_RefreshDone = true;
                Debug.LogWarning("[FramePacing] \"Meta Quest: Display Utilities\" is not enabled, so the display " +
                                 $"refresh rate is left at the runtime default instead of {m_TargetRefreshHz} Hz. " +
                                 "Enable it under OpenXR ▸ Android or run Full Setup.");
                return;
            }

            if (++m_RefreshAttempts > MaxAttempts)
            {
                m_RefreshDone = true;
                Debug.LogWarning($"[FramePacing] gave up requesting {m_TargetRefreshHz} Hz after {MaxAttempts} attempts.");
                return;
            }

            bool supported = false;
            var listed = new StringBuilder();
            if (m_Display.TryGetSupportedDisplayRefreshRates(Allocator.Temp, out NativeArray<float> rates))
            {
                foreach (float r in rates)
                {
                    listed.Append(r.ToString("0.##")).Append(' ');
                    if (Mathf.Abs(r - m_TargetRefreshHz) < 0.01f) supported = true;
                }
                rates.Dispose();
            }
            else
            {
                return;   // the runtime did not answer yet; try again in a second
            }

            if (!supported)
            {
                m_RefreshDone = true;
                Debug.LogWarning($"[FramePacing] {m_TargetRefreshHz} Hz is not a supported refresh rate " +
                                 $"(supported: {listed}); leaving the runtime default.");
                return;
            }

            if (m_Display.TryRequestDisplayRefreshRate(m_TargetRefreshHz))
            {
                m_RefreshDone = true;
                Debug.Log($"[FramePacing] requested a {m_TargetRefreshHz} Hz display refresh rate " +
                          $"(supported: {listed}).");
            }
#else
            // XR_FB_display_refresh_rate is requested on the headset only: the
            // Meta extension methods call into the Android-only native plugin.
            m_RefreshDone = true;
#endif
        }

        void TryApplyHints()
        {
            if (m_HintsDone || !m_SetPerformanceHints || Time.unscaledTime < m_NextHintAttempt)
                return;
            m_NextHintAttempt = Time.unscaledTime + 1f;

            var feature = OpenXRSettings.Instance != null
                ? OpenXRSettings.Instance.GetFeature<XrPerformanceSettingsFeature>() : null;
            if (feature == null || !feature.enabled)
            {
                m_HintsDone = true;
                Debug.LogWarning("[FramePacing] \"XR Performance Settings\" is not enabled: no CPU/GPU performance " +
                                 "hints and no performance notifications. Enable it under OpenXR ▸ Android or run Full Setup.");
                return;
            }
            if (m_PerfExtensionEnabled != 1)
            {
                m_HintsDone = true;
                Debug.LogWarning($"[FramePacing] the runtime did not enable {PerfExtension}: no performance hints.");
                return;
            }

            if (++m_HintAttempts > MaxAttempts)
            {
                m_HintsDone = true;
                Debug.LogWarning($"[FramePacing] gave up setting performance hints after {MaxAttempts} attempts.");
                return;
            }

            bool cpu = XrPerformanceSettingsFeature.SetPerformanceLevelHint(PerformanceDomain.Cpu, m_Hint);
            bool gpu = XrPerformanceSettingsFeature.SetPerformanceLevelHint(PerformanceDomain.Gpu, m_Hint);
            if (cpu && gpu)
            {
                m_HintsDone = true;
                Debug.Log($"[FramePacing] CPU and GPU performance level hint set to {m_Hint}.");
            }
        }
    }
}
