using BepInEx;
using BepInEx.Logging;
using GlobalEnums;
using HarmonyLib;
using UnityEngine;

namespace Stumble
{
    /// <summary>
    /// Every so often while Hornet is running on the ground, she trips: she
    /// falls over, slides, and lies flat until the player presses left or
    /// right, then gets back up. How often is set by Clumsiness.
    ///
    /// Ported from Stumble for Hollow Knight. The files:
    ///   StumblePlugin.cs    start-up, starting and ending a trip
    ///   StumblePatches.cs   the Harmony patches into the game
    ///   StumbleSequence.cs  one trip from start to finish, and its safety checks
    ///   StumbleEffects.cs   the fall animation, sounds and dust
    ///   StumbleSlip.cs      wall and ledge slips, and the no-grab window after one
    ///   StumbleSettings.cs  the settings and their defaults
    ///   StumbleDiagnostics.cs  DetailedLogging output (the sprint, wall and ledge state machines)
    /// </summary>
    [BepInPlugin(Guid, "Stumble", Version)]
    public partial class StumblePlugin : BaseUnityPlugin
    {
        public const string Guid = "com.tcm.stumble";
        public const string Version = "0.1.0.15";

        internal static StumblePlugin Instance;
        internal static ManualLogSource Log;

        private StumbleSettings _settings;
        private Harmony _harmony;

        // The trip in progress, or null. Everything about one trip lives in
        // this object, so each trip starts fresh and ending one is one step.
        private ActiveTrip _trip;

        internal bool Tripping => _trip != null;

        private void Awake()
        {
            Instance = this;
            Log = Logger;
            _settings = new StumbleSettings(Config);
            _settings.Enabled.SettingChanged += (_, __) =>
            {
                if (!_settings.Enabled.Value) EndTrip(_trip, TripEnd.StandUp);
            };

            _harmony = new Harmony(Guid);
            _harmony.PatchAll(typeof(StumblePatches));
            UnityEngine.SceneManagement.SceneManager.activeSceneChanged += (_, scene) =>
            {
                EndGrabLockout();
                if (_trip == null) return;
                EndTrip(_trip, TripEnd.GameTookOver);
                Log.LogInfo($"Trip ended by a scene change ({scene.name}).");
            };

            Log.LogInfo($"Stumble {Version} loaded.");
        }

        // ---- Starting a trip -------------------------------------------------

        /// <summary>Runs after HeroController.Update, once a frame.</summary>
        internal void OnHeroUpdate(HeroController hc)
        {
            // A trip whose hero was destroyed (quit to menu, etc.) died with her.
            if (_trip != null && _trip.Hero == null) _trip = null;

            // How the sprint state machine moves (StumbleDiagnostics.cs).
            if (_settings.DetailedLogging.Value) WatchSprint(hc);

            // How walls and ledge grabs behave (StumbleDiagnostics.cs).
            if (_settings.DetailedLogging.Value) WatchWalls(hc);

            if (_trip != null) return;
            if (!_settings.Enabled.Value)
            {
                EndGrabLockout();
                return;
            }

            // Walls and ledges (StumbleSlip.cs). On or against a wall, no trip.
            if (UpdateWallSlips(hc)) return;

            if (IsRunningOnGround(hc))
            {
                if (TripRollSucceeds(_settings.AverageTripSeconds())) StartTrip(hc, fromSprint: false);
            }
            else if (IsSprintingOnGround(hc))
            {
                if (TripRollSucceeds(_settings.AverageSprintTripSeconds())) StartTrip(hc, fromSprint: true);
            }
        }

        /// <summary>
        /// This frame's roll. The chance is scaled to how long the frame took,
        /// so trips average one per averageSeconds of running at any frame rate.
        /// </summary>
        private static bool TripRollSucceeds(float averageSeconds)
        {
            float chance = 1f - Mathf.Exp(-Time.deltaTime / averageSeconds);
            return Random.value < chance;
        }

        /// <summary>
        /// A steady sprint along the ground. The sprint is run by a PlayMaker
        /// state machine that takes control away from the player while it
        /// runs, so it's recognised by that machine's state instead of the
        /// control flags. Turning, jumping, attacking and wall-running out of
        /// a sprint are other states, so they're left alone.
        /// </summary>
        private static bool IsSprintingOnGround(HeroController hc)
        {
            HeroControllerStates s = hc.cState;
            if (!s.isSprinting || !s.onGround || s.dashing || s.recoiling || s.transitioning
                || s.dead || s.hazardDeath || s.hazardRespawning || s.isPaused || s.swimming) return false;

            PlayMakerFSM fsm = hc.sprintFSM;
            string state = fsm != null ? fsm.ActiveStateName : null;
            if (state != "Ground Sprint L" && state != "Ground Sprint R") return false;

            // Coming out of a turn, the sprint builds up again from almost a
            // standstill. Until she's going faster than a run, she isn't
            // really sprinting yet.
            return hc.Body != null && Mathf.Abs(hc.Body.linearVelocity.x) > hc.RUN_SPEED;
        }

        private static bool IsRunningOnGround(HeroController hc)
        {
            HeroControllerStates s = hc.cState;
            return hc.acceptingInput
                && !hc.controlReqlinquished
                && hc.hero_state == ActorStates.running
                && s.onGround
                && !s.dashing
                && !s.isSprinting
                && !s.focusing
                && !s.isBinding
                && !s.recoiling
                && !s.transitioning
                && !s.dead
                && !s.hazardDeath
                && !s.hazardRespawning
                && !s.isPaused
                && !s.swimming;
        }

        private void StartTrip(HeroController hc, bool fromSprint)
        {
            tk2dSpriteAnimator anim = hc.GetComponent<tk2dSpriteAnimator>();
            HeroAnimationController animCtrl = hc.GetComponent<HeroAnimationController>();
            Rigidbody2D body = hc.Body;
            Collider2D collider = hc.GetComponent<Collider2D>();
            if (anim == null || animCtrl == null || body == null || collider == null) return;

            tk2dSpriteAnimationClip lying = FindClip(animCtrl, anim, _settings.LyingClip.Value);
            if (lying == null) return;

            tk2dSpriteAnimationClip rise = null;
            if (!string.IsNullOrEmpty(_settings.RiseClip.Value))
                rise = FindClip(animCtrl, anim, _settings.RiseClip.Value);

            var trip = new ActiveTrip(hc, body, collider, anim, animCtrl)
            {
                LyingClip = lying,
                RiseClip = rise,
                FallClip = _settings.FallAnimation.Value ? GetFallClip(rise, fromSprint) : null,
                FromSprint = fromSprint
            };
            _trip = trip;
            if (_settings.DetailedLogging.Value) Log.LogInfo(fromSprint ? "Trip started from a sprint." : "Trip started.");
            hc.StartCoroutine(TripRoutine(trip));
        }

        // ---- Ending a trip -------------------------------------------------

        private enum TripEnd
        {
            /// <summary>Hand control back: standing up, a hit, water, the mod switched off.</summary>
            StandUp,

            /// <summary>The game is taking over: room transition, death, hazard respawn.</summary>
            GameTookOver
        }

        /// <summary>
        /// Ends a trip. The only place a trip ends, whatever the reason. The
        /// trip's routine notices on its next step and stops by itself.
        /// Does nothing if this trip has already ended.
        /// </summary>
        private void EndTrip(ActiveTrip trip, TripEnd how)
        {
            if (trip == null || _trip != trip) return;

            // Clear the trip first, so the patches let the calls below through.
            _trip = null;

            HeroController hc = trip.Hero;
            if (hc == null) return;
            hc.StartAnimationControl();

            // A cutscene or the death sequence took control during the trip:
            // it hands control back itself when it's done.
            if (trip.ExternalHold) return;

            if (how == TripEnd.StandUp)
            {
                hc.RegainControl();
            }
            else
            {
                // Put Hornet back the way she'd be if she'd never tripped, then
                // step aside. RegainControl would start her moving
                // mid-sequence, so only the trip's hold is dropped.
                hc.controlReqlinquished = false;
            }
        }

        // ---- Called from the patches -----------------------------------------

        /// <summary>
        /// A hit is about to land. If Hornet is down, control goes back first,
        /// so the game's knockback plays out as it would otherwise. Hazards
        /// (spikes, pits) are left to the hazard respawn, which takes control
        /// itself.
        /// </summary>
        internal void OnTakeDamage(HeroController hc, int damageAmount, HazardType hazardType)
        {
            if (_trip == null || damageAmount <= 0) return;
            if (hazardType != HazardType.ENEMY && hazardType != HazardType.NON_HAZARD && hazardType != HazardType.EXPLOSION) return;
            if (!hc.CanTakeDamage()) return;
            EndTrip(_trip, TripEnd.StandUp);
        }

        internal void OnLeavingScene()
        {
            if (_trip == null) return;
            EndTrip(_trip, TripEnd.GameTookOver);
            if (_settings.DetailedLogging.Value) Log.LogInfo("Trip ended: leaving the room.");
        }

        // Cutscenes take control of Hornet when they start and hand it back
        // when they end, with no idea a trip is going on. While tripped, the
        // mod keeps hold of her through both: she can't stand up during the
        // cutscene, and when it ends she's still down, with MinLieTime counted
        // from that moment.

        internal void OnRelinquishControl()
        {
            if (_trip != null && !_trip.TakingControl) _trip.ExternalHold = true;
        }

        /// <summary>Returns false to keep control taken while tripped.</summary>
        internal bool OnRegainControl()
        {
            if (_trip == null) return true;
            _trip.ExternalHold = false;
            _trip.RestartLieClock = true;
            return false;
        }

        // ---- Small helpers -------------------------------------------------

        /// <summary>Writes to the log only with DetailedLogging on.</summary>
        private void LogDetail(string message)
        {
            if (_settings.DetailedLogging.Value) Log.LogInfo(message);
        }

        private readonly System.Collections.Generic.HashSet<string> _warnedClips =
            new System.Collections.Generic.HashSet<string>();

        /// <summary>
        /// A clip by name, through the game's own lookup (which picks the
        /// version for the equipped crest). A missing name is logged once,
        /// with every clip Hornet has, so the right name can go in the config.
        /// </summary>
        private tk2dSpriteAnimationClip FindClip(HeroAnimationController animCtrl, tk2dSpriteAnimator anim, string name)
        {
            tk2dSpriteAnimationClip clip = null;
            try { clip = animCtrl.GetClip(name); } catch { }
            if (clip == null) clip = anim.GetClipByName(name);
            if (clip != null) return clip;

            if (_warnedClips.Add(name))
            {
                var names = new System.Collections.Generic.List<string>();
                if (anim.Library != null)
                    foreach (tk2dSpriteAnimationClip c in anim.Library.clips)
                        if (c != null && !string.IsNullOrEmpty(c.name)) names.Add(c.name);
                names.Sort();
                Log.LogWarning($"Animation \"{name}\" not found. Hornet's animations: {string.Join(", ", names)}");
            }
            return null;
        }
    }
}
