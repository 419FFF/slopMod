using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace SlopMod
{
    /// <summary>
    /// Times each throw-button press against the throw window (<c>PickableItem._isThrowing</c>).
    ///
    /// A press inside the window reports how long was left when it closed; a press just after it reports
    /// how late it was. The window's length is measured rather than assumed, so this works on every build.
    /// It times presses only - it does not check whether the game counted an extra throw. Times are game
    /// time (so slow motion does not change them) and accurate to about a frame.
    /// </summary>
    internal static class ThrowTiming
    {
        /// <summary>A press this long after the window closed still counts as a late attempt.</summary>
        private const float LateLimit = 1f;

        /// <summary>A "late" press that starts a new window within this time was just the next throw.</summary>
        private const float NewThrowGrace = 0.1f;

        private sealed class Window
        {
            public bool Open;
            public float ClosedAt = -100f;
            public readonly List<float> Presses = new List<float>();
            public float LatePressAt = -100f;
        }

        private static readonly Dictionary<PlayerController, Window> Windows = new Dictionary<PlayerController, Window>();
        private static FieldInfo _isThrowingField;

        internal static int Hits { get; private set; }
        internal static int Misses { get; private set; }

        /// <summary>The latest result, or null before the first one.</summary>
        internal static string Last { get; private set; }

        internal static bool LastWasHit { get; private set; }

        /// <summary>Unscaled time of the latest result, for fading it off screen.</summary>
        internal static float LastShownAt { get; private set; }

        /// <summary>Called when a player presses a button that can throw.</summary>
        internal static void NotePress(PlayerController player)
        {
            Window window;
            if (player == null || !Windows.TryGetValue(player, out window)) return;

            if (window.Open) window.Presses.Add(Time.time);
            else if (Time.time - window.ClosedAt <= LateLimit) window.LatePressAt = Time.time;
        }

        /// <summary>Watches every player's window. Called once a frame.</summary>
        internal static void Update()
        {
            GameplayManager gm = GameManager.m_gameplayManager;
            if (gm == null || gm.m_playerControllers == null)
            {
                Windows.Clear();
                return;
            }

            if (_isThrowingField == null) _isThrowingField = AccessTools.Field(typeof(PickableItem), "_isThrowing");
            if (_isThrowingField == null) return;

            for (int i = 0; i < gm.m_playerControllers.Length; i++)
            {
                PlayerController player = gm.m_playerControllers[i];
                if (player == null) continue;

                Window window;
                if (!Windows.TryGetValue(player, out window)) Windows[player] = window = new Window();

                PickableItem item = player.GetPickableItem();
                bool open = item != null && (bool)_isThrowingField.GetValue(item);

                if (open && !window.Open)
                {
                    if (Time.time - window.LatePressAt <= NewThrowGrace) window.LatePressAt = -100f;
                    window.Presses.Clear();
                }
                else if (!open && window.Open)
                {
                    window.ClosedAt = Time.time;
                    for (int p = 0; p < window.Presses.Count; p++)
                    {
                        Report(true, "IN - " + (Time.time - window.Presses[p]).ToString("0.00") + " s to spare");
                    }
                    window.Presses.Clear();
                }

                window.Open = open;

                if (window.LatePressAt > 0f && Time.time - window.LatePressAt > NewThrowGrace)
                {
                    Report(false, "LATE by " + (window.LatePressAt - window.ClosedAt).ToString("0.00") + " s");
                    window.LatePressAt = -100f;
                }
            }
        }

        private static void Report(bool hit, string text)
        {
            if (hit) Hits++;
            else Misses++;

            Last = text;
            LastWasHit = hit;
            LastShownAt = Time.unscaledTime;

            if (SlopModPlugin.Log != null) SlopModPlugin.Log.LogInfo("Re-throw " + text + ".");
        }
    }
}
