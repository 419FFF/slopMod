using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using KinematicCharacterController;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SlopMod
{
    /// <summary>
    /// Shared helpers that read/modify the save-file episode state and toggle noclip.
    ///
    /// This is the port of <c>DynamicDebugOverlay.ModifyEpisodeData</c>,
    /// <c>TriggerNativeNoclipToggle</c> and <c>GetNoclipStatusString</c>. Unlike the original it
    /// prefers the game's public API (UpdateEpisodeState / UpdateUnlockedEpisode) and only falls
    /// back to cached reflection for the members that have no public setter.
    /// </summary>
    internal static class EpisodeTools
    {
        // --- cached reflection (original used un-cached FieldInfo lookups every call) ---
        private static FieldInfo _gameProgressField;
        private static FieldInfo _episodesProgressField;
        private static FieldInfo _modifiedDataField;
        private static FieldInfo _ignoreCollidersField;

        private static FieldInfo GameProgressField
        {
            get
            {
                if (_gameProgressField == null) _gameProgressField = AccessTools.Field(typeof(SaveManager), "_gameProgress");
                return _gameProgressField;
            }
        }

        private static FieldInfo EpisodesProgressField
        {
            get
            {
                if (_episodesProgressField == null) _episodesProgressField = AccessTools.Field(typeof(GameProgressData), "episodesProgress");
                return _episodesProgressField;
            }
        }

        private static FieldInfo ModifiedDataField
        {
            get
            {
                if (_modifiedDataField == null) _modifiedDataField = AccessTools.Field(typeof(SaveManager), "_modifiedData");
                return _modifiedDataField;
            }
        }

        private static FieldInfo IgnoreCollidersField
        {
            get
            {
                if (_ignoreCollidersField == null) _ignoreCollidersField = AccessTools.Field(typeof(PlayerMovementKinematic), "_ignoreAllCollidersButGround");
                return _ignoreCollidersField;
            }
        }

        // EnumClass.Episodes has exactly four members (Episode1..Episode4).
        private static int EpisodeCount
        {
            get { return Enum.GetValues(typeof(EnumClass.Episodes)).Length; }
        }

        internal static bool HasSave
        {
            get { return GameManager.m_saveManager != null; }
        }

        internal static EpisodesProgress GetProgress()
        {
            SaveManager sm = GameManager.m_saveManager;
            return sm != null ? sm.GetEpisodesProgress() : default(EpisodesProgress);
        }

        // --- episode editing (feature: ModifyEpisodeData) ---

        internal static void AdjustUnlockedEpisode(int delta)
        {
            SaveManager sm = GameManager.m_saveManager;
            if (sm == null) return;

            EpisodesProgress p = sm.GetEpisodesProgress();
            // 0..EpisodeCount (EpisodeCount == "all unlocked").
            int value = Mathf.Clamp(p.unlockedEpisode + delta, 0, EpisodeCount);
            sm.UpdateUnlockedEpisode(value);
        }

        internal static void AdjustActiveEpisode(int delta)
        {
            SaveManager sm = GameManager.m_saveManager;
            if (sm == null) return;

            EpisodesProgress p = sm.GetEpisodesProgress();
            int value = Mathf.Clamp((int)p.activeEpisode + delta, 0, EpisodeCount - 1);
            Commit(sm, p, p.unlockedEpisode, value, p.episodePhase, p.wasEpisodeRunning, p.allEpisodesCompleted);
        }

        internal static void AdjustPhase(int delta)
        {
            SaveManager sm = GameManager.m_saveManager;
            if (sm == null) return;

            EpisodesProgress p = sm.GetEpisodesProgress();
            int value = Mathf.Max(0, p.episodePhase + delta);
            Commit(sm, p, p.unlockedEpisode, (int)p.activeEpisode, value, p.wasEpisodeRunning, p.allEpisodesCompleted);
        }

        internal static void ToggleRunning()
        {
            SaveManager sm = GameManager.m_saveManager;
            if (sm == null) return;

            EpisodesProgress p = sm.GetEpisodesProgress();
            Commit(sm, p, p.unlockedEpisode, (int)p.activeEpisode, p.episodePhase, !p.wasEpisodeRunning, p.allEpisodesCompleted);
        }

        internal static void ToggleAllCompleted()
        {
            SaveManager sm = GameManager.m_saveManager;
            if (sm == null) return;

            EpisodesProgress p = sm.GetEpisodesProgress();
            Commit(sm, p, p.unlockedEpisode, (int)p.activeEpisode, p.episodePhase, p.wasEpisodeRunning, !p.allEpisodesCompleted);
        }

        internal static void EndCurrentCheckpoint()
        {
            GameplayManager gm = GameManager.m_gameplayManager;
            if (gm == null || gm.m_episodeManager == null) return;

            // EndCurrentCheckPoint() dereferences the current checkpoint, so guard against running it
            // when no episode is active (otherwise it throws a NullReferenceException).
            if (!gm.m_episodeManager.EpisodeActive()) return;

            gm.m_episodeManager.EndCurrentCheckPoint();
        }

        // --- cutscene (feature: end the current cinematic) ---

        internal static bool IsCutscenePlaying()
        {
            GameplayManager gm = GameManager.m_gameplayManager;
            return gm != null && gm.m_cinematicManager != null && gm.m_cinematicManager.IsCinematicPlaying();
        }

        /// <summary>
        /// A skip is wanted: set every frame from the auto-skip toggle by <see cref="ExtrasRuntime"/>.
        /// </summary>
        private static bool _autoSkipping;

        /// <summary>Until this time a manual skip (F4) is still acting, so the always-on prefixes can help.</summary>
        private static float _manualSkipUntil;

        private static bool _revealAnnounced;

        /// <summary>Whether the auto-skip toggle is on.</summary>
        internal static bool AutoSkipping
        {
            get { return _autoSkipping; }
            set { _autoSkipping = value; }
        }

        /// <summary>
        /// True while a skip is wanted: the auto-skip toggle is on, or a manual skip was asked for in the
        /// last couple of seconds. The Harmony prefixes that cut the title card and the sticker book reveal
        /// read this, so a skip asked for while one of those is already up still cuts it.
        /// </summary>
        internal static bool Skipping
        {
            get { return _autoSkipping || Time.unscaledTime <= _manualSkipUntil; }
        }

        /// <summary>
        /// Ends whatever is on: the cutscene, the episode-finished screen, or its "you found a piece of the
        /// map" pop-up. Returns false when there was nothing it could end - a title card or a sticker book
        /// reveal is cut from inside the game's own code, which this only arms.
        /// </summary>
        internal static bool SkipPresentation()
        {
            _manualSkipUntil = Time.unscaledTime + 2f;

            GameplayManager gm = GameManager.m_gameplayManager;
            if (gm == null) return false;

            if (gm.m_cinematicManager != null && gm.m_cinematicManager.IsCinematicPlaying())
            {
                gm.m_cinematicManager.SkipCinematic();
                LogInfo("Cutscene skipped.");
                return true;
            }

            if (IsStickerRevealOn())
            {
                if (!_revealAnnounced)
                {
                    _revealAnnounced = true;
                    LogInfo("Sticker book reveal: skipping.");
                }
                return true;
            }
            _revealAnnounced = false;

            return SkipEndScreen();
        }

        /// <summary>
        /// The feedback when a skip was asked for and nothing was there to end. A title card is the one
        /// thing that cannot be cut once it has opened, so it says why instead of looking like a dead key.
        /// </summary>
        internal static void ReportNothingToSkip()
        {
            if (IsIntroOn())
            {
                LogInfo("Title card: a card that is already playing has to finish - the auto-skip toggle cuts " +
                        "title cards the moment they open.");
                return;
            }

            LogInfo("Nothing to skip (no cutscene, title card, sticker book reveal or finished screen is up).");
        }

        // --- episode title card (the narrated "Episode N: ..." splash) ---

        internal static bool IsIntroOn()
        {
            GameplayManager gm = GameManager.m_gameplayManager;
            return gm != null && gm.m_episodeIntroController != null && gm.m_episodeIntroController.IsOnIntro();
        }

        // --- sticker book reveal (the "here is your new sticker" sequence) ---

        private static float _revealSeenUntil;

        /// <summary>
        /// Reports that the sticker book's unlock reveal is on screen. The prefix that trims the reveal's
        /// own waits calls this every time it runs, which is how the polling loop and the F1 monitor know
        /// it is there.
        /// </summary>
        internal static void NoteStickerReveal()
        {
            _revealSeenUntil = Time.unscaledTime + 0.5f;
        }

        internal static bool IsStickerRevealOn()
        {
            return Time.unscaledTime < _revealSeenUntil;
        }

        /// <summary>
        /// Silences whatever is being narrated: the voice line and the subtitle that goes with it. The game
        /// starts both just before the waits the skipper trims, so they have to be stopped or they keep
        /// talking over the gameplay that carries on.
        /// </summary>
        internal static void StopNarration()
        {
            try
            {
                GameplayManager gm = GameManager.m_gameplayManager;
                SubtitleManager subtitles = gm != null ? gm.m_subtitleManager : null;
                if (subtitles != null) subtitles.StopPlayingText();

                AudioManager audio = GameManager.m_audioManager;
                if (audio != null) audio.StopAllVoiceOverInstances();
            }
            catch (Exception e)
            {
                LogWarning("Stopping the narration failed: " + e.Message);
            }
        }

        // --- episode-finished screen (the unlock screen with the Continue button, and its pop-up) ---

        private static bool _endScreenFired;
        private static bool _popUpFired;

        /// <summary>True while any part of the episode-finished flow is up and the game is listening for it.</summary>
        internal static bool IsEndScreenOpen()
        {
            return IsEndMenuOpen(FindEndEpisodeMenu()) || IsRewardPopUpOpen();
        }

        /// <summary>True while anything the skipper can end is on screen (keeps the polling loop idle).</summary>
        internal static bool IsPresentationOn()
        {
            return IsCutscenePlaying() || IsIntroOn() || IsEndScreenOpen() || IsStickerRevealOn();
        }

        /// <summary>Short label for the F1 monitor's presentation line.</summary>
        internal static string DescribePresentation()
        {
            if (IsCutscenePlaying()) return "PLAYING";
            if (IsIntroOn()) return "title card";
            if (IsEndScreenOpen()) return "episode-finished screen";
            if (IsStickerRevealOn()) return "sticker book reveal";
            return "none";
        }

        /// <summary>
        /// Ends the episode-finished flow: the unlock screen, or the "you found a piece of the map" pop-up
        /// that follows it. Whichever is up is left through the game's own menu exit - exactly the call its
        /// own Continue / close path finishes with - after the waiting (the animation coroutines) has been
        /// stopped and the narration silenced, so the episode carries on as if the screen had been played
        /// through and dismissed.
        /// </summary>
        internal static bool SkipEndScreen()
        {
            EndEpisodeMenuController menu = FindEndEpisodeMenu();

            if (IsEndMenuOpen(menu))
            {
                if (!_endScreenFired && FinishMenu(menu, "Episode-finished screen")) _endScreenFired = true;
                return true;
            }
            _endScreenFired = false;

            Component popUp = FindRewardPopUp(menu);
            if (popUp != null && popUp.gameObject.activeInHierarchy)
            {
                if (!_popUpFired && FinishMenu(popUp, "You-found pop-up"))
                {
                    _popUpFired = true;
                    RestoreGameplayUI();
                }
                return true;
            }
            _popUpFired = false;

            return false;
        }

        /// <summary>
        /// Leaves a menu the way the game does. Each of these screens ends its own Continue / close path
        /// with its (protected) <c>ExitMenu</c>, which fires the state machine's exit trigger, and then
        /// runs the rest of its teardown in <c>OnCloseMenu</c> - so that is the call made here, with the
        /// screen's own timers stopped first. Returns true once the screen has been asked to leave.
        ///
        /// Older builds (0.20.3.2 - 1.0.6) have no state-machine menus: there the press goes to the game's
        /// own close handler, and only once the game has finished its open animation and attached it - so
        /// nothing is stopped early on those, and this simply retries until the game is ready.
        /// </summary>
        private static bool FinishMenu(Component menu, string label)
        {
            if (GameReflection.HasMostDerived(menu, "ExitMenu", 0))
            {
                StopPresentation(menu);
                // No arguments: anything after the name is passed to the method, not an argument count.
                if (!GameReflection.InvokeMostDerived(menu, "ExitMenu")) return false;
                LogInfo(label + ": skipped - the game carries on as if it had been dismissed.");
                return true;
            }

            GameplayManager gm = GameManager.m_gameplayManager;
            if (gm == null) return false;

            System.Collections.IList attached =
                GameReflection.GetField(gm.m_episodeManager, "_actionsAttachedToEndMenu") as System.Collections.IList;
            if (attached == null || attached.Count == 0) return false;

            StopNarration();
            GameReflection.InvokeQuiet(gm.m_episodeManager, "OnPlayerClosedEndMenu",
                                       default(UnityEngine.InputSystem.InputAction.CallbackContext));
            LogInfo(label + ": skipped (this game version's own close path).");
            return true;
        }

        /// <summary>
        /// Ends a presentation's own timers and sound before it is left: its coroutines (the animation and
        /// voice-over waits) are stopped and the narration is silenced, so nothing is left running or
        /// waiting behind the skip.
        /// </summary>
        private static void StopPresentation(Component menu)
        {
            MonoBehaviour behaviour = menu as MonoBehaviour;
            if (behaviour != null) behaviour.StopAllCoroutines();
            StopNarration();
        }

        /// <summary>
        /// The "you found" pop-up's own close path asks the gameplay UI to re-check whether the HUD should
        /// be showing; doing it here keeps the HUD right when the pop-up is dismissed early.
        /// </summary>
        private static void RestoreGameplayUI()
        {
            object ui = GameReflection.GetField(GameManager.m_gameplayManager, "m_gameplayUIController");
            if (ui != null) GameReflection.InvokeQuiet(ui, "UpdateUIVisibility");
        }

        private static bool IsEndMenuOpen(EndEpisodeMenuController menu)
        {
            return menu != null && menu.gameObject.activeInHierarchy &&
                   menu.m_state == EnumClass.EndEpisodeMenuState.EndMenu;
        }

        private static bool IsRewardPopUpOpen()
        {
            Component popUp = FindRewardPopUp(FindEndEpisodeMenu());
            return popUp != null && popUp.gameObject.activeInHierarchy;
        }

        /// <summary>
        /// The pop-up that follows the unlock screen ("you found a piece of the map"). It is a field of the
        /// end screen on newer builds; the pop-up older ones have belongs to the tutorial flow and is left
        /// alone.
        /// </summary>
        private static Component FindRewardPopUp(EndEpisodeMenuController menu)
        {
            if (menu == null) return null;
            return GameReflection.GetField(menu, "_popUpController") as Component;
        }

        private static EndEpisodeMenuController FindEndEpisodeMenu()
        {
            GameplayManager gm = GameManager.m_gameplayManager;
            return gm != null ? gm.m_endEpisodeMenu : null;
        }

        // --- sticker book (feature: open it anywhere) ---

        internal static bool IsStickerBookOpen()
        {
            GameplayManager gm = GameManager.m_gameplayManager;
            return gm != null && gm.m_stickerManager != null &&
                   GameReflection.InvokeBool(gm.m_stickerManager, "IsMenuOpen");
        }

        /// <summary>
        /// Opens (or closes) the sticker book from anywhere - normally this is only reachable from the
        /// bedroom.
        ///
        /// The API changed between game versions: 0.20.3.2-1.0.6 expose
        /// <c>StickerManager.OpenMenu(int playerId, bool, bool)</c> + <c>CloseMenu()</c>, while
        /// 1.0.10(65)C replaced them with <c>OpenMenu(PlayerController)</c> and drives closing through
        /// its menu state machine (there is no CloseMenu). Both are called through reflection so a single
        /// DLL works on either version.
        /// </summary>
        internal static void ToggleStickerBook()
        {
            GameplayManager gm = GameManager.m_gameplayManager;
            if (gm == null || gm.m_stickerManager == null)
            {
                if (SlopModPlugin.Log != null) SlopModPlugin.Log.LogWarning("Sticker book unavailable (no active gameplay).");
                return;
            }

            object stickerManager = gm.m_stickerManager;

            if (GameReflection.InvokeBool(stickerManager, "IsMenuOpen"))
            {
                if (GameReflection.Has(stickerManager, "CloseMenu", 0))
                {
                    GameReflection.Invoke(stickerManager, "CloseMenu");
                    if (SlopModPlugin.Log != null) SlopModPlugin.Log.LogInfo("Sticker book closed.");
                }
                else if (CloseStickerBookMenu(stickerManager))
                {
                    if (SlopModPlugin.Log != null) SlopModPlugin.Log.LogInfo("Sticker book closed.");
                }
                else if (SlopModPlugin.Log != null)
                {
                    SlopModPlugin.Log.LogWarning("Could not close the sticker book - use the in-game back button.");
                }
                return;
            }

            PlayerController player = GameReflection.FirstPlayerController();
            if (player == null)
            {
                if (SlopModPlugin.Log != null) SlopModPlugin.Log.LogWarning("Sticker book unavailable (no active player).");
                return;
            }

            if (GameReflection.Has(stickerManager, "OpenMenu", 3))
            {
                GameReflection.Invoke(stickerManager, "OpenMenu", player.m_inputID, false, false);
            }
            else if (GameReflection.Has(stickerManager, "OpenMenu", 1))
            {
                GameReflection.Invoke(stickerManager, "OpenMenu", player);
            }
            else
            {
                if (SlopModPlugin.Log != null) SlopModPlugin.Log.LogWarning("StickerManager.OpenMenu not found on this game version.");
                return;
            }

            if (SlopModPlugin.Log != null) SlopModPlugin.Log.LogInfo("Sticker book opened.");
        }

        /// <summary>
        /// 1.10A and newer have no <c>StickerManager.CloseMenu</c>: the book is a state-machine menu, so it
        /// is left the way its own back button leaves it.
        /// </summary>
        private static bool CloseStickerBookMenu(object stickerManager)
        {
            GameObject root = GameReflection.GetField(stickerManager, "_stickerMenu") as GameObject;
            Type menuType = GameReflection.FindType("StickerBookMenu");
            if (root == null || menuType == null) return false;

            Component menu = root.GetComponentInChildren(menuType, true);
            return menu != null && GameReflection.InvokeMostDerived(menu, "ExitMenu");
        }

        internal static void Save()
        {
            SaveManager sm = GameManager.m_saveManager;
            if (sm != null) sm.SaveEpisodesProgress();
        }

        /// <summary>
        /// Mirrors the legacy ModifyEpisodeData exactly: it calls UpdateEpisodeState for the fields
        /// that API owns and then writes the *whole* episodesProgress struct (unlockedEpisode,
        /// activeEpisode, episodePhase, wasEpisodeRunning, allEpisodesCompleted) back through
        /// reflection. The legacy version did this so that the "Running State" / "All Completed"
        /// toggles persist - writing only some fields left wasEpisodeRunning unchanged.
        /// </summary>
        private static void Commit(SaveManager sm, EpisodesProgress original, int unlocked, int active, int phase, bool running, bool allCompleted)
        {
            EnumClass.Episodes activeEpisode = (EnumClass.Episodes)active;
            Vector3 returnPoints = new Vector3(original.returnPositions.x, original.returnPositions.y, original.returnPositions.z);

            sm.UpdateEpisodeState(running, activeEpisode, phase, original.spawnPoints, returnPoints); // also marks dirty [2]

            FieldInfo gpField = GameProgressField;
            FieldInfo epField = EpisodesProgressField;
            if (gpField == null || epField == null) return;

            // GameProgressData is a struct -> get the boxed value, mutate it and write it back.
            object gp = gpField.GetValue(sm);
            if (gp == null) return;

            EpisodesProgress ep = (EpisodesProgress)epField.GetValue(gp);
            ep.unlockedEpisode = unlocked;
            ep.activeEpisode = activeEpisode;
            ep.episodePhase = phase;
            ep.wasEpisodeRunning = running;
            ep.allEpisodesCompleted = allCompleted;
            epField.SetValue(gp, ep);
            gpField.SetValue(sm, gp);

            bool[] modified = ModifiedDataField.GetValue(sm) as bool[];
            if (modified != null && modified.Length > 2) modified[2] = true; // CachedElements.Episodes
        }

        // --- noclip (feature: TriggerNativeNoclipToggle / GetNoclipStatusString) ---

        internal static string GetNoclipStatus()
        {
            FieldInfo field = IgnoreCollidersField;
            if (field == null) return "n/a";

            List<PlayerMovementKinematic> movements = FindPlayerMovements();
            if (movements.Count == 0) return "n/a";

            for (int i = 0; i < movements.Count; i++)
            {
                if ((bool)field.GetValue(movements[i])) return "ENABLED";
            }
            return "DISABLED";
        }

        internal static void ToggleNoclip()
        {
            FieldInfo field = IgnoreCollidersField;
            if (field == null) return;

            List<PlayerMovementKinematic> movements = FindPlayerMovements();
            if (movements.Count == 0)
            {
                if (SlopModPlugin.Log != null) SlopModPlugin.Log.LogWarning("No PlayerMovementKinematic found - noclip unavailable.");
                return;
            }

            bool anyEnabled = false;
            for (int i = 0; i < movements.Count; i++)
            {
                if ((bool)field.GetValue(movements[i])) { anyEnabled = true; break; }
            }

            bool enable = !anyEnabled;
            for (int i = 0; i < movements.Count; i++)
            {
                // Use the game's own noclip API (it also clears the nav-mesh-jump flag, like the
                // legacy mod's on-field toggle but through the public methods).
                if (enable) movements[i].IgnoreAllColliders();
                else movements[i].DisableIgnoreAllColliders();
            }

            if (SlopModPlugin.Log != null)
            {
                SlopModPlugin.Log.LogInfo("Noclip " + (enable ? "ENABLED" : "DISABLED") + " (" + movements.Count + " player(s))");
            }
        }

        // --- free player (release the game's movement lock) ---

        /// <summary>
        /// Sets the game's own movement lock on every active player. The game locks the player in
        /// place with <c>CanMove(false)</c> / <c>CanMoveWithInput(false)</c>; passing <c>true</c>
        /// releases them.
        /// </summary>
        internal static void SetPlayersCanMove(bool canMove)
        {
            List<PlayerMovementKinematic> movements = FindPlayerMovements();
            for (int i = 0; i < movements.Count; i++)
            {
                movements[i].CanMove(canMove);
                movements[i].CanMoveWithInput(canMove);
            }
        }

        /// <summary>
        /// Collects the movement controller of EVERY active player. The legacy mod toggled all active
        /// PlayerControllers (matching the component by name via a child search); toggling only the
        /// first one (via GetComponent) is why noclip did not work properly.
        /// </summary>
        private static List<PlayerMovementKinematic> FindPlayerMovements()
        {
            List<PlayerMovementKinematic> result = new List<PlayerMovementKinematic>();

            GameplayManager gm = GameManager.m_gameplayManager;
            if (gm != null && gm.m_playerControllers != null)
            {
                for (int i = 0; i < gm.m_playerControllers.Length; i++)
                {
                    PlayerController pc = gm.m_playerControllers[i];
                    if (pc == null || !pc.gameObject.activeInHierarchy) continue;
                    PlayerMovementKinematic pm = pc.GetComponentInChildren<PlayerMovementKinematic>(true);
                    if (pm != null && !result.Contains(pm)) result.Add(pm);
                }
            }

            if (result.Count == 0)
            {
                // Fallback for odd scene states (menu, transitions): scan like the legacy mod.
                PlayerMovementKinematic[] all = UnityEngine.Object.FindObjectsOfType<PlayerMovementKinematic>();
                for (int i = 0; i < all.Length; i++)
                {
                    if (all[i] != null && all[i].gameObject.activeInHierarchy) result.Add(all[i]);
                }
            }
            return result;
        }

        // --- practice mode: jump straight into a chosen episode / phase ---

        internal const int PracticeEpisodePhase = 51;   // Episode 4 - the trash area of The Creek
        internal const int PracticeE1EpisodePhase = 26; // Episode 1

        /// <summary>
        /// True under the same conditions the Episode 4 trash counter appears: the active save is on
        /// Episode 4 and the loaded scene is The Creek.
        /// </summary>
        internal static bool IsTrashScene()
        {
            SaveManager sm = GameManager.m_saveManager;
            if (sm == null) return false;

            EpisodesProgress progress = sm.GetEpisodesProgress();
            if (progress.activeEpisode != EnumClass.Episodes.Episode4) return false;
            return SceneManager.GetActiveScene().name == EnumClass.Scenes.TheCreek.ToString();
        }

        /// <summary>
        /// "PRACTICE EXTENDED": wipes the save, parks it at Episode 4 / phase 51 and loads the level.
        /// </summary>
        internal static void StartPracticeExtended()
        {
            StartPractice(EnumClass.Episodes.Episode4, PracticeEpisodePhase, "extended");
        }

        /// <summary>
        /// "PRACTICE E1 JUMP": wipes the save, parks it at Episode 1 / phase 26 and loads the level.
        /// </summary>
        internal static void StartPracticeE1Jump()
        {
            StartPractice(EnumClass.Episodes.Episode1, PracticeE1EpisodePhase, "E1 jump");
        }

        /// <summary>
        /// Wipes the save, writes a fresh slot parked at <paramref name="episode"/> /
        /// <paramref name="phase"/> and restarts the level (the main menu Start Game / F7 flow).
        /// </summary>
        private static void StartPractice(EnumClass.Episodes episode, int phase, string label)
        {
            SaveManager sm = GameManager.m_saveManager;
            if (sm == null)
            {
                LogInfo("Practice " + label + ": no SaveManager.");
                return;
            }

            LogInfo("Practice " + label + ": clearing the save, starting " + episode + " phase " + phase + "...");

            // 1. Clear the save.
            SaveManager.DeleteAll();

            // 2. Fresh slot 1 in memory, parked at the practice state.
            sm.LoadAllProgress(1);
            ApplyPracticeState(sm, episode, phase);
            sm.SaveEpisodesProgress(); // persists the slot and marks it as used

            // 3. Start the level (the main menu's Start Game / F7 reload flow).
            ExtrasRuntime.ReloadLevel();
        }

        /// <summary>
        /// Restarts the level in the practice state matching the currently-active practice episode
        /// (Episode 1 -> phase 26, Episode 4 -> phase 51). Safe to bind to a hotkey while practising.
        /// </summary>
        internal static void RestartPracticeLevel()
        {
            SaveManager sm = GameManager.m_saveManager;
            if (sm == null) return;

            EpisodesProgress p = sm.GetEpisodesProgress();
            EnumClass.Episodes episode;
            int phase;
            if (p.activeEpisode == EnumClass.Episodes.Episode1)
            {
                episode = EnumClass.Episodes.Episode1;
                phase = PracticeE1EpisodePhase;
            }
            else if (p.activeEpisode == EnumClass.Episodes.Episode4)
            {
                episode = EnumClass.Episodes.Episode4;
                phase = PracticeEpisodePhase;
            }
            else
            {
                LogInfo("Practice restart ignored (active episode is not a practice episode).");
                return;
            }

            LogInfo("Practice restart: reloading " + episode + " phase " + phase + "...");
            ApplyPracticeState(sm, episode, phase);
            sm.SaveEpisodesProgress();
            ExtrasRuntime.ReloadLevel();
        }

        private static void ApplyPracticeState(SaveManager sm, EnumClass.Episodes episode, int phase)
        {
            EpisodesProgress p = sm.GetEpisodesProgress();
            Vector3 returnPoints = new Vector3(p.returnPositions.x, p.returnPositions.y, p.returnPositions.z);
            sm.UpdateUnlockedEpisode(EpisodeCount); // 4 == everything unlocked
            sm.UpdateEpisodeState(true, episode, phase, p.spawnPoints, returnPoints);
        }

        private static void LogInfo(string message)
        {
            if (SlopModPlugin.Log != null) SlopModPlugin.Log.LogInfo(message);
        }

        private static void LogWarning(string message)
        {
            if (SlopModPlugin.Log != null) SlopModPlugin.Log.LogWarning(message);
        }

        // --- Episode 4 "throw the trash into the bag" counter (The Creek) ---

        private static int _trashBagCount = -1;
        private static int _trashBagTotal;
        private static float _trashBagNextCheck;

        /// <summary>
        /// While in Episode 4 and the loaded scene is The Creek, reports how many items are in the
        /// trash bag (<c>TrashBag.count</c>) and the total number of trash points. Returns false
        /// anywhere else.
        /// </summary>
        internal static bool TryGetTrashBagCounter(out int count, out int total)
        {
            count = 0;
            total = 0;

            if (!IsTrashScene()) return false;

            float now = Time.unscaledTime;
            if (now >= _trashBagNextCheck)
            {
                _trashBagNextCheck = now + 0.5f;

                TrashBag bag = FindTrashBag();

                if (bag != null)
                {
                    _trashBagCount = bag.count;
                    _trashBagTotal = bag.m_trashPoints != null ? bag.m_trashPoints.Length : 0;
                }
                else
                {
                    _trashBagCount = -1;
                }
            }

            if (_trashBagCount < 0) return false;
            count = _trashBagCount;
            total = _trashBagTotal;
            return true;
        }

        /// <summary>
        /// Sets <c>TrashBag.count</c> by hand (the Episode 4 practice bin). Returns false when not in the
        /// trash scene or when no bag is loaded. The change is purely in-memory for the current session.
        /// </summary>
        internal static bool TrySetTrashCount(int value)
        {
            if (!IsTrashScene()) return false;

            TrashBag bag = FindTrashBag();
            if (bag == null) return false;

            bag.count = Mathf.Max(0, value);
            _trashBagCount = bag.count;
            _trashBagTotal = bag.m_trashPoints != null ? bag.m_trashPoints.Length : 0;
            _trashBagNextCheck = Time.unscaledTime + 0.5f; // keep our cached value for the next poll
            LogInfo("Trash count set to " + bag.count + " / " + _trashBagTotal + ".");
            return true;
        }

        private static TrashBag FindTrashBag()
        {
            TrashBag[] found = UnityEngine.Object.FindObjectsOfType<TrashBag>(true);
            return (found != null && found.Length > 0) ? found[0] : null;
        }
    }
}
