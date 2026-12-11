using System.Collections;
using UnityEngine;
using UnityEngine.XR.ARFoundation;

namespace HandTrackingViz
{
    /// <summary>
    /// Minimal passthrough enablement for Meta Quest via Unity's Meta OpenXR support.
    ///
    /// The actual passthrough image is composited by the OpenXR runtime once the
    /// "Meta Quest: Passthrough" OpenXR feature is enabled in
    /// Project Settings ▸ XR Plug-in Management ▸ OpenXR (Android).
    ///
    /// This component makes the camera clear to fully transparent so the passthrough feed shows
    /// through as the background, with every visualization rendered on top, and it starts passthrough
    /// again after the OpenXR session was restarted. Attach it to the Main Camera (the one under the
    /// XR Origin), next to the ARCameraManager.
    ///
    /// Why the restart: when the activity is paused (the headset sleeps and wakes, a system window
    /// such as a permission request opens) the runtime stops the session and begins it again. Unity's
    /// Meta OpenXR 2.2 keeps its passthrough layer object across that, but the layer is no longer
    /// composited: the app shows its HUD on black (seen 2026-12-10 after a permission window, and
    /// 2026-12-11 after the headset slept). A freshly created layer works, and passthrough runs
    /// exactly while the ARCameraManager is enabled, so the manager is switched off and on once.
    /// Nothing is done while it is off on purpose (the control panel's 3D view).
    /// </summary>
    [RequireComponent(typeof(Camera))]
    public sealed class PassthroughSetup : MonoBehaviour
    {
        // without TrackingStateFeature (which reports session restarts): this long after the app resumes
        const float FallbackDelaySeconds = 1f;

        Camera m_Camera;
        ARCameraManager m_Manager;
        int m_SeenRestarts;
        float m_FallbackAt = -1f;
        Coroutine m_Restart;

        void OnEnable()
        {
            m_Camera = GetComponent<Camera>();
            m_Manager = GetComponent<ARCameraManager>();
            m_SeenRestarts = TrackingStateFeature.SessionRestarts;

            // Solid color clear with alpha 0 => the OpenXR passthrough layer shows behind our content.
            m_Camera.clearFlags = CameraClearFlags.SolidColor;
            m_Camera.backgroundColor = new Color(0f, 0f, 0f, 0f);

            // On URP the per-camera "Background Type" also needs to be Solid Color; setting clearFlags
            // above keeps the camera in sync. If you use a skybox anywhere, disable it for this camera.
        }

        void OnDisable()
        {
            m_Restart = null;   // coroutines stop with the component
            m_FallbackAt = -1f;
        }

        void OnApplicationPause(bool paused)
        {
            if (!paused && !TrackingStateFeature.CountsSessionRestarts)
                m_FallbackAt = Time.unscaledTime + FallbackDelaySeconds;
        }

        void Update()
        {
            int restarts = TrackingStateFeature.SessionRestarts;
            if (restarts != m_SeenRestarts)
            {
                m_SeenRestarts = restarts;
                m_FallbackAt = -1f;
                RestartPassthrough();
            }
            else if (m_FallbackAt >= 0f && Time.unscaledTime >= m_FallbackAt)
            {
                m_FallbackAt = -1f;
                RestartPassthrough();
            }
        }

        void RestartPassthrough()
        {
            if (m_Restart != null || m_Manager == null || !m_Manager.enabled)
                return;   // already under way, or passthrough is off on purpose
            m_Restart = StartCoroutine(OffAndOn());
        }

        IEnumerator OffAndOn()
        {
            m_Manager.enabled = false;   // destroys the passthrough layer
            yield return null;
            yield return null;
            m_Manager.enabled = true;    // creates a new one
            Debug.Log("[PassthroughSetup] passthrough started again after the session restart.");
            m_Restart = null;
        }
    }
}
