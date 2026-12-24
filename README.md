# slopMod

**A vibecoded mod for _Bluey: The Videogame_ that gives useful information for speedrunning, plus some fun
extras.**

It adds an in-game overlay with tools to help you practice, route, and understand the game - and a few
just-for-fun options on the side. Everything is off until you switch it on, and you don't need to be a
programmer to use it: if you can copy a file and press a few keys, you're set.

> **Disclaimer:** this project is **entirely vibe-coded** - including this README. The code and this document
> were written by AI coding agents (**Cline** running **DeepSeek 4.1 Flash**, and **Claude Code** for 1.1.0)
> from plain-English requests, with no human hand-writing. It works,
> but please treat it as a fun hobby / debugging tool rather than polished, professional software. Read
> before you run it.

## Does it work on my game?

One `SlopMod.dll` covers every build below.

| Game version | Status |
| --- | --- |
| `0.23.2` | ✅ Played |
| `1.0.10 (65)C` | ✅ Played |
| `0.20.3.2`, `0.20.4`, `1.0.3`, `1.0.5`, `1.0.6` | ⚠️ Not played - checked only that the game code the mod uses is there |
| `1.10A`, `1.10B`, `1.0.10 (60)C` | ⚠️ Not played - checked only that the game code the mod uses is there |

"Played" does not mean every feature was tried on that version. If something misbehaves, please open an issue
with your game version and `BepInEx\LogOutput.log`.

## Known issues

* The **randomizer** can softlock in its default instant mode, especially after finishing an episode. Turn on
  **Safe randomizer** if it does.
* On `1.10A` and newer, **F7** (and the practice jumps) reload by going through the pause menu and title
  screen. Don't press buttons while it does.
* **Throw timing** on `1.0.10` builds counts holding to charge a throw as an open window.
* **Slow motion** does not slow the game's audio.

## What it can do

Speedrunning and practice tools:

* **Info panel** (`F1`) - an on-screen readout of your progress: which episode you're on, what's on screen
  (a cutscene, a title card or the episode-finished screen), the sticker book, and how many pieces of trash
  are in the Episode 4 bag.
* **Tool window** (`F2`) - a movable window (tabs: World / Player / Episode / Extras / About) where you
  switch features on and off.
* **Episode 4 trash helper** - shows how many pieces of trash are in the bag, plus a countdown bar for the
  timing "window" that lets you throw in extra trash (a well-known time-saver).
* **Skip cutscenes** (`F4`) - instantly end the story scene that's playing. It also handles the other
  things that stop you playing: **episode title cards** (the narrated "Episode N: ..." splash is cut, with
  its narration, the moment it opens), the **sticker book reveal** ("here is your new sticker" - its waits
  are trimmed, so the game's own reveal runs through at full speed; on 0.23.2 that is the sticker animation
  and the voice lines it is held with) and the **episode-finished screen**, together with the "you found a
  piece of the map" pop-up that follows it: their waiting is stopped and they are left through the game's own
  menu exit, so the episode carries on exactly as if each screen had been played through and dismissed. Can
  also **auto-skip** all of them.
* **Practice jumps** - a new **EXTRAS** option on the main menu (and buttons in the tool window) wipes the
  save and drops you straight into a practice spot: **Episode 4 - The Creek (trash area)** or **Episode 1**.
* **Reload / restart a level** (`F7` / `F8`) - rebuild the current level, or restart into a practice area.
* **Jump around the game** (`PgUp` / `PgDn`) - skip the current checkpoint, or step back one episode phase.
  You can also edit your episode/save state in the tool window.
* **Slow motion and frame advance** (`F11`, `.`) - play at 0.5x, 0.25x or 0.1x, or pause with `F9` and advance
  one physics tick at a time. Game audio is not slowed.
* **Throw timing** - after a re-throw attempt, shows how much of the window was left, or how late you were.
  It times button presses; it does not check that the game counted an extra throw.
* **Input display** (Player tab) - shows held keys, mouse buttons, controller buttons and sticks.
* **Teleports** - jump to the level start, to the next cutscene, or to wherever your free camera is looking.
* **Player position** - the `F1` monitor shows the player's live X/Y/Z, and the **Player** tab has X/Y/Z
  fields with **Apply position** (a blank or unparsable axis keeps its current value) and **Copy current**.
* **See hidden things** (`T` / `C`) - colour-coded views of the invisible stuff in a level: triggers, solid
  collision, and character hitboxes. Handy for understanding routes and geometry. Where two **red**
  (mission-objective) triggers overlap, the shared volume (A∩B, not the whole boxes) is filled in
  **light yellow** and outlined, so you can see precisely where two trigger areas meet. Two boxes are
  clipped exactly; a sphere / capsule / terrain trigger is estimated with a small 3D sampling grid
  instead (the patch position is exact, only its resolution is finite). World tab >
  "Overlap highlight (red)" has its own **Fill / Opacity / Outline** sliders, and a live readout that
  names the shapes it found (e.g. `1 pair(s) - 1 box, 1 sphere in view (sampled)`), so "found nothing to
  mark" and "found the triggers but they do not share space" are easy to tell apart.
* **Free camera** (`F6`) - detach the camera and look around freely, even during cutscenes. **Teleport
  player to freecam** sits next to it in the Player tab.
* **Camera locked on player** - a toggle (Player tab). Switching it **on snaps the camera straight onto the
  player** (Cinemachine's raw, undamped state is applied to the camera and its cached state invalidated, so
  the view jumps rather than gliding across), and from then on the follow target's damping, aim damping and
  framing dead zone are held at zero - the same trick the game uses for its instant camera moves - so the
  camera keeps up with any fall, jump or dash with no lag. The player is also kept in the camera follow
  group, dominant inside it, so the view stays on them even when the game drops them out of the group for
  leaving the room, which is what falling out of bounds looks like.

Fun extras (the **Extras** tab of the tool window):

* **Double vision** - shows two camera framings one frame apart: the game's own framing and one with the
  player pulled dead centre, alternating every frame. The screen shows both at once and strobes, which is
  exactly as silly as it sounds.
* **Blind** - makes the game render nothing: every camera draws nothing, the screen is cleared to black and
  the game's UI is hidden. slopMod's own overlay keeps drawing, so the toggle (and `F2`) still work, and
  switching it back off restores every camera and canvas exactly as it was.
* **Randomizer** - every N episode phases (**N** is set in the tab, `1` by default) the running episode is
  swapped for a random other one. The swap goes through the game's own episode pick - the very
  `EpisodeSelected` call the sticker book's episode buttons make - after unlocking every episode, i.e.
  exactly like a completed sticker book. The phase you are on is carried over and **clamped to what the new
  episode actually has**, an episode with no checkpoints is never picked, and the swap waits while the game
  is mid-cutscene, mid-dialog or mid-menu: a phase past the end of an episode's checkpoint list is an
  out-of-range checkpoint, which is what leaves the game hanging, so it is never handed to the game.
  **Safe randomizer** (off by default) leaves the episode with the game's own "leave episode" before starting
  the next one: a brief trip home, so the old episode is properly cleaned up.
* **Sticker book anywhere** (`F3`) - open the sticker book without walking back to the bedroom.
* **Free the player** (`F5`) - keep moving during cutscenes and dialogs.
* **Noclip** (`F10`) - walk through walls and floors.
* **Pause time** (`F9`) - freeze the world (you can still fly the free camera around).

If you *do* want the nerdy details, see the [For developers](#for-developers) section at the bottom.

## Controls

Press these on your keyboard while playing (most of them are also buttons in the tool window):

* **F1** - show / hide the info panel
* **F2** - show / hide the tool window (drag its title bar to move it, drag the bottom-right corner to
  resize it; while the pointer is over the window the mouse wheel scrolls the page instead of changing the
  freecam speed)
* **F3** - open / close the sticker book
* **F4** - end the current cutscene (or the episode-finished screen, if that is what is up; title cards and
  sticker reveals are cut by the auto-skip toggle the moment they open)
* **F5** - free the player (lets you move during cutscenes and dialogs)
* **F6** - free camera: hold the **right mouse button** to look, **W A S D** to move, **Q / E** to go
  down / up, **Shift** to go faster, and the **mouse wheel** to change speed
* **F7** - reload the current level
* **F8** (or the controller **View / Share** button) - restart the current practice level
* **F9** - pause / resume time
* **F10** - noclip (walk through walls)
* **F11** - change game speed
* **.** - advance one physics tick while paused
* **PgUp** - skip the current checkpoint
* **PgDn** - go back one episode step
* **T** - show / hide triggers
* **C** - show / hide solid collision

## Install

1. **Get BepInEx 6 for the game.** BepInEx is the free framework that lets mods like this one load -
   install it once and you're done (it has its own instructions; search "BepInEx 6 install").
2. **Copy `SlopMod.dll`** into the game's `BepInEx\plugins\` folder. Download it from this repo's
   **Releases** page, or build it yourself (see below).
3. **Start the game** (see the version table above). The mod loads by itself -
   no extra setup needed.

To uninstall, just delete `SlopMod.dll` from the plugins folder.

## Build it yourself (only if you want to)

You only need this if you'd rather build the mod from source instead of downloading it. You'll need:

* the **.NET SDK** (free),
* your own copy of the **game**, and
* **BepInEx 6** installed.

Then, in this folder, run:

```
dotnet build -c Release
```

By default it looks for the game and BepInEx next to this project. If yours live somewhere else, point
it at them:

```
dotnet build -c Release -p:ManagedDir="C:\path\to\game\Project biscuits_Data\Managed" -p:BepInExCoreDir="C:\path\to\BepInEx\core"
```

The finished file lands in `bin\Release\SlopMod.dll` - copy that into `BepInEx\plugins\` as in the
Install steps above. (No game files are included in this repo, which is why you have to supply your own.)

## For developers

The short technical version, for anyone who wants to poke at the code:

* **What it is:** a **BepInEx 6 (Unity Mono)** plugin that uses **Harmony** patches and reflection. It
  never edits the game's files.
* **How it hooks in:** it patches a couple of the game's own startup methods to create the overlay and
  menu, and otherwise reads/writes game internals through cached reflection.
* **Layout:**
  * `Plugin.cs` - the entry point (loads the mod, applies the patches).
  * `Behaviour/` - the runtime pieces: `DebugOverlay` (F1/F2 + hotkeys), `ExtrasRuntime` (free player,
    auto-skip, reload), `FreeCam`, `DoubleVision`, `PlayerCameraFollow`, `WorldDebugView`
    (colliders/triggers), `ThrowWindowIndicator`, `InputDisplay`, and the main-menu pieces `ModMenuController` /
    `SlopExtrasMenu` / `SlopMenuRow`.
  * `Patches/` - the Harmony hooks that attach the above at boot, plus the ones that let the skipper cut a
    presentation from inside the game's own code: `EpisodeIntroController.WaitUntillAudioEnds` (a title
    card's wait) and the sticker book reveal's timers (`UnlockStickerBookMenu.UpdateMenu`).
  * `Utils/` - helpers: `EpisodeTools` (save/episode editing, noclip, the presentation skipper, sticker
    book, practice), `TeleportTools`, `TimeTools`, `BlindMode` (the "game draws nothing" toggle), `ThrowTiming`,
    `RandomizerMode` (the episode/phase randomizer), `GameReflection` (the version-tolerant reflection
    cache) and `UiKit` (reads the game's menu art).
* **Built against:** BepInEx `6.0.0-be.788` (Unity Mono), `.NET Framework 4.7.2`.
* **Settings** live in `BepInEx\config\com.slopmod.plugin.cfg` (for example `EnableDebugOverlay`,
  `AutoSkipCutscenes`, `ShowThrowWindowIndicator`).

## Credits

Managed by **419FFF**. Built with **Cline** running **DeepSeek 4.1 Flash** and with **Claude Code**.

This is an unofficial fan tool and is **not affiliated with the game's developers or publishers**. Use at
your own risk.
