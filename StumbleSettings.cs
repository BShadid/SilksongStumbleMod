using BepInEx.Configuration;
using UnityEngine;

namespace Stumble
{
    /// <summary>
    /// Settings, saved by BepInEx to BepInEx/config/com.tcm.stumble.cfg and
    /// shown in game by ConfigurationManager (F1). Edit the file with the game
    /// closed, or delete it to go back to the defaults.
    /// </summary>
    public class StumbleSettings
    {
        // The clumsiness levels and the average seconds of running on the
        // ground between trips for each. Retune the numbers here.
        public static readonly string[] ClumsinessLevels = { "Low", "Medium", "High", "Very High" };
        private static readonly float[] ClumsinessSeconds = { 30f, 15f, 8f, 4f };
        private const int DefaultClumsiness = 1; // Medium

        // The wall clumsiness levels, the average seconds of sliding down or
        // clinging to a wall between slips for each, and the chance of
        // slipping each time she catches a wall or a ledge. Retune here.
        public static readonly string[] WallClumsinessLevels = { "Off", "Low", "Medium", "High", "Very High" };
        private static readonly float[] WallClumsinessSeconds = { 0f, 20f, 10f, 5f, 2f };
        private static readonly float[] WallClumsinessGrabChance = { 0f, 0.03f, 0.06f, 0.12f, 0.25f };
        private const int DefaultWallClumsiness = 2; // Medium

        // How much more often Hornet trips while sprinting than while running.
        private const float SprintTripFactor = 1.5f;

        private const string General = "1. General";
        private const string Fall = "2. Falling over";
        private const string Feel = "3. Sound and effects";
        private const string Anim = "4. Animations";
        private const string Walls = "5. Walls and ledges";

        public readonly ConfigEntry<bool> Enabled;
        public readonly ConfigEntry<string> Clumsiness;
        public readonly ConfigEntry<string> WallClumsiness;
        public readonly ConfigEntry<float> SlipNoGrabTime;
        public readonly ConfigEntry<float> SlipNoDoubleJumpTime;
        public readonly ConfigEntry<bool> SlipSpark;
        public readonly ConfigEntry<string> SlipSound;
        public readonly ConfigEntry<float> MinLieTime;
        public readonly ConfigEntry<bool> DetailedLogging;

        public readonly ConfigEntry<float> SlideTime;
        public readonly ConfigEntry<float> ProneSlideTime;
        public readonly ConfigEntry<bool> TumbleOffEdges;
        public readonly ConfigEntry<bool> FallAnimation;
        public readonly ConfigEntry<float> FallSpeed;
        public readonly ConfigEntry<bool> FallSkipHolds;
        public readonly ConfigEntry<string> FallSkipFrames;
        public readonly ConfigEntry<string> SprintFallSkipFrames;

        public readonly ConfigEntry<bool> TripThud;
        public readonly ConfigEntry<bool> LandingSounds;
        public readonly ConfigEntry<bool> ImpactDust;
        public readonly ConfigEntry<int> ThudFramesEarly;

        public readonly ConfigEntry<string> LyingClip;
        public readonly ConfigEntry<string> RiseClip;

        public StumbleSettings(ConfigFile config)
        {
            Enabled = config.Bind(General, "Stumble", true,
                "Turns the mod on or off. Switching it off mid-trip stands Hornet back up.");
            Clumsiness = config.Bind(General, "Clumsiness", ClumsinessLevels[DefaultClumsiness],
                new ConfigDescription("How often Hornet trips while running.",
                    new AcceptableValueList<string>(ClumsinessLevels)));
            WallClumsiness = config.Bind(General, "WallClumsiness", WallClumsinessLevels[DefaultWallClumsiness],
                new ConfigDescription("How often Hornet loses her grip on walls and ledges.",
                    new AcceptableValueList<string>(WallClumsinessLevels)));
            SlipNoGrabTime = config.Bind(Walls, "SlipNoGrabTime", 0.5f,
                new ConfigDescription("Seconds after a slip during which she can't grab a wall or ledge, or wall-jump. Landing ends it sooner.",
                    new AcceptableValueRange<float>(0.05f, 5f)));
            SlipNoDoubleJumpTime = config.Bind(Walls, "SlipNoDoubleJumpTime", 0.25f,
                new ConfigDescription("Seconds at the start of that window (the startle) when double jumps don't work either. 0 turns it off.",
                    new AcceptableValueRange<float>(0f, 5f)));
            SlipSpark = config.Bind(Walls, "SlipSpark", true,
                "Show a spark where she loses her grip.");
            SlipSound = config.Bind(Walls, "SlipSound", "sword_terrain_temp",
                "Sound played on a slip, by sound clip name. Blank plays nothing. With DetailedLogging on, the first slip each session lists likely clips in the log.");
            MinLieTime = config.Bind(General, "MinLieTime", 0.35f,
                new ConfigDescription("Seconds on the ground before a left/right press stands her up, counted from the impact.",
                    new AcceptableValueRange<float>(0f, 5f)));
            DetailedLogging = config.Bind(General, "DetailedLogging", false,
                "Extra detail in BepInEx/LogOutput.log, for reporting problems.");

            SlideTime = config.Bind(Fall, "SlideTime", 0.75f,
                new ConfigDescription("Seconds Hornet keeps sliding forward after tripping, slowing to a stop. 0 turns it off.",
                    new AcceptableValueRange<float>(0f, 2f)));
            ProneSlideTime = config.Bind(Fall, "ProneSlideTime", 0f,
                new ConfigDescription("Shortens skids: once Hornet hits the floor, seconds for whatever speed she has left to scrape to a stop. 0 is off (the full slide). Values up to about 0.6 make a difference.",
                    new AcceptableValueRange<float>(0f, 2f)));
            TumbleOffEdges = config.Bind(Fall, "TumbleOffEdges", true,
                "On: a slide carries her off ledges and she falls in the lying pose. Off: the slide stops at the edge.");
            FallAnimation = config.Bind(Fall, "FallAnimation", true,
                "Play the stand-up animation in reverse as a fall.");
            FallSpeed = config.Bind(Fall, "FallSpeed", 1.5f,
                new ConfigDescription("How much faster than standing up the fall plays.",
                    new AcceptableValueRange<float>(0.25f, 10f)));
            FallSkipHolds = config.Bind(Fall, "FallSkipHolds", true,
                "Drop held poses (repeated frames) from the fall.");
            FallSkipFrames = config.Bind(Fall, "FallSkipFrames", "22-27, 32-33",
                "Frames of the stand-up animation to leave out of the fall, e.g. \"6-11, 14\". The first trip each session lists the frames in the log.");
            SprintFallSkipFrames = config.Bind(Fall, "SprintFallSkipFrames", "22-27, 29-33",
                "FallSkipFrames for a trip out of a sprint. Hornet is already leaning forward, so the upright frames are left out too.");

            TripThud = config.Bind(Feel, "TripThud", true,
                "Soft thud when Hornet hits the floor on every trip.");
            LandingSounds = config.Bind(Feel, "LandingSounds", true,
                "Soft landing sound when a tumble drops a short way. Long falls always get the game's heavy landing.");
            ImpactDust = config.Bind(Feel, "ImpactDust", true,
                "Show the game's landing dust where she hits the floor.");
            ThudFramesEarly = config.Bind(Feel, "ThudFramesEarly", 3,
                new ConfigDescription("Play the trip thud this many animation frames before the fall ends. 0 plays it as the lying pose starts.",
                    new AcceptableValueRange<int>(0, 30)));

            LyingClip = config.Bind(Anim, "LyingClip", "Prostrate",
                "Hornet's animation while down.");
            RiseClip = config.Bind(Anim, "RiseClip", "Wake Up Ground",
                "Animation for getting up, and reversed for the fall. Blank skips both.");
        }

        public int ClumsinessIndex()
        {
            string wanted = (Clumsiness.Value ?? "").Replace(" ", "").ToLowerInvariant();
            for (int i = 0; i < ClumsinessLevels.Length; i++)
                if (ClumsinessLevels[i].Replace(" ", "").ToLowerInvariant() == wanted) return i;
            return DefaultClumsiness;
        }

        /// <summary>Average seconds of running on the ground between trips at this clumsiness.</summary>
        public float AverageTripSeconds() => ClumsinessSeconds[ClumsinessIndex()];

        /// <summary>Average seconds of sprinting along the ground between trips at this clumsiness.</summary>
        public float AverageSprintTripSeconds() => AverageTripSeconds() / SprintTripFactor;

        public float MinLie => Mathf.Clamp(MinLieTime.Value, 0f, 5f);
        public int WallClumsinessIndex()
        {
            string wanted = (WallClumsiness.Value ?? "").Replace(" ", "").ToLowerInvariant();
            for (int i = 0; i < WallClumsinessLevels.Length; i++)
                if (WallClumsinessLevels[i].Replace(" ", "").ToLowerInvariant() == wanted) return i;
            return DefaultWallClumsiness;
        }

        /// <summary>Average seconds of sliding down or clinging to a wall between slips; 0 when Off.</summary>
        public float AverageSlipSeconds() => WallClumsinessSeconds[WallClumsinessIndex()];

        /// <summary>Chance of slipping each time she catches a wall or a ledge.</summary>
        public float GrabSlipChance() => WallClumsinessGrabChance[WallClumsinessIndex()];

        public float NoGrabTime => Mathf.Clamp(SlipNoGrabTime.Value, 0.05f, 5f);
        public float StartleTime => Mathf.Clamp(SlipNoDoubleJumpTime.Value, 0f, 5f);

        public float Slide => Mathf.Clamp(SlideTime.Value, 0f, 2f);
        public float ProneSlide => Mathf.Clamp(ProneSlideTime.Value, 0f, 2f);
        public float FallSpeedValue => Mathf.Clamp(FallSpeed.Value, 0.25f, 10f);
    }
}
