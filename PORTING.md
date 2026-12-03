# Porting Stumble to Silksong

Notes from decompiling Silksong's `Assembly-CSharp.dll` (ILSpy, output in
`C:\Claude\SilksongDecomp`, not for committing). Game runs Unity 6000.0.50;
mods load through BepInEx 5.4.23 with Harmony. Settings move to a BepInEx
config file, which ConfigurationManager shows in game (F1).

## Hollow Knight -> Silksong

| Stumble uses (HK) | Silksong | Notes |
|---|---|---|
| Modding API `Mod` class | BepInEx `BaseUnityPlugin` | Plugin goes in `BepInEx/plugins/Stumble/`. |
| `On.HeroController.X += ...` | Harmony `[HarmonyPatch]` prefix/postfix | Private methods patch by name too. |
| `GlobalSettings` + menu | `Config.Bind(...)` | `StumbleMenu.cs` not needed. |
| `HeroController` | `HeroController` (12k lines) | Same class name and much the same shape. |
| `cState.onGround`, `hero_state == running` | same | `ActorStates`: grounded, idle, running, airborne, wall_sliding, hard_landing, dash_landing, no_input. |
| Dash end roll: `FinishedDashing` | `FinishedDashing(bool wasDashingDown)` | Ground dash is Hornet's sprint start; `cState.isSprinting` while sprinting. Sprinting is a new thing to roll trips on. |
| `RelinquishControl` / `RegainControl` | same | `controlReqlinquished` (sic) and `acceptingInput` fields. |
| `StopAnimationControl` / `StartAnimationControl` | same | |
| `LyingClip` "Prostrate" | **"Prostrate"** exists | Used by `HeroController.Respawn`. |
| `RiseClip` "Prostrate Rise" | **"Wake Up Ground"** | Respawn plays it after Prostrate. Reverse it for the fall, as in HK. Also "Stun", "HardLand" exist. |
| Playing clips | `animCtrl.PlayClipForced(name)`, `animCtrl.GetClipDuration(name)`, `animCtrl.animator` (tk2dSpriteAnimator) | Same tk2d animator as HK. |
| Damage hook | `TakeDamage(GameObject, CollisionSide, int, HazardType, DamagePropertyFlags)` | Prefix it to stand up before knockback. |
| Scene ends trip | `LeaveScene`, `EnterScene`, `Respawn`, `HazardRespawn` | Also `cState.transitioning`, `hazardRespawning`, `dead`. |
| Water | `HeroWaterController`, `cState.swimming` | Needs a look. |
| Map / inventory block | `CanQuickMap()`, `CanOpenInventory()` | Postfix to false while down. |
| `CanWallSlide` | private `CanWallSlide()` -> `CanContinueWallSlide()` | |
| `CanWallJump` | private `CanWallJump(bool mustBeNearWall = true)` | |
| `CanDoubleJump` | public `CanDoubleJump(bool checkControlState = true)` | |
| `doubleJumpQueuing` | same (private) | |
| `ResetAirMoves` | same (public) | |
| `CancelWallsliding` | same (private) | |
| `touchingWallL` / `touchingWallR` | same | |

## New in Silksong worth deciding on

- **Wall sliding vs clinging.** `cState.wallSliding` needs `playerData.hasWalljump`
  (Cling Grip). `cState.wallClinging` (holding still) needs the wall-cling tool
  equipped and has its own `wallClingCooldownTimer`. Slips could treat these
  differently.
- **Mantling** (`cState.mantling`): Hornet pulls herself up ledges. A new place
  to lose grip.
- **Sprinting** (`cState.isSprinting`): faster than running; could trip more.
- Things that block slides: `SlideSurface.IsHeroInside`, `NoWallClingRegion`.
- No HKMP. Multiplayer is out unless a Silksong multiplayer mod is in use.
