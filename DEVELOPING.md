# Developing Stumble (Silksong)

How to build the mod, where things are in the code, every setting, how it
behaves in detail, and what it writes to the log. For how the Hollow Knight
version's hooks map onto Silksong, see [PORTING.md](PORTING.md).

## Building

You need Silksong with BepInEx 5 installed, and the .NET SDK (any recent
version).

1. Open `Stumble.csproj` and set `GameDir` to your Silksong install folder.
2. Run `dotnet build -c Release` in this folder.

The build copies `Stumble.dll` into `BepInEx/plugins/Stumble/`. Close the game
first: while it's running the DLL is locked, the copy fails after ten retries,
and the build reports an error (the DLL in `bin/Release/netstandard2.1/` is
still built). The build compiles every `.cs` file in the folder and its
subfolders, so keep other `.cs` files out.

Test builds count up the last number of the version (`0.1.0.13`,
`0.1.0.14`, ...) in both `Stumble.csproj` and `StumblePlugin.Version`.

## Reading the game's code

Silksong's code isn't shipped as source. To look something up, decompile
`Hollow Knight Silksong_Data/Managed/Assembly-CSharp.dll` with ILSpy's command
line tool:

```
dotnet tool install -g ilspycmd
ilspycmd -p -o <output folder> -r <Managed folder> <Managed folder>/Assembly-CSharp.dll
```

Don't commit the output. Some of Hornet's moves (the sprint, the ledge grab)
are PlayMaker state machines whose steps live in the game's data, not its
code: with DetailedLogging on, the mod writes them out while the game runs
(see Log messages).

## Source files

| File | What's in it |
|---|---|
| `StumblePlugin.cs` | Start-up, deciding when to trip (running or sprinting), starting and ending a trip (every way a trip ends goes through `EndTrip`), and what the patches call into. |
| `StumblePatches.cs` | Every Harmony patch into the game. Each hands off to the plugin; the logic lives elsewhere. |
| `StumbleSequence.cs` | One trip from start to finish (fall, lie, get up), the per-trip state, the checks run every frame while she's down (`TickDown`), and the slide. |
| `StumbleEffects.cs` | The fall animation (the stand-up played in reverse), the thud and landing sounds, and the landing dust. |
| `StumbleSlip.cs` | Wall and ledge slips, the no-grab window and startle that follow, the spark and the slip sound. |
| `StumbleDiagnostics.cs` | DetailedLogging output: the sprint and mantle state machines and how her wall flags change. |
| `StumbleSettings.cs` | The settings, their defaults and ranges, and the timing behind each clumsiness level. |

Common changes:

- **A new setting:** add a `ConfigEntry` to `StumbleSettings` and bind it in
  the constructor. It appears in the config file and in ConfigurationManager.
- **A new reason to end a trip early:** add a check to `TickDown` in
  `StumbleSequence.cs` that calls `EndTrip`.
- **Anything about one trip:** add a field to `ActiveTrip` in
  `StumbleSequence.cs`. A new one is made for each trip.
- **Retuning clumsiness:** the average seconds of running between trips, the
  sprint factor, the average seconds on a wall between slips, and the chance
  of slipping on each wall or ledge caught are near the top of
  `StumbleSettings.cs`.

## Settings

Saved by BepInEx to `BepInEx/config/com.tcm.stumble.cfg`, and shown in game by
ConfigurationManager (F1). Edit the file with the game closed; delete it to go
back to the defaults. Changes made in game apply straight away.

| Setting | Default | What it does |
|---|---|---|
| Stumble | true | Turns the mod on or off. Switching it off mid-trip stands her back up. |
| Clumsiness | Medium | How often she trips while running: Low, Medium, High or Very High (an average of 30, 15, 8 or 4 seconds of running). Sprinting trips her 1.5 times as often. |
| WallClumsiness | Medium | How often she loses her grip: Off, Low, Medium, High or Very High. The chance per wall or ledge caught is 0, 3, 6, 12 or 25%; on a wall, an average of 20, 10, 5 or 2 seconds between slips. |
| MinLieTime | 0.35 | Seconds on the ground before a left/right press stands her up, counted from the impact. |
| DetailedLogging | false | Extra detail in `LogOutput.log` (see Log messages). |
| SlideTime | 0.75 | Seconds she keeps sliding forward after tripping, slowing to a stop. 0 turns it off. |
| ProneSlideTime | 0 | Shortens skids: once she hits the floor, seconds for the speed left to scrape to a stop, if that's sooner than SlideTime. 0 is off. Values above about 0.6 make no difference. |
| TumbleOffEdges | true | true: a slide carries her off ledges and she falls in the lying pose. false: the slide stops at the edge. |
| FallAnimation | true | Play the stand-up animation in reverse as a fall. |
| FallSpeed | 1.5 | How much faster than standing up the fall plays. |
| FallSkipHolds | true | Drop held poses (repeated frames) from the fall. |
| FallSkipFrames | 22-27, 32-33 | Frames of the stand-up to leave out of the fall when tripping from a run. |
| SprintFallSkipFrames | 22-27, 29-33 | The same, out of a sprint. She's already leaning forward, so the upright frames go too. |
| TripThud | true | Soft thud when she hits the floor on every trip. |
| LandingSounds | true | Soft landing sound when a tumble drops a short way. Long falls get the game's heavy landing. |
| ImpactDust | true | The game's landing dust where she hits the floor. |
| ThudFramesEarly | 3 | Play the trip thud this many animation frames before the fall ends. 0 plays it as the lying pose starts. |
| LyingClip | Prostrate | Hornet's animation while down. |
| RiseClip | Wake Up Ground | Animation for getting up, and reversed for the fall. Blank skips both. |
| SlipNoGrabTime | 0.5 | Seconds after a slip during which she can't grab a wall or ledge, or wall-jump. Landing ends it sooner. |
| SlipNoDoubleJumpTime | 0.25 | Seconds at the start of that window (the startle) when double jumps don't work either. 0 turns it off. |
| SlipSpark | true | A spark where she loses her grip. |
| SlipSound | sword_terrain_temp | Sound played on a slip, by sound clip name. Blank plays nothing. With DetailedLogging on, the first slip each session lists likely clips. |

### Tuning the fall

The fall is Hornet's bench wake-up ("Wake Up Ground", 33 frames at 12 fps)
played backwards. Frames 1-20 are her lying down, 21-23 rising to her knees,
24-30 the pickup to standing, and 31-33 settling into her idle stance. With
DetailedLogging on, the first trip each session writes every frame to the log,
with its sprite name, so the frame numbers in FallSkipFrames can be checked.

## How it behaves, in detail

### Trips

- A running trip can start while she's running on the ground with full control
  (`hero_state` running; not dashing, sprinting, binding, recoiling, swimming,
  transitioning or paused). Each frame's chance is scaled to how long the frame
  took, so trips average one per clumsiness interval at any frame rate.
- **Sprinting** is run by the game's "Sprint" PlayMaker state machine, which
  takes control away from the player while it runs. A sprint trip can start
  in its steady ground states (`Ground Sprint L` / `Ground Sprint R`) once
  she's faster than running speed: coming out of a turn, the sprint builds up
  again from almost a standstill. The trip sends the sprint machine
  `FSM CANCEL`, the cleanup the game uses when something interrupts a sprint,
  then switches gravity back on.
- The slide starts at her speed when she tripped, capped at 12 for a run
  (running is 8.3) and 20 for a sprint (sprinting settles around 17; the dash
  burst at its start is 28), and eases to a stop over SlideTime.
- While sliding, the game's own bump check (`HeroController.CheckForBump`) runs
  each physics step in the direction of the slide, so she's lifted over small
  steps in the floor as she is while running. Without it, a slide stops dead
  at any step.
- The mod's ground checks use the layers the game counts as ground for Hornet
  (8 and 13).
- Standing up needs a fresh left/right press, solid ground and MinLieTime.
  The stand-up plays through the game's animation controller
  (`PlayClipForced`), so it gets the wake-up's own cloak sounds.
- A hit while down hands control back just before the damage lands (a prefix
  on `TakeDamage`, for enemy hits the game will accept), so the normal
  knockback plays out. Hazards are left to the hazard respawn.
- Falling into water ends the trip just before the splash.
- Cutscenes that take and give back control during a trip are held off: she
  stays down, and MinLieTime restarts when the cutscene ends.
  (`RegainControl` is blocked while tripped; `StartAnimationControl` and the
  animation controller's `StartControl*` are blocked so the trip's animation
  stays.)
- A room transition, death, hazard respawn or scene change mid-trip ends the
  trip and leaves her to the game.
- While down, `CanQuickMap` and `CanOpenInventory` answer no.
- On standing up, any trigger area she slid or fell into is told she left and
  came back in.

### Wall and ledge slips

- **Catching a wall:** one roll each time she starts touching a climbable wall
  in the air (with Cling Grip and the player in control; not dashing,
  sprinting or mantling). Contact that drops out for under a tenth of a second
  counts as the same catch. The roll runs in a **prefix** on
  `HeroController.Update`: physics registers the contact before the game's
  update, so a slip cancels the catch before a jump pressed on the same frame
  can turn it into a wall jump.
- **On a wall:** while she's sliding down or clinging to one, a slip is rolled
  each frame like a trip.
- A wall slip lets go through the game's `CancelWallsliding`, then ends the
  climb: any rising jump is cut off (`CancelHeroJump`), upward speed goes to
  zero, the push from the last wall jump stops (`wallLocked`, `wallJumpedL/R`),
  and any queued wall jump is dropped (`queuedWallJumpInterrupt`). She falls
  along the wall she slipped from.
- **Ledges:** the ledge grab is the game's "Mantle" PlayMaker state machine:
  Idle, checks for a ledge, Take Control, **Cling** (hanging on the lip, with
  the grab sound), Vault (pulling up), Land. Entering Cling gets one roll at
  the per-catch chance. On a slip, she hangs for 0.1s, then the mod sends the
  mantle machine `FSM CANCEL` and hands back what the grab took (control,
  animation, gravity). Once the machine moves on to Vault, the climb is
  committed. The machine's own Drop state is never reached, so it isn't used.
- Every slip gives back her double jump and air dash (`ResetAirMoves`), shows
  the spark (`nailTerrainImpactEffectPrefab`, at the wall at her middle height
  and a random angle, as the game spawns it) and plays SlipSound.
- **The no-grab window** lasts SlipNoGrabTime. During it, `CanWallSlide`,
  `CanStartWithWallSlide` and `CanWallJump` answer no, and the "AIR MANTLE"
  event that starts a ledge grab (sent from `HeroController.Update`) is
  stopped on its way into the mantle machine. For the startle at its start,
  `CanDoubleJump` answers no and a double jump the game queued from an early
  press is forgotten.
- **Phantom ground:** right after a slip, her feet can clip the wall and the
  game's physics counts her as on the ground for a step or two, between
  frames. That would end the window and give her the coyote-time jump
  (`ledgeBufferSteps`) for leaving the ground. So during the window, the
  coyote buffer is cleared every frame, `CanJump` only allows a jump if the
  mod's own check (rays down from her feet) finds her standing on something,
  and the window only ends on a landing that check confirms.
- The window also ends on death, respawn, room change, or the mod being
  switched off.

## Log messages

The log is `BepInEx/LogOutput.log`.

Always written:

- the plugin loading, with its version;
- a trip ended by a scene change (names the scene);
- a trip ended just before water (names the object);
- damage the game missed while she was down was applied (names the source);
- control handed back because she was held in mid-air;
- an animation in LyingClip or RiseClip that doesn't exist (lists every
  animation Hornet has);
- the fall skip settings removing every frame;
- the game's `CancelWallsliding` not found (wall slips are then off);
- a SlipSound that isn't a loaded clip (once per name);
- the spark, the landing dust, the bump check or re-entering an area failing.

Only with DetailedLogging on:

- trips starting and ending, the sprint state after cancelling a sprint, and
  each trip's slide distance; a slide stopped early, with what's ahead of her
  and how high;
- the stand-up animation's frame list (first trip each session);
- areas re-entered after standing up;
- each slip with its time, the no-grab window ending (and why), a jump blocked
  during the window, and any double jump within two seconds of a slip;
- the mantle state after a ledge slip;
- loaded sound clips that might suit SlipSound (first slip each session);
- the sprint state machine, written to `BepInEx/Stumble.SprintFsm.txt` the
  first time she sprints, and each of its state changes;
- the mantle state machine, written to `BepInEx/Stumble.MantleFsm.txt` the
  first time she grabs a ledge, and each change of its state or of her wall
  flags (up to 200 lines a session).

## Releasing

To be decided for the Silksong version: where it's published, how it's
packaged, and an equivalent of the Hollow Knight version's Path of Pain rule.
