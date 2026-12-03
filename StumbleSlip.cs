using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace Stumble
{
    // Wall slips: losing grip as a wall is caught, while sliding down or
    // clinging to one, or while hanging on a ledge before pulling up. After a
    // slip, a short window where walls and ledges can't be grabbed, and a
    // startle at its start where double jumps don't work either.
    public partial class StumblePlugin
    {
        // Contact that drops out for less than this and comes back is the
        // same contact, so a flicker doesn't count as a new catch.
        private const float WallContactRearm = 0.1f;

        // Seconds Hornet visibly hangs on a ledge before a slip lets go.
        private const float LedgeSlipDelay = 0.1f;

        // The mantle state machine's state where she hangs on the lip. Once it
        // moves on (the vault up), the climb is committed.
        private const string MantleClingState = "Cling";

        private bool _wasTouchingWall;
        private float _wallContactEndedAt = -1f;

        private string _lastMantleStateForSlip;
        private float _ledgeSlipAt = -1f; // when a rolled ledge slip lets go, or -1

        // The no-grab window after a slip.
        private HeroController _noGrabHero;
        private float _noGrabUntil;
        private float _startleUntil;

        internal bool GrabBlocked => _noGrabHero != null && Time.time < _noGrabUntil;
        internal bool Startled => GrabBlocked && Time.time < _startleUntil;

        // Private HeroController members, looked up once by name.
        private static readonly AccessTools.FieldRef<HeroController, bool> TouchingWallL =
            SafeFieldRef<bool>("touchingWallL");
        private static readonly AccessTools.FieldRef<HeroController, bool> TouchingWallR =
            SafeFieldRef<bool>("touchingWallR");
        private static readonly AccessTools.FieldRef<HeroController, bool> DoubleJumpQueuing =
            SafeFieldRef<bool>("doubleJumpQueuing");
        private static readonly AccessTools.FieldRef<HeroController, int> LedgeBufferSteps =
            SafeFieldRef<int>("ledgeBufferSteps");
        private static readonly AccessTools.FieldRef<HeroController, bool> QueuedWallJumpInterrupt =
            SafeFieldRef<bool>("queuedWallJumpInterrupt");
        private static readonly AccessTools.FieldRef<HeroController, bool> WallLocked =
            SafeFieldRef<bool>("wallLocked");
        private static readonly AccessTools.FieldRef<HeroController, bool> WallJumpedL =
            SafeFieldRef<bool>("wallJumpedL");
        private static readonly AccessTools.FieldRef<HeroController, bool> WallJumpedR =
            SafeFieldRef<bool>("wallJumpedR");
        private static readonly System.Reflection.MethodInfo CancelWallslidingMethod =
            AccessTools.Method(typeof(HeroController), "CancelWallsliding");

        private static AccessTools.FieldRef<HeroController, T> SafeFieldRef<T>(string name)
        {
            try { return AccessTools.FieldRefAccess<HeroController, T>(name); }
            catch { return null; }
        }

        /// <summary>
        /// Every frame, before trips are rolled: the no-grab window, a ledge
        /// slip in progress, and the rolls for wall slips. Returns true if
        /// Hornet is on or against a wall (or slipping), so no trip is rolled.
        /// </summary>
        private bool UpdateWallSlips(HeroController hc)
        {
            UpdateGrabLockout(hc);
            if (_settings.AverageSlipSeconds() <= 0f && _settings.GrabSlipChance() <= 0f)
            {
                _ledgeSlipAt = -1f;
                return false;
            }

            if (UpdateLedgeSlip(hc)) return true;

            // Sliding down or clinging to a wall: rolled the same way as a trip.
            if (IsOnWall(hc))
            {
                float average = _settings.AverageSlipSeconds();
                if (average > 0f && Random.value < 1f - Mathf.Exp(-Time.deltaTime / average))
                    StartSlip(hc, WallSide(hc), hc.cState.wallClinging ? "clinging" : "sliding down a wall");
                return true;
            }
            return false;
        }

        /// <summary>
        /// Before HeroController.Update: catching a wall gets one roll,
        /// however briefly she touches it. Physics registers the contact
        /// before the game's update, so rolling here lets a slip cancel the
        /// catch before a jump pressed on the same frame turns it into a wall
        /// jump.
        /// </summary>
        internal void OnHeroUpdatePrefix(HeroController hc)
        {
            if (_trip != null || !_settings.Enabled.Value || _settings.GrabSlipChance() <= 0f) return;
            if (WallContactBegan(hc) && Random.value < _settings.GrabSlipChance())
                StartSlip(hc, WallSide(hc), "catching a wall");
        }

        /// <summary>
        /// True on the frame Hornet, in the air with Cling Grip and the player
        /// in control, starts touching a wall she could climb. Not while
        /// dashing or during the no-grab window.
        /// </summary>
        private bool WallContactBegan(HeroController hc)
        {
            HeroControllerStates s = hc.cState;
            bool touching = s.touchingWall
                && !s.touchingNonSlider
                && !s.onGround
                && !s.dashing
                && !s.isSprinting
                && !s.mantling
                && hc.acceptingInput
                && !hc.controlReqlinquished
                && !s.recoiling
                && !s.transitioning
                && !s.dead
                && !s.hazardDeath
                && !s.hazardRespawning
                && !s.isPaused
                && PlayerData.instance != null
                && PlayerData.instance.hasWalljump;

            bool began = touching && !_wasTouchingWall
                && Time.time - _wallContactEndedAt >= WallContactRearm;
            if (!touching && _wasTouchingWall) _wallContactEndedAt = Time.time;
            _wasTouchingWall = touching;
            return began && !GrabBlocked;
        }

        /// <summary>Sliding down or clinging to a wall, with the player in control.</summary>
        private static bool IsOnWall(HeroController hc)
        {
            HeroControllerStates s = hc.cState;
            return (s.wallSliding || s.wallClinging)
                && hc.acceptingInput
                && !hc.controlReqlinquished
                && !s.recoiling
                && !s.transitioning
                && !s.dead
                && !s.hazardDeath
                && !s.hazardRespawning
                && !s.isPaused;
        }

        // ---- Ledges ----------------------------------------------------------

        /// <summary>
        /// The mantle reaching its hanging state gets one roll. A slip lets
        /// her hang for LedgeSlipDelay, then cancels the mantle and drops her.
        /// If the mantle moves on first (the vault), the climb goes ahead.
        /// Returns true while a ledge grab or a pending ledge slip is going on.
        /// </summary>
        private bool UpdateLedgeSlip(HeroController hc)
        {
            PlayMakerFSM mantle = hc.mantleFSM;
            if (mantle == null) return false;

            string state = mantle.ActiveStateName;
            bool enteredCling = state == MantleClingState && _lastMantleStateForSlip != MantleClingState;
            _lastMantleStateForSlip = state;

            if (state != MantleClingState)
            {
                _ledgeSlipAt = -1f;
                return hc.cState.mantling;
            }

            if (enteredCling && Random.value < _settings.GrabSlipChance())
                _ledgeSlipAt = Time.time + LedgeSlipDelay;

            if (_ledgeSlipAt >= 0f && Time.time >= _ledgeSlipAt)
            {
                _ledgeSlipAt = -1f;
                SlipOffLedge(hc);
            }
            return true;
        }

        /// <summary>
        /// Lets go of a ledge mid-grab: cancels the mantle the way the game
        /// does when something interrupts it, then hands back what the grab
        /// took (control, animation, gravity). She's facing the ledge, so the
        /// spark goes on that side.
        /// </summary>
        private void SlipOffLedge(HeroController hc)
        {
            int wallSide = hc.cState.facingRight ? 1 : -1;
            hc.mantleFSM.SendEvent("FSM CANCEL");
            hc.RegainControl();
            hc.StartAnimationControl();
            hc.AffectedByGravity(true);
            if (hc.Body != null) hc.Body.linearVelocity = Vector2.zero;
            BeginSlipAftermath(hc, wallSide, "hanging on a ledge");
            if (_settings.DetailedLogging.Value)
                Log.LogInfo($"Ledge slip: mantle state after cancelling: {hc.mantleFSM.ActiveStateName}, mantling={hc.cState.mantling}, controlReqlinquished={hc.controlReqlinquished}.");
        }

        // ---- Starting a slip -------------------------------------------------

        /// <summary>Lets go of the wall, then the spark, sound and no-grab window.</summary>
        private void StartSlip(HeroController hc, int wallSide, string when)
        {
            if (CancelWallslidingMethod == null)
            {
                if (_warnedNoCancel) return;
                _warnedNoCancel = true;
                Log.LogWarning("The game's way of letting go of a wall (CancelWallsliding) wasn't found, so wall slips are off.");
                return;
            }
            CancelWallslidingMethod.Invoke(hc, null);
            StopClimbing(hc);
            BeginSlipAftermath(hc, wallSide, when);
        }

        /// <summary>
        /// Losing grip ends the climb: any jump still rising is cut off, the
        /// push away from the last wall jumped off stops, and she drops along
        /// the wall she slipped from instead of carrying on up or across.
        /// </summary>
        private static void StopClimbing(HeroController hc)
        {
            hc.CancelHeroJump();
            hc.cState.wallJumping = false;
            if (WallLocked != null) WallLocked(hc) = false;
            if (WallJumpedL != null) WallJumpedL(hc) = false;
            if (WallJumpedR != null) WallJumpedR(hc) = false;
            if (QueuedWallJumpInterrupt != null) QueuedWallJumpInterrupt(hc) = false;
            if (hc.Body != null)
                hc.Body.linearVelocity = new Vector2(0f, Mathf.Min(hc.Body.linearVelocity.y, 0f));
        }

        private bool _warnedNoCancel;

        private void BeginSlipAftermath(HeroController hc, int wallSide, string when)
        {
            // A slip counts as touching the wall: double jump and air dash back.
            hc.ResetAirMoves();
            ShowSlipSpark(hc, wallSide);
            PlaySlipSound(hc);

            _noGrabHero = hc;
            float noGrab = _settings.NoGrabTime;
            _noGrabUntil = Time.time + noGrab;
            float startle = Mathf.Min(_settings.StartleTime, noGrab);
            _startleUntil = startle > 0f ? Time.time + startle : 0f;
            _wasTouchingWall = false;
            _loggedBlockedJump = false;

            _lastSlipAt = Time.time;
            LogDetail($"Wall slip at {Time.time:0.00}s: {when}. No-grab window {noGrab:0.00}s, startle {startle:0.00}s.");
        }

        private float _lastSlipAt = -10f;

        /// <summary>
        /// With DetailedLogging on: a double jump soon after a slip is logged with how
        /// long after the slip it came and whether the startle was still on,
        /// to check the startle holds.
        /// </summary>
        internal void OnDoubleJump(HeroController hc)
        {
            float since = Time.time - _lastSlipAt;
            if (since > 2f) return;
            LogDetail($"Double jump {since:0.00}s after a slip (startle {(Startled ? "STILL ON" : "over")}, " +
                $"no-grab window {(GrabBlocked ? "on" : "over")}, onGround={hc.cState.onGround}, controlReqlinquished={hc.controlReqlinquished}).");
        }

        /// <summary>
        /// Every frame: ends the no-grab window once time is up or Hornet
        /// lands, dies, respawns or changes room. During the startle, forgets
        /// any double jump the game is holding on to from a press.
        /// </summary>
        private void UpdateGrabLockout(HeroController hc)
        {
            if (_noGrabHero == null) return;
            HeroControllerStates s = hc.cState;
            string reason = _noGrabHero != hc ? "different hero"
                : !GrabBlocked ? "time up"
                : s.dead || s.hazardDeath || s.hazardRespawning ? "death or respawn"
                : s.transitioning ? "room change"
                // The game's ground flag can flicker on for a physics step as
                // her feet clip the wall, so a landing is confirmed by the
                // mod's own check that she's standing on something.
                : s.onGround && StandingOnTerrain(hc) ? "landed"
                : null;
            if (reason != null)
            {
                LogDetail($"No-grab window ended {Time.time - _lastSlipAt:0.00}s after the slip: {reason}.");
                EndGrabLockout();
                return;
            }

            // No coyote-time jump: she was never on the ground. And no wall
            // jump the game queued during the window, to fire when it ends.
            if (LedgeBufferSteps != null) LedgeBufferSteps(hc) = 0;
            if (QueuedWallJumpInterrupt != null) QueuedWallJumpInterrupt(hc) = false;
            if (Startled && DoubleJumpQueuing != null) DoubleJumpQueuing(hc) = false;
        }

        /// <summary>
        /// During the no-grab window, a normal jump only if she's really
        /// standing on something (the mod's own check). Stops a jump straight
        /// up the wall when her feet clip it and the game briefly counts her
        /// as grounded, or gives her the coyote-time jump for leaving it.
        /// </summary>
        internal bool AllowJumpDuringSlip(HeroController hc)
        {
            if (!GrabBlocked || StandingOnTerrain(hc)) return true;
            if (!_loggedBlockedJump)
            {
                _loggedBlockedJump = true;
                LogDetail($"Blocked a jump {Time.time - _lastSlipAt:0.00}s after a slip (game's onGround={hc.cState.onGround}, " +
                    $"coyote buffer={(LedgeBufferSteps != null ? LedgeBufferSteps(hc).ToString() : "?")}).");
            }
            return false;
        }

        private bool _loggedBlockedJump;

        /// <summary>Rays down from the left, middle and right of her feet onto terrain.</summary>
        private bool StandingOnTerrain(HeroController hc)
        {
            Collider2D col = hc.GetComponent<Collider2D>();
            if (col == null) return hc.cState.onGround;
            Bounds b = col.bounds;
            float y = b.min.y + 0.05f;
            float inset = Mathf.Min(0.05f, b.extents.x);
            foreach (float x in new[] { b.min.x + inset, b.center.x, b.max.x - inset })
                if (Physics2D.Raycast(new Vector2(x, y), Vector2.down, 0.15f, TerrainMask).collider != null)
                    return true;
            return false;
        }

        internal void EndGrabLockout()
        {
            _noGrabHero = null;
            _noGrabUntil = 0f;
            _startleUntil = 0f;
        }

        /// <summary>1 if the wall is on her right, -1 on her left.</summary>
        private static int WallSide(HeroController hc)
        {
            if (TouchingWallR != null && TouchingWallR(hc)) return 1;
            if (TouchingWallL != null && TouchingWallL(hc)) return -1;
            // Sliding down a wall, she faces away from it.
            return hc.cState.facingRight ? -1 : 1;
        }

        // ---- The spark and the sound -----------------------------------------

        /// <summary>
        /// Hornet's own spark for her needle hitting terrain, against the wall
        /// at her middle height, at a random angle as the game spawns it.
        /// </summary>
        private void ShowSlipSpark(HeroController hc, int wallSide)
        {
            if (!_settings.SlipSpark.Value) return;
            GameObject spark = hc.nailTerrainImpactEffectPrefab;
            Collider2D col = hc.GetComponent<Collider2D>();
            if (spark == null || col == null) return;

            Bounds b = col.bounds;
            Vector3 at = new Vector3(wallSide > 0 ? b.max.x : b.min.x, b.center.y, hc.transform.position.z);
            try
            {
                spark.Spawn(at, Quaternion.Euler(0f, 0f, Random.Range(0f, 360f)));
            }
            catch (System.Exception e)
            {
                Log.LogWarning("Couldn't show the slip spark: " + e.Message);
            }
        }

        private readonly Dictionary<string, AudioClip> _foundClips =
            new Dictionary<string, AudioClip>(System.StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _warnedSounds = new HashSet<string>();
        private bool _loggedSoundCandidates;

        /// <summary>
        /// SlipSound, by clip name, through one of Hornet's audio sources so
        /// the game's volume applies. Blank plays nothing. A clip is kept once
        /// found, so it keeps playing in areas that wouldn't load it.
        /// </summary>
        private void PlaySlipSound(HeroController hc)
        {
            if (_settings.DetailedLogging.Value) LogSoundCandidatesOnce();

            string wanted = (_settings.SlipSound.Value ?? "").Trim();
            if (wanted.Length == 0) return;

            if (!_foundClips.TryGetValue(wanted, out AudioClip clip) || clip == null)
            {
                clip = Resources.FindObjectsOfTypeAll<AudioClip>()
                    .FirstOrDefault(c => c != null && string.Equals(c.name, wanted, System.StringComparison.OrdinalIgnoreCase));
                if (clip != null) _foundClips[wanted] = clip;
            }

            AudioSource source = hc.GetComponentsInChildren<AudioSource>(true)
                .Where(a => a != null)
                .OrderByDescending(a => a.outputAudioMixerGroup != null)
                .FirstOrDefault();

            if (clip != null && source != null) source.PlayOneShot(clip);
            else if (_warnedSounds.Add(wanted))
                Log.LogWarning($"Slip sound \"{wanted}\" isn't a sound clip loaded right now.");
        }

        /// <summary>
        /// With DetailedLogging on: on the first slip each session, lists loaded sound
        /// clips whose names suggest a tink or a grab, as candidates for
        /// SlipSound.
        /// </summary>
        private void LogSoundCandidatesOnce()
        {
            if (_loggedSoundCandidates) return;
            _loggedSoundCandidates = true;

            string[] hints = { "tink", "clang", "clink", "impact", "terrain", "grab", "edge", "wall", "slip", "scrape", "needle" };
            List<string> names = Resources.FindObjectsOfTypeAll<AudioClip>()
                .Where(c => c != null && !string.IsNullOrEmpty(c.name))
                .Select(c => c.name)
                .Where(n => hints.Any(h => n.IndexOf(h, System.StringComparison.OrdinalIgnoreCase) >= 0))
                .Distinct()
                .OrderBy(n => n)
                .ToList();
            LogDetail($"Possible slip sounds loaded right now ({names.Count}): {string.Join(", ", names)}");
        }
    }
}
