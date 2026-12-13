using System;
using UnityEngine;

namespace HandTrackingViz
{
    // ====================================================================
    // CameraViewGuide ("Meta with UMI" build)
    // --------------------------------------------------------------------
    // Shows the operator, in passthrough, what the recording PC's head camera
    // sees. The camera is fixed to the headset, so the region it records is a
    // fixed pyramid in the headset's frame; passthrough is far wider (the
    // D435i colour image is 69 x 42 degrees), and without this the operator
    // cannot tell that the work has left the picture.
    //
    // The pyramid is drawn as real 3D lines (both eyes), not as a flat frame
    // on the screen: how much is recorded depends on the distance, and the
    // camera sits about 12 cm in front of the eyes, so a flat frame would be
    // wrong by 4-5 degrees between 0.4 m and 0.8 m. Drawn:
    //
    //   - four thin edge lines of the pyramid, from 0.25 m to 1 m;
    //   - thin frames at fixed distances (the PC names them, e.g. 0.4, 0.8 m);
    //   - a thicker green frame with corner marks at the distance of the
    //     gripper's finger tip, which moves in and out with the hand: "what
    //     is recorded where the hand works". When the right controller is
    //     not tracked it stays at its last distance.
    //   - at that same distance, when the PC sends them: a white cross at the
    //     middle of the picture (the operator aims it at the work, as EgoMI's
    //     reticle) and a yellow frame around the middle columns that a
    //     training export keeps when it cuts the picture's sides off.
    //     Orange instead of green: the PC has no calibration applied (the
    //     message's source is "nominal"), so the region is only approximate.
    //
    // Everything comes from the PC in one "camera_view" message (UmiRig), in
    // the headset's pose frame with the wire axes (x forward, y left, z up):
    // the camera's origin, its axis, the four image corners at 1 m along the
    // axis, and the finger tip in the right controller's pose frame. So a new
    // calibration needs no new build, and with no PC nothing is drawn.
    //
    // Lines are LineRenderers under the HMD camera (head-locked), unlit.
    // ====================================================================
    public sealed class CameraViewGuide
    {
        const float RayNear = 0.25f, RayFar = 1.0f;
        const float MinHandDepth = 0.20f, MaxHandDepth = 1.20f;
        const float ThinWidth = 0.0012f, HandWidth = 0.0026f, MarkWidth = 0.0045f;
        const float MarkLength = 0.035f;       // corner marks of the hand frame, m
        const float CrossHalf = 0.020f;        // half length of the centre mark's arms at the hand's distance, m
        const float InnerWidth = 0.0018f;
        const int MaxDepthFrames = 4;

        static readonly Color EdgeColor = new Color(0.47f, 0.86f, 1f, 0.55f);
        static readonly Color FrameColor = new Color(0.47f, 0.86f, 1f, 0.75f);
        static readonly Color HandColor = new Color(0.24f, 1f, 0.47f, 0.95f);
        static readonly Color MarkColor = new Color(1f, 1f, 1f, 0.95f);
        static readonly Color InnerColor = new Color(1f, 0.86f, 0.2f, 0.9f);     // the part training keeps
        static readonly Color CrossColor = new Color(1f, 1f, 1f, 0.95f);
        // No calibration applied on the PC: the region is drawn from the mounts' design values and can be off by
        // several degrees (2026-12-11: 8 degrees, the frame's centre a fifth of the image height too high).
        static readonly Color UncalibratedColor = new Color(1f, 0.55f, 0.1f, 0.95f);

        readonly Transform m_Root;
        readonly LineRenderer[] m_Edges = new LineRenderer[4];
        readonly LineRenderer[] m_Frames = new LineRenderer[MaxDepthFrames];
        readonly LineRenderer m_Hand;
        readonly LineRenderer[] m_Marks = new LineRenderer[4];
        readonly LineRenderer m_Inner;
        readonly LineRenderer[] m_Cross = new LineRenderer[2];
        readonly Material m_Material;

        int m_Version = -1;
        Vector3 m_Origin, m_Axis, m_TipInController;
        readonly Vector3[] m_Corners = new Vector3[4];   // at 1 m along the axis, HMD local (Unity axes)
        readonly Vector3[] m_InnerCorners = new Vector3[4];
        Vector3 m_Centre;
        bool m_HasInner, m_HasCentre;
        float m_HandDepth = 0.5f;

        CameraViewGuide(Transform hmdCamera)
        {
            var go = new GameObject("CameraViewGuide");
            m_Root = go.transform;
            m_Root.SetParent(hmdCamera, false);
            m_Material = new Material(Shader.Find("Sprites/Default"));
            for (int i = 0; i < 4; i++) m_Edges[i] = Line("Edge" + i, 2, ThinWidth, EdgeColor, false);
            for (int i = 0; i < MaxDepthFrames; i++) m_Frames[i] = Line("Frame" + i, 4, ThinWidth, FrameColor, true);
            m_Hand = Line("HandFrame", 4, HandWidth, HandColor, true);
            for (int i = 0; i < 4; i++) m_Marks[i] = Line("Mark" + i, 3, MarkWidth, MarkColor, false);
            m_Inner = Line("InnerFrame", 4, InnerWidth, InnerColor, true);
            for (int i = 0; i < 2; i++) m_Cross[i] = Line("Cross" + i, 2, HandWidth, CrossColor, false);
            m_Inner.gameObject.SetActive(false);
            for (int i = 0; i < 2; i++) m_Cross[i].gameObject.SetActive(false);
            go.SetActive(false);
        }

        /// <summary>Creates the guide under the HMD camera; nothing shows until the PC sends a view.</summary>
        public static CameraViewGuide Attach(Transform hmdCamera)
        {
            return hmdCamera != null ? new CameraViewGuide(hmdCamera) : null;
        }

        LineRenderer Line(string name, int points, float width, Color color, bool loop)
        {
            var go = new GameObject(name);
            go.transform.SetParent(m_Root, false);
            var lr = go.AddComponent<LineRenderer>();
            lr.useWorldSpace = false;
            lr.sharedMaterial = m_Material;
            lr.positionCount = points;
            lr.loop = loop;
            lr.startWidth = lr.endWidth = width;
            lr.startColor = lr.endColor = color;
            lr.numCornerVertices = 2;
            lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            lr.receiveShadows = false;
            return lr;
        }

        // Wire axes (x forward, y left, z up) -> Unity local axes (x right, y up, z forward). The same change of
        // basis PoseFramePublisher applies the other way to everything it sends.
        static Vector3 FromWire(float[] a, int i)
        {
            return new Vector3(-a[i + 1], a[i + 2], a[i]);
        }

        /// <summary>Main thread, once per frame. <paramref name="view"/> is UmiRig.View (null = none).</summary>
        public void Update(UmiRig.CameraView view, Transform hmdCamera, ControllerData right)
        {
            bool show = view != null && view.show;
            if (m_Root.gameObject.activeSelf != show) m_Root.gameObject.SetActive(show);
            if (!show) return;

            if (view.version != m_Version)
            {
                m_Version = view.version;
                m_Origin = FromWire(view.origin, 0);
                m_Axis = FromWire(view.axis, 0).normalized;
                for (int i = 0; i < 4; i++) m_Corners[i] = FromWire(view.corners, 3 * i);
                m_TipInController = FromWire(view.tip, 0);
                m_HasInner = view.inner != null;
                if (m_HasInner)
                    for (int i = 0; i < 4; i++) m_InnerCorners[i] = FromWire(view.inner, 3 * i);
                m_HasCentre = view.centre != null;
                if (m_HasCentre) m_Centre = FromWire(view.centre, 0);
                m_Inner.gameObject.SetActive(m_HasInner);
                for (int i = 0; i < 2; i++) m_Cross[i].gameObject.SetActive(m_HasCentre);
                Color hand = view.nominal ? UncalibratedColor : HandColor;
                m_Hand.startColor = m_Hand.endColor = hand;
                for (int i = 0; i < 4; i++) m_Marks[i].startColor = m_Marks[i].endColor = view.nominal ? UncalibratedColor : MarkColor;
                for (int i = 0; i < 4; i++)
                {
                    m_Edges[i].SetPosition(0, At(i, RayNear));
                    m_Edges[i].SetPosition(1, At(i, RayFar));
                }
                int n = view.depths != null ? Mathf.Min(view.depths.Length, MaxDepthFrames) : 0;
                for (int k = 0; k < MaxDepthFrames; k++)
                {
                    bool on = k < n && view.depths[k] > 0.05f;
                    m_Frames[k].gameObject.SetActive(on);
                    if (on)
                        for (int i = 0; i < 4; i++) m_Frames[k].SetPosition(i, At(i, view.depths[k]));
                }
            }

            // The frame at the finger tip's distance along the camera's axis.
            if (right != null && right.tracked && right.pose.tracked && hmdCamera != null)
            {
                Vector3 tipWorld = right.pose.position + right.pose.rotation * m_TipInController;
                Vector3 tipLocal = hmdCamera.InverseTransformPoint(tipWorld);
                float depth = Vector3.Dot(tipLocal - m_Origin, m_Axis);
                if (!float.IsNaN(depth))
                    m_HandDepth = Mathf.Clamp(depth, MinHandDepth, MaxHandDepth);
            }
            for (int i = 0; i < 4; i++) m_Hand.SetPosition(i, At(i, m_HandDepth));
            for (int i = 0; i < 4; i++)
            {
                Vector3 c = At(i, m_HandDepth);
                Vector3 toPrev = (At((i + 3) % 4, m_HandDepth) - c).normalized * MarkLength;
                Vector3 toNext = (At((i + 1) % 4, m_HandDepth) - c).normalized * MarkLength;
                m_Marks[i].SetPosition(0, c + toPrev);
                m_Marks[i].SetPosition(1, c);
                m_Marks[i].SetPosition(2, c + toNext);
            }

            // The part of the picture training keeps, and the middle of the picture, at the same distance.
            if (m_HasInner)
                for (int i = 0; i < 4; i++)
                    m_Inner.SetPosition(i, m_Origin + (m_InnerCorners[i] - m_Origin) * m_HandDepth);
            if (m_HasCentre)
            {
                Vector3 mid = m_Origin + (m_Centre - m_Origin) * m_HandDepth;
                Vector3 alongWidth = (At(1, m_HandDepth) - At(0, m_HandDepth)).normalized * CrossHalf;
                Vector3 alongHeight = (At(3, m_HandDepth) - At(0, m_HandDepth)).normalized * CrossHalf;
                m_Cross[0].SetPosition(0, mid - alongWidth); m_Cross[0].SetPosition(1, mid + alongWidth);
                m_Cross[1].SetPosition(0, mid - alongHeight); m_Cross[1].SetPosition(1, mid + alongHeight);
            }
        }

        // Image corner i at this distance along the camera's axis (HMD local).
        Vector3 At(int corner, float depth)
        {
            return m_Origin + (m_Corners[corner] - m_Origin) * depth;
        }
    }
}
