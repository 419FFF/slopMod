using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SlopMod
{
    /// <summary>
    /// Always-on runtime that drives the "Extras" game tweaks:
    ///   * Free player   - keeps every player movable even while the game locks them in place
    ///                     (the game blocks movement via <c>PlayerMovementKinematic.CanMove(false)</c> /
    ///                     <c>CanMoveWithInput(false)</c> during cutscenes, dialogs, character select...).
    ///                     Re-applied a few times a second so it wins even if the game re-locks.
    ///   * Auto-skip presentations - ends every cutscene exactly like pressing F4
    ///                     (<c>CinematicManager.SkipCinematic</c>), cuts episode title cards short the moment
    ///                     they open, trims the sticker book's unlock reveal and leaves the
    ///                     episode-finished screen (and its "you found" pop-up) through the game's own menu
    ///                     exit - see <see cref="EpisodeTools.SkipPresentation"/>.
    ///   * Reload level  - tears gameplay down and reloads the GameplayLoader scene (hotkey F7).
    ///   * Blind         - re-applied every frame while it is on, because the game rewrites the camera
    ///                     masks it depends on by itself (see <see cref="BlindMode"/>).
    ///
    /// It also keeps the "pause time" toggle (hotkey F9, <see cref="TimeTools"/>) honest: if the game
    /// resumes time by itself (a scene load or its own pause menu both set <c>Time.timeScale = 1</c>),
    /// the toggle drops back to "off" instead of showing a stale state.
    /// </summary>
    internal sealed class ExtrasRuntime : MonoBehaviour
    {
        internal static ExtrasRuntime Instance { get; private set; }

        /// <summary>"Free player" is a session-only toggle (hotkey F5).</summary>
        internal static bool FreePlayers;

        private float _nextSkipAttempt;
        private float _nextFreeReapply;
        private bool _restarting;

        internal static void EnsureExists()
        {
            if (Instance != null) return;
            GameObject go = new GameObject("SlopMod_ExtrasRuntime");
            Object.DontDestroyOnLoad(go);
            go.AddComponent<ExtrasRuntime>();
        }

        internal static void ToggleFreePlayers()
        {
            EnsureExists();
            FreePlayers = !FreePlayers;
            if (FreePlayers) EpisodeTools.SetPlayersCanMove(true);
            if (SlopModPlugin.Log != null)
            {
                SlopModPlugin.Log.LogInfo("Free player " + (FreePlayers ? "ON" : "OFF"));
            }
        }

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Object.Destroy(gameObject);
                return;
            }
            Instance = this;
            Object.DontDestroyOnLoad(gameObject);
            if (SlopModPlugin.Log != null) SlopModPlugin.Log.LogInfo("Extras runtime started.");
        }

        private void OnDestroy()
        {
            if (Instance == this && SlopModPlugin.Log != null) SlopModPlugin.Log.LogInfo("Extras runtime destroyed.");
        }

        private void Update()
        {
            float now = Time.unscaledTime;

            // Keep the "pause time" toggle (F9) honest if the game resumed time by itself.
            TimeTools.SyncWithGame();

            if (FreePlayers && now >= _nextFreeReapply)
            {
                _nextFreeReapply = now + 0.1f;
                EpisodeTools.SetPlayersCanMove(true);
            }

            // The skipper covers the whole flow now: a cutscene, the episode title card, the sticker book's
            // unlock reveal and the episode-finished screen (with the "you found" pop-up that follows it).
            // The ones that are cut from inside the game's own code only need arming here - see
            // EpisodeTools.Skipping and the prefixes in Patches.CompatPatches.
            bool skipping = SlopModPlugin.AutoSkipCutscenes != null && SlopModPlugin.AutoSkipCutscenes.Value;
            EpisodeTools.AutoSkipping = skipping;

            if (skipping && now >= _nextSkipAttempt)
            {
                if (EpisodeTools.IsPresentationOn())
                {
                    _nextSkipAttempt = now + 0.1f;
                    EpisodeTools.SkipPresentation();
                }
            }

            // Blind is re-applied every frame: the game rewrites camera masks by itself (it swaps between
            // the gameplay and the cutscene camera, and a scene load brings new cameras and canvases in).
            BlindMode.Apply();

            // The randomizer counts episode phases and swaps the episode when it has counted enough.
            RandomizerMode.Apply();
        }

        // --- reload level ---

        /// <summary>
        /// Fully reloads the current level. This mirrors the game's own "return to main menu, then
        /// Start Game" flow: drop the active GameplayManager (its OnDestroy runs
        /// UnregisterGameplayManager and tears everything down), then reload the GameplayLoader
        /// bootstrap scene in Single mode so the level is rebuilt from scratch at the current
        /// save/checkpoint.
        /// </summary>
        internal static void ReloadLevel()
        {
            EnsureExists();
            Instance.StartCoroutine(Instance.ReloadRoutine());
        }

        private IEnumerator ReloadRoutine()
        {
            SceneLoaderManager loader = GameManager.m_sceneLoaderManager;
            if (loader == null)
            {
                Warn("Reload level: no SceneLoaderManager.");
                yield break;
            }
            if (_restarting || loader.IsLoadingScene())
            {
                Warn("Reload level: a scene is already loading.");
                yield break;
            }

            Info("Reload level: restarting the current level...");

            // 1.10 and newer drive start-up with a state machine: loading the gameplay scene directly
            // leaves it half built, so go the long way round there.
            if (GameReflection.FindMethod(typeof(MainMenu), "OnOpenMenu", 0, false) != null)
            {
                _restarting = true;
                yield return RestartThroughMainMenu(loader);
                _restarting = false;
                yield break;
            }

            // Drop the current gameplay manager so the reload starts clean instead of stacking a
            // second manager (exactly what the game does when you return to the main menu).
            if (GameManager.m_gameplayManager != null)
            {
                Object.Destroy(GameManager.m_gameplayManager.gameObject);
            }

            // Let the Destroy take effect before the scene swap.
            yield return null;

            // Re-enter gameplay through the GameplayLoader bootstrap scene, exactly like "Start Game".
            loader.LoadScene(
                EnumClass.Scenes.GameplayLoader.ToString(),
                EnumClass.ScreenLoader.LoadingScreen,
                false,
                LoadSceneMode.Single,
                true,
                EnumClass.DayTime.Morning,
                null);

            GameReflection.ChangeGameState(StatesClass.GameState.SandboxState);
        }

        /// <summary>
        /// The newer builds' reload: quit to the main menu the way the pause menu does, then press Start.
        /// The episode state is noted first and written back at the menu, so leaving cannot change it.
        /// </summary>
        private static IEnumerator RestartThroughMainMenu(SceneLoaderManager loader)
        {
            SaveManager save = GameManager.m_saveManager;
            EpisodesProgress wanted = save.GetEpisodesProgress();

            TimeTools.SetPaused(false);

            GameplayManager gm = GameManager.m_gameplayManager;
            if (gm != null)
            {
                // The game only accepts "go to the main menu" from its pause menu, so open that first, as
                // a player would. Quitting from anywhere else leaves the menu half set up and the loader
                // stuck.
                float giveUp = Time.unscaledTime + 10f;
                while (!IsGamePaused(gm))
                {
                    if (Time.unscaledTime >= giveUp)
                    {
                        Warn("Reload level: the game would not pause here - nothing was reloaded.");
                        yield break;
                    }

                    PlayerController player = GameReflection.FirstPlayerController();
                    if (player != null) GameReflection.InvokeMostDerived(gm, "PauseGame", player.m_inputID);

                    float retry = Time.unscaledTime + 0.5f;
                    while (!IsGamePaused(gm) && Time.unscaledTime < retry) yield return null;
                }
                yield return null;

                // From here it is what the pause menu's "go to main menu" does.
                object pauseMenu = GameReflection.GetField(gm, "_pauseMenuController");
                if (pauseMenu != null) GameReflection.InvokeMostDerived(pauseMenu, "RemovePauseMenu");
                if (gm.m_episodeManager != null && gm.m_episodeManager.EpisodeActive()) gm.m_episodeManager.StopEpisode();
                gm.ExitGame();
                yield return null;
            }

            // Wait for the menu to have set up its Start button.
            MainMenu menu = null;
            float deadline = Time.unscaledTime + 30f;
            while (menu == null && Time.unscaledTime < deadline)
            {
                yield return null;
                if (loader.IsLoadingScene() || GameManager.m_gameplayManager != null) continue;

                MainMenu found = Object.FindObjectOfType<MainMenu>();
                if (found != null && GameReflection.GetField(found, "_startGame") != null) menu = found;
            }
            if (menu == null)
            {
                Warn("Reload level: the main menu never opened (loading=" + loader.IsLoadingScene() +
                     ", gameplay=" + (GameManager.m_gameplayManager != null) + ") - press Start yourself.");
                yield break;
            }

            yield return new WaitForSecondsRealtime(1f);

            save.UpdateUnlockedEpisode(wanted.unlockedEpisode);
            save.UpdateEpisodeState(wanted.wasEpisodeRunning, wanted.activeEpisode, wanted.episodePhase, wanted.spawnPoints,
                new Vector3(wanted.returnPositions.x, wanted.returnPositions.y, wanted.returnPositions.z));
            save.SaveEpisodesProgress();

            if (!GameReflection.InvokeMostDerived(menu, "StartGame"))
            {
                Warn("Reload level: could not start the game - press Start yourself.");
            }
        }

        private static bool IsGamePaused(GameplayManager gm)
        {
            object state = GameReflection.GetField(gm, "_gameplayState");
            return state != null && state.ToString() == "Paused";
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
