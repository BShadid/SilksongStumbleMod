using System.Collections.Generic;
using System.Text;
using GlobalEnums;
using UnityEngine;

namespace Stumble
{
    // What the player sees and hears: the fall animation, the thud and landing
    // sounds, and the landing dust.
    public partial class StumblePlugin
    {
        // Shortest time in the air that counts as a landing worth a sound.
        private const float MinAirTimeForSound = 0.15f;

        // How long to wait for the game to register a landing before the mod
        // decides the game won't play a landing sound itself.
        private const float LandingWaitTime = 0.1f;

        // Reversed fall clips, built once and reused until the source clip or
        // a fall setting changes. Running and sprinting trips skip different
        // frames, so each gets its own.
        private readonly Dictionary<string, tk2dSpriteAnimationClip> _fallClips =
            new Dictionary<string, tk2dSpriteAnimationClip>();
        private readonly HashSet<tk2dSpriteAnimationClip> _loggedRiseFrames = new HashSet<tk2dSpriteAnimationClip>();

        // ---- The fall animation --------------------------------------------

        /// <summary>
        /// Builds the fall animation: the stand-up clip's frames in reverse
        /// order, played faster, optionally without held poses or chosen
        /// frames (FallSkipFrames, or SprintFallSkipFrames out of a sprint).
        /// The frames point at the game's existing sprites.
        /// </summary>
        private tk2dSpriteAnimationClip GetFallClip(tk2dSpriteAnimationClip rise, bool fromSprint)
        {
            if (rise == null || rise.frames == null || rise.frames.Length == 0) return null;

            if (_settings.DetailedLogging.Value) LogRiseFramesOnce(rise);

            string skipText = fromSprint ? _settings.SprintFallSkipFrames.Value : _settings.FallSkipFrames.Value;
            string key = $"{rise.GetHashCode()}|{_settings.FallSpeedValue}|{_settings.FallSkipHolds.Value}|{skipText}";
            if (_fallClips.TryGetValue(key, out tk2dSpriteAnimationClip cached)) return cached;

            HashSet<int> skip = ParseFrameRanges(skipText);

            var frames = new List<tk2dSpriteAnimationFrame>();
            tk2dSpriteAnimationFrame previous = null;
            for (int i = rise.frames.Length - 1; i >= 0; i--)
            {
                if (skip.Contains(i + 1)) continue;

                tk2dSpriteAnimationFrame f = rise.frames[i];
                if (_settings.FallSkipHolds.Value && previous != null && SameSprite(f, previous)) continue;

                frames.Add(new tk2dSpriteAnimationFrame
                {
                    spriteCollection = f.spriteCollection,
                    spriteId = f.spriteId,
                    // The stand-up's events (its sounds) belong to standing up.
                    triggerEvent = false
                });
                previous = f;
            }

            tk2dSpriteAnimationClip clip = null;
            if (frames.Count == 0)
            {
                Log.LogWarning($"{(fromSprint ? "SprintFallSkipFrames" : "FallSkipFrames")} removed every frame of the fall, so the fall is skipped.");
            }
            else
            {
                clip = new tk2dSpriteAnimationClip
                {
                    name = fromSprint ? "Trip Fall Sprint" : "Trip Fall",
                    frames = frames.ToArray(),
                    fps = rise.fps * _settings.FallSpeedValue,
                    loopStart = 0,
                    wrapMode = tk2dSpriteAnimationClip.WrapMode.Once
                };
            }

            _fallClips[key] = clip;
            return clip;
        }

        /// <summary>
        /// Writes every frame of the stand-up animation to the log, once per
        /// session, so FallSkipFrames can be tuned. Frame numbers start at 1.
        /// </summary>
        private void LogRiseFramesOnce(tk2dSpriteAnimationClip rise)
        {
            if (!_loggedRiseFrames.Add(rise)) return;

            var sb = new StringBuilder();
            sb.Append($"Stand-up animation \"{rise.name}\": {rise.frames.Length} frames at {rise.fps} fps.");
            for (int i = 0; i < rise.frames.Length; i++)
            {
                tk2dSpriteAnimationFrame f = rise.frames[i];
                string sprite = "?";
                if (f.spriteCollection != null && f.spriteCollection.spriteDefinitions != null
                    && f.spriteId >= 0 && f.spriteId < f.spriteCollection.spriteDefinitions.Length)
                    sprite = f.spriteCollection.spriteDefinitions[f.spriteId].name;
                bool repeat = i > 0 && SameSprite(f, rise.frames[i - 1]);
                sb.Append($"\n  {i + 1}: {sprite}{(repeat ? " (same as previous)" : "")}");
            }
            Log.LogInfo(sb.ToString());
        }

        private static bool SameSprite(tk2dSpriteAnimationFrame a, tk2dSpriteAnimationFrame b) =>
            a.spriteCollection == b.spriteCollection && a.spriteId == b.spriteId;

        /// <summary>Parses "6-11, 14" into {6,7,8,9,10,11,14}. Bad entries are ignored.</summary>
        private static HashSet<int> ParseFrameRanges(string text)
        {
            var result = new HashSet<int>();
            if (string.IsNullOrEmpty(text)) return result;

            foreach (string part in text.Split(','))
            {
                string[] bounds = part.Trim().Split('-');
                if (bounds.Length == 1 && int.TryParse(bounds[0].Trim(), out int single))
                {
                    result.Add(single);
                }
                else if (bounds.Length == 2
                    && int.TryParse(bounds[0].Trim(), out int from)
                    && int.TryParse(bounds[1].Trim(), out int to))
                {
                    for (int n = Mathf.Min(from, to); n <= Mathf.Max(from, to); n++) result.Add(n);
                }
            }
            return result;
        }

        // ---- Impact and landings -------------------------------------------

        /// <summary>
        /// Hornet's body hits the floor: starts the clock for MinLieTime,
        /// plays the trip thud and spawns the landing dust if switched on.
        /// </summary>
        private void Impact(ActiveTrip t)
        {
            t.Impacted = true;
            if (_settings.TripThud.Value && !t.ThudPlayed) PlaySoftThud(t);
            SpawnImpactDust(t);
        }

        /// <summary>
        /// Times how long Hornet is in the air during a tumble and makes sure
        /// each landing gets exactly one sound. Long falls get the game's
        /// heavy landing; short drops the game noticed get its soft landing;
        /// anything else gets the mod's.
        /// </summary>
        private void TrackLanding(ActiveTrip t)
        {
            HeroControllerStates s = t.Hero.cState;

            if (!t.Grounded)
            {
                t.AirTime += Time.deltaTime;
                if (!s.onGround) t.GameSawFlight = true;
                if (s.willHardLand) t.GameHardLanding = true;
                t.LandingWait = 0f;
                return;
            }

            if (t.AirTime <= 0f) return;

            if (t.GameHardLanding)
            {
                t.ThudPlayed = true;
                t.Impacted = true;
                t.EndFlight();
                return;
            }

            if (t.GameSawFlight)
            {
                if (!s.onGround && t.LandingWait < LandingWaitTime)
                {
                    t.LandingWait += Time.deltaTime;
                    return;
                }

                if (s.onGround)
                {
                    t.ThudPlayed = true;
                    t.Impacted = true;
                    t.EndFlight();
                    return;
                }
            }

            if (t.AirTime >= MinAirTimeForSound)
            {
                if (_settings.LandingSounds.Value || (_settings.TripThud.Value && !t.ThudPlayed))
                    PlaySoftThud(t);
                SpawnImpactDust(t);
                t.Impacted = true;
            }
            t.EndFlight();
        }

        private static void PlaySoftThud(ActiveTrip t)
        {
            HeroAudioController audio = t.Hero.GetComponent<HeroAudioController>();
            if (audio == null) return;

            audio.PlaySound(HeroSounds.SOFT_LANDING);
            t.ThudPlayed = true;
        }

        /// <summary>
        /// Spawns the game's own soft-landing effect, the same object and
        /// position the game uses for a normal landing.
        /// </summary>
        private void SpawnImpactDust(ActiveTrip t)
        {
            if (!_settings.ImpactDust.Value) return;

            GameObject prefab = t.Hero.softLandingEffectPrefab;
            if (prefab == null) return;

            try
            {
                prefab.Spawn(t.Hero.transform.position);
            }
            catch (System.Exception e)
            {
                Log.LogWarning("Couldn't spawn the landing dust: " + e.Message);
            }
        }
    }
}
