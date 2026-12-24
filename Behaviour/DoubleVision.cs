using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace SlopMod
{
    /// <summary>
    /// Fun mode: the double exposure the camera lock used to produce by accident.
    ///
    /// The camera lock briefly dragged the camera onto the player right before each frame was drawn
    /// (after Cinemachine had placed it), and the game's own framing pulled it straight back on the next
    /// update - so the two framings alternated at the frame rate and the screen showed both views at once,
    /// strobing. It looked great, so it is kept here as its own toggle, completely separate from the lock.
    ///
    /// While it is on, every SECOND frame the sideways / vertical offset between the camera's axis and the
    /// player is removed just before the frame is drawn, so that frame shows the player dead centre and
    /// the next one shows the game's framing again. Rotation and distance are never touched, so the two
    /// images differ only by the follow offset.
    /// </summary>
    internal sealed class DoubleVision : MonoBehaviour
    {
        internal static DoubleVision Instance { get; private set; }

        private static bool _enabled;
        private bool _hooked;

        internal static bool Enabled { get { return _enabled; } }

        internal static void EnsureExists()
        {
            if (Instance != null) return;
            GameObject go = new GameObject("SlopMod_DoubleVision");
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.AddComponent<DoubleVision>();
        }

        internal static void Toggle()
        {
            EnsureExists();
            Instance.ApplyEnabled(!_enabled);
        }

        /// <summary>Sets the mode directly (used by the toolbox toggle).</summary>
        internal static void SetEnabled(bool enabled)
        {
            EnsureExists();
            Instance.ApplyEnabled(enabled);
        }

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                UnityEngine.Object.Destroy(gameObject);
                return;
            }
            Instance = this;
            UnityEngine.Object.DontDestroyOnLoad(gameObject);

            // Subscribed for the whole lifetime of the component: the flip is decided per frame, so the
            // hook has to exist even while the mode is off (it returns immediately then).
            RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
            _hooked = true;
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
            Unhook();
        }

        private void OnDisable()
        {
            Unhook();
        }

        private void Unhook()
        {
            if (!_hooked) return;
            _hooked = false;
            RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
        }

        private void ApplyEnabled(bool enabled)
        {
            if (_enabled == enabled) return;
            _enabled = enabled;

            if (SlopModPlugin.Log == null) return;
            if (enabled) SlopModPlugin.Log.LogInfo("Double vision ON - alternating between the game's framing and a player-centred one.");
            else SlopModPlugin.Log.LogInfo("Double vision OFF.");
        }

        /// <summary>
        /// Runs for every camera right before it is drawn. Half the frames get the second view (the player
        /// pulled onto the camera's axis), which is what makes the two images alternate.
        /// </summary>
        private void OnBeginCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            if (!_enabled) return;
            if ((Time.frameCount & 1) != 0) return; // every other frame

            // A cutscene drives its own camera through a Timeline - leave those alone.
            if (EpisodeTools.IsCutscenePlaying()) return;
            if (FreeCam.Active) return;

            GameplayManager gm = GameManager.m_gameplayManager;
            if (gm == null) return;

            CameraManager cameraManager = gm.m_cameraManager;
            if (cameraManager == null) return;

            Camera main = cameraManager.m_mainCamera;
            if (main == null || camera != main) return;

            Transform anchor = PlayerCameraFollow.PlayerAnchor();
            if (anchor == null) return;

            Vector3 toPlayer = anchor.position - main.transform.position;
            main.transform.position += toPlayer - Vector3.Project(toPlayer, main.transform.forward);
        }
    }
}
