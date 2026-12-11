using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using AOT;
using UnityEngine;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features;
using UnityEngine.XR.OpenXR.Input;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace HandTrackingViz
{
    /// <summary>
    /// OpenXR feature that asks the runtime itself how well the headset and both
    /// controllers are tracked, every frame.
    ///
    /// WHY THIS EXISTS AS A CUSTOM FEATURE
    /// -----------------------------------
    /// Unity's input layer only hands out <c>isTracked</c> and an
    /// <c>InputTrackingState</c> with one Position and one Rotation bit. OpenXR
    /// reports more: for position and orientation separately, whether the value is
    /// VALID (usable, possibly estimated) and whether it is TRACKED (actively
    /// observed). On Quest the difference matters — a controller that leaves the
    /// cameras' view keeps a valid but inferred position (IMU + model) for a
    /// while, which the existing <c>tracked</c> flag cannot show. Which OpenXR
    /// bits Unity folds into its two bits is not documented and its native
    /// provider is not shipped as source, so this feature does not guess: it
    /// creates its own XrSpaces for the same poses and calls xrLocateSpace with
    /// XrSpaceVelocity chained, which returns the four location flags and the
    /// linear / angular velocity straight from the runtime.
    ///
    ///   Headset     — an XR_REFERENCE_SPACE_TYPE_VIEW space (the centre eye,
    ///                 the same pose the HMD camera follows).
    ///   Controllers — an action space on the SAME XrAction Unity created for
    ///                 the controller's grip pose (the "controller" pose on the
    ///                 wire), found through OpenXRInput.GetActionHandle.
    ///
    /// Every space is located in the current app space at the frame's predicted
    /// display time, i.e. the frame the published poses belong to.
    ///
    /// FRAME TIMING
    /// xrWaitFrame is hooked (same technique as <see cref="BodyTrackingFeature"/>,
    /// independently, so either feature works without the other) to capture
    /// XrFrameState.predictedDisplayTime — needed for xrLocateSpace — and
    /// predictedDisplayPeriod, the period at which the runtime is pacing the app's
    /// frames. The OpenXR spec allows that period to differ from the panel's
    /// refresh cycle, so it is published separately from the refresh rate.
    ///
    /// COST
    /// Three xrLocateSpace calls per frame and no managed allocation on the
    /// per-frame path. Spaces are created lazily (the action set must be
    /// attached first) and retried at most once a second.
    ///
    /// This feature must be ENABLED in Project Settings ▸ XR Plug-in Management ▸
    /// OpenXR ▸ Android. The project's Full Setup step enables it. When it is off,
    /// every device's state is published as "unknown" and nothing else changes.
    /// </summary>
#if UNITY_EDITOR
    [UnityEditor.XR.OpenXR.Features.OpenXRFeature(
        UiName = "Tracking State (publisher)",
        BuildTargetGroups = new[] { BuildTargetGroup.Android, BuildTargetGroup.Standalone },
        Company = "dongridong",
        Desc = "Locates the headset and controller grip poses itself every frame so PoseFramePublisher can " +
               "stream the runtime's own valid/tracked flags, velocities and frame pacing.",
        OpenxrExtensionStrings = "",
        Version = "1",
        Category = UnityEditor.XR.OpenXR.Features.FeatureCategory.Feature,
        FeatureId = featureId)]
#endif
    public sealed class TrackingStateFeature : OpenXRFeature
    {
        public const string featureId = "com.dongridong.openxr.feature.tracking_state";

        // ------------------------------------------------------------------
        // OpenXR constants (values verified against openxr_reflection_full.h
        // bundled with com.unity.xr.openxr 1.15.1)
        // ------------------------------------------------------------------
        const int XR_SUCCESS = 0;
        const int XR_ERROR_PATH_UNSUPPORTED = -22;

        const int XR_TYPE_REFERENCE_SPACE_CREATE_INFO = 37;
        const int XR_TYPE_ACTION_SPACE_CREATE_INFO = 38;
        const int XR_TYPE_SPACE_LOCATION = 42;
        const int XR_TYPE_SPACE_VELOCITY = 43;

        const int XR_REFERENCE_SPACE_TYPE_VIEW = 1;

        const ulong XR_SPACE_LOCATION_ORIENTATION_VALID_BIT = 0x00000001;
        const ulong XR_SPACE_LOCATION_POSITION_VALID_BIT = 0x00000002;
        const ulong XR_SPACE_LOCATION_ORIENTATION_TRACKED_BIT = 0x00000004;
        const ulong XR_SPACE_LOCATION_POSITION_TRACKED_BIT = 0x00000008;

        const ulong XR_SPACE_VELOCITY_LINEAR_VALID_BIT = 0x00000001;
        const ulong XR_SPACE_VELOCITY_ANGULAR_VALID_BIT = 0x00000002;

        // XrFrameState: XrStructureType type (4) + 4 padding + void* next (8)
        // = 16 for predictedDisplayTime, + XrTime (8) = 24 for predictedDisplayPeriod.
        const int FrameStatePredictedDisplayTimeOffset = 16;
        const int FrameStatePredictedDisplayPeriodOffset = 24;

        /// <summary>Left = 0, right = 1, as everywhere else in this project.</summary>
        static readonly string[] UserPaths = { "/user/hand/left", "/user/hand/right" };
        static readonly string[] SideNames = { "left", "right" };

        // Names tried, in order, to find the XrAction behind a controller's grip
        // pose through OpenXRInput.GetActionHandle(device, name). "Device" is the
        // usage the interaction profiles give their grip-pose action (e.g.
        // OculusTouchControllerProfile "devicePose"); the others cover a lookup
        // keyed by feature or action name instead. Never "Grip": that is the
        // squeeze AXIS, not the pose.
        static readonly string[] GripPoseUsageNames = { "Device", "DevicePosition", "devicePose" };

        // ------------------------------------------------------------------
        // Native structs (C layout; offsets are read back with Marshal.OffsetOf)
        // ------------------------------------------------------------------
        [StructLayout(LayoutKind.Sequential)]
        struct XrPosef
        {
            public float qx, qy, qz, qw;   // orientation first, then position (OpenXR order)
            public float px, py, pz;

            public static XrPosef Identity => new XrPosef { qw = 1f };
        }

        [StructLayout(LayoutKind.Sequential)]
        struct XrReferenceSpaceCreateInfo
        {
            public int type;
            public IntPtr next;
            public int referenceSpaceType;      // XrReferenceSpaceType
            public XrPosef poseInReferenceSpace;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct XrActionSpaceCreateInfo
        {
            public int type;
            public IntPtr next;
            public ulong action;                // XrAction
            public ulong subactionPath;         // XrPath (0 = XR_NULL_PATH)
            public XrPosef poseInActionSpace;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct XrSpaceLocation
        {
            public int type;
            public IntPtr next;
            public ulong locationFlags;         // XrSpaceLocationFlags
            public XrPosef pose;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct XrSpaceVelocity
        {
            public int type;
            public IntPtr next;
            public ulong velocityFlags;         // XrSpaceVelocityFlags
            public float lx, ly, lz;            // linearVelocity  (m/s)
            public float ax, ay, az;            // angularVelocity (rad/s)
        }

        // ------------------------------------------------------------------
        // Entry points
        // ------------------------------------------------------------------
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate int GetInstanceProcAddrDelegate(ulong instance, IntPtr name, out IntPtr function);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate int WaitFrameDelegate(ulong session, IntPtr frameWaitInfo, IntPtr frameState);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate int CreateReferenceSpaceDelegate(ulong session, ref XrReferenceSpaceCreateInfo createInfo, out ulong space);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate int CreateActionSpaceDelegate(ulong session, ref XrActionSpaceCreateInfo createInfo, out ulong space);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate int DestroySpaceDelegate(ulong space);

        // location points at an XrSpaceLocation in unmanaged memory whose next
        // points at an XrSpaceVelocity, so it is passed as a raw pointer.
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate int LocateSpaceDelegate(ulong space, ulong baseSpace, long time, IntPtr location);

        // ------------------------------------------------------------------
        // Hook state — static for the same reason as in BodyTrackingFeature: the
        // interceptor is a reverse P/Invoke under IL2CPP and its delegates must
        // outlive every function pointer handed to the runtime.
        // ------------------------------------------------------------------
        static GetInstanceProcAddrDelegate s_OriginalGetProcAddr;
        static GetInstanceProcAddrDelegate s_InterceptorKeepAlive;
        static WaitFrameDelegate s_OriginalWaitFrame;
        static WaitFrameDelegate s_WaitFrameHookKeepAlive;
        static IntPtr s_WaitFrameHookPtr;
        static long s_PredictedDisplayTime;
        static long s_PredictedDisplayPeriod;

        // Resolved once per instance.
        CreateReferenceSpaceDelegate m_CreateReferenceSpace;
        CreateActionSpaceDelegate m_CreateActionSpace;
        DestroySpaceDelegate m_DestroySpace;
        LocateSpaceDelegate m_LocateSpace;

        ulong m_Instance;
        ulong m_Session;

        // One XrSpaceLocation + one XrSpaceVelocity, reused for every locate.
        IntPtr m_LocationBuffer;
        IntPtr m_VelocityBuffer;
        int m_OffsetNext;
        int m_OffsetLocationFlags;
        int m_OffsetVelocityFlags;
        int m_OffsetLinearVelocity;
        readonly float[] m_VelocityScratch = new float[6];

        ulong m_ViewSpace;
        float m_NextViewSpaceAttempt;
        bool m_LoggedViewSpaceFailure;
        bool m_LoggedLocateFailure;

        sealed class Side
        {
            public ulong action;
            public ulong space;
            public bool withSubactionPath;
            public float nextAttempt;
            public bool loggedFailure;
            public bool loggedSharedAction;
        }
        readonly Side[] m_Sides = { new Side(), new Side() };
        readonly List<UnityEngine.XR.InputFeatureUsage> m_UsageScratch = new List<UnityEngine.XR.InputFeatureUsage>();

        /// <summary>
        /// The enabled instance of this feature, or null when it is turned off in
        /// the OpenXR settings (or OpenXR is not running at all).
        /// </summary>
        public static TrackingStateFeature GetEnabledInstance()
        {
            OpenXRSettings settings = OpenXRSettings.Instance;
            if (settings == null)
                return null;
            var feature = settings.GetFeature<TrackingStateFeature>();
            return feature != null && feature.enabled ? feature : null;
        }

        /// <summary>
        /// XrFrameState.predictedDisplayPeriod of the current frame in nanoseconds,
        /// or 0 before the first xrWaitFrame (or when the feature is off).
        /// </summary>
        public static long PredictedDisplayPeriodNs => Interlocked.Read(ref s_PredictedDisplayPeriod);

        // ------------------------------------------------------------------
        // Lifecycle
        // ------------------------------------------------------------------

        protected override IntPtr HookGetInstanceProcAddr(IntPtr func)
        {
            if (func == IntPtr.Zero)
                return func;

            s_OriginalGetProcAddr = Marshal.GetDelegateForFunctionPointer<GetInstanceProcAddrDelegate>(func);

            if (s_WaitFrameHookPtr == IntPtr.Zero)
            {
                s_WaitFrameHookKeepAlive = WaitFrameHook;
                s_WaitFrameHookPtr = Marshal.GetFunctionPointerForDelegate(s_WaitFrameHookKeepAlive);
            }

            s_InterceptorKeepAlive = InterceptGetInstanceProcAddr;
            return Marshal.GetFunctionPointerForDelegate(s_InterceptorKeepAlive);
        }

        [MonoPInvokeCallback(typeof(GetInstanceProcAddrDelegate))]
        static int InterceptGetInstanceProcAddr(ulong instance, IntPtr name, out IntPtr function)
        {
            function = IntPtr.Zero;

            GetInstanceProcAddrDelegate original = s_OriginalGetProcAddr;
            if (original == null)
                return -1;   // XR_ERROR_VALIDATION_FAILURE

            int result = original(instance, name, out function);
            if (result != XR_SUCCESS || function == IntPtr.Zero)
                return result;

            // Only during instance setup, never per frame.
            if (Marshal.PtrToStringAnsi(name) == "xrWaitFrame")
            {
                s_OriginalWaitFrame = Marshal.GetDelegateForFunctionPointer<WaitFrameDelegate>(function);
                function = s_WaitFrameHookPtr;
            }

            return result;
        }

        [MonoPInvokeCallback(typeof(WaitFrameDelegate))]
        static int WaitFrameHook(ulong session, IntPtr frameWaitInfo, IntPtr frameState)
        {
            WaitFrameDelegate original = s_OriginalWaitFrame;
            if (original == null)
                return -1;

            int result = original(session, frameWaitInfo, frameState);
            if (result == XR_SUCCESS && frameState != IntPtr.Zero)
            {
                Interlocked.Exchange(ref s_PredictedDisplayTime,
                                     Marshal.ReadInt64(frameState, FrameStatePredictedDisplayTimeOffset));
                Interlocked.Exchange(ref s_PredictedDisplayPeriod,
                                     Marshal.ReadInt64(frameState, FrameStatePredictedDisplayPeriodOffset));
            }
            return result;
        }

        protected override bool OnInstanceCreate(ulong xrInstance)
        {
            m_Instance = xrInstance;

            if (!TryResolve("xrCreateReferenceSpace", out m_CreateReferenceSpace) ||
                !TryResolve("xrCreateActionSpace", out m_CreateActionSpace) ||
                !TryResolve("xrDestroySpace", out m_DestroySpace) ||
                !TryResolve("xrLocateSpace", out m_LocateSpace))
            {
                Debug.LogError("[TrackingStateFeature] failed to resolve the core space entry points; " +
                               "tracking state will be published as \"unknown\".");
                return false;
            }

            m_OffsetNext = Marshal.OffsetOf<XrSpaceLocation>(nameof(XrSpaceLocation.next)).ToInt32();
            m_OffsetLocationFlags = Marshal.OffsetOf<XrSpaceLocation>(nameof(XrSpaceLocation.locationFlags)).ToInt32();
            m_OffsetVelocityFlags = Marshal.OffsetOf<XrSpaceVelocity>(nameof(XrSpaceVelocity.velocityFlags)).ToInt32();
            m_OffsetLinearVelocity = Marshal.OffsetOf<XrSpaceVelocity>(nameof(XrSpaceVelocity.lx)).ToInt32();

            FreeBuffers();   // an OpenXR restart without destroy must not leak them
            m_LocationBuffer = Marshal.AllocHGlobal(Marshal.SizeOf<XrSpaceLocation>());
            m_VelocityBuffer = Marshal.AllocHGlobal(Marshal.SizeOf<XrSpaceVelocity>());

            Debug.Log("[TrackingStateFeature] ready: headset and controller grip poses will be located " +
                      "every frame for their valid/tracked flags and velocities.");
            return true;
        }

        protected override void OnSessionCreate(ulong xrSession)
        {
            m_Session = xrSession;
            CountsSessionRestarts = true;
            m_NextViewSpaceAttempt = 0f;
            foreach (Side s in m_Sides)
                s.nextAttempt = 0f;
        }

        protected override void OnSessionDestroy(ulong xrSession)
        {
            DestroySpaces();
            m_Session = 0;
        }

        // ------------------------------------------------------------------
        // Session restarts
        // ------------------------------------------------------------------
        const int XR_SESSION_STATE_FOCUSED = 5;
        const int XR_SESSION_STATE_STOPPING = 6;

        /// <summary>True once an enabled instance exists, i.e. <see cref="SessionRestarts"/> is being counted.</summary>
        public static bool CountsSessionRestarts { get; private set; }

        /// <summary>How many times the OpenXR session came back to FOCUSED after it had been stopped
        /// (the headset slept and woke, a system window paused the activity, ...). The runtime ends
        /// and begins the same session then, and what was submitted with the old run of it is not
        /// carried over: PassthroughSetup watches this number to start passthrough again.
        /// Main thread only.</summary>
        public static int SessionRestarts { get; private set; }

        bool m_SessionStopped;

        protected override void OnSessionStateChange(int oldState, int newState)
        {
            if (newState == XR_SESSION_STATE_STOPPING)
            {
                m_SessionStopped = true;
            }
            else if (newState == XR_SESSION_STATE_FOCUSED && m_SessionStopped)
            {
                m_SessionStopped = false;
                SessionRestarts++;
            }
        }

        protected override void OnInstanceDestroy(ulong xrInstance)
        {
            DestroySpaces();
            FreeBuffers();
            Interlocked.Exchange(ref s_PredictedDisplayTime, 0);
            Interlocked.Exchange(ref s_PredictedDisplayPeriod, 0);

            m_Instance = 0;
            m_Session = 0;
            m_CreateReferenceSpace = null;
            m_CreateActionSpace = null;
            m_DestroySpace = null;
            m_LocateSpace = null;
        }

        bool TryResolve<T>(string name, out T fn) where T : Delegate
        {
            fn = null;
            GetInstanceProcAddrDelegate getProc = s_OriginalGetProcAddr;
            if (getProc == null || m_Instance == 0)
                return false;

            IntPtr namePtr = Marshal.StringToHGlobalAnsi(name);
            try
            {
                if (getProc(m_Instance, namePtr, out IntPtr function) != XR_SUCCESS || function == IntPtr.Zero)
                    return false;
                fn = Marshal.GetDelegateForFunctionPointer<T>(function);
                return true;
            }
            finally
            {
                Marshal.FreeHGlobal(namePtr);
            }
        }

        void DestroySpaces()
        {
            DestroySpace(ref m_ViewSpace);
            foreach (Side s in m_Sides)
            {
                DestroySpace(ref s.space);
                s.action = 0;
                s.withSubactionPath = false;
            }
        }

        void DestroySpace(ref ulong space)
        {
            if (space != 0 && m_DestroySpace != null)
            {
                try { m_DestroySpace(space); } catch { /* session already gone */ }
            }
            space = 0;
        }

        void FreeBuffers()
        {
            if (m_LocationBuffer != IntPtr.Zero) { Marshal.FreeHGlobal(m_LocationBuffer); m_LocationBuffer = IntPtr.Zero; }
            if (m_VelocityBuffer != IntPtr.Zero) { Marshal.FreeHGlobal(m_VelocityBuffer); m_VelocityBuffer = IntPtr.Zero; }
        }

        // ------------------------------------------------------------------
        // Per-frame queries (main thread)
        // ------------------------------------------------------------------

        /// <summary>
        /// The runtime's report on the headset (VIEW space) for this frame. Unity
        /// tracking-space convention; <see cref="PoseTrackingState.Unknown"/> when
        /// the runtime could not be asked.
        /// </summary>
        public SpaceTrackingState LocateHead()
        {
            if (!TryGetLocateContext(out ulong baseSpace, out long time))
                return SpaceTrackingState.Unknown;
            if (m_ViewSpace == 0 && !TryCreateViewSpace())
                return SpaceTrackingState.Unknown;
            return Locate(m_ViewSpace, baseSpace, time);
        }

        /// <summary>
        /// The runtime's report on one controller's grip pose (side 0 = left,
        /// 1 = right) for this frame. <paramref name="device"/> is the controller
        /// ControllerSampler picked this frame (only needed until the grip space
        /// exists). With no space yet and no controller present, the controller
        /// is reported as not located ("none"), which is what it is.
        /// </summary>
        public SpaceTrackingState LocateController(int side, UnityEngine.XR.InputDevice device, bool deviceFound)
        {
            if (side < 0 || side > 1)
                return SpaceTrackingState.Unknown;
            if (!TryGetLocateContext(out ulong baseSpace, out long time))
                return SpaceTrackingState.Unknown;

            Side s = m_Sides[side];
            if (s.space == 0)
            {
                if (!deviceFound)
                    return SpaceTrackingState.NotLocated;
                if (!TryCreateGripSpace(side, device))
                    return SpaceTrackingState.Unknown;
            }

            // Guard against one action space standing for both hands: if Unity
            // created a single grip action WITHOUT subaction paths, a space made
            // from it with XR_NULL_PATH follows whichever hand the runtime picks.
            Side other = m_Sides[1 - side];
            if (!s.withSubactionPath && other.space != 0 && !other.withSubactionPath && other.action == s.action)
            {
                if (!s.loggedSharedAction)
                {
                    s.loggedSharedAction = true;
                    Debug.LogWarning("[TrackingStateFeature] both controllers resolved to the same grip action " +
                                     "without subaction paths; their states cannot be told apart and are " +
                                     "published as \"unknown\". (Logged once.)");
                }
                return SpaceTrackingState.Unknown;
            }

            return Locate(s.space, baseSpace, time);
        }

        bool TryGetLocateContext(out ulong baseSpace, out long time)
        {
            baseSpace = 0;
            time = 0;
            if (m_Session == 0 || m_LocateSpace == null || m_LocationBuffer == IntPtr.Zero)
                return false;
            time = Interlocked.Read(ref s_PredictedDisplayTime);
            if (time <= 0)
                return false;
            baseSpace = GetCurrentAppSpace();
            return baseSpace != 0;
        }

        bool TryCreateViewSpace()
        {
            if (m_CreateReferenceSpace == null || Time.unscaledTime < m_NextViewSpaceAttempt)
                return false;
            m_NextViewSpaceAttempt = Time.unscaledTime + 1f;

            var info = new XrReferenceSpaceCreateInfo
            {
                type = XR_TYPE_REFERENCE_SPACE_CREATE_INFO,
                next = IntPtr.Zero,
                referenceSpaceType = XR_REFERENCE_SPACE_TYPE_VIEW,
                poseInReferenceSpace = XrPosef.Identity
            };
            int result = m_CreateReferenceSpace(m_Session, ref info, out ulong space);
            if (result != XR_SUCCESS || space == 0)
            {
                if (!m_LoggedViewSpaceFailure)
                {
                    m_LoggedViewSpaceFailure = true;
                    Debug.LogWarning($"[TrackingStateFeature] xrCreateReferenceSpace(VIEW) returned {result}; " +
                                     "retrying once a second. (Logged once.)");
                }
                return false;
            }
            m_ViewSpace = space;
            return true;
        }

        bool TryCreateGripSpace(int side, UnityEngine.XR.InputDevice device)
        {
            Side s = m_Sides[side];
            if (m_CreateActionSpace == null || Time.unscaledTime < s.nextAttempt)
                return false;
            s.nextAttempt = Time.unscaledTime + 1f;

            ulong action = 0;
            string usedName = null;
            foreach (string name in GripPoseUsageNames)
            {
                action = OpenXRInput.GetActionHandle(device, name);
                if (action != 0) { usedName = name; break; }
            }
            if (action == 0)
            {
                LogSideFailureOnce(s, side, $"no grip-pose action found for '{device.name}' under the names " +
                                            $"{string.Join(", ", GripPoseUsageNames)}. Device features: {FeatureNames(device)}");
                return false;
            }

            // First try the hand's subaction path (one action shared by both
            // hands); if the action was created without subaction paths (one
            // action per device), the runtime answers PATH_UNSUPPORTED and the
            // action is bound on its own with XR_NULL_PATH.
            ulong path = StringToPath(UserPaths[side]);
            var info = new XrActionSpaceCreateInfo
            {
                type = XR_TYPE_ACTION_SPACE_CREATE_INFO,
                next = IntPtr.Zero,
                action = action,
                subactionPath = path,
                poseInActionSpace = XrPosef.Identity
            };
            ulong space = 0;
            bool withPath = path != 0;
            int result = withPath ? m_CreateActionSpace(m_Session, ref info, out space) : XR_ERROR_PATH_UNSUPPORTED;
            if (result == XR_ERROR_PATH_UNSUPPORTED)
            {
                withPath = false;
                info.subactionPath = 0;
                result = m_CreateActionSpace(m_Session, ref info, out space);
            }

            if (result != XR_SUCCESS || space == 0)
            {
                LogSideFailureOnce(s, side, $"xrCreateActionSpace returned {result} for the grip action found " +
                                            $"under '{usedName}'");
                return false;
            }

            s.action = action;
            s.space = space;
            s.withSubactionPath = withPath;
            Debug.Log($"[TrackingStateFeature] {SideNames[side]} controller: grip space created from the action " +
                      $"found under '{usedName}' (subaction path: {(withPath ? UserPaths[side] : "none")}). " +
                      $"Device '{device.name}' features: {FeatureNames(device)}");
            return true;
        }

        void LogSideFailureOnce(Side s, int side, string message)
        {
            if (s.loggedFailure)
                return;
            s.loggedFailure = true;
            Debug.LogWarning($"[TrackingStateFeature] {SideNames[side]} controller: {message}. Its state is " +
                             "published as \"unknown\"; retrying once a second. (Logged once.)");
        }

        string FeatureNames(UnityEngine.XR.InputDevice device)
        {
            m_UsageScratch.Clear();
            if (!device.TryGetFeatureUsages(m_UsageScratch))
                return "(none)";
            var names = new System.Text.StringBuilder();
            foreach (var u in m_UsageScratch)
                names.Append(u.name).Append(' ');
            return names.ToString();
        }

        SpaceTrackingState Locate(ulong space, ulong baseSpace, long time)
        {
            IntPtr loc = m_LocationBuffer;
            IntPtr vel = m_VelocityBuffer;

            Marshal.WriteInt32(loc, 0, XR_TYPE_SPACE_LOCATION);
            Marshal.WriteIntPtr(loc, m_OffsetNext, vel);
            Marshal.WriteInt64(loc, m_OffsetLocationFlags, 0);
            Marshal.WriteInt32(vel, 0, XR_TYPE_SPACE_VELOCITY);
            Marshal.WriteIntPtr(vel, m_OffsetNext, IntPtr.Zero);
            Marshal.WriteInt64(vel, m_OffsetVelocityFlags, 0);

            int result = m_LocateSpace(space, baseSpace, time, loc);
            if (result != XR_SUCCESS)
            {
                if (!m_LoggedLocateFailure)
                {
                    m_LoggedLocateFailure = true;
                    Debug.LogWarning($"[TrackingStateFeature] xrLocateSpace returned {result}; that device is " +
                                     "published as \"unknown\" for the frame. (Logged once.)");
                }
                return SpaceTrackingState.Unknown;
            }

            ulong flags = (ulong)Marshal.ReadInt64(loc, m_OffsetLocationFlags);
            ulong velocityFlags = (ulong)Marshal.ReadInt64(vel, m_OffsetVelocityFlags);

            var state = new SpaceTrackingState
            {
                position = Classify(flags, XR_SPACE_LOCATION_POSITION_VALID_BIT, XR_SPACE_LOCATION_POSITION_TRACKED_BIT),
                rotation = Classify(flags, XR_SPACE_LOCATION_ORIENTATION_VALID_BIT, XR_SPACE_LOCATION_ORIENTATION_TRACKED_BIT),
            };

            if ((velocityFlags & (XR_SPACE_VELOCITY_LINEAR_VALID_BIT | XR_SPACE_VELOCITY_ANGULAR_VALID_BIT)) != 0)
            {
                // linearVelocity and angularVelocity are 6 consecutive floats.
                Marshal.Copy(vel + m_OffsetLinearVelocity, m_VelocityScratch, 0, 6);
                float[] f = m_VelocityScratch;

                // OpenXR (right-handed, -Z forward) -> Unity (left-handed, +Z
                // forward), the same basis change BodyTrackingFeature applies:
                //   linear  (a polar vector, like a position)   (x, y, z) -> (x, y, -z)
                //   angular (an axial vector, like a quaternion's
                //            vector part)                        (x, y, z) -> (-x, -y, z)
                if ((velocityFlags & XR_SPACE_VELOCITY_LINEAR_VALID_BIT) != 0)
                {
                    state.hasLinearVelocity = true;
                    state.linearVelocity = new Vector3(f[0], f[1], -f[2]);
                }
                if ((velocityFlags & XR_SPACE_VELOCITY_ANGULAR_VALID_BIT) != 0)
                {
                    state.hasAngularVelocity = true;
                    state.angularVelocity = new Vector3(-f[3], -f[4], f[5]);
                }
            }

            return state;
        }

        static PoseTrackingState Classify(ulong flags, ulong validBit, ulong trackedBit)
        {
            if ((flags & validBit) == 0)
                return PoseTrackingState.None;
            return (flags & trackedBit) != 0 ? PoseTrackingState.Tracked : PoseTrackingState.Inferred;
        }
    }
}
