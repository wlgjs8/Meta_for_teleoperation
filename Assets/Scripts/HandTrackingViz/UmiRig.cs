using System;
using System.Collections.Concurrent;
using UnityEngine;
using UnityEngine.XR.OpenXR.Input;

namespace HandTrackingViz
{
    /// <summary>
    /// Whether this APK is the "Meta with UMI" build. Set by BuildAndroid's
    /// <c>-umi on</c>, which adds the player-only scripting define HTV_UMI; the
    /// hand and controller builds never define it, so none of the UMI behaviour
    /// below runs there. A static readonly rather than a const so the UMI code
    /// paths are compiled (and kept honest) in every build without
    /// unreachable-code warnings.
    /// </summary>
    public static class UmiBuild
    {
#if HTV_UMI
        public static readonly bool Enabled = true;
#else
        public static readonly bool Enabled = false;
#endif
    }

    /// <summary>
    /// Three-level controller tracking shown on the UMI HUD:
    /// Full (position and rotation tracked), RotationOnly (rotation tracked,
    /// position only inferred or missing) and Lost (anything less).
    /// </summary>
    public enum TrackLevel
    {
        Lost = 0,
        RotationOnly = 1,
        Full = 2,
    }

    /// <summary>What the PC recorder last told the headset.</summary>
    public enum RecorderState
    {
        Unknown = 0,   // no recorder message yet, or its sender disconnected
        Idle = 1,      // "recording": false
        Recording = 2, // "recording": true
    }

    // ====================================================================
    // UmiRig
    // --------------------------------------------------------------------
    // Everything the "Meta with UMI" build adds for the hand-held data-
    // collection rig (a person in passthrough holding a gripper with the RIGHT
    // controller clamped to it, a PC recording the pose stream with cameras).
    // PoseFramePublisher owns one only when UmiBuild.Enabled.
    //
    //   1. PC -> headset messages. The headset READS newline-terminated JSON
    //      lines from every connected TCP client (one reader thread per client,
    //      started by PoseFramePublisher; the send path is untouched). One
    //      message type today (SCHEMA.md, "PC -> headset"):
    //
    //        {"type": "recording", "recording": true, "episode": 12, "text": "cup"}
    //
    //      "type" and "recording" are required; "episode" (int >= 0) and
    //      "text" are optional. Other types are ignored, so the protocol can
    //      grow. The state is kept until the next message, or until the client
    //      that sent it disconnects (then it is Unknown again). It is echoed in
    //      every frame as "recorder" so the PC can confirm it arrived.
    //
    //   2. Haptics, on both controllers when recording starts (one 150 ms
    //      pulse) or stops (two 80 ms pulses — also when the recorder drops
    //      while recording); on one controller (one 60 ms pulse) when its
    //      tracking level gets worse, at most once a second per controller.
    //
    //   3. The levels and the recorder state for the HUD (StatusIndicator).
    //
    // Threading: reader threads only Enqueue; everything else runs on the main
    // thread in Update().
    // ====================================================================
    public sealed class UmiRig
    {
        /// <summary>Longest PC -> headset line accepted, in bytes; longer lines are dropped.</summary>
        public const int MaxLineBytes = 1024;

        /// <summary>Characters of "text" shown on the HUD.</summary>
        public const int MaxTextChars = 24;

        const float DegradePulseHoldoff = 1f;   // s between tracking-loss pulses per controller

        [Serializable]
        sealed class RecorderMessage
        {
            public string type;
            public bool recording;
            public int episode;
            public string text;
        }

        // {"type": "camera_view", "show": true, "origin": [3], "axis": [3], "corners": [12], "tip": [3],
        //  "depths": [0.4, 0.8]} — what the PC's head camera records, for CameraViewGuide. Positions in metres in
        // the headset's pose frame, wire axes (x forward, y left, z up); "corners" are the image's top-left,
        // top-right, bottom-right, bottom-left at 1 m along "axis"; "tip" is the gripper's finger tip in the right
        // controller's pose frame. Kept until the client that sent it disconnects.
        [Serializable]
        sealed class CameraViewMessage
        {
            public string type;
            public bool show = true;
            public float[] origin;
            public float[] axis;
            public float[] corners;
            public float[] tip;
            public float[] depths;
            public string source;      // the calibration's id, or "nominal" (no calibration applied on the PC)
            public float[] centre;     // optional: the middle of the picture, 1 m along the axis
            public float[] inner;      // optional: the four corners of the middle columns a training export keeps
        }

        /// <summary>The head camera's recorded region, as the PC last sent it (see CameraViewGuide).</summary>
        public sealed class CameraView
        {
            public int version;
            public bool show;
            public float[] origin, axis, corners, tip, depths;
            /// <summary>Null when the PC did not send them (an older PC): the middle of the picture, and the corners
            /// of the part of the picture that training keeps, both 1 m along the axis.</summary>
            public float[] centre, inner;
            /// <summary>True when the PC drew this from the design values of the mounts, not from a calibration:
            /// the region can be off by several degrees.</summary>
            public bool nominal;
        }

        /// <summary>Null until a PC has sent a valid "camera_view"; null again when that client is gone.</summary>
        public CameraView View { get; private set; }
        int m_ViewClient = -1;
        int m_ViewVersion;

        struct Incoming
        {
            public int clientId;
            public string line;        // null = the client disconnected
        }

        readonly ConcurrentQueue<Incoming> m_Incoming = new ConcurrentQueue<Incoming>();
        bool m_LoggedBadMessage;
        bool m_LoggedUnknownType;

        public RecorderState Recorder { get; private set; } = RecorderState.Unknown;
        public int Episode { get; private set; } = -1;   // -1 = none given
        public string Text { get; private set; } = "";
        public int Received { get; private set; }        // valid recording messages since launch
        int m_SourceClient = -1;

        /// <summary>Raised on the main thread whenever Recorder, Episode or Text changes.</summary>
        public event Action RecorderChanged;

        public TrackLevel LeftLevel { get; private set; } = TrackLevel.Lost;
        public TrackLevel RightLevel { get; private set; } = TrackLevel.Lost;
        readonly TrackLevel[] m_PrevLevel = { TrackLevel.Lost, TrackLevel.Lost };
        bool m_LevelsInitialized;
        readonly float[] m_LastDegradePulse = { -999f, -999f };

        // Pending haptic pulses: fire time, which controllers (bit 0 left, bit 1 right), amplitude, duration.
        struct Pulse { public float at; public int sides; public float amplitude; public float duration; }
        readonly Pulse[] m_Pulses = new Pulse[8];
        int m_PulseCount;

        // -------------------------------------------------------------- input

        /// <summary>Any thread. A complete line (without the '\n') from client <paramref name="clientId"/>.</summary>
        public void EnqueueLine(int clientId, string line)
        {
            m_Incoming.Enqueue(new Incoming { clientId = clientId, line = line });
        }

        /// <summary>Any thread. Client <paramref name="clientId"/> is gone.</summary>
        public void EnqueueDisconnect(int clientId)
        {
            m_Incoming.Enqueue(new Incoming { clientId = clientId, line = null });
        }

        // ------------------------------------------------------------- update

        /// <summary>Main thread, once per frame, after controllers and tracking state were sampled.</summary>
        public void Update(ControllerData left, ControllerData right, TrackingStateSampler tracking)
        {
            float now = Time.unscaledTime;
            while (m_Incoming.TryDequeue(out Incoming item))
            {
                if (item.line == null) OnDisconnect(item.clientId, now);
                else OnLine(item.clientId, item.line, now);
            }

            UpdateLevels(left, right, tracking, now);
            FirePulses(left, right, now);
        }

        void OnLine(int clientId, string line, float now)
        {
            line = line.Trim();
            if (line.Length == 0)
                return;

            // JsonUtility cannot say whether a key was present, and a missing
            // "recording" must not read as false (that would stop a recording).
            // So the line is read twice into objects with opposite defaults:
            // a key is present exactly when both reads agree on its value.
            RecorderMessage a, b;
            try
            {
                a = new RecorderMessage { recording = false, episode = -1 };
                b = new RecorderMessage { recording = true, episode = -2 };
                JsonUtility.FromJsonOverwrite(line, a);
                JsonUtility.FromJsonOverwrite(line, b);
            }
            catch (Exception e)
            {
                LogBadOnce($"not JSON ({e.Message}): {Clip(line)}");
                return;
            }

            if (a.type == "camera_view")
            {
                OnCameraView(clientId, line);
                return;
            }
            if (a.type != "recording")
            {
                if (!m_LoggedUnknownType)
                {
                    m_LoggedUnknownType = true;
                    Debug.Log($"[UmiRig] ignoring PC message of type '{a.type}' (known: \"recording\", \"camera_view\"). (Logged once.)");
                }
                return;
            }
            if (a.recording != b.recording)
            {
                LogBadOnce($"\"recording\" (true/false) is required: {Clip(line)}");
                return;
            }

            int episode = a.episode == b.episode && a.episode >= 0 ? a.episode : -1;
            string text = Sanitize(a.text);

            RecorderState previous = Recorder;
            RecorderState next = a.recording ? RecorderState.Recording : RecorderState.Idle;
            bool changed = next != Recorder || episode != Episode || text != Text;
            Recorder = next;
            Episode = episode;
            Text = text;
            Received++;
            m_SourceClient = clientId;

            if (next == RecorderState.Recording && previous != RecorderState.Recording)
                SchedulePulses(now, 3, 1, 0.8f, 0.15f);                 // start: one long pulse
            else if (next == RecorderState.Idle && previous == RecorderState.Recording)
                SchedulePulses(now, 3, 2, 0.8f, 0.08f);                 // stop: two short pulses

            if (changed)
            {
                Debug.Log($"[UmiRig] recorder -> {Recorder} episode={Episode} text='{Text}' (client {clientId}).");
                RecorderChanged?.Invoke();
            }
        }

        void OnCameraView(int clientId, string line)
        {
            CameraViewMessage m;
            try
            {
                m = JsonUtility.FromJson<CameraViewMessage>(line);
            }
            catch (Exception e)
            {
                LogBadOnce($"camera_view is not JSON ({e.Message}): {Clip(line)}");
                return;
            }
            if (m == null || !Finite(m.origin, 3) || !Finite(m.axis, 3) || !Finite(m.corners, 12) || !Finite(m.tip, 3))
            {
                LogBadOnce($"camera_view needs origin[3], axis[3], corners[12], tip[3] (finite numbers): {Clip(line)}");
                return;
            }
            View = new CameraView
            {
                version = ++m_ViewVersion, show = m.show, origin = m.origin, axis = m.axis, corners = m.corners, tip = m.tip,
                depths = m.depths ?? new float[0], nominal = m.source == "nominal",
                centre = Finite(m.centre, 3) ? m.centre : null, inner = Finite(m.inner, 12) ? m.inner : null
            };
            m_ViewClient = clientId;
            Debug.Log($"[UmiRig] camera view from client {clientId}: show={m.show}, origin=({m.origin[0]:F3}, {m.origin[1]:F3}, {m.origin[2]:F3}), " +
                      $"{View.depths.Length} fixed frame(s), source={m.source ?? "?"}.");
        }

        static bool Finite(float[] a, int length)
        {
            if (a == null || a.Length != length) return false;
            foreach (float v in a)
                if (float.IsNaN(v) || float.IsInfinity(v)) return false;
            return true;
        }

        void OnDisconnect(int clientId, float now)
        {
            if (clientId == m_ViewClient)
            {
                View = null;
                m_ViewClient = -1;
            }
            if (clientId != m_SourceClient || Recorder == RecorderState.Unknown)
                return;
            bool wasRecording = Recorder == RecorderState.Recording;
            Recorder = RecorderState.Unknown;
            Episode = -1;
            Text = "";
            m_SourceClient = -1;
            if (wasRecording)
                SchedulePulses(now, 3, 2, 0.8f, 0.08f);                 // the recorder is gone mid-recording
            Debug.Log($"[UmiRig] recorder client {clientId} disconnected" +
                      (wasRecording ? " while recording." : "."));
            RecorderChanged?.Invoke();
        }

        void LogBadOnce(string message)
        {
            if (m_LoggedBadMessage) return;
            m_LoggedBadMessage = true;
            Debug.LogWarning($"[UmiRig] ignoring a PC message: {message} (Logged once.)");
        }

        static string Clip(string s) => s.Length <= 120 ? s : s.Substring(0, 120) + "...";

        // Short, single-line, printable; TMP rich-text tags are neutralised by
        // the HUD's <noparse>, so only its closing tag has to go.
        static string Sanitize(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new System.Text.StringBuilder(Math.Min(s.Length, MaxTextChars));
            foreach (char c in s)
            {
                if (sb.Length >= MaxTextChars) break;
                if (!char.IsControl(c)) sb.Append(c);
            }
            return sb.ToString().Replace("</noparse>", "");
        }

        // ------------------------------------------------------------ levels

        /// <summary>
        /// Controller level from the runtime's own flags ("tracking"); falls back
        /// to Unity's tracked flag (2 levels only) while those are unknown.
        /// </summary>
        public static TrackLevel Level(SpaceTrackingState s, bool unityTracked)
        {
            if (s.position == PoseTrackingState.Unknown && s.rotation == PoseTrackingState.Unknown)
                return unityTracked ? TrackLevel.Full : TrackLevel.Lost;
            if (s.rotation == PoseTrackingState.Tracked)
                return s.position == PoseTrackingState.Tracked ? TrackLevel.Full : TrackLevel.RotationOnly;
            return TrackLevel.Lost;
        }

        void UpdateLevels(ControllerData left, ControllerData right, TrackingStateSampler tracking, float now)
        {
            LeftLevel = Level(tracking.Left, left.tracked);
            RightLevel = Level(tracking.Right, right.tracked);

            for (int side = 0; side < 2; side++)
            {
                TrackLevel level = side == 0 ? LeftLevel : RightLevel;
                if (m_LevelsInitialized && level < m_PrevLevel[side] &&
                    now - m_LastDegradePulse[side] >= DegradePulseHoldoff)
                {
                    m_LastDegradePulse[side] = now;
                    SchedulePulses(now, 1 << side, 1, 0.5f, 0.06f);
                }
                m_PrevLevel[side] = level;
            }
            m_LevelsInitialized = true;
        }

        // ----------------------------------------------------------- haptics

        void SchedulePulses(float now, int sides, int count, float amplitude, float duration)
        {
            const float gap = 0.12f;
            for (int i = 0; i < count && m_PulseCount < m_Pulses.Length; i++)
            {
                m_Pulses[m_PulseCount++] = new Pulse
                {
                    at = now + i * (duration + gap),
                    sides = sides,
                    amplitude = amplitude,
                    duration = duration
                };
            }
        }

        void FirePulses(ControllerData left, ControllerData right, float now)
        {
            int i = 0;
            while (i < m_PulseCount)
            {
                Pulse p = m_Pulses[i];
                if (p.at > now) { i++; continue; }

                if ((p.sides & 1) != 0) Buzz(left, p);
                if ((p.sides & 2) != 0) Buzz(right, p);

                m_Pulses[i] = m_Pulses[--m_PulseCount];   // order does not matter
            }
        }

        static void Buzz(ControllerData c, Pulse p)
        {
            // A controller that is off simply does not buzz; one that is
            // connected but untracked (out of view) still does.
            if (!c.deviceFound || !c.device.isValid)
                return;
            try
            {
                OpenXRInput.SendHapticImpulse(c.device, p.amplitude, 0f, p.duration);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[UmiRig] haptic impulse failed: {e.Message}");
            }
        }
    }
}
