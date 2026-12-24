using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace SlopMod.Patches
{
    /// <summary>
    /// Applies slopMod's Harmony patches by hand instead of with <c>[HarmonyPatch]</c> attributes, and
    /// skips any hook whose target is missing on the running game version.
    ///
    /// Game updates rename/move entry points - 1.0.10(65)C moved the main menu from a MonoBehaviour
    /// <c>Start()</c> to the <c>InputMenuStateBase.OnOpenMenu()</c> lifecycle - and a hard attribute
    /// patch would make <c>Harmony.CreateAndPatchAll</c> throw, which stops the whole plugin from
    /// loading. Resolving each target at runtime and tolerating a miss keeps one DLL working on both
    /// 0.20.3.2-1.0.6 and 1.0.10(65)C.
    /// </summary>
    internal static class CompatPatches
    {
        internal static void Install(Harmony harmony)
        {
            // Create the overlay as soon as the game boots (GameManager.Initialize exists on every version).
            Patch(harmony, typeof(GameManager), "Initialize", nameof(OnGameManagerInitialize));

            // Main menu: try the new lifecycle hook first, then the old Start().
            bool menuPatched = Patch(harmony, typeof(MainMenu), "OnOpenMenu", nameof(OnMainMenuOpened));
            if (!menuPatched)
            {
                menuPatched = Patch(harmony, typeof(MainMenu), "Start", nameof(OnMainMenuOpened));
            }
            if (!menuPatched)
            {
                Warn("main-menu hook not found on this game version - the EXTRAS entry will not appear.");
            }

            // The EXTRAS submenu selects its first row when the game hands it focus.
            PatchPostfix(harmony, AccessTools.Method(typeof(MenuController), "OnMenuGainedFocus"), nameof(OnMenuFocused));

            PatchThrowPresses(harmony);

            // The skipper's presentations that are cut from inside the game's own code: the episode title
            // card and the sticker book's unlock reveal (see EpisodeTools.Skipping).
            PatchTitleCardSkip(harmony);
            PatchStickerReveal(harmony);
        }

        /// <summary>
        /// Hooks <c>EpisodeIntroController.WaitUntillAudioEnds(float, Callback)</c> - the coroutine that
        /// keeps the "Episode N: ..." title card up for <c>m_episodeIntroLength</c> seconds.
        ///
        /// The wait is an argument of that method, so a prefix can trim it (and stop the narration) before
        /// the coroutine is even started. The card is then ended by the game's own code one frame later -
        /// the same movement unlock, notifications and episode callback as usual, just without the wait.
        /// </summary>
        private static void PatchTitleCardSkip(Harmony harmony)
        {
            MethodInfo target = GameReflection.FindMethod(typeof(EpisodeIntroController), "WaitUntillAudioEnds", 2, false);
            if (target == null)
            {
                Info("hook EpisodeIntroController.WaitUntillAudioEnds() not present on this version - title cards will not be skipped.");
                return;
            }

            try
            {
                harmony.Patch(target, prefix: new HarmonyMethod(AccessTools.Method(typeof(CompatPatches), nameof(SkipTitleCard))));
                Info("hooked EpisodeIntroController.WaitUntillAudioEnds().");
            }
            catch (Exception e)
            {
                Warn("title-card hook failed: " + e.Message);
            }
        }

        /// <summary>
        /// Trims the title card's wait to nothing while a skip is wanted. <c>__0</c> is the wait in seconds
        /// (the parameter the coroutine captures), so the card ends on the next frame.
        /// </summary>
        private static void SkipTitleCard(ref float __0)
        {
            if (!EpisodeTools.Skipping) return;

            __0 = 0f;
            EpisodeTools.StopNarration();
        }

        /// <summary>
        /// Hooks the sticker book's unlock reveal - the "here is your new sticker" sequence.
        ///
        /// Newer builds run it from a no-input menu that holds itself on screen with its own timers (and, on
        /// the extended pages, with DOTween intervals), so those are trimmed to nothing while a skip is
        /// wanted: the game's own phase machine then plays the reveal through at full speed and finishes it
        /// exactly as it always does (next menu + <c>StickerManager.UnlockStickerFinished</c>).
        ///
        /// Older builds (0.20.3.2 - 1.0.6) reveal the sticker with <c>Sticker.AnimateUnlockSticker</c> and
        /// narrate it with voice lines wrapped in the game's own pause-aware
        /// <c>WaitForSecondsWithPause</c>; both are handled below.
        /// </summary>
        private static void PatchStickerReveal(Harmony harmony)
        {
            Type reveal = GameReflection.FindType("UnlockStickerBookMenu");
            if (reveal != null) PatchPrefix(harmony, AccessTools.Method(reveal, "UpdateMenu"), nameof(SkipStickerRevealWaits));

            Type extended = GameReflection.FindType("UnlockStickerBookExtensionMenu");
            if (extended != null) PatchPrefix(harmony, AccessTools.Method(extended, "UpdateMenu"), nameof(SkipExtendedStickerReveal));

            // The book itself is opened after a dramatic three-second pause in which the players cannot
            // move; while skipping there is nothing to sit through.
            PatchPostfix(harmony, AccessTools.Method(typeof(StickerManager), "OpenMenuWithDelay"), nameof(SkipStickerBookOpenDelay));

            // Older builds: the reveal animation and the waits its narration is held with.
            PatchPrefix(harmony, AccessTools.Method(typeof(Sticker), "AnimateUnlockSticker"), nameof(SkipStickerUnlockAnimation));

            Type pauseWait = GameReflection.FindType("WaitForSecondsWithPause");
            if (pauseWait != null)
            {
                PatchPrefix(harmony, AccessTools.Constructor(pauseWait, new[] { typeof(float) }), nameof(SkipStickerRevealWait));
            }
        }

        /// <summary>
        /// Replaces the older builds' sticker reveal animation with what that animation does at its end.
        ///
        /// It cannot simply be cancelled: the end of <c>Sticker.StickerUnlockedAnimation</c> is also where
        /// the game comes back out of the no-input overlay state and into the sticker book state again, so
        /// skipping it would leave the game sitting in a state that takes no input. Those two calls - and
        /// the sticker's unlocked sprite - are made here instead, and the animation itself is not run.
        /// </summary>
        private static bool SkipStickerUnlockAnimation(Sticker __instance, Sprite stickerImage)
        {
            if (!EpisodeTools.Skipping) return true;

            EpisodeTools.NoteStickerReveal();
            EpisodeTools.StopNarration();

            try
            {
                GameReflection.Invoke(__instance, "StopAnimsCoroutines");
                if (__instance.m_image != null) __instance.m_image.sprite = stickerImage;

                GameStateManager states = GameManager.m_gameStateManager;
                // Newer builds leave these two calls to the menu's own sequence, which runs on after this.
                if (states != null && !GameReflection.StateChangeHasInstantOption)
                {
                    states.EndOverlayState(StatesClass.GameState.GenericAnimationNoInputState);
                    GameReflection.ChangeGameState(StatesClass.GameState.StickerBookState);
                }
            }
            catch (Exception e)
            {
                Warn("sticker reveal skip failed: " + e.Message);
            }

            return false; // the original animation is not started
        }

        /// <summary>
        /// The sticker book holds its reveal and its narration with the game's own pause-aware
        /// <c>WaitForSecondsWithPause</c>. While a skip is wanted and the book (or a reveal that just ran)
        /// is up, those waits are cut to nothing and the voice line started just before one is silenced, so
        /// the book's sequence runs straight through instead of talking at the player for seconds.
        /// </summary>
        private static void SkipStickerRevealWait(ref float __0)
        {
            if (!EpisodeTools.Skipping) return;
            if (!EpisodeTools.IsStickerRevealOn() && !EpisodeTools.IsStickerBookOpen()) return;

            __0 = 0f;
            EpisodeTools.NoteStickerReveal();
            EpisodeTools.StopNarration();
        }

        /// <summary>
        /// The reveal's own timers: no hold before a phase starts, and the current phase's timer already
        /// past its end so the phase machine advances on the next tick instead of over seconds.
        /// </summary>
        private static void SkipStickerRevealWaits(ref float ____waitTime, ref float ____currentWaitTime,
                                                   ref float ____elapsedTime, float ____performTime)
        {
            if (!EpisodeTools.Skipping) return;

            EpisodeTools.NoteStickerReveal();
            EpisodeTools.StopNarration();

            ____waitTime = 0f;
            ____currentWaitTime = 0f;
            ____elapsedTime = ____performTime + 1f;
        }

        /// <summary>
        /// The extended page's reveal waits on a DOTween sequence and only ends when its completion callback
        /// sets this flag. The sequence is left running (it is what animates the stamp in), but the wait for
        /// it is not.
        /// </summary>
        private static void SkipExtendedStickerReveal(ref bool ____unlockFinished)
        {
            if (!EpisodeTools.Skipping) return;

            EpisodeTools.NoteStickerReveal();
            EpisodeTools.StopNarration();
            ____unlockFinished = true;
        }

        /// <summary>
        /// Runs after <c>OpenMenuWithDelay</c> has reset its own counter: setting the elapsed time to the
        /// full delay makes the very next manager update open the book instead of waiting three seconds.
        /// </summary>
        private static void SkipStickerBookOpenDelay(ref float ____elapsedDelayTime, float ____delayTime)
        {
            if (!EpisodeTools.Skipping) return;
            ____elapsedDelayTime = ____delayTime;
        }

        /// <summary>Patches a method with a prefix when the target exists; tolerates a missing target.</summary>
        private static void PatchPrefix(Harmony harmony, MethodBase target, string prefixName)
        {
            if (target == null)
            {
                Warn("hook target for " + prefixName + " is not present on this game version - skipped.");
                return;
            }

            try
            {
                harmony.Patch(target, prefix: new HarmonyMethod(AccessTools.Method(typeof(CompatPatches), prefixName)));
                Info("hooked " + target.DeclaringType.Name + "." + target.Name + "().");
            }
            catch (Exception e)
            {
                Warn("hook " + prefixName + " failed: " + e.Message);
            }
        }

        /// <summary>Patches a method with a postfix when the target exists; tolerates a missing target.</summary>
        private static void PatchPostfix(Harmony harmony, MethodInfo target, string postfixName)
        {
            if (target == null)
            {
                Warn("hook target for " + postfixName + " is not present on this game version - skipped.");
                return;
            }

            try
            {
                harmony.Patch(target, postfix: new HarmonyMethod(AccessTools.Method(typeof(CompatPatches), postfixName)));
                Info("hooked " + target.DeclaringType.Name + "." + target.Name + "().");
            }
            catch (Exception e)
            {
                Warn("hook " + postfixName + " failed: " + e.Message);
            }
        }

        /// <summary>Patches a parameterless method when it exists; returns false when it does not.</summary>
        private static bool Patch(Harmony harmony, Type type, string name, string postfixName)
        {
            MethodInfo target = AccessTools.Method(type, name, new Type[0]);
            if (target == null)
            {
                Info("hook " + type.Name + "." + name + "() not present on this version - skipped.");
                return false;
            }

            MethodInfo postfix = AccessTools.Method(typeof(CompatPatches), postfixName);
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            Info("hooked " + type.Name + "." + name + "().");
            return true;
        }

        private static void OnGameManagerInitialize()
        {
            // Objects made while BepInEx is still loading can be destroyed before the first scene, so make
            // sure the always-on ones exist now that the game is up.
            ExtrasRuntime.EnsureExists();
            ThrowWindowIndicator.EnsureExists();

            if (SlopModPlugin.EnableDebugOverlay != null && SlopModPlugin.EnableDebugOverlay.Value)
            {
                DebugOverlay.EnsureExists();
            }
        }

        private static void OnMainMenuOpened(MainMenu __instance)
        {
            if (SlopModPlugin.EnableModMenu != null && SlopModPlugin.EnableModMenu.Value)
            {
                ModMenuController.AttachTo(__instance);
            }
        }

        /// <summary>
        /// Hooks the two buttons that can throw, for <see cref="ThrowTiming"/>. Up to 1.0.6 the action
        /// button acts when it is released; newer builds have no release handler and act on the press.
        /// </summary>
        private static void PatchThrowPresses(Harmony harmony)
        {
            Type player = typeof(PlayerController);
            MethodInfo release = GameReflection.FindMethod(player, "ActionButtonReleased", 1, false);
            if (release != null) PatchPrefix(harmony, release, nameof(OnThrowButtonReleased));
            else PatchPrefix(harmony, GameReflection.FindMethod(player, "ActionButtonPressed", 1, false), nameof(OnThrowButtonPressed));

            PatchPrefix(harmony, GameReflection.FindMethod(player, "CancelButtonPressed", 1, false), nameof(OnThrowButtonPressed));
        }

        private static void OnThrowButtonReleased(PlayerController __instance)
        {
            ThrowTiming.NotePress(__instance);
        }

        private static void OnThrowButtonPressed(PlayerController __instance, UnityEngine.InputSystem.InputAction.CallbackContext __0)
        {
            if (__0.performed) ThrowTiming.NotePress(__instance);
        }

        private static void OnMenuFocused(MenuController __instance)
        {
            SlopExtrasMenu extras = __instance as SlopExtrasMenu;
            if (extras != null) extras.SelectFirstOption();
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
