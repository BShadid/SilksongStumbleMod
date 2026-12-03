using System.Collections;
using System.Collections.Generic;
using GlobalEnums;
using UnityEngine;

namespace Stumble
{
    // One trip from start to finish: fall, lie, get up. Plus the safety checks
    // run every frame while Hornet is down.
    public partial class StumblePlugin
    {
        // Safety caps on how long to wait for the fall and stand-up animations.
        private const float MaxFallTime = 3f;
        private const float MaxRiseTime = 3f;

        // Fastest a trip's slide can start: a little above running speed (8.3),
        // or above sprinting speed (about 17) for a trip out of a sprint. The
        // burst at the start of a dash (28) never carries into a slide.
        private const float MaxSlideStartSpeed = 12f;
        private const float MaxSprintSlideStartSpeed = 20f;

        // How far ahead of Hornet's middle to look for ground while sliding.
        private const float EdgeLookahead = 0.15f;

        // Cap on falling speed during a tumble.
        private const float MaxFallSpeed = 20f;

        // How long Hornet may be off the ground without falling before the
        // mod assumes she's stuck and hands control back.
        private const float MaxStuckInAirTime = 0.5f;

        // How far below Hornet to look for water while she's falling, so the
        // trip ends just before she touches it.
        private const float WaterLookahead = 0.6f;

        // Frames Hornet must overlap something damaging, with the game not
        // reacting, before the mod applies the damage itself.
        private const int MissedDamageFrames = 2;

        private int _terrainMask;

        /// <summary>
        /// Everything about one trip in progress. A new one is made for each
        /// trip, so nothing carries over from the last.
        /// </summary>
        private sealed class ActiveTrip
        {
            public readonly HeroController Hero;
            public readonly Rigidbody2D Body;
            public readonly Collider2D Collider;
            public readonly tk2dSpriteAnimator Anim;
            public readonly HeroAnimationController AnimCtrl;

            public tk2dSpriteAnimationClip FallClip;
            public tk2dSpriteAnimationClip LyingClip;
            public tk2dSpriteAnimationClip RiseClip;
            public bool FromSprint;       // tripped mid-sprint

            // Control hand-offs (see the control patches).
            public bool TakingControl;    // the trip's own RelinquishControl call is in progress
            public bool ExternalHold;     // a cutscene or other sequence has taken control
            public bool RestartLieClock;  // control was handed back: restart MinLieTime

            // Movement.
            public float SlideStartVx;
            public float SlideVx;         // the slide speed set this frame
            public float SlideStartX;     // where the slide started, for the log
            public bool LoggedSlideBlock; // a slide that stopped early is logged once
            public float ImpactTripTime = -1f; // TripTime when she hit the floor, or -1
            public float ImpactVx;        // slide speed at that moment
            public bool SlideStopped;
            public float TripTime;
            public bool Grounded;
            public float StuckInAirTime;
            public int DamageOverlapFrames;

            // Impact and landings (see StumbleEffects.cs).
            public bool Impacted;
            public float TimeDown;
            public bool ThudPlayed;
            public float AirTime;
            public bool GameSawFlight;
            public bool GameHardLanding;
            public float LandingWait;

            // Areas Hornet was already in when the trip started.
            public readonly HashSet<Collider2D> TriggersAtStart = new HashSet<Collider2D>();

            public ActiveTrip(HeroController hero, Rigidbody2D body, Collider2D collider,
                tk2dSpriteAnimator anim, HeroAnimationController animCtrl)
            {
                Hero = hero;
                Body = body;
                Collider = collider;
                Anim = anim;
                AnimCtrl = animCtrl;
            }

            public void EndFlight()
            {
                AirTime = 0f;
                GameSawFlight = false;
                GameHardLanding = false;
                LandingWait = 0f;
            }
        }

        // ---- The sequence --------------------------------------------------

        /// <summary>
        /// One trip, one step per frame. Whenever the trip has been ended (by
        /// the routine itself or from outside, through EndTrip), the routine
        /// sees _trip has changed and stops without touching anything.
        /// </summary>
        private IEnumerator TripRoutine(ActiveTrip t)
        {
            HeroController hc = t.Hero;

            float maxSlide = t.FromSprint ? MaxSprintSlideStartSpeed : MaxSlideStartSpeed;
            t.SlideStartVx = Mathf.Clamp(t.Body.linearVelocity.x, -maxSlide, maxSlide);
            t.SlideStartX = t.Body.position.x;
            foreach (Collider2D col in OverlappingTriggers(t)) t.TriggersAtStart.Add(col);

            // Mid-sprint: stop the sprint state machine the way the game does
            // when something interrupts a sprint. Its cancel tidies up (the
            // sprint flag, camera, effects) without handing control back, and
            // the sprint already took control from the player, which the trip
            // now keeps. Gravity is switched back on in case the sprint had it
            // off.
            if (t.FromSprint && hc.sprintFSM != null)
            {
                hc.sprintFSM.SendEvent("FSM CANCEL");
                hc.AffectedByGravity(true);
                LogDetail($"Tripped mid-sprint at speed {t.Body.linearVelocity.x:0.0}; sprint state after cancelling: {hc.sprintFSM.ActiveStateName}, isSprinting={hc.cState.isSprinting}.");
            }

            t.TakingControl = true;
            try { hc.RelinquishControl(); }
            finally { t.TakingControl = false; }
            hc.StopAnimationControl();
            ApplyTripMotion(t);

            // Fall over.
            if (t.FallClip != null)
            {
                t.Anim.Play(t.FallClip);
                float duration = Mathf.Min(ClipLength(t.FallClip), MaxFallTime);
                float thudAt = t.FallClip.fps > 0f
                    ? Mathf.Max(0f, duration - _settings.ThudFramesEarly.Value / t.FallClip.fps)
                    : duration;

                float elapsed = 0f;
                while (elapsed < duration)
                {
                    if (!TickDown(t)) yield break;
                    if (t.Anim.CurrentClip != t.FallClip) t.Anim.Play(t.FallClip);
                    if (elapsed >= thudAt && !t.Impacted && t.Grounded) Impact(t);
                    AdvanceClocks(t);
                    yield return null;
                    elapsed += Time.deltaTime;
                }
                if (_trip != t) yield break;
            }

            // Lie there until the player tries to move again. Any slide left
            // over finishes here, and if she went over a ledge she keeps
            // falling in this pose until she lands.
            t.Anim.Play(t.LyingClip);
            if (!t.Impacted && IsGrounded(t)) Impact(t);

            while (true)
            {
                if (!TickDown(t)) yield break;
                AdvanceClocks(t);

                if (t.RestartLieClock)
                {
                    t.RestartLieClock = false;
                    t.TimeDown = 0f;
                }

                // Something else played over the lying pose: lie back down.
                if (t.Anim.CurrentClip != t.LyingClip) t.Anim.Play(t.LyingClip);

                // Only stand up from solid ground, and never mid-cutscene.
                // WasPressed (not IsPressed) so holding the direction she was
                // running in doesn't instantly stand her back up.
                if (!t.ExternalHold && t.Grounded && t.TimeDown >= _settings.MinLie && MovePressedThisFrame()) break;

                yield return null;
            }

            LogDetail($"{(t.FromSprint ? "Sprint trip" : "Trip")}: slid {Mathf.Abs(t.Body.position.x - t.SlideStartX):0.00} units from speed {t.SlideStartVx:0.0}.");

            // Get back up.
            if (t.RiseClip != null)
            {
                PlayRise(t);
                float duration = Mathf.Min(ClipLength(t.RiseClip), MaxRiseTime);
                for (float elapsed = 0f; elapsed < duration; elapsed += Time.deltaTime)
                {
                    if (_trip != t || HandleInterruption(t)) yield break;
                    if (ApplyMissedDamage(t)) yield break;
                    t.Body.linearVelocity = new Vector2(0f, t.Body.linearVelocity.y);
                    yield return null;
                }
                if (_trip != t) yield break;
            }

            // A cutscene that started while she was getting up keeps her until
            // it's done; control comes back when it ends.
            while (t.ExternalHold)
            {
                if (_trip != t || HandleInterruption(t)) yield break;
                yield return null;
            }
            if (_trip != t) yield break;

            EndTrip(t, TripEnd.StandUp);
            ReenterNewAreas(t);
        }

        /// <summary>
        /// The stand-up, through the game's own animation controller when
        /// possible, so it plays the clip's sounds (the cloak rustle on
        /// "Wake Up Ground").
        /// </summary>
        private void PlayRise(ActiveTrip t)
        {
            try
            {
                t.AnimCtrl.PlayClipForced(_settings.RiseClip.Value);
                if (t.Anim.CurrentClip == t.RiseClip) return;
            }
            catch (System.Exception e)
            {
                if (_settings.DetailedLogging.Value) Log.LogWarning("Playing the stand-up through the game failed: " + e.Message);
            }
            t.Anim.Play(t.RiseClip);
        }

        /// <summary>
        /// One frame while Hornet is falling over or lying down: every check
        /// that can end the trip early, then the slide and the landing
        /// tracking. Returns false if the trip has ended.
        /// </summary>
        private bool TickDown(ActiveTrip t)
        {
            if (_trip != t || HandleInterruption(t)) return false;

            t.Grounded = IsGrounded(t);
            if (StuckInAir(t) || EnteringWater(t) || ApplyMissedDamage(t)) return false;

            LogSlideBlockedOnce(t);
            ApplyTripMotion(t);
            TrackLanding(t);
            return true;
        }

        private static void AdvanceClocks(ActiveTrip t)
        {
            t.TripTime += Time.deltaTime;
            if (t.Impacted) t.TimeDown += Time.deltaTime;
        }

        // ---- Reasons a trip ends early -------------------------------------

        private bool HandleInterruption(ActiveTrip t)
        {
            HeroControllerStates s = t.Hero.cState;
            if (s.dead || s.hazardDeath || s.hazardRespawning || s.transitioning)
            {
                EndTrip(t, TripEnd.GameTookOver);
                return true;
            }
            if (s.recoiling)
            {
                EndTrip(t, TripEnd.StandUp);
                return true;
            }
            return false;
        }

        private bool StuckInAir(ActiveTrip t)
        {
            if (t.Grounded || Mathf.Abs(t.Body.linearVelocity.y) > 0.05f)
            {
                t.StuckInAirTime = 0f;
                return false;
            }

            t.StuckInAirTime += Time.deltaTime;
            if (t.StuckInAirTime < MaxStuckInAirTime) return false;

            Log.LogWarning("Hornet was held in mid-air during a trip; handing control back.");
            EndTrip(t, TripEnd.StandUp);
            return true;
        }

        private bool EnteringWater(ActiveTrip t)
        {
            if (t.Grounded) return false;

            Bounds b = t.Collider.bounds;
            float reach = WaterLookahead + Mathf.Max(0f, -t.Body.linearVelocity.y) * Time.deltaTime * 2f;
            Vector2 center = new Vector2(b.center.x, b.center.y - reach / 2f);
            Vector2 size = new Vector2(b.size.x, b.size.y + reach);

            foreach (Collider2D col in Physics2D.OverlapBoxAll(center, size, 0f))
            {
                if (col == null || !col.isTrigger || !IsWater(col)) continue;
                if (GroundAboveWater(b, reach, col.bounds.max.y)) continue;

                Log.LogInfo($"Trip ended just before entering water ({col.gameObject.name}).");
                EndTrip(t, TripEnd.StandUp);
                return true;
            }
            return false;
        }

        private bool GroundAboveWater(Bounds body, float reach, float waterTop)
        {
            float y = body.min.y + 0.05f;
            float inset = Mathf.Min(0.05f, body.extents.x);
            foreach (float x in new[] { body.min.x + inset, body.center.x, body.max.x - inset })
            {
                RaycastHit2D hit = Physics2D.Raycast(new Vector2(x, y), Vector2.down, reach + 0.05f, TerrainMask);
                if (hit.collider != null && hit.point.y >= waterTop - 0.05f) return true;
            }
            return false;
        }

        private static bool IsWater(Collider2D col)
        {
            if (col.GetComponent<SurfaceWaterRegion>() != null) return true;
            return col.gameObject.name.ToLowerInvariant().Contains("water");
        }

        /// <summary>
        /// Safety net for damage the game misses while Hornet is down: if she
        /// overlaps something that should hurt her for a couple of frames and
        /// the game hasn't reacted, apply that damage the way the game would.
        /// </summary>
        private bool ApplyMissedDamage(ActiveTrip t)
        {
            Bounds b = t.Collider.bounds;
            DamageHero source = null;
            Collider2D sourceCol = null;
            foreach (Collider2D col in Physics2D.OverlapBoxAll(b.center, b.size, 0f))
            {
                if (col == null || !col.enabled) continue;
                DamageHero dh = col.GetComponent<DamageHero>();
                if (dh == null || !dh.enabled || dh.damageDealt <= 0) continue;
                source = dh;
                sourceCol = col;
                break;
            }

            if (source == null)
            {
                t.DamageOverlapFrames = 0;
                return false;
            }

            if (++t.DamageOverlapFrames < MissedDamageFrames) return false;
            t.DamageOverlapFrames = 0;

            if (!t.Hero.CanTakeDamage()) return false;

            CollisionSide side = sourceCol.bounds.center.y > b.center.y ? CollisionSide.top
                : sourceCol.bounds.center.y < b.min.y ? CollisionSide.bottom
                : sourceCol.bounds.center.x < b.center.x ? CollisionSide.left
                : CollisionSide.right;

            Log.LogInfo($"Applied damage the game missed during a trip ({source.gameObject.name}).");
            t.Hero.TakeDamage(source.gameObject, side, source.damageDealt, source.hazardType);

            // A normal hit ends the trip through the TakeDamage patch.
            return _trip != t;
        }

        // ---- Movement ------------------------------------------------------

        /// <summary>
        /// The forward slide horizontally. Vertical speed is only capped, and
        /// gravity is left to the game.
        /// </summary>
        private void ApplyTripMotion(ActiveTrip t)
        {
            float vy = Mathf.Max(t.Body.linearVelocity.y, -MaxFallSpeed);
            t.SlideVx = SlideVelocity(t);
            t.Body.linearVelocity = new Vector2(t.SlideVx, vy);
        }

        /// <summary>
        /// Each physics step while sliding: the game's own check for a small
        /// step in the floor ahead, which lifts Hornet over it the way it
        /// does while she runs. Without it, the slide catches on any step and
        /// stops dead.
        /// </summary>
        internal void OnHeroFixedUpdate(HeroController hc)
        {
            ActiveTrip t = _trip;
            if (t == null || t.Hero != hc || Mathf.Abs(t.SlideVx) < 0.1f) return;

            try
            {
                hc.CheckForBump(t.SlideVx > 0f ? CollisionSide.right : CollisionSide.left, out _, out _, out _);
            }
            catch (System.Exception e)
            {
                if (!t.LoggedSlideBlock) Log.LogWarning("The game's bump check failed during a slide: " + e.Message);
                t.LoggedSlideBlock = true;
            }
        }

        /// <summary>
        /// Logs, once per trip, a slide that physics stopped: the speed the
        /// mod set last frame was mostly lost. Names what's ahead at her feet
        /// and how high it is, to tell a step from a wall.
        /// </summary>
        private void LogSlideBlockedOnce(ActiveTrip t)
        {
            if (t.LoggedSlideBlock || Mathf.Abs(t.SlideVx) < 3f || !t.Grounded) return;
            if (Mathf.Abs(t.Body.linearVelocity.x) > Mathf.Abs(t.SlideVx) * 0.3f) return;
            t.LoggedSlideBlock = true;

            float dir = Mathf.Sign(t.SlideVx);
            Bounds b = t.Collider.bounds;
            float frontX = dir > 0f ? b.max.x : b.min.x;
            string ahead = "nothing found";
            RaycastHit2D wall = Physics2D.Raycast(new Vector2(b.center.x, b.min.y + 0.02f), new Vector2(dir, 0f), b.extents.x + 0.3f, TerrainMask);
            if (wall.collider != null)
            {
                // How high the obstacle is: drop a ray onto it from above.
                RaycastHit2D top = Physics2D.Raycast(new Vector2(frontX + dir * 0.1f, b.max.y), Vector2.down, b.size.y + 0.1f, TerrainMask);
                string height = top.collider != null ? $"{top.point.y - b.min.y:0.00} above her feet" : "taller than her";
                ahead = $"{wall.collider.gameObject.name} (layer {LayerMask.LayerToName(wall.collider.gameObject.layer)}), {height}";
            }
            LogDetail($"Slide stopped early after {Mathf.Abs(t.Body.position.x - t.SlideStartX):0.00} units, " +
                $"{t.TripTime:0.00}s in, at speed {t.SlideVx:0.0}. Ahead: {ahead}.");
        }

        private float SlideVelocity(ActiveTrip t)
        {
            float slideTime = _settings.Slide;
            if (t.SlideStopped || slideTime <= 0f || Mathf.Approximately(t.SlideStartVx, 0f))
                return 0f;

            // Stumbling: the running speed eases off over SlideTime.
            float v = t.SlideStartVx * Mathf.Clamp01(1f - t.TripTime / slideTime);

            // Optional friction once she's down on the floor (the impact, or
            // landing after a tumble): whatever speed is left goes over
            // ProneSlideTime, if that stops her sooner. 0 is off.
            float prone = _settings.ProneSlide;
            if (t.Impacted && prone > 0f)
            {
                if (t.ImpactTripTime < 0f)
                {
                    t.ImpactTripTime = t.TripTime;
                    t.ImpactVx = v;
                }
                float v2 = t.ImpactVx * Mathf.Clamp01(1f - (t.TripTime - t.ImpactTripTime) / prone);
                if (Mathf.Abs(v2) < Mathf.Abs(v)) v = v2;
            }
            if (Mathf.Approximately(v, 0f)) return 0f;

            if (!_settings.TumbleOffEdges.Value && !GroundAhead(t, Mathf.Sign(v)))
            {
                t.SlideStopped = true;
                return 0f;
            }
            return v;
        }

        // ---- Ground and area checks ----------------------------------------

        /// <summary>
        /// The mod's own "standing on something" check: rays down from the
        /// left, middle and right of Hornet's feet.
        /// </summary>
        private bool IsGrounded(ActiveTrip t)
        {
            Bounds b = t.Collider.bounds;
            float y = b.min.y + 0.05f;
            float inset = Mathf.Min(0.05f, b.extents.x);
            foreach (float x in new[] { b.min.x + inset, b.center.x, b.max.x - inset })
            {
                if (Physics2D.Raycast(new Vector2(x, y), Vector2.down, 0.15f, TerrainMask).collider != null)
                    return true;
            }
            return false;
        }

        private bool GroundAhead(ActiveTrip t, float direction)
        {
            Bounds b = t.Collider.bounds;
            Vector2 origin = new Vector2(b.center.x + direction * EdgeLookahead, b.min.y + 0.1f);
            return Physics2D.Raycast(origin, Vector2.down, 0.6f, TerrainMask).collider != null;
        }

        private int TerrainMask
        {
            get
            {
                // The same layers the game counts as ground for Hornet (its
                // bump check and roof checks use 8448: layers 8 and 13).
                if (_terrainMask == 0) _terrainMask = (1 << 8) | (1 << 13);
                return _terrainMask;
            }
        }

        private static List<Collider2D> OverlappingTriggers(ActiveTrip t)
        {
            var result = new List<Collider2D>();
            Bounds b = t.Collider.bounds;
            int heroLayer = t.Hero.gameObject.layer;
            foreach (Collider2D col in Physics2D.OverlapBoxAll(b.center, b.size, 0f))
            {
                if (col == null || !col.enabled || !col.isTrigger) continue;
                if (col.transform.IsChildOf(t.Hero.transform)) continue;
                if (Physics2D.GetIgnoreLayerCollision(heroLayer, col.gameObject.layer)) continue;
                result.Add(col);
            }
            return result;
        }

        /// <summary>
        /// Areas the game may have ignored Hornet entering while she was down
        /// get told she left and came back in, now that she has normal
        /// control. Room exits and things that deal damage are left alone.
        /// </summary>
        private void ReenterNewAreas(ActiveTrip t)
        {
            if (t.Hero == null) return;

            var names = new List<string>();
            foreach (Collider2D col in OverlappingTriggers(t))
            {
                if (t.TriggersAtStart.Contains(col)) continue;
                if (col.GetComponent<TransitionPoint>() != null) continue;
                if (col.GetComponent<DamageHero>() != null) continue;

                var targets = new List<GameObject> { col.gameObject };
                if (col.attachedRigidbody != null && col.attachedRigidbody.gameObject != col.gameObject)
                    targets.Add(col.attachedRigidbody.gameObject);

                foreach (GameObject go in targets)
                {
                    try
                    {
                        go.SendMessage("OnTriggerExit2D", t.Collider, SendMessageOptions.DontRequireReceiver);
                        go.SendMessage("OnTriggerEnter2D", t.Collider, SendMessageOptions.DontRequireReceiver);
                    }
                    catch (System.Exception e)
                    {
                        Log.LogWarning($"Re-entering {go.name} after a trip failed: {e.Message}");
                    }
                }
                names.Add(col.gameObject.name);
            }

            if (names.Count > 0 && _settings.DetailedLogging.Value)
                Log.LogInfo("Re-entered areas after standing up: " + string.Join(", ", names));
        }

        // ---- Small helpers -------------------------------------------------

        private static float ClipLength(tk2dSpriteAnimationClip clip) =>
            clip.fps > 0f ? clip.frames.Length / clip.fps : 0f;

        private static bool MovePressedThisFrame()
        {
            InputHandler input = InputHandler.Instance;
            if (input == null || input.inputActions == null) return false;
            HeroActions actions = input.inputActions;
            return actions.Left.WasPressed || actions.Right.WasPressed;
        }
    }
}
