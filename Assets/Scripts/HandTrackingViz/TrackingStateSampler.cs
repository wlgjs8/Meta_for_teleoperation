using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;

namespace HandTrackingViz
{
    // ====================================================================
    // TrackingStateSampler
    // --------------------------------------------------------------------
    // Per-frame "how well is each device tracked, and at what rate is the app
    // being paced" — the "tracking" and "system.refresh_hz / frame_hz" parts of
    // the wire format (SCHEMA.md). Plain C#; PoseFramePublisher owns one and
    // calls Sample() once per frame after the controllers were sampled.
    //
    //   tracking  — TrackingStateFeature's own xrLocateSpace report for the
    //               headset and both controller grip poses: position and
    //               rotation each tracked / inferred / none / unknown, plus
    //               linear and angular velocity when the runtime marks them
    //               valid. Velocities leave here in Unity WORLD space (through
    //               the XR Origin, like every pose in this project);
    //               PoseFramePublisher converts them to robot_world.
    //   refresh   — the display refresh rate the XR display subsystem reports.
    //   frame     — 1 / XrFrameState.predictedDisplayPeriod of this frame, i.e.
    //               the rate the runtime is pacing the app at (may differ from
    //               the panel refresh, per the OpenXR spec).
    //
    // Nothing here is fatal: a disabled feature or a runtime that will not
    // answer yields "unknown" / an omitted rate, never an exception.
    // ====================================================================
    public sealed class TrackingStateSampler
    {
        TrackingStateFeature m_Feature;
        bool m_LoggedFeatureDisabled;

        XRDisplaySubsystem m_Display;
        readonly List<XRDisplaySubsystem> m_Displays = new List<XRDisplaySubsystem>();

        public SpaceTrackingState Hmd { get; private set; }
        public SpaceTrackingState Left { get; private set; }
        public SpaceTrackingState Right { get; private set; }

        /// <summary>Display refresh rate (Hz) from the XR display subsystem; 0 = unknown.</summary>
        public float RefreshHz { get; private set; }

        /// <summary>1 / predictedDisplayPeriod of this frame (Hz); 0 = unknown.</summary>
        public float FrameHz { get; private set; }

        public void Clear()
        {
            Hmd = Left = Right = SpaceTrackingState.Unknown;
            RefreshHz = 0f;
            FrameHz = 0f;
        }

        /// <param name="trackingOrigin">XR Origin; null = tracking space is world space.</param>
        /// <param name="controllersSampled">False when controller sampling is off or failed:
        /// the controllers are then reported "unknown" rather than located.</param>
        public void Sample(Transform trackingOrigin, ControllerData left, ControllerData right, bool controllersSampled)
        {
            Clear();
            RefreshHz = SampleRefreshRate();

            if (!EnsureFeature())
                return;

            long periodNs = TrackingStateFeature.PredictedDisplayPeriodNs;
            if (periodNs > 0)
                FrameHz = (float)(1e9 / periodNs);

            Hmd = ToWorld(m_Feature.LocateHead(), trackingOrigin);
            if (controllersSampled)
            {
                Left = ToWorld(m_Feature.LocateController(0, left.device, left.deviceFound), trackingOrigin);
                Right = ToWorld(m_Feature.LocateController(1, right.device, right.deviceFound), trackingOrigin);
            }
        }

        // Velocities are vectors, not points: only the origin's rotation (and
        // scale, for the linear one) applies — its translation does not.
        static SpaceTrackingState ToWorld(SpaceTrackingState s, Transform origin)
        {
            if (origin == null)
                return s;
            if (s.hasLinearVelocity)
                s.linearVelocity = origin.TransformVector(s.linearVelocity);
            if (s.hasAngularVelocity)
                s.angularVelocity = origin.rotation * s.angularVelocity;
            return s;
        }

        float SampleRefreshRate()
        {
            if (m_Display == null || !m_Display.running)
            {
                m_Display = null;
                SubsystemManager.GetSubsystems(m_Displays);
                foreach (var d in m_Displays)
                    if (d.running) { m_Display = d; break; }
                if (m_Display == null)
                    return 0f;
            }
            return m_Display.TryGetDisplayRefreshRate(out float hz) && hz > 0f ? hz : 0f;
        }

        bool EnsureFeature()
        {
            if (m_Feature != null)
                return true;

            m_Feature = TrackingStateFeature.GetEnabledInstance();
            if (m_Feature == null)
            {
                if (!m_LoggedFeatureDisabled)
                {
                    m_LoggedFeatureDisabled = true;
                    Debug.LogWarning("[TrackingStateSampler] the tracking-state OpenXR feature is not enabled — " +
                                     "publishing every device's tracking as \"unknown\" and no frame_hz. Enable " +
                                     "\"Tracking State (publisher)\" under Project Settings ▸ XR Plug-in Management ▸ " +
                                     "OpenXR ▸ Android, or run Tools ▸ Hand Tracking Viz ▸ 3. Full Setup. (Logged once.)");
                }
                return false;
            }
            return true;
        }
    }
}
