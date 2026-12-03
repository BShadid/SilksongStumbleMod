using GlobalEnums;
using HarmonyLib;
using UnityEngine;

namespace Stumble
{
    /// <summary>
    /// The Harmony patches into the game. Each one hands off to the plugin;
    /// the logic lives there.
    /// </summary>
    internal static class StumblePatches
    {
        private static StumblePlugin P => StumblePlugin.Instance;

        // ---- Every frame -----------------------------------------------------

        [HarmonyPrefix]
        [HarmonyPatch(typeof(HeroController), "Update")]
        private static void HeroUpdatePrefix(HeroController __instance)
        {
            if (P != null) P.OnHeroUpdatePrefix(__instance);
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(HeroController), "Update")]
        private static void HeroUpdate(HeroController __instance)
        {
            if (P != null) P.OnHeroUpdate(__instance);
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(HeroController), "FixedUpdate")]
        private static void HeroFixedUpdate(HeroController __instance)
        {
            if (P != null) P.OnHeroFixedUpdate(__instance);
        }

        // ---- Hits and the game taking over -------------------------------------

        [HarmonyPrefix]
        [HarmonyPatch(typeof(HeroController), nameof(HeroController.TakeDamage))]
        private static void TakeDamage(HeroController __instance, int damageAmount, HazardType hazardType)
        {
            if (P != null) P.OnTakeDamage(__instance, damageAmount, hazardType);
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(HeroController), nameof(HeroController.LeaveScene))]
        private static void LeaveScene()
        {
            if (P != null) P.OnLeavingScene();
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(HeroController), nameof(HeroController.Respawn))]
        private static void Respawn()
        {
            if (P != null) P.OnLeavingScene();
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(HeroController), nameof(HeroController.HazardRespawn))]
        private static void HazardRespawn()
        {
            if (P != null) P.OnLeavingScene();
        }

        // ---- Control hand-offs during a trip -------------------------------

        [HarmonyPrefix]
        [HarmonyPatch(typeof(HeroController), nameof(HeroController.RelinquishControl))]
        private static void RelinquishControl()
        {
            if (P != null) P.OnRelinquishControl();
        }

        // RegainControl() calls this one, so both are covered.
        [HarmonyPrefix]
        [HarmonyPatch(typeof(HeroController), nameof(HeroController.RegainControl), typeof(bool))]
        private static bool RegainControl()
        {
            return P == null || P.OnRegainControl();
        }

        // Keep the trip's animation; the game gets animation back when the trip
        // ends. HeroController's StartAnimationControl variants all end up in
        // one of these.
        [HarmonyPrefix]
        [HarmonyPatch(typeof(HeroController), nameof(HeroController.StartAnimationControl), new System.Type[0])]
        private static bool StartAnimationControl() => P == null || !P.Tripping;

        [HarmonyPrefix]
        [HarmonyPatch(typeof(HeroAnimationController), nameof(HeroAnimationController.StartControl))]
        private static bool AnimStartControl() => P == null || !P.Tripping;

        [HarmonyPrefix]
        [HarmonyPatch(typeof(HeroAnimationController), nameof(HeroAnimationController.StartControlWithoutSettingState))]
        private static bool AnimStartControlWithoutState() => P == null || !P.Tripping;

        [HarmonyPrefix]
        [HarmonyPatch(typeof(HeroAnimationController), nameof(HeroAnimationController.StartControlToIdle), typeof(bool))]
        private static bool AnimStartControlToIdle() => P == null || !P.Tripping;

        // ---- The no-grab window after a wall slip ----------------------------
        //
        // Walls can't be slid down, clung to or jumped off, and ledges can't
        // be grabbed. For the startle at its start, double jumps don't work
        // either.

        [HarmonyPostfix]
        [HarmonyPatch(typeof(HeroController), "CanWallSlide")]
        private static void CanWallSlide(ref bool __result)
        {
            if (P != null && P.GrabBlocked) __result = false;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(HeroController), "CanStartWithWallSlide")]
        private static void CanStartWithWallSlide(ref bool __result)
        {
            if (P != null && P.GrabBlocked) __result = false;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(HeroController), "CanWallJump", typeof(bool))]
        private static void CanWallJump(ref bool __result)
        {
            if (P != null && P.GrabBlocked) __result = false;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(HeroController), nameof(HeroController.CanJump))]
        private static void CanJump(HeroController __instance, ref bool __result)
        {
            if (__result && P != null && !P.AllowJumpDuringSlip(__instance)) __result = false;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(HeroController), nameof(HeroController.CanDoubleJump), typeof(bool))]
        private static void CanDoubleJump(ref bool __result)
        {
            if (P != null && P.Startled) __result = false;
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(HeroController), "DoDoubleJump")]
        private static void DoDoubleJump(HeroController __instance)
        {
            if (P != null) P.OnDoubleJump(__instance);
        }

        // The ledge grab is started from HeroController.Update by sending this
        // event to the mantle state machine, so it's stopped on the way in.
        [HarmonyPrefix]
        [HarmonyPatch(typeof(PlayMakerFSM), nameof(PlayMakerFSM.SendEvent), typeof(string))]
        private static bool MantleEvent(PlayMakerFSM __instance, string eventName)
        {
            if (P == null || !P.GrabBlocked || eventName != "AIR MANTLE") return true;
            HeroController hc = HeroController.instance;
            return hc == null || __instance != hc.mantleFSM;
        }

        // ---- Menus while down ----------------------------------------------

        [HarmonyPostfix]
        [HarmonyPatch(typeof(HeroController), "CanQuickMap", typeof(bool))]
        private static void CanQuickMap(ref bool __result)
        {
            if (P != null && P.Tripping) __result = false;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(HeroController), nameof(HeroController.CanOpenInventory))]
        private static void CanOpenInventory(ref bool __result)
        {
            if (P != null && P.Tripping) __result = false;
        }
    }
}
