using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Gandalf;
using UnityEngine;

namespace SlopMod
{
    /// <summary>
    /// "Randomizer" (Extras tab): every N episode phases, the running episode is swapped for another one -
    /// as if it had been picked from a sticker book with every episode unlocked.
    ///
    /// The swap takes the same route the practice jumps do: the save slot is parked on the target episode
    /// and phase (with every episode unlocked, so the game itself is happy to resume it) and the level is
    /// reloaded, which is what makes the game start that episode on its own.
    ///
    /// That route is also why the phase is the thing that has to be guarded: the saved phase is an index
    /// into the target episode's checkpoint list, and the game dereferences it without a bounds check
    /// (<c>EpisodeScriptableObject.GetCurrentCheckPoint</c> returns null past the end, and the loading
    /// coroutine then throws and never finishes - the softlock). So the phase is always clamped to the
    /// target episode's own last checkpoint, an episode is only ever picked when it has checkpoints at
    /// all, and the switch never fires while the game is mid-presentation or mid-menu.
    /// </summary>
    internal static class RandomizerMode
    {
        /// <summary>How many episode phases pass between two switches (the UI sets this; 1 = every phase).</summary>
        internal const int DefaultEveryPhases = 1;
        private const int MinEveryPhases = 1;
        private const int MaxEveryPhases = 999;

        /// <summary>Grace period after a switch: the reload takes a moment and must not be re-triggered.</summary>
        private const float SwitchCooldownSeconds = 6f;

        private static bool _enabled;
        private static int _everyPhases = DefaultEveryPhases;
        private static int _lastPhase;
        private static int _phasesSinceSwitch;
        private static float _nextSwitchAllowed;
        private static bool _resync;
        private static bool _switching;

        /// <summary>Leave the episode properly before starting the next, instead of switching instantly.</summary>
        internal static bool Safe;
        private static string _status = "off";

        // The episode manager's phase / current-episode members, resolved once (see ResolveAccessors).
        private static bool _accessorsResolved;
        private static PropertyInfo _phaseProperty;
        private static FieldInfo _phaseField;
        private static PropertyInfo _episodeProperty;
        private static FieldInfo _episodeField;

        internal static bool Enabled { get { return _enabled; } }
        internal static int EveryPhases { get { return _everyPhases; } }
        internal static int PhasesSinceSwitch { get { return _phasesSinceSwitch; } }

        /// <summary>A short line for the UI: what the mode is waiting for, or how far into the count it is.</summary>
        internal static string Status { get { return _status; } }

        internal static void Toggle()
        {
            SetEnabled(!_enabled);
        }

        internal static void SetEnabled(bool enabled)
        {
            _enabled = enabled;
            _phasesSinceSwitch = 0;
            _nextSwitchAllowed = 0f;
            _resync = false;

            if (!enabled)
            {
                _status = "off";
                Info("Randomizer OFF.");
                return;
            }

            EpisodeManager episodes = EpisodeManager();
            if (episodes != null) _lastPhase = CurrentPhase(episodes);
            _status = "armed";

            Info("Randomizer ON - swapping the episode every " + _everyPhases + " phase(s).");
        }

        internal static void SetEveryPhases(int value)
        {
            _everyPhases = Mathf.Clamp(value, MinEveryPhases, MaxEveryPhases);
        }

        /// <summary>
        /// Counts the phases that pass and, once enough have, swaps the episode. Called once a frame from
        /// <see cref="ExtrasRuntime"/> while the mode is on.
        /// </summary>
        internal static void Apply()
        {
            if (!_enabled || _switching) return;

            EpisodeManager episodes = EpisodeManager();
            if (episodes == null || !episodes.EpisodeActive())
            {
                _status = "waiting: no episode";
                return;
            }

            if (Time.unscaledTime < _nextSwitchAllowed)
            {
                _status = "waiting: reload";
                return;
            }

            int phase = CurrentPhase(episodes);
            if (phase < 0 || phase > MaxPhase(CurrentEpisode(episodes)))
            {
                // Already outside this episode's checkpoints - do not touch it. Switching now would carry
                // the bad number into the next episode, which is exactly the softlock to avoid.
                _status = "this phase is out of range";
                return;
            }

            if (_resync)
            {
                // First look after a Safe switch: its starting phase is not progress.
                _resync = false;
                _lastPhase = phase;
            }

            // Phases passed are counted from the live checkpoint index. Going backwards means a reload, a
            // new episode or a manual step back, so the count starts again from there.
            if (phase != _lastPhase)
            {
                if (phase > _lastPhase) _phasesSinceSwitch += phase - _lastPhase;
                else _phasesSinceSwitch = 0;
                _lastPhase = phase;
            }

            if (_phasesSinceSwitch < _everyPhases)
            {
                _status = "in " + (_everyPhases - _phasesSinceSwitch) + " phase(s)";
                return;
            }

            if (IsBusy())
            {
                _status = "waiting: on screen";
                return;
            }

            SwitchEpisode();
        }

        /// <summary>
        /// True while the game is in the middle of something the swap must not interrupt: a presentation
        /// (cutscene, title card, finished screen, sticker reveal), a dialog, a menu or paused time. The
        /// swap reloads the level, and reloading from inside the game's own flow is what leaves it half
        /// loaded.
        /// </summary>
        private static bool IsBusy()
        {
            GameplayManager gm = GameManager.m_gameplayManager;
            if (gm == null) return true;

            if (TimeTools.Paused) return true;
            if (EpisodeTools.IsPresentationOn()) return true;
            if (gm.m_dialogManager != null && gm.m_dialogManager.IsDialogPlaying()) return true;
            if (gm.m_stickerManager != null && gm.m_stickerManager.IsMenuOpen()) return true;

            CharacterSelectorManager selector = gm.GetCharacterSelectorManager();
            if (selector != null && selector.IsMenuActive()) return true;

            SceneLoaderManager loader = GameManager.m_sceneLoaderManager;
            if (loader != null && loader.IsLoadingScene()) return true;

            return false;
        }

        /// <summary>
        /// Switches to another episode through the game's own episode pick -
        /// <c>EpisodeManager.EpisodeSelected</c>, the very call the sticker book's episode buttons make in
        /// both game versions. That way the swap runs the same path a manual pick does: the outgoing
        /// episode's objects are torn down, the new episode's are set up, its checkpoint starts (including
        /// the scene teleport and the character-selection detour the game puts in front of an episode) and
        /// the save is written by the game itself.
        ///
        /// Two things have to be arranged first, because the sticker book is only ever used *between*
        /// episodes:
        ///   * the phase - the game's pick does not touch it, so it would keep the index from the episode
        ///     being left behind. A phase past the new episode's last checkpoint is an out-of-range index
        ///     (or a null checkpoint inside the game's own loading coroutine), which is the softlock. It is
        ///     carried over clamped to what the target episode actually has.
        ///   * the unlock - <c>EpisodeSelected</c> silently does nothing for an episode that is not in the
        ///     manager's unlocked list, so the target is unlocked through the game's own
        ///     <c>UnlockEpisode</c> first (that is the "all episodes unlocked sticker book" part).
        /// </summary>
        private static void SwitchEpisode()
        {
            GameplayManager gm = GameManager.m_gameplayManager;
            SaveManager save = GameManager.m_saveManager;
            EpisodeManager episodes = EpisodeManager();
            if (gm == null || save == null || episodes == null) return;

            EpisodeScriptableObject current = CurrentEpisode(episodes);
            if (current == null) return;

            int fromEpisode = (int)current.m_episode;
            int fromPhase = CurrentPhase(episodes);

            int toEpisode;
            if (!PickEpisode(fromEpisode, out toEpisode))
            {
                _status = "no episode available";
                _phasesSinceSwitch = 0; // do not retry every frame
                Warn("Randomizer: no other episode has any checkpoints to load.");
                return;
            }

            int lastPhase = MaxPhase(FindEpisode(toEpisode));
            int toPhase = Mathf.Clamp(fromPhase, 0, Mathf.Max(0, lastPhase));

            if (Safe)
            {
                _switching = true;
                _phasesSinceSwitch = 0;
                _status = "switching";
                Info("Randomizer (safe): episode " + (fromEpisode + 1) + " phase " + fromPhase + " -> episode " +
                     (toEpisode + 1) + " phase " + toPhase + ".");

                ExtrasRuntime.EnsureExists();
                ExtrasRuntime.Instance.StartCoroutine(SafeSwitch(toEpisode, toPhase));
                return;
            }

            // Unlock first (that call also writes the save), then make sure the save ends up saying
            // "everything unlocked" rather than just up to the episode that was unlocked.
            episodes.UnlockEpisode((EnumClass.Episodes)toEpisode);
            save.UpdateUnlockedEpisode(EpisodeCount);

            // Park the save on the new episode and phase too, so a level reload in between resumes the
            // same place instead of the episode that was left behind.
            EpisodesProgress progress = save.GetEpisodesProgress();
            Vector3 returnPoints = new Vector3(progress.returnPositions.x, progress.returnPositions.y, progress.returnPositions.z);
            save.UpdateEpisodeState(true, (EnumClass.Episodes)toEpisode, toPhase, progress.spawnPoints, returnPoints);
            save.SaveEpisodesProgress();

            // And put the live checkpoint index where the new episode can actually start. EpisodeSelected
            // itself never touches this - it is the one thing a mid-run pick has to do for the sticker
            // book's own behaviour to be safe here.
            SetCurrentPhase(episodes, toPhase);

            // firstRun is true because this is not coming from the sticker book's menu: the menu cleanup
            // that false triggers would touch a stale menu reference.
            episodes.EpisodeSelected((EnumClass.Episodes)toEpisode, true);

            _lastPhase = toPhase;
            _phasesSinceSwitch = 0;
            _nextSwitchAllowed = Time.unscaledTime + SwitchCooldownSeconds;
            _status = "switched to episode " + (toEpisode + 1);

            Info("Randomizer: episode " + (fromEpisode + 1) + " phase " + fromPhase + " -> episode " +
                 (toEpisode + 1) + " phase " + toPhase +
                 (toPhase != fromPhase ? " (clamped from " + fromPhase + ")" : "") + ".");
        }

        /// <summary>
        /// The safe switch: leave the running episode with the game's own "leave episode" (which tears
        /// everything down and goes home), then start the next one the way the game resumes a saved
        /// episode, which also creates the objects of the checkpoints before the one being joined.
        /// </summary>
        private static IEnumerator SafeSwitch(int toEpisode, int toPhase)
        {
            GameplayManager gm = GameManager.m_gameplayManager;
            EpisodeManager episodes = gm.m_episodeManager;

            try
            {
                GameReflection.ChangeGameState(StatesClass.GameState.SandboxState);
                SetEpisodeFlag(episodes, false);
                try { Notifications.Invoke(NotificationEvents.OnResetPlayers); }
                catch (Exception e) { Warn("Randomizer: the game's player reset failed (" + e.Message + ")."); }
                episodes.ExitEpisode();
            }
            catch (Exception e)
            {
                Warn("Randomizer: could not leave the episode. " + e);
                _switching = false;
                yield break;
            }

            // Leaving goes home, which can mean a short load.
            yield return null;
            yield return null;
            SceneLoaderManager loader = GameManager.m_sceneLoaderManager;
            while (loader.IsLoadingScene()) yield return null;
            yield return new WaitForSeconds(1f);

            try
            {
                if (GameManager.m_gameplayManager == gm) Resume(gm, episodes, toEpisode, toPhase);
            }
            catch (Exception e)
            {
                Warn("Randomizer: could not start the next episode - pick one from the sticker book. " + e);
            }

            _switching = false;
            _resync = true;
            _nextSwitchAllowed = Time.unscaledTime + SwitchCooldownSeconds;
            _status = "switched to episode " + (toEpisode + 1);
        }

        private static void Resume(GameplayManager gm, EpisodeManager episodes, int toEpisode, int toPhase)
        {
            EpisodeScriptableObject next = FindEpisode(toEpisode);
            GameManager.m_saveManager.UpdateUnlockedEpisode(EpisodeCount);
            episodes.UnlockEpisode((EnumClass.Episodes)toEpisode);

            SetEpisodeFlag(episodes, true);
            GameReflection.InvokeMostDerived(episodes, "ResetObjectsInEpisodeList");
            GameReflection.SetField(episodes, "_currentMissionPointId", 0);
            List<string> toys = GameReflection.GetField(episodes, "_toysRecolected") as List<string>;
            if (toys != null) toys.Clear();
            GameReflection.SetField(episodes, "_currenEpisode", next);
            next.CheckPointsMissionList();
            SetCurrentPhase(episodes, toPhase);
            GameReflection.SetField(episodes, "m_episodeMusic", next.m_episodeMusic);

            SaveManager save = GameManager.m_saveManager;
            EpisodesProgress progress = save.GetEpisodesProgress();
            save.UpdateEpisodeState(true, (EnumClass.Episodes)toEpisode, toPhase, progress.spawnPoints,
                new Vector3(progress.returnPositions.x, progress.returnPositions.y, progress.returnPositions.z));
            save.SaveEpisodesProgress();

            var scene = next.GetCurrentCheckPoint(toPhase).m_scene;
            Notifications.AddListener(NotificationEvents.OnFinishedLoadingScene, episodes.OnFinishedLoadingScene);
            if (!GameReflection.InvokeMostDerived(gm, "TeleportPlayersToSceneInCheckpoint", scene))
            {
                GameReflection.InvokeMostDerived(gm, "TeleportPlayersToSceneInCheckpoint", scene, EnumClass.DayTime.Morning);
            }

            // Already home: no load will happen, so finish by hand (as the game does).
            if (scene == EnumClass.Scenes.HeelerHouse)
            {
                episodes.OnFinishedLoadingScene();
                GameManager.m_sceneLoaderManager.DisableLoadingScreen();
            }
        }

        /// <summary>Newer builds also track "an episode is running" in their state machine.</summary>
        private static void SetEpisodeFlag(EpisodeManager episodes, bool running)
        {
            object fsm = GameReflection.GetField(episodes, "_fsmManager");
            Type parameters = GameReflection.FindType("Parameters");
            if (fsm == null || parameters == null) return;

            GameReflection.InvokeMostDerived(fsm, "SetGameStateParamValue", Enum.Parse(parameters, "Episode"), running);
        }

        /// <summary>Picks a random other episode that has checkpoints to load. False when there is none.</summary>
        private static bool PickEpisode(int currentEpisode, out int episode)
        {
            episode = -1;

            List<EpisodeScriptableObject> all = AllEpisodes();
            if (all == null) return false;

            List<int> candidates = new List<int>();
            for (int i = 0; i < all.Count; i++)
            {
                EpisodeScriptableObject candidate = all[i];
                if (candidate == null) continue;

                int value = (int)candidate.m_episode;
                if (value == currentEpisode) continue;
                if (MaxPhase(candidate) < 0) continue; // nothing to load in that episode
                candidates.Add(value);
            }
            if (candidates.Count == 0) return false;

            episode = candidates[UnityEngine.Random.Range(0, candidates.Count)];
            return true;
        }

        /// <summary>
        /// The last usable phase of an episode - a phase indexes that episode's checkpoint list, so an
        /// episode with N checkpoints accepts phases 0..N-1. -1 means there is nothing to load.
        /// </summary>
        private static int MaxPhase(EpisodeScriptableObject episode)
        {
            if (episode == null || episode.m_checkPointsList == null) return -1;
            return episode.m_checkPointsList.Count - 1;
        }

        private static EpisodeScriptableObject FindEpisode(int episode)
        {
            List<EpisodeScriptableObject> all = AllEpisodes();
            if (all == null) return null;

            for (int i = 0; i < all.Count; i++)
            {
                EpisodeScriptableObject candidate = all[i];
                if (candidate != null && (int)candidate.m_episode == episode) return candidate;
            }
            return null;
        }

        private static List<EpisodeScriptableObject> AllEpisodes()
        {
            GameplayManager gm = GameManager.m_gameplayManager;
            return gm != null ? gm.m_episodeScriptableObjects : null;
        }

        private static EpisodeManager EpisodeManager()
        {
            GameplayManager gm = GameManager.m_gameplayManager;
            return gm != null ? gm.m_episodeManager : null;
        }

        /// <summary>
        /// The live episode phase: the index the game is at inside the running episode's checkpoint list.
        /// Newer builds expose it as <c>CurrentCheckpoint</c>, older ones only as the private field - and the
        /// save's copy is only written at the episode's intro, so it would lag behind the real progress.
        /// Returns -1 when neither can be read.
        /// </summary>
        private static int CurrentPhase(EpisodeManager episodes)
        {
            ResolveAccessors();
            if (episodes == null) return -1;

            if (_phaseProperty != null)
            {
                object value = _phaseProperty.GetValue(episodes, null);
                if (value is int) return (int)value;
            }
            if (_phaseField != null)
            {
                object value = _phaseField.GetValue(episodes);
                if (value is int) return (int)value;
            }
            return -1;
        }

        /// <summary>The episode that is running (<c>CurrentEpisode</c> on newer builds, its field on older).</summary>
        private static EpisodeScriptableObject CurrentEpisode(EpisodeManager episodes)
        {
            ResolveAccessors();
            if (episodes == null) return null;

            if (_episodeProperty != null)
            {
                EpisodeScriptableObject episode = _episodeProperty.GetValue(episodes, null) as EpisodeScriptableObject;
                if (episode != null) return episode;
            }
            if (_episodeField != null) return _episodeField.GetValue(episodes) as EpisodeScriptableObject;
            return null;
        }

        /// <summary>
        /// Puts the game's own checkpoint index on a phase. On 0.20.3.2 - 1.0.6 that index is only a private
        /// field; newer builds also expose it as the settable <c>CurrentCheckpoint</c> property.
        /// </summary>
        private static bool SetCurrentPhase(EpisodeManager episodes, int phase)
        {
            ResolveAccessors();
            if (episodes == null) return false;

            try
            {
                if (_phaseProperty != null && _phaseProperty.CanWrite)
                {
                    _phaseProperty.SetValue(episodes, phase, null);
                    return true;
                }
                if (_phaseField != null && !_phaseField.IsInitOnly)
                {
                    _phaseField.SetValue(episodes, phase);
                    return true;
                }
            }
            catch (Exception e)
            {
                Warn("Randomizer: could not set the episode phase (" + e.Message + ").");
            }

            return false;
        }

        /// <summary>
        /// Resolves the phase / current-episode accessors once. Newer builds expose both as public
        /// properties, older ones only as private fields, and this has to compile against one and run on
        /// both - so they are looked up by reflection once, not per frame.
        /// </summary>
        private static void ResolveAccessors()
        {
            if (_accessorsResolved) return;
            _accessorsResolved = true;

            const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

            try
            {
                Type type = typeof(EpisodeManager);
                _phaseProperty = type.GetProperty("CurrentCheckpoint", Any);
                _episodeProperty = type.GetProperty("CurrentEpisode", Any);
                _phaseField = type.GetField("_currentCheckpoint", Any);
                _episodeField = type.GetField("_currenEpisode", Any);
            }
            catch (Exception e)
            {
                Warn("Randomizer: could not read the episode manager's members (" + e.Message + ").");
            }

            if (_phaseProperty == null && _phaseField == null)
            {
                Warn("Randomizer: this game version exposes no current-checkpoint member, so phases cannot be counted.");
            }
        }

        /// <summary>How many episodes the game has (4) - also the save's "everything unlocked" value.</summary>
        private static int EpisodeCount
        {
            get { return System.Enum.GetValues(typeof(EnumClass.Episodes)).Length; }
        }

        private static void Info(string message)
        {
            if (SlopModPlugin.Log != null) SlopModPlugin.Log.LogInfo(message);
        }

        private static void Warn(string message)
        {
            if (SlopModPlugin.Log != null) SlopModPlugin.Log.LogWarning(message);
        }
    }
}
