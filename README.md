# Stumble (Silksong)

Every so often while running, Hornet will trip, fall flat on her face, and
have to pick herself back up. Walls and ledges aren't safe either.

![Ow.](stumble.gif)

A port of [Stumble for Hollow Knight](https://github.com/BShadid/HKStumbleMod).

## Installation

Stumble is a [BepInEx 5](https://github.com/BepInEx/BepInEx) plugin. With
BepInEx installed in Silksong, put `Stumble.dll` in
`BepInEx/plugins/Stumble/`.

To change settings in the game, also install
[ConfigurationManager](https://github.com/BepInEx/BepInEx.ConfigurationManager)
and press F1.

## What happens

- She can trip whenever she's running along the ground, and more often while
  sprinting: she's going faster and paying less attention.
- She slides forward with her momentum (further out of a sprint), falls, and
  stays down until you press left or right once again. A slide can carry her
  right off a ledge.

  ![Mind the gap.](stumble-tumble.gif)

- Getting hit while she's down knocks her back as usual.
- With Cling Grip, she can lose her grip as she catches a wall, or while
  sliding down or clinging to one. A spark marks the spot. She drops off and
  can't grab a wall, grab a ledge or wall-jump again until she lands or a
  moment passes. Even a failed grab gives back her double jump and air dash,
  as touching a wall always does. The slip startles her, so a double jump
  pressed right as she loses her grip does nothing, but a quick one a beat
  later might still save her.

  ![Butterfingers.](stumble-slip.gif)
- Ledges too: she can catch the lip, hang there for a moment, and lose her
  grip before she pulls herself up. Once she's climbing over, she's safe.

## Options

In the game, press F1 (ConfigurationManager) and find **Stumble**.

| Option | What it does |
|---|---|
| Stumble | Turns the mod on or off. |
| Clumsiness | How often she trips: Low, Medium (default), High or Very High. |
| WallClumsiness | How often she loses her grip on walls and ledges: Off, Low, Medium (default), High or Very High. |
| DetailedLogging | Extra detail in the log, for reporting problems. |

Everything else is under the numbered sections in the same window, and in
`BepInEx/config/com.tcm.stumble.cfg`. [DEVELOPING.md](DEVELOPING.md) lists
every setting.

## Good to know

- She can't trip mid-dash, in the air, while binding or swimming, or
  in the moment a sprint is building back up after a turn.
- The map and inventory can't be opened while she's down. The pause menu
  still works.
- Tripping into a cutscene keeps her down until it's over.
- Falling into water ends the trip just before the splash, so swimming works
  normally.
- A trip isn't damage.
- How often she trips or slips doesn't depend on your frame rate.
- No multiplayer: the Hollow Knight version's help-ups need HKMP, which
  doesn't support Silksong.

## Reporting problems

1. Turn on **DetailedLogging**.
2. Make the problem happen again.
3. Open an issue describing what happened, and attach `BepInEx/LogOutput.log`
   and a list of your other installed plugins.

## Credits

Made by TCM, with help from Claude (Anthropic).

Building the mod from source is covered in [DEVELOPING.md](DEVELOPING.md).
