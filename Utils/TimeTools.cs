using UnityEngine;

namespace SlopMod
{
    /// <summary>
    /// Time controls: pause (F9), slow motion (F11) and, while paused, advancing one physics tick (.).
    ///
    /// Pause sets <c>Time.timeScale = 0</c>, the mechanism the game itself uses, without opening the pause
    /// menu. Slow motion replaces the game's normal scale of 1 and is re-applied whenever the game puts it
    /// back (a scene load or closing the pause menu both do). A scale of 0 set by the game is left alone.
    /// <see cref="FreeCam"/> uses unscaled time, so it keeps moving through all of this.
    /// </summary>
    internal static class TimeTools
    {
        private static readonly float[] Speeds = { 1f, 0.5f, 0.25f, 0.1f };

        private static bool _paused;
        private static float _savedTimeScale = 1f;
        private static int _speedIndex;
        private static bool _stepping;
        private static int _stepFrame;

        /// <summary>True while slopMod is holding time paused.</summary>
        internal static bool Paused { get { return _paused; } }

        /// <summary>The chosen game speed (1 = normal).</summary>
        internal static float Speed { get { return Speeds[_speedIndex]; } }

        internal static void Toggle()
        {
            SetPaused(!_paused);
        }

        internal static void SetPaused(bool paused)
        {
            if (paused == _paused)
            {
                // Already in the requested state; just make sure the clock matches (the game may have
                // reset it behind our back, e.g. on a scene load).
                if (paused) Time.timeScale = 0f;
                return;
            }

            EndStep();
            _paused = paused;

            if (paused)
            {
                _savedTimeScale = Time.timeScale > 0.0001f ? Time.timeScale : 1f;
                Time.timeScale = 0f;
            }
            else
            {
                if (_speedIndex != 0) Time.timeScale = Speed;
                else Time.timeScale = _savedTimeScale > 0.0001f && _savedTimeScale >= 1f ? _savedTimeScale : 1f;
                _savedTimeScale = 1f;
            }

            Info("Time " + (paused ? "paused" : "resumed") + " (timeScale = " + Time.timeScale.ToString("0.##") + ").");
        }

        /// <summary>Steps through normal speed, 0.5x, 0.25x and 0.1x.</summary>
        internal static void CycleSpeed()
        {
            float previous = Speed;
            _speedIndex = (_speedIndex + 1) % Speeds.Length;

            if (!_paused && (Mathf.Approximately(Time.timeScale, previous) || Mathf.Approximately(Time.timeScale, 1f)))
            {
                Time.timeScale = Speed;
            }

            Info("Game speed " + Speed.ToString("0.##") + "x.");
        }

        /// <summary>Advances a paused game by one physics tick.</summary>
        internal static void StepFrame()
        {
            if (!_paused || _stepping) return;

            ExtrasRuntime.EnsureExists(); // ends the step on the next frame

            _stepping = true;
            _stepFrame = Time.frameCount;

            // The next frame lasts exactly one physics step, however long it really takes.
            Time.captureDeltaTime = Time.fixedDeltaTime;
            Time.timeScale = 1f;
        }

        private static void EndStep()
        {
            if (!_stepping) return;

            _stepping = false;
            Time.captureDeltaTime = 0f;
            Time.timeScale = 0f;
        }

        /// <summary>
        /// Keeps the controls honest. Called once a frame from <see cref="ExtrasRuntime"/>: ends a single
        /// step, drops "paused" if something else resumed time, and re-applies slow motion.
        /// </summary>
        internal static void SyncWithGame()
        {
            if (_stepping)
            {
                if (Time.frameCount > _stepFrame) EndStep();
                return;
            }

            if (_paused && Time.timeScale > 0.0001f) _paused = false;

            if (!_paused && _speedIndex != 0 && Mathf.Approximately(Time.timeScale, 1f)) Time.timeScale = Speed;
        }

        private static void Info(string message)
        {
            if (SlopModPlugin.Log != null) SlopModPlugin.Log.LogInfo(message);
        }
    }
}
