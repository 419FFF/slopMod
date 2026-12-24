using UnityEngine;
using UnityEngine.InputSystem;

namespace SlopMod
{
    /// <summary>
    /// Runtime port of the legacy <c>DynamicDebugOverlay</c> MonoBehaviour.
    ///
    /// UI fixes over the original:
    ///   * a semi-transparent backdrop behind the monitor text (it used to be unreadable green-on-gameplay);
    ///   * the toolbox is an auto-sized/scrollable GUILayout window instead of fixed rects that could clip;
    ///   * noclip status no longer performs a full scene scan every OnGUI event.
    ///
    /// The component is created once (DontDestroyOnLoad) via <see cref="EnsureExists"/>.
    /// </summary>
    internal sealed class DebugOverlay : MonoBehaviour
    {
        internal static DebugOverlay Instance { get; private set; }

        private const int ToolboxWindowId = 0x51A70001;

        private bool _monitorVisible;
        private bool _toolboxVisible;
        private Rect _toolboxRect = new Rect(40f, 40f, 340f, 400f);

        // The window is resizable: these are the CONTENT size constraints handed to GUILayout.Window every
        // frame, and the grip in the bottom-right corner changes them (see HandleWindowResize). They are
        // kept apart from _toolboxRect so reading the window rect back cannot feed window growth.
        private const float MinToolboxWidth = 300f;
        private const float MinToolboxHeight = 140f;
        private const float MaxToolboxWidth = 900f;
        private const float MaxToolboxHeight = 1600f;
        private float _toolboxContentWidth = 380f;
        private float _toolboxContentHeight = 400f;
        private int _tab;
        private Vector2 _scrollPosition;
        private string _trashCountInput = "";
        private string _randomizerPhasesInput = RandomizerMode.DefaultEveryPhases.ToString();
        private string _positionX = "";
        private string _positionY = "";
        private string _positionZ = "";
        private bool _categoriesOpen = true;
        private bool _displayOpen = true;
        private bool _frequencyOpen;
        private bool _overlapOpen = true;
        private bool[] _categoryOpen;

        private static readonly string[] TabNames = { "World", "Player", "Episode", "Extras", "About" };

        private GUIStyle _monitorStyle;
        private bool _stylesReady;

        internal static void EnsureExists()
        {
            if (Instance != null) return;
            GameObject go = new GameObject("SlopMod_DebugOverlay");
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.AddComponent<DebugOverlay>();
        }

        internal static void DestroyInstance()
        {
            if (Instance == null) return;
            UnityEngine.Object.Destroy(Instance.gameObject);
            Instance = null;
        }

        internal static void ToggleMonitor()
        {
            EnsureExists();
            Instance._monitorVisible = !Instance._monitorVisible;
        }

        internal static void ToggleToolbox()
        {
            EnsureExists();
            Instance._toolboxVisible = !Instance._toolboxVisible;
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
        }

        private void Update()
        {
            // Auto-skip, the randomizer, frame stepping and throw timing all depend on these.
            ExtrasRuntime.EnsureExists();
            ThrowWindowIndicator.EnsureExists();

            // Gamepad: mirror the F8 practice-restart hotkey on the "View" button (Xbox View,
            // PlayStation Share/Create, Switch Minus -> Gamepad.selectButton on every layout).
            // Read before the keyboard check so it also works with no keyboard attached.
            Gamepad pad = Gamepad.current;
            if (pad != null && pad.selectButton.wasPressedThisFrame) EpisodeTools.RestartPracticeLevel();

            Keyboard kb = Keyboard.current;
            if (kb == null) return;

            if (kb.f1Key.wasPressedThisFrame) _monitorVisible = !_monitorVisible;
            if (kb.f2Key.wasPressedThisFrame) _toolboxVisible = !_toolboxVisible;
            if (kb.f3Key.wasPressedThisFrame) EpisodeTools.ToggleStickerBook();
            if (kb.f4Key.wasPressedThisFrame) SkipPresentation();
            if (kb.f5Key.wasPressedThisFrame) ExtrasRuntime.ToggleFreePlayers();
            if (kb.f6Key.wasPressedThisFrame) FreeCam.Toggle();
            if (kb.f7Key.wasPressedThisFrame) ExtrasRuntime.ReloadLevel();
            if (kb.f8Key.wasPressedThisFrame) EpisodeTools.RestartPracticeLevel();
            if (kb.f9Key.wasPressedThisFrame) TimeTools.Toggle();
            if (kb.f10Key.wasPressedThisFrame) EpisodeTools.ToggleNoclip();
            if (kb.f11Key.wasPressedThisFrame) TimeTools.CycleSpeed();
            if (kb.periodKey.wasPressedThisFrame) TimeTools.StepFrame();
            if (kb.tKey.wasPressedThisFrame) WorldDebugView.ToggleTriggers();
            if (kb.cKey.wasPressedThisFrame) WorldDebugView.ToggleColliders();

            if (EpisodeTools.HasSave)
            {
                if (kb.pageUpKey.wasPressedThisFrame) EpisodeTools.EndCurrentCheckpoint();
                if (kb.pageDownKey.wasPressedThisFrame) EpisodeTools.AdjustPhase(-1);
            }
        }

        /// <summary>
        /// F4 ("skip what is on screen"): ends the cutscene, or the episode-finished screen. It says so when
        /// there was nothing to end - including the title-card case, because a card that is already playing
        /// can only be cut before it opens, which is what the auto-skip toggle arms.
        /// </summary>
        private static void SkipPresentation()
        {
            if (!EpisodeTools.SkipPresentation()) EpisodeTools.ReportNothingToSkip();
        }

        private void EnsureStyles()
        {
            if (_stylesReady) return;

            _monitorStyle = new GUIStyle(GUI.skin.label);
            _monitorStyle.fontSize = 14;
            _monitorStyle.normal.textColor = Color.green;

            _stylesReady = true;
        }

        private void OnGUI()
        {
            EnsureStyles();
            if (_monitorVisible) DrawMonitor();
            if (_toolboxVisible)
            {
                // Draggable window - move it by its title bar or the grab strip at the top, resize it from
                // the bottom-right corner. The page content scrolls instead of running off the screen.
                _toolboxRect = GUILayout.Window(
                    ToolboxWindowId, _toolboxRect, DrawToolbox,
                    "slopMod v" + SlopModPlugin.PluginVersion + " (F2 to hide)",
                    GUILayout.Width(_toolboxContentWidth),
                    GUILayout.Height(_toolboxContentHeight));

                HandleWindowResize();
            }
        }

        /// <summary>Draws a translucent panel behind text (the old GUIStyle backdrop didn't render).</summary>
        private static void DrawBackdrop(Rect rect)
        {
            Color previous = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.65f);
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = previous;
        }

        private void DrawMonitor()
        {
            const float width = 460f;
            // Headroom for every optional line (sticker book, player position, trash, throw window,
            // trigger overlaps, blind mode, randomizer): the panel is a fixed-size backdrop, and the last
            // line used to spill past its bottom.
            float lines = EpisodeTools.HasSave ? 18f : 2f;

            // Anchored to the BOTTOM-LEFT corner. Drawn inside a group, so every child rect below uses
            // group-local coordinates.
            const float panelX = 12f;
            float height = 34f + lines * 22f;
            float panelY = Mathf.Max(12f, Screen.height - height - 12f);

            GUI.BeginGroup(new Rect(panelX, panelY, width, height));
            DrawBackdrop(new Rect(0f, 0f, width, height));

            // Header: just the build version. (The old hotkey line got cut off here - the full list
            // lives in the About tab / README.)
            GUI.Label(new Rect(8f, 6f, width - 16f, 22f), "slopMod v" + SlopModPlugin.PluginVersion, _monitorStyle);

            if (!EpisodeTools.HasSave)
            {
                GUI.Label(new Rect(8f, 28f, width - 16f, 22f), "Waiting for an active save profile...", _monitorStyle);
                GUI.EndGroup();
                return;
            }

            EpisodesProgress p = EpisodeTools.GetProgress();
            float y = 28f;
            GUI.Label(new Rect(8f, y, width - 16f, 22f), "Unlocked Episode: " + p.unlockedEpisode, _monitorStyle); y += 22f;
            GUI.Label(new Rect(8f, y, width - 16f, 22f), "Active Episode: " + p.activeEpisode, _monitorStyle); y += 22f;
            GUI.Label(new Rect(8f, y, width - 16f, 22f), "Episode Phase: " + p.episodePhase, _monitorStyle); y += 22f;
            GUI.Label(new Rect(8f, y, width - 16f, 22f), "Running State: " + p.wasEpisodeRunning, _monitorStyle); y += 22f;
            GUI.Label(new Rect(8f, y, width - 16f, 22f), "All Completed: " + p.allEpisodesCompleted, _monitorStyle); y += 22f;
            GUI.Label(new Rect(8f, y, width - 16f, 22f), "Unlocked Activities: " + (p.unlockedActivities != null ? p.unlockedActivities.Count : 0), _monitorStyle); y += 22f;
            GUI.Label(new Rect(8f, y, width - 16f, 22f), "Unlocked Collectibles: " + (p.unlockedCollectiblesArea != null ? p.unlockedCollectiblesArea.Count : 0), _monitorStyle); y += 22f;
            GUI.Label(new Rect(8f, y, width - 16f, 22f), "Noclip (F10): " + EpisodeTools.GetNoclipStatus(), _monitorStyle); y += 22f;
            GUI.Label(new Rect(8f, y, width - 16f, 22f), "Presentation: " + EpisodeTools.DescribePresentation(), _monitorStyle); y += 22f;
            if (BlindMode.Enabled)
            {
                GUI.Label(new Rect(8f, y, width - 16f, 22f), "Blind: on - the game renders nothing (Extras tab restores it)", _monitorStyle);
                y += 22f;
            }
            if (RandomizerMode.Enabled)
            {
                GUI.Label(new Rect(8f, y, width - 16f, 22f),
                          "Randomizer: every " + RandomizerMode.EveryPhases + " phase(s) - " + RandomizerMode.Status, _monitorStyle);
                y += 22f;
            }
            GUI.Label(new Rect(8f, y, width - 16f, 22f), "Stickerbook: " + (EpisodeTools.IsStickerBookOpen() ? "OPEN" : "closed"), _monitorStyle);
            y += 22f;
            GUI.Label(new Rect(8f, y, width - 16f, 22f), "Player Position: " + DescribePlayerPosition(), _monitorStyle);

            // Live camera-lock readout: it reports which virtual camera it found and how many smoothing
            // values it zeroed, so "it does nothing" can be told apart from "it found nothing".
            if (PlayerCameraFollow.Enabled)
            {
                y += 22f;
                GUI.Label(new Rect(8f, y, width - 16f, 22f), "Camera lock: " + PlayerCameraFollow.Status, _monitorStyle);
            }

            // The overlap highlight only means anything while the trigger view is on, so it is reported
            // next to it. The pair count is the honest answer to "is it finding anything?".
            if (WorldDebugView.TriggersVisible)
            {
                y += 22f;
                string overlapText = WorldDebugView.HighlightOverlaps
                    ? WorldDebugView.DescribeOverlaps()
                    : "OFF";
                GUI.Label(new Rect(8f, y, width - 16f, 22f), "Red trigger overlaps: " + overlapText, _monitorStyle);
            }

            int trashCount;
            int trashTotal;
            if (EpisodeTools.TryGetTrashBagCounter(out trashCount, out trashTotal))
            {
                y += 22f;
                GUI.Label(new Rect(8f, y, width - 16f, 22f), "Trash in bag: " + trashCount + " / " + trashTotal, _monitorStyle);
            }

            // Live "throw detach" window (the ~0.4 s that makes the trash-bag dupe possible). Always drawn
            // so the exact moment a re-throw counts can be seen - see ThrowWindowIndicator.
            y += 22f;
            ThrowWindowIndicator throwWindow = ThrowWindowIndicator.Instance;
            string throwText = (throwWindow != null && throwWindow.WindowActive)
                ? "ACTIVE (" + throwWindow.WindowRemainingSeconds.ToString("0.00") + " s left)"
                : "idle";
            GUI.Label(new Rect(8f, y, width - 16f, 22f), "Throw window (0.4 s): " + throwText, _monitorStyle);
            GUI.EndGroup();
        }

        private void DrawToolbox(int windowId)
        {
            // Fixed grab strip at the top: dragging anywhere in this band moves the window (the title
            // bar works too). A literal rect is used because GetRect-based drag areas are unreliable.
            GUILayout.Space(16f);
            GUI.DragWindow(new Rect(0f, 0f, 10000f, 16f));

            // The menu is split into separate pages.
            _tab = GUILayout.Toolbar(_tab, TabNames);
            GUILayout.Space(4f);

            // Scrollable page area - some tabs (World, Episode, About) are taller than the window,
            // which used to clip the bottom of the list.
            _scrollPosition = GUILayout.BeginScrollView(_scrollPosition, false, true, GUILayout.ExpandHeight(true));
            switch (_tab)
            {
                case 0: DrawWorldTab(); break;
                case 1: DrawPlayerTab(); break;
                case 2: DrawEpisodeTab(); break;
                case 3: DrawExtrasTab(); break;
                default: DrawAboutTab(); break;
            }
            GUILayout.EndScrollView();
        }

        /// <summary>World / collider-view page (works without a save profile).</summary>
        private void DrawWorldTab()
        {
            if (GUILayout.Button("Show triggers (T): " + (WorldDebugView.TriggersVisible ? "ON" : "OFF"))) WorldDebugView.ToggleTriggers();
            if (GUILayout.Button("Show colliders (C): " + (WorldDebugView.CollidersVisible ? "ON" : "OFF"))) WorldDebugView.ToggleColliders();
            // --- Overlap highlight submenu: the light-yellow patches get the same treatment as a
            // category (Fill + its own Opacity / Outline sliders), because the fill alone is faint.
            _overlapOpen = GUILayout.Toggle(_overlapOpen,
                (_overlapOpen ? " v " : " > ") + "Overlap highlight (red): " + (WorldDebugView.HighlightOverlaps ? "ON" : "OFF"));
            if (_overlapOpen)
            {
                if (GUILayout.Button("    " + (WorldDebugView.HighlightOverlaps ? "Turn OFF" : "Turn ON"))) WorldDebugView.ToggleHighlightOverlaps();
                GUILayout.Label("    Yellow = the space two red (Mission objective) triggers share.");
                GUILayout.Label("    Box vs box is exact; sphere / capsule shapes are sampled.");
                GUILayout.Label("    " + (WorldDebugView.TriggersVisible
                    ? "Found: " + WorldDebugView.DescribeOverlaps()
                    : "Turn on 'Show triggers' to see it."));

                bool overlapFill = GUILayout.Toggle(WorldDebugView.OverlapFill, "    Fill");
                WorldDebugView.SetOverlapFill(overlapFill);

                GUILayout.Label("    Opacity: " + WorldDebugView.OverlapOpacity.ToString("0.00") + "  (x Display opacity)");
                WorldDebugView.OverlapOpacity = GUILayout.HorizontalSlider(WorldDebugView.OverlapOpacity, WorldDebugView.MinOverlapOpacity, WorldDebugView.MaxOverlapOpacity);

                GUILayout.Label("    Outline: " + WorldDebugView.OverlapOutline.ToString("0.000") + " m  (0 = 1 px)");
                WorldDebugView.OverlapOutline = GUILayout.HorizontalSlider(WorldDebugView.OverlapOutline, WorldDebugView.MinOverlapOutline, WorldDebugView.MaxOverlapOutline);

                GUILayout.Label("    Rebuilds with the Mission objective category.");
            }
            if (GUILayout.Button("Hide world while viewing: " + (WorldDebugView.HideWorld ? "ON" : "OFF"))) WorldDebugView.ToggleHideWorld();
            if (WorldDebugView.TriggersVisible || WorldDebugView.CollidersVisible)
            {
                // --- Display submenu ---
                _displayOpen = GUILayout.Toggle(_displayOpen, (_displayOpen ? " v " : " > ") + "Display");
                if (_displayOpen)
                {
                    GUILayout.Label("  View distance: " + WorldDebugView.CullRadius.ToString("0") + " m");
                    WorldDebugView.CullRadius = GUILayout.HorizontalSlider(WorldDebugView.CullRadius, WorldDebugView.MinCullRadius, WorldDebugView.MaxCullRadius);

                    GUILayout.Label("  Wire thickness: " + WorldDebugView.WireThickness.ToString("0.000") + " m  (0 = 1 px)");
                    WorldDebugView.WireThickness = GUILayout.HorizontalSlider(WorldDebugView.WireThickness, WorldDebugView.MinWireThickness, WorldDebugView.MaxWireThickness);

                    GUILayout.Label("  Opacity: " + WorldDebugView.Opacity.ToString("0.00"));
                    WorldDebugView.Opacity = GUILayout.HorizontalSlider(WorldDebugView.Opacity, WorldDebugView.MinOpacity, WorldDebugView.MaxOpacity);
                }

                GUILayout.Space(4f);

                // --- Update frequency submenu (sets every category at once) ---
                _frequencyOpen = GUILayout.Toggle(_frequencyOpen, (_frequencyOpen ? " v " : " > ") + "Update frequency (all): " + FormatHz(WorldDebugView.UpdateFrequency));
                if (_frequencyOpen)
                {
                    float hz = WorldDebugView.UpdateFrequency;
                    GUILayout.Label("  All categories: " + FormatHz(hz));
                    float newHz = GUILayout.HorizontalSlider(hz, WorldDebugView.MinUpdateFrequency, WorldDebugView.MaxUpdateFrequency);
                    if (!Mathf.Approximately(newHz, hz)) WorldDebugView.SetAllUpdateFrequencies(newHz);
                    GUILayout.Label("  0 = freeze; lower = cheaper, higher = smoother");
                }

                GUILayout.Space(4f);

                // --- Colliders submenu: one collapsible submenu per category ---
                _categoriesOpen = GUILayout.Toggle(_categoriesOpen, (_categoriesOpen ? " v " : " > ") + "Colliders (" + ShownCategoryCount() + "/" + WorldDebugView.CategoryCount + ")");
                if (_categoriesOpen)
                {
                    EnsureCategoryFoldouts();
                    for (int i = 0; i < WorldDebugView.CategoryCount; i++)
                    {
                        WorldDebugView.CategoryInfo info = WorldDebugView.GetCategory(i);
                        bool visible = WorldDebugView.IsCategoryVisible(i);
                        bool filled = WorldDebugView.IsCategoryFilled(i);

                        Color previous = GUI.color;
                        GUI.color = new Color(info.Color.r, info.Color.g, info.Color.b, 1f);
                        _categoryOpen[i] = GUILayout.Toggle(_categoryOpen[i],
                            " " + info.Name + (filled ? " (filled)" : "") + (visible ? "" : "  (off)"), GUILayout.ExpandWidth(true));
                        GUI.color = previous;

                        if (_categoryOpen[i])
                        {
                            bool vis = GUILayout.Toggle(visible, "    Visible");
                            WorldDebugView.SetCategoryVisible(i, vis);

                            bool fill = GUILayout.Toggle(filled, "    Fill");
                            WorldDebugView.SetCategoryFilled(i, fill);

                            float catHz = WorldDebugView.GetCategoryFrequency(i);
                            GUILayout.Label("    Update: " + FormatHz(catHz));
                            float newCatHz = GUILayout.HorizontalSlider(catHz, WorldDebugView.MinUpdateFrequency, WorldDebugView.MaxUpdateFrequency);
                            if (!Mathf.Approximately(newCatHz, catHz)) WorldDebugView.SetCategoryFrequency(i, newCatHz);
                        }
                    }
                }
            }
        }

        private void EnsureCategoryFoldouts()
        {
            if (_categoryOpen == null || _categoryOpen.Length != WorldDebugView.CategoryCount)
                _categoryOpen = new bool[WorldDebugView.CategoryCount];
        }

        private static string FormatHz(float hz)
        {
            if (hz <= 0.001f) return "frozen";
            return hz.ToString("0.#") + " Hz (" + (1000f / hz).ToString("0") + " ms)";
        }

        /// <summary>Player / gameplay page.</summary>
        private void DrawPlayerTab()
        {
            if (GUILayout.Button("Free player (F5): " + (ExtrasRuntime.FreePlayers ? "ON" : "OFF"))) ExtrasRuntime.ToggleFreePlayers();
            if (GUILayout.Button("Freecam (F6): " + (FreeCam.Active ? "ON" : "OFF"))) FreeCam.Toggle();

            // Always clickable. It used to grey itself out whenever freecam was off, which read as a
            // broken button (the F6 hotkey still worked, so the state and the button disagreed). The
            // label explains what to do instead of disabling the control.
            string freecamLabel = FreeCam.Active
                ? "Teleport player to freecam"
                : "Teleport player to freecam (press F6 first)";
            if (GUILayout.Button(freecamLabel)) TeleportTools.TeleportPlayersToFreecam();

            // Keeps the player in the game's camera follow group (dominant weight), so the view tracks them
            // everywhere - including an out-of-bounds fall, where the game drops them from the group and
            // would leave the camera behind.
            if (GUILayout.Button("Camera locked on player: " + (PlayerCameraFollow.Enabled ? "ON" : "OFF"))) PlayerCameraFollow.Toggle();
            GUILayout.Label("  Snaps onto the player when switched on, then no smoothing or lag.");
            GUILayout.Label("  Status: " + PlayerCameraFollow.Status);

            if (GUILayout.Button("Pause time (F9): " + (TimeTools.Paused ? "ON" : "OFF") + "  - freecam still moves")) TimeTools.Toggle();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Game speed (F11): " + TimeTools.Speed.ToString("0.##") + "x")) TimeTools.CycleSpeed();
            if (GUILayout.Button("Step (.)", GUILayout.Width(80f))) TimeTools.StepFrame();
            GUILayout.EndHorizontal();
            GUILayout.Label("  Step advances one physics tick while paused.");
            if (GUILayout.Button("Input display: " + (InputDisplay.Enabled ? "ON" : "OFF"))) InputDisplay.Toggle();
            if (GUILayout.Button("Toggle sticker book (F3)")) EpisodeTools.ToggleStickerBook();
            GUILayout.Label("Noclip (F10): " + EpisodeTools.GetNoclipStatus());
            if (GUILayout.Button("Toggle noclip")) EpisodeTools.ToggleNoclip();

            // Teleports sit here with the player tools; the level/cutscene buttons they used to share a page
            // with are now in the Episode tab.
            GUILayout.Space(6f);
            if (GUILayout.Button("Teleport to level spawn")) TeleportTools.TeleportToLevelSpawn();
            if (GUILayout.Button("Teleport to next cutscene")) TeleportTools.TeleportToNextCutscene();

            GUILayout.Space(6f);

            // --- Player position: the live value is in the F1 monitor, these fields set it exactly ---
            Vector3 current;
            bool havePosition = TeleportTools.TryGetPlayerPosition(out current);
            GUILayout.Label("Player position: " + (havePosition ? current.ToString("0.00") : "n/a (no active player)"));

            GUILayout.BeginHorizontal();
            GUILayout.Label("X", GUILayout.Width(14f));
            _positionX = GUILayout.TextField(_positionX, GUILayout.Width(86f));
            GUILayout.Label("Y", GUILayout.Width(14f));
            _positionY = GUILayout.TextField(_positionY, GUILayout.Width(86f));
            GUILayout.Label("Z", GUILayout.Width(14f));
            _positionZ = GUILayout.TextField(_positionZ, GUILayout.Width(86f));
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Apply position")) ApplyTypedPlayerPosition(current, havePosition);
            if (GUILayout.Button("Copy current")) CopyPlayerPositionToFields(current, havePosition);
            GUILayout.EndHorizontal();
            GUILayout.Label("  Blank or unparsable axis keeps its current value.");
        }

        /// <summary>Moves the player to the typed X/Y/Z. A blank or malformed axis keeps its current value.</summary>
        private void ApplyTypedPlayerPosition(Vector3 current, bool havePosition)
        {
            if (!havePosition)
            {
                if (SlopModPlugin.Log != null) SlopModPlugin.Log.LogWarning("Set position: no player found.");
                return;
            }

            Vector3 target = current;
            float value;
            if (float.TryParse(_positionX, out value)) target.x = value;
            if (float.TryParse(_positionY, out value)) target.y = value;
            if (float.TryParse(_positionZ, out value)) target.z = value;

            if (TeleportTools.TrySetPlayerPosition(target)) CopyPlayerPositionToFields(target, true);
        }

        /// <summary>Fills the X/Y/Z fields with a position (the "Copy current" button).</summary>
        private void CopyPlayerPositionToFields(Vector3 position, bool havePosition)
        {
            if (!havePosition) return;
            _positionX = position.x.ToString("0.00");
            _positionY = position.y.ToString("0.00");
            _positionZ = position.z.ToString("0.00");
        }

        /// <summary>Player X/Y/Z for the monitor, or a short reason when there is no player yet.</summary>
        private static string DescribePlayerPosition()
        {
            Vector3 position;
            if (!TeleportTools.TryGetPlayerPosition(out position)) return "n/a (no active player)";
            return position.ToString("0.00");
        }

        /// <summary>
        /// Extras page: the silly and the deliberately-blunt toggles, kept off the functional pages.
        /// </summary>
        private void DrawExtrasTab()
        {
            // Double vision moved here from the Player tab - it is a toy, not a tool.
            if (GUILayout.Button("Double vision (fun): " + (DoubleVision.Enabled ? "ON" : "OFF"))) DoubleVision.Toggle();
            GUILayout.Label("  Two framings, a frame apart, strobing.");

            GUILayout.Space(8f);

            if (GUILayout.Button("Blind (render nothing): " + (BlindMode.Enabled ? "ON" : "OFF"))) BlindMode.Toggle();
            GUILayout.Label("  Cameras and UI stop drawing: black screen.");
            GUILayout.Label("  The overlay stays, so it can be undone here.");

            GUILayout.Space(8f);

            if (GUILayout.Button("Randomizer: " + (RandomizerMode.Enabled ? "ON" : "OFF"))) RandomizerMode.Toggle();
            GUILayout.Label("  Every N phases, pick a random episode.");
            if (GUILayout.Button("Safe randomizer: " + (RandomizerMode.Safe ? "ON" : "OFF"))) RandomizerMode.Safe = !RandomizerMode.Safe;
            GUILayout.Label("  Safe leaves the episode properly first (goes home briefly).");
            GUILayout.Label("  N = phases between two switches:");
            GUILayout.BeginHorizontal();
            GUILayout.Label("Every", GUILayout.Width(42f));
            _randomizerPhasesInput = GUILayout.TextField(_randomizerPhasesInput, GUILayout.Width(46f));
            if (GUILayout.Button("Set", GUILayout.Width(42f))) ApplyRandomizerPhases();
            if (GUILayout.Button("-", GUILayout.Width(26f))) StepRandomizerPhases(-1);
            if (GUILayout.Button("+", GUILayout.Width(26f))) StepRandomizerPhases(1);
            GUILayout.EndHorizontal();
            GUILayout.Label("  Status: " + RandomizerMode.Status);
            GUILayout.Label("  Phase is kept, clamped to the new episode.");
        }

        /// <summary>Applies the typed "every N phases" value (a blank or unparsable entry is ignored).</summary>
        private void ApplyRandomizerPhases()
        {
            int parsed;
            if (!int.TryParse(_randomizerPhasesInput, out parsed)) return;

            RandomizerMode.SetEveryPhases(parsed);
            _randomizerPhasesInput = RandomizerMode.EveryPhases.ToString();
        }

        /// <summary>Steps the "every N phases" value and keeps the field in step with it.</summary>
        private void StepRandomizerPhases(int delta)
        {
            RandomizerMode.SetEveryPhases(RandomizerMode.EveryPhases + delta);
            _randomizerPhasesInput = RandomizerMode.EveryPhases.ToString();
        }

        /// <summary>Episode / save page.</summary>
        private void DrawEpisodeTab()
        {
            if (GUILayout.Button("Practice extended")) EpisodeTools.StartPracticeExtended();
            if (GUILayout.Button("Practice E1 jump")) EpisodeTools.StartPracticeE1Jump();

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Restart practice level (F8)")) EpisodeTools.RestartPracticeLevel();
            if (GUILayout.Button("Reload level (F7)")) ExtrasRuntime.ReloadLevel();
            GUILayout.EndHorizontal();

            GUILayout.Space(4f);

            // The skipper covers the whole flow - cutscene, title card, sticker reveal and finished screen.
            if (GUILayout.Button("End cutscene (F4)")) SkipPresentation();

            bool autoSkip = SlopModPlugin.AutoSkipCutscenes != null && SlopModPlugin.AutoSkipCutscenes.Value;
            if (GUILayout.Button("Auto-skip cutscenes: " + (autoSkip ? "ON" : "OFF")) && SlopModPlugin.AutoSkipCutscenes != null)
            {
                SlopModPlugin.AutoSkipCutscenes.Value = !SlopModPlugin.AutoSkipCutscenes.Value;
            }
            GUILayout.Label("  Arms cards, reveals and the end screen too.");

            if (GUILayout.Button("Throw window + timing: " + (ThrowWindowIndicator.Enabled ? "ON" : "OFF"))) ThrowWindowIndicator.Toggle();

            GUILayout.Space(6f);

            if (!EpisodeTools.HasSave)
            {
                GUILayout.Label("No save profile loaded (episode tools unavailable).");
                return;
            }

            EpisodesProgress p = EpisodeTools.GetProgress();

            GUILayout.Label("Unlocked Episode: " + p.unlockedEpisode);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("-", GUILayout.Width(32f))) EpisodeTools.AdjustUnlockedEpisode(-1);
            if (GUILayout.Button("+", GUILayout.Width(32f))) EpisodeTools.AdjustUnlockedEpisode(1);
            GUILayout.EndHorizontal();

            GUILayout.Label("Active Episode: " + p.activeEpisode);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("-", GUILayout.Width(32f))) EpisodeTools.AdjustActiveEpisode(-1);
            if (GUILayout.Button("+", GUILayout.Width(32f))) EpisodeTools.AdjustActiveEpisode(1);
            GUILayout.EndHorizontal();

            GUILayout.Label("Episode Phase: " + p.episodePhase);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("-", GUILayout.Width(32f))) EpisodeTools.AdjustPhase(-1);
            if (GUILayout.Button("+", GUILayout.Width(32f))) EpisodeTools.AdjustPhase(1);
            if (GUILayout.Button("Skip checkpoint")) EpisodeTools.EndCurrentCheckpoint();
            GUILayout.EndHorizontal();

            GUILayout.Label("Cutscene playing: " + EpisodeTools.IsCutscenePlaying());

            GUILayout.Label("Running State: " + p.wasEpisodeRunning);
            if (GUILayout.Button("Toggle running state")) EpisodeTools.ToggleRunning();

            GUILayout.Label("All Completed: " + p.allEpisodesCompleted);
            if (GUILayout.Button("Toggle all completed")) EpisodeTools.ToggleAllCompleted();

            GUILayout.Label("Unlocked Activities: " + (p.unlockedActivities != null ? p.unlockedActivities.Count : 0));
            GUILayout.Label("Unlocked Collectibles: " + (p.unlockedCollectiblesArea != null ? p.unlockedCollectiblesArea.Count : 0));

            int trashCount;
            int trashTotal;
            if (EpisodeTools.TryGetTrashBagCounter(out trashCount, out trashTotal))
            {
                GUILayout.Label("Trash in bag (Ep4 / Creek): " + trashCount + " / " + trashTotal);

                GUILayout.Label("Set trash count:");
                GUILayout.BeginHorizontal();
                _trashCountInput = GUILayout.TextField(_trashCountInput ?? "", GUILayout.Width(70f));
                if (GUILayout.Button("Set", GUILayout.Width(46f)))
                {
                    int parsed;
                    if (int.TryParse(_trashCountInput, out parsed)) EpisodeTools.TrySetTrashCount(parsed);
                }
                if (GUILayout.Button("-1", GUILayout.Width(38f))) EpisodeTools.TrySetTrashCount(trashCount - 1);
                if (GUILayout.Button("+1", GUILayout.Width(38f))) EpisodeTools.TrySetTrashCount(trashCount + 1);
                if (GUILayout.Button("Fill", GUILayout.Width(50f))) EpisodeTools.TrySetTrashCount(trashTotal);
                GUILayout.EndHorizontal();
            }

            if (GUILayout.Button("Save episode progress")) EpisodeTools.Save();
        }

        /// <summary>About / hotkey reference page.</summary>
        private void DrawAboutTab()
        {
            GUILayout.Label("Keyboard shortcuts");
            GUILayout.Space(4f);
            GUILayout.Label("F1   - toggle the state monitor");
            GUILayout.Label("F2   - toggle this window");
            GUILayout.Label("F3   - open / close the sticker book");
            GUILayout.Label("F4   - end the current cutscene");
            GUILayout.Label("F5   - free the player");
            GUILayout.Label("F6   - freecam (RMB look, WASD move, wheel = speed)");
            GUILayout.Label("F7   - reload the current level");
            GUILayout.Label("F8   - restart the current practice level (Ep1 phase 26 / Ep4 phase 51)");
            GUILayout.Label("F9   - pause / resume time (freecam still moves)");
            GUILayout.Label("F10  - toggle noclip");
            GUILayout.Label("F11  - game speed: 1x / 0.5x / 0.25x / 0.1x");
            GUILayout.Label(".    - advance one physics tick while paused");
            GUILayout.Label("PgUp - end the current checkpoint");
            GUILayout.Label("PgDn - go back one episode phase");
            GUILayout.Label("T    - show / hide trigger volumes");
            GUILayout.Label("C    - show / hide solid colliders");

            GUILayout.Space(8f);
            GUILayout.Label("Drag the window by its title bar, resize it from the bottom-right corner.");
            GUILayout.Label("Player tab: free player / freecam / noclip, the teleports,");
            GUILayout.Label("the camera lock and the player position (X/Y/Z + Apply).");
            GUILayout.Label("Episode tab: practice jumps, restart / reload, end cutscene,");
            GUILayout.Label("the auto-skip toggle, the throw-window indicator and the save.");
            GUILayout.Label("Extras tab: the toys - double vision, blind (renders nothing)");
            GUILayout.Label("and the randomizer (a random episode every N phases).");
            GUILayout.Label("Each category rebuilds on its own schedule (World tab > Update frequency).");
            GUILayout.Label("World tab: Display / Update frequency submenus, one submenu per");
            GUILayout.Label("category (Visible + Fill toggles), a 'Hide world' toggle and the");
            GUILayout.Label("overlap highlight: the space two red (Mission objective) triggers");
            GUILayout.Label("share is painted light yellow, with its own Fill / Opacity / Outline");
            GUILayout.Label("sliders and the live pair count.");
        }

        /// <summary>
        /// Drag the bottom-right corner of the window to resize it. Legacy IMGUI has no resize handle, so
        /// the grip rect is hit-tested in screen space (the same space <see cref="_toolboxRect"/> uses) and
        /// the drag delta changes the content size the window is built with.
        /// </summary>
        private void HandleWindowResize()
        {
            const float grip = 18f;
            Rect gripRect = new Rect(_toolboxRect.xMax - grip, _toolboxRect.yMax - grip, grip, grip);

            int controlId = GUIUtility.GetControlID(FocusType.Passive);
            Event current = Event.current;
            switch (current.GetTypeForControl(controlId))
            {
                case EventType.MouseDown:
                    if (current.button == 0 && gripRect.Contains(current.mousePosition))
                    {
                        GUIUtility.hotControl = controlId;
                        current.Use();
                    }
                    break;

                case EventType.MouseDrag:
                    if (GUIUtility.hotControl == controlId)
                    {
                        float maxHeight = Mathf.Max(MinToolboxHeight, Mathf.Min(MaxToolboxHeight, Screen.height - 20f));
                        _toolboxContentWidth = Mathf.Clamp(_toolboxContentWidth + current.delta.x, MinToolboxWidth, MaxToolboxWidth);
                        _toolboxContentHeight = Mathf.Clamp(_toolboxContentHeight + current.delta.y, MinToolboxHeight, maxHeight);
                        current.Use();
                    }
                    break;

                case EventType.MouseUp:
                    if (GUIUtility.hotControl == controlId)
                    {
                        GUIUtility.hotControl = 0;
                        current.Use();
                    }
                    break;
            }

            // Three little diagonal lines, so the corner reads as a grip.
            Color previous = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, 0.4f);
            GUI.DrawTexture(new Rect(gripRect.xMax - 4f, gripRect.yMax - 14f, 14f, 1f), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(gripRect.xMax - 4f, gripRect.yMax - 9f, 9f, 1f), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(gripRect.xMax - 4f, gripRect.yMax - 4f, 4f, 1f), Texture2D.whiteTexture);
            GUI.color = previous;
        }

        /// <summary>
        /// True while the mouse is over the tool window. Freecam reads the same wheel for its speed, and
        /// without this both would react to one scroll (scrolling the page would also speed the camera up).
        /// </summary>
        internal static bool PointerOverToolbox
        {
            get
            {
                DebugOverlay overlay = Instance;
                if (overlay == null || !overlay._toolboxVisible) return false;

                Mouse mouse = Mouse.current;
                if (mouse == null) return false;

                Vector2 position = mouse.position.ReadValue();
                // IMGUI rects use a top-left origin, the mouse reports from the bottom-left.
                return overlay._toolboxRect.Contains(new Vector2(position.x, Screen.height - position.y));
            }
        }

        private static int ShownCategoryCount()
        {
            int count = 0;
            for (int i = 0; i < WorldDebugView.CategoryCount; i++)
            {
                if (WorldDebugView.IsCategoryVisible(i)) count++;
            }
            return count;
        }
    }
}
