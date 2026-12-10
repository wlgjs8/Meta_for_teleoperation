using TMPro;
using UnityEngine;

namespace HandTrackingViz
{
    // ====================================================================
    // StatusIndicator
    // --------------------------------------------------------------------
    // Head-locked HUD of four small dots pinned to the top-centre of the
    // operator's view, just below the control panel's gear button. Fixed
    // order, left to right:
    //
    //   1. HMD      — head pose is live this frame
    //   2. LEFT     — left hand OR left controller tracked
    //   3. RIGHT    — right hand OR right controller tracked
    //   4. RECEIVER — at least one TCP subscriber is connected (set apart by
    //                 an extra gap, marking it as the network dot)
    //
    // GREEN = OK, RED = missing. PoseFramePublisher owns one and feeds it the
    // same values it serializes, so a green dot means the receiver is actually
    // getting that source as tracked — not merely that the headset thinks so.
    //
    // In the "Meta with UMI" build (UmiRig) the row explains itself:
    //   - LEFT / RIGHT show the CONTROLLER only, on three levels (SetLevels):
    //     GREEN position and rotation tracked, YELLOW rotation tracked but
    //     position only inferred, RED not tracked. The rig records the
    //     controller pose, so a tracked hand must not turn the dot green.
    //   - a fifth mark, a small square after RECEIVER (SetRecorder): RED while
    //     the PC recorder says it is recording, GREY when it says it is idle,
    //     hidden while no recorder has said anything.
    //   - every mark has its name next to it on a dark plate:
    //         o HMD   o LEFT   o RIGHT    o PC    [] REC
    //     (the recorder's name reads REC while recording, IDLE while idle).
    //   - the line below says in words what a mark that is not green means
    //     ("RIGHT position inferred", "PC not connected", ...) or "all OK",
    //     then "REC", the episode number and the recorder's text while
    //     recording. It replaces the operator-mode line, which this build
    //     has no use for.
    //
    // The dots are tiny spheres parented to the HMD camera (head-locked), so
    // they need no billboarding and stay in the corner of the view.
    //
    // Directly below the dots is the operator-mode line, always visible
    // (hands / controller builds):
    //
    //   state: Normal          (OperatorMode.Normal)
    //   state: BOX handling    (OperatorMode.Box)
    //
    // followed by a short voice-pipeline note when there is one ("listening..."
    // after the wake phrase, or why voice commands are off).
    // ====================================================================
    public sealed class StatusIndicator : MonoBehaviour
    {
        private const int DotCount = 4;

        /// <summary>m in front of the camera. Shared with ControlPanel, whose
        /// gear and panel are laid out around this row on the same plane, so
        /// the whole cluster sits at one depth and the gear is in poke reach.</summary>
        public const float Distance = 0.40f;

        /// <summary>Centre of the dot row in the camera's local x/y (m):
        /// horizontally centred, ~10 deg above the line of sight.</summary>
        public static readonly Vector2 RowCenter = new Vector2(0f, 0.072f);

        /// <summary>How far (m) below the dot row the state line is centred.
        /// ControlPanel leaves room for it between the dots and its panel.</summary>
        public const float StateLineDrop = 0.012f;

        // Same angular size as the original 0.5 m layout (scaled by 0.8).
        private const float DotDiameter = 0.004f;
        private const float Spacing = 0.0096f;       // dot centre-to-centre
        private const float GroupGap = 0.0048f;      // extra gap before RECEIVER

        private static readonly Color Green = new Color(0.1f, 0.9f, 0.2f);
        private static readonly Color Red = new Color(0.95f, 0.15f, 0.1f);
        private static readonly Color Yellow = new Color(1f, 0.78f, 0.1f);
        private static readonly Color RecordingColor = new Color(0.95f, 0.15f, 0.1f);
        private static readonly Color IdleColor = new Color(0.55f, 0.57f, 0.6f);

        private static readonly string[] DotNames =
            { "Dot_HMD", "Dot_Left", "Dot_Right", "Dot_Receiver" };

        private readonly Renderer[] dots = new Renderer[DotCount];
        private readonly int[] states = new int[DotCount];   // 0 red, 1 yellow, 2 green; -1 = not set yet
        private Material greenMat;
        private Material redMat;
        private Material yellowMat;

        // UMI build only: recorder mark (a cube, so it never reads as a dot) and
        // the recorder part of the state line.
        private bool withRecorderMark;
        private Renderer recorderMark;
        private Material recordingMat;
        private Material idleMat;
        private RecorderState recorderState = RecorderState.Unknown;
        private int recorderEpisode = -1;
        private string recorderText = "";
        private string recorderNote = "";

        // UMI build only: the names next to the marks. Layout in units of
        // 0.1 mm on a canvas 1 mm behind the dots, so the dots draw over it.
        private static readonly string[] MarkNames = { "HMD", "LEFT", "RIGHT", "PC" };
        private const float NameFont = 46f, NameRowHeight = 100f;
        private const float MarkToName = 16f, ItemGap = 70f, NameGroupGap = 60f, NamePlatePad = 45f;
        private const float NamePlaneOffset = 0.001f;
        private static readonly Color NameColor = new Color(0.86f, 0.88f, 0.92f);
        private TextMeshProUGUI recorderName;

        // State line: a small world-space canvas on the same plane as the dots.
        private const float MetersPerUnit = 0.0001f;    // 1 layout unit = 0.1 mm, as ControlPanel
        private const float LineHeight = 120f, LineFont = 70f, PlatePad = 50f;
        private static readonly Color PlateColor = new Color(0.07f, 0.08f, 0.10f, 0.70f);
        private static readonly Color NormalColor = Color.white;
        private static readonly Color BoxColor = new Color(1f, 0.72f, 0.18f);
        private TextMeshProUGUI stateLabel;
        private RectTransform statePlate;

        // Creates the HUD as a head-locked child of the HMD camera.
        // withRecorderMark adds the UMI build's recorder mark to the row.
        public static StatusIndicator Attach(Transform hmdCamera, bool withRecorderMark = false)
        {
            var go = new GameObject("StatusHUD");
            go.SetActive(false);   // so Awake sees withRecorderMark
            go.transform.SetParent(hmdCamera, false);
            var hud = go.AddComponent<StatusIndicator>();
            hud.withRecorderMark = withRecorderMark;
            go.SetActive(true);
            return hud;
        }

        private void Awake()
        {
            // Unlit so the colors read over passthrough (same shader choice as
            // HandVisualizer's fallback). Two shared materials; dots swap
            // between them instead of mutating per-dot materials.
            greenMat = MakeUnlit(Green);
            redMat = MakeUnlit(Red);
            yellowMat = MakeUnlit(Yellow);

            // Hands / controller builds: four bare dots centred on RowCenter.x,
            // RECEIVER set apart by a gap. UMI build: BuildNamedRow lays the
            // marks out with their names and returns where each one goes.
            float[] markX = new float[DotCount + 1];
            if (withRecorderMark)
            {
                BuildNamedRow(markX);
            }
            else
            {
                float rowWidth = (DotCount - 1) * Spacing + GroupGap;
                float x0 = RowCenter.x - rowWidth * 0.5f;
                for (int i = 0; i < DotCount; i++)
                    markX[i] = x0 + i * Spacing + (i == DotCount - 1 ? GroupGap : 0f);
            }

            for (int i = 0; i < DotCount; i++)
            {
                var sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                sphere.name = DotNames[i];
                sphere.transform.SetParent(transform, false);
                sphere.transform.localPosition = new Vector3(markX[i], RowCenter.y, Distance);
                sphere.transform.localScale = Vector3.one * DotDiameter;

                // Colliders are useless here and just cost physics work.
                var col = sphere.GetComponent<Collider>();
                if (col != null) Destroy(col);

                dots[i] = sphere.GetComponent<Renderer>();
                dots[i].sharedMaterial = redMat;   // pessimistic until first update
                states[i] = -1;
            }

            if (withRecorderMark)
            {
                recordingMat = MakeUnlit(RecordingColor);
                idleMat = MakeUnlit(IdleColor);
                var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                cube.name = "Mark_Recorder";
                cube.transform.SetParent(transform, false);
                cube.transform.localPosition = new Vector3(markX[DotCount], RowCenter.y, Distance);
                cube.transform.localScale = Vector3.one * DotDiameter * 0.85f;   // same visual weight as a dot
                var col = cube.GetComponent<Collider>();
                if (col != null) Destroy(col);
                recorderMark = cube.GetComponent<Renderer>();
                recorderMark.sharedMaterial = idleMat;
                recorderMark.enabled = false;   // hidden until a recorder speaks
            }

            BuildStateLine();
            OperatorState.Changed += RefreshStateLine;
            VoiceCommandListener.StatusChanged += RefreshStateLine;
            RefreshStateLine();
        }

        private void OnDestroy()
        {
            OperatorState.Changed -= RefreshStateLine;
            VoiceCommandListener.StatusChanged -= RefreshStateLine;
        }

        // UMI build: one dark plate holding "o HMD  o LEFT  o RIGHT   o PC   [] REC".
        // Writes each mark's x (m, camera local) into markX: the four dots, then
        // the recorder mark. The recorder's slot is as wide as its longer name
        // so the row does not move when the name changes.
        private void BuildNamedRow(float[] markX)
        {
            var go = new GameObject("MarkNames", typeof(RectTransform));
            var rt = (RectTransform)go.transform;
            rt.SetParent(transform, false);
            var canvas = go.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.localRotation = Quaternion.identity;
            rt.localScale = Vector3.one * MetersPerUnit;

            var plate = PanelUi.Box("Plate", rt, Vector2.zero, new Vector2(0f, NameRowHeight),
                                    PlateColor, NameRowHeight * 0.5f);

            float markSize = DotDiameter / MetersPerUnit;
            float x = NamePlatePad;
            for (int i = 0; i <= DotCount; i++)
            {
                bool recorder = i == DotCount;
                if (i >= DotCount - 1) x += NameGroupGap;   // before PC and before the recorder
                float markCentre = x + markSize * 0.5f;
                x += markSize + MarkToName;

                var label = PanelUi.Label(recorder ? "Name_Recorder" : "Name_" + MarkNames[i], rt,
                                          new Vector2(x, 0f), new Vector2(10f, NameRowHeight), NameFont,
                                          TextAlignmentOptions.MidlineLeft, NameColor,
                                          recorder ? "IDLE" : MarkNames[i]);
                float width = label.GetPreferredValues(label.text).x;
                if (recorder) width = Mathf.Max(width, label.GetPreferredValues("REC").x);
                label.rectTransform.sizeDelta = new Vector2(width, NameRowHeight);
                if (recorder)
                {
                    recorderName = label;
                    label.enabled = false;   // hidden with its mark until a recorder speaks
                }

                markX[i] = markCentre;       // units from the plate's left edge, for now
                x += width + (recorder ? 0f : ItemGap);
            }
            float total = x + NamePlatePad;

            rt.sizeDelta = new Vector2(total, NameRowHeight);
            rt.localPosition = new Vector3(RowCenter.x, RowCenter.y, Distance + NamePlaneOffset);
            plate.rectTransform.sizeDelta = new Vector2(total, NameRowHeight);

            for (int i = 0; i <= DotCount; i++)
                markX[i] = RowCenter.x + (markX[i] - total * 0.5f) * MetersPerUnit;
        }

        private void BuildStateLine()
        {
            var go = new GameObject("StateLine", typeof(RectTransform));
            var rt = (RectTransform)go.transform;
            rt.SetParent(transform, false);
            var canvas = go.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(1900f, LineHeight);
            rt.localPosition = new Vector3(RowCenter.x, RowCenter.y - StateLineDrop, Distance);
            rt.localRotation = Quaternion.identity;
            rt.localScale = Vector3.one * MetersPerUnit;

            // Pill behind the text so it reads over passthrough; resized to the
            // text in RefreshStateLine.
            var plate = PanelUi.Box("Plate", rt, Vector2.zero, new Vector2(0f, LineHeight), PlateColor, LineHeight * 0.5f);
            statePlate = plate.rectTransform;

            stateLabel = PanelUi.Label("Text", rt, Vector2.zero, rt.sizeDelta, LineFont,
                                       TextAlignmentOptions.Center, NormalColor);
        }

        private void RefreshStateLine()
        {
            if (stateLabel == null) return;
            if (withRecorderMark)
            {
                RefreshUmiLine();
                return;
            }
            OperatorMode mode = OperatorState.Mode;
            string text = "state: " + OperatorState.DisplayName(mode);
            string note = VoiceCommandListener.StatusLine;
            if (!string.IsNullOrEmpty(note))
            {
                string noteColor = VoiceCommandListener.IsArmed ? "#6CD4FF" : "#B4B8C0";
                text += $"  <size=75%><color={noteColor}>{note}</color></size>";
            }
            if (!string.IsNullOrEmpty(recorderNote))
                text += "  <size=75%>" + recorderNote + "</size>";
            stateLabel.text = text;
            stateLabel.color = mode == OperatorMode.Box ? BoxColor : NormalColor;

            float width = stateLabel.GetPreferredValues(text).x + PlatePad * 2f;
            statePlate.sizeDelta = new Vector2(width, LineHeight);
            statePlate.anchoredPosition = new Vector2((1900f - width) * 0.5f, 0f);
        }

        // UMI build: what the marks that are not green mean, in words.
        private void RefreshUmiLine()
        {
            var sb = new System.Text.StringBuilder();
            if (states[0] == 0) Problem(sb, "#FF5A4A", "HMD not tracked");
            for (int i = 1; i <= 2; i++)
            {
                if (states[i] == 1) Problem(sb, "#FFC71A", MarkNames[i] + " position inferred");
                else if (states[i] == 0) Problem(sb, "#FF5A4A", MarkNames[i] + " not tracked");
            }
            if (states[3] == 0) Problem(sb, "#FF5A4A", "PC not connected");
            if (sb.Length == 0)
            {
                bool known = states[0] >= 0;   // nothing published yet: say nothing
                sb.Append(known ? "<color=#4BE25A>all OK</color>" : "starting");
            }
            if (!string.IsNullOrEmpty(recorderNote))
                sb.Append("   ").Append(recorderNote);

            string text = "<size=80%>" + sb + "</size>";
            stateLabel.text = text;
            stateLabel.color = NormalColor;
            float width = stateLabel.GetPreferredValues(text).x + PlatePad * 2f;
            statePlate.sizeDelta = new Vector2(width, LineHeight);
            statePlate.anchoredPosition = new Vector2((1900f - width) * 0.5f, 0f);
        }

        private static void Problem(System.Text.StringBuilder sb, string colour, string words)
        {
            if (sb.Length > 0) sb.Append("   ");
            sb.Append("<color=").Append(colour).Append('>').Append(words).Append("</color>");
        }

        private static Material MakeUnlit(Color c)
        {
            var mat = new Material(Shader.Find("Sprites/Default"));
            mat.color = c;
            return mat;
        }

        // Called once per frame by PoseFramePublisher, AFTER the snapshot has
        // been published, with the published tracked flags + client count.
        public void SetStates(bool hmd, bool left, bool right, bool receiver)
        {
            Apply(0, hmd ? 2 : 0);
            Apply(1, left ? 2 : 0);
            Apply(2, right ? 2 : 0);
            Apply(3, receiver ? 2 : 0);
        }

        // UMI build: the left / right dots show each controller's three-level
        // tracking instead of "hand or controller tracked".
        public void SetLevels(bool hmd, TrackLevel left, TrackLevel right, bool receiver)
        {
            Apply(0, hmd ? 2 : 0);
            Apply(1, (int)left);
            Apply(2, (int)right);
            Apply(3, receiver ? 2 : 0);
        }

        // UMI build: the recorder mark and the recorder note on the state line.
        // Cheap to call every frame; only a change touches the scene.
        public void SetRecorder(RecorderState state, int episode, string text)
        {
            text = text ?? "";
            if (state == recorderState && episode == recorderEpisode && text == recorderText) return;
            recorderState = state;
            recorderEpisode = episode;
            recorderText = text;

            string note = "";
            if (state == RecorderState.Recording)
            {
                note = "<color=#FF5A4A>REC</color>";
                if (episode >= 0) note += " #" + episode;
                if (text.Length > 0) note += " <noparse>" + text + "</noparse>";
            }
            recorderNote = note;
            if (recorderMark != null)
            {
                recorderMark.enabled = state != RecorderState.Unknown;
                recorderMark.sharedMaterial = state == RecorderState.Recording ? recordingMat : idleMat;
            }
            if (recorderName != null)
            {
                recorderName.enabled = state != RecorderState.Unknown;
                recorderName.text = state == RecorderState.Recording ? "REC" : "IDLE";
                recorderName.color = state == RecorderState.Recording ? RecordingColor : NameColor;
            }
            RefreshStateLine();
        }

        private void Apply(int i, int level)
        {
            if (states[i] == level || dots[i] == null) return;
            states[i] = level;
            dots[i].sharedMaterial = level >= 2 ? greenMat : level == 1 ? yellowMat : redMat;
            if (withRecorderMark) RefreshStateLine();
        }
    }
}
