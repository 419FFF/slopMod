using System.Collections.Generic;
using UnityEngine;

namespace SlopMod
{
    /// <summary>
    /// "Blind" (Extras tab): the game stops drawing.
    ///
    /// Every camera gets an empty culling mask plus a solid black clear - so the world, the characters and
    /// anything else camera-rendered go away and the screen is simply black - and every canvas is switched
    /// off as well, because a screen-space canvas is drawn by the canvas system rather than by a camera.
    /// slopMod's own overlay is IMGUI (not a canvas) and is drawn after everything else, so it stays
    /// readable and the toggle can be switched back off from it.
    ///
    /// The effect is re-applied every frame (<see cref="ExtrasRuntime"/> calls <see cref="Apply"/>): the
    /// game rewrites camera masks itself when it swaps between the gameplay and the cutscene camera, so a
    /// one-shot change would be undone within seconds. The original values are remembered per camera and
    /// per canvas, so switching Blind off puts the game back exactly as it was.
    /// </summary>
    internal static class BlindMode
    {
        private struct SavedCamera
        {
            public Camera Camera;
            public int CullingMask;
            public CameraClearFlags ClearFlags;
            public Color BackgroundColor;
        }

        private struct SavedCanvas
        {
            public Canvas Canvas;
            public bool WasEnabled;
        }

        /// <summary>How often the canvas list is re-scanned while Blind is on (a scene load brings new ones in).</summary>
        private const float CanvasRescanInterval = 0.5f;

        private static bool _enabled;
        private static readonly List<SavedCamera> Cameras = new List<SavedCamera>();
        private static readonly List<SavedCanvas> Canvases = new List<SavedCanvas>();
        private static Camera[] _cameraBuffer;
        private static float _nextCanvasScan;

        internal static bool Enabled { get { return _enabled; } }

        internal static void Toggle()
        {
            SetEnabled(!_enabled);
        }

        internal static void SetEnabled(bool enabled)
        {
            if (_enabled == enabled) return;
            _enabled = enabled;

            if (enabled) Apply();
            else Restore();

            Info(enabled
                ? "Blind ON - the game renders nothing (black screen, game UI hidden). slopMod's overlay stays visible."
                : "Blind OFF - every camera and canvas put back the way it was.");
        }

        /// <summary>Re-applies the effect. Cheap enough to run once a frame while it is on.</summary>
        internal static void Apply()
        {
            if (!_enabled) return;

            BlankCameras();
            BlankCanvases();
        }

        private static void BlankCameras()
        {
            int count = Camera.allCamerasCount;
            if (count <= 0) return;

            if (_cameraBuffer == null || _cameraBuffer.Length < count) _cameraBuffer = new Camera[count];

            // Fills the buffer with the scene's cameras (the same set Camera.allCameras reports).
            int written = Camera.GetAllCameras(_cameraBuffer);

            for (int i = 0; i < written; i++)
            {
                Camera camera = _cameraBuffer[i];
                if (camera == null) continue;

                if (!IsRemembered(camera))
                {
                    SavedCamera saved = new SavedCamera();
                    saved.Camera = camera;
                    saved.CullingMask = camera.cullingMask;
                    saved.ClearFlags = camera.clearFlags;
                    saved.BackgroundColor = camera.backgroundColor;
                    Cameras.Add(saved);
                }

                // An empty culling mask draws nothing at all, and the solid black clear replaces whatever
                // the previous frame left on the screen with a plain black image.
                camera.cullingMask = 0;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.black;
            }
        }

        private static void BlankCanvases()
        {
            float now = Time.unscaledTime;
            bool rescan = now >= _nextCanvasScan;

            // Only active canvases are found (an inactive one does not draw anyway) and only a couple of
            // times a second, because FindObjectsOfType walks the whole scene.
            if (rescan)
            {
                _nextCanvasScan = now + CanvasRescanInterval;

                Canvas[] found = UnityEngine.Object.FindObjectsOfType<Canvas>();
                for (int i = 0; i < found.Length; i++)
                {
                    Canvas canvas = found[i];
                    if (canvas == null || IsRemembered(canvas)) continue;

                    SavedCanvas saved = new SavedCanvas();
                    saved.Canvas = canvas;
                    saved.WasEnabled = canvas.enabled;
                    Canvases.Add(saved);
                }
            }

            // Kept off rather than switched off once: the game re-enables its menus while it plays them.
            for (int i = 0; i < Canvases.Count; i++)
            {
                Canvas canvas = Canvases[i].Canvas;
                if (canvas == null) continue;
                canvas.enabled = false;
            }
        }

        private static bool IsRemembered(Camera camera)
        {
            for (int i = 0; i < Cameras.Count; i++)
            {
                if (Cameras[i].Camera == camera) return true;
            }
            return false;
        }

        private static bool IsRemembered(Canvas canvas)
        {
            for (int i = 0; i < Canvases.Count; i++)
            {
                if (Canvases[i].Canvas == canvas) return true;
            }
            return false;
        }

        /// <summary>Puts every camera and canvas it touched back the way it found it.</summary>
        private static void Restore()
        {
            for (int i = 0; i < Cameras.Count; i++)
            {
                Camera camera = Cameras[i].Camera;
                if (camera == null) continue;

                camera.cullingMask = Cameras[i].CullingMask;
                camera.clearFlags = Cameras[i].ClearFlags;
                camera.backgroundColor = Cameras[i].BackgroundColor;
            }
            Cameras.Clear();

            for (int i = 0; i < Canvases.Count; i++)
            {
                Canvas canvas = Canvases[i].Canvas;
                if (canvas == null) continue;
                canvas.enabled = Canvases[i].WasEnabled;
            }
            Canvases.Clear();

            _nextCanvasScan = 0f;
        }

        private static void Info(string message)
        {
            if (SlopModPlugin.Log != null) SlopModPlugin.Log.LogInfo(message);
        }
    }
}
