using System;
using System.Collections;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace MagicStorageAutoReload;

/// <summary>
/// Applies the two Harmony postfix patches. Targets are resolved by full type
/// name at mod-load time; a missing target logs once and disables the patch
/// instead of throwing.
/// </summary>
internal static class MsarBootstrap
{
    private static bool applied;

    public static void Apply(Harmony harmony)
    {
        if (applied)
        {
            return;
        }

        applied = true;
        try
        {
            if (!AutoReloadBridge.Init())
            {
                return;
            }

            var tManager = AccessTools.TypeByName("AutoReload.AutoReloadManager");
            var tComp = AccessTools.TypeByName("AutoReload.CompAutoReload");
            var mProcess = tManager != null ? AccessTools.Method(tManager, "ProcessAutoReload") : null;
            var mTryReload = tComp != null ? AccessTools.Method(tComp, "TryReload") : null;
            if (mProcess == null || mTryReload == null)
            {
                Log.WarningOnce("[MagicStorageAutoReload] Patch targets not found (AutoReload updated?); nothing patched.", 8101);
                return;
            }

            harmony.Patch(mProcess, postfix: new HarmonyMethod(typeof(Patches), nameof(Patches.ProcessAutoReloadPostfix)));
            harmony.Patch(mTryReload, postfix: new HarmonyMethod(typeof(Patches), nameof(Patches.TryReloadPostfix)));

            Log.Message("[MagicStorageAutoReload] Patched AutoReloadManager.ProcessAutoReload and CompAutoReload.TryReload; turrets can now top up from Magic Storage networks.");
        }
        catch (Exception e)
        {
            Log.ErrorOnce("[MagicStorageAutoReload] Failed to apply patches: " + e, 8102);
        }
    }
}

internal static class Patches
{
    // Postfix of AutoReload.AutoReloadManager.ProcessAutoReload() (private, runs every 300 ticks).
    public static void ProcessAutoReloadPostfix(MapComponent __instance)
    {
        try
        {
            if (!AutoReloadBridge.Available)
            {
                return;
            }

            var map = __instance.map;
            if (map == null)
            {
                return;
            }

            var comps = AutoReloadBridge.GetRegisteredComps(__instance);
            if (comps == null)
            {
                return;
            }

            foreach (object comp in comps)
            {
                TopUp(comp, map, ignoreSettings: false);
            }
        }
        catch (Exception e)
        {
            Log.ErrorOnce("[MagicStorageAutoReload] ProcessAutoReload postfix failed: " + e, 8201);
        }
    }

    // Postfix of AutoReload.CompAutoReload.TryReload(bool ignoreSettings = false) (public, non-virtual; covers CE turrets too).
    public static void TryReloadPostfix(ThingComp __instance, bool ignoreSettings)
    {
        try
        {
            if (!AutoReloadBridge.Available)
            {
                return;
            }

            var map = __instance.parent != null ? __instance.parent.Map : null;
            if (map == null)
            {
                return;
            }

            if (MsarMod.Settings != null && MsarMod.Settings.VerboseLog)
            {
                Log.Message("[MagicStorageAutoReload] TryReload(ignoreSettings=" + ignoreSettings + ") on " + __instance.parent?.LabelCap);
            }

            TopUp(__instance, map, ignoreSettings);
        }
        catch (Exception e)
        {
            Log.ErrorOnce("[MagicStorageAutoReload] TryReload postfix failed: " + e, 8202);
        }
    }

    /// <summary>
    /// Mirrors AutoReload's own top-up algorithm (thresholds, waste check and
    /// reserve all come from AutoReload's settings via reflection), then fills
    /// whatever the original logic could not cover from the Magic Storage
    /// network. AddFuel is virtual, so CE turrets behave identically.
    /// </summary>
    private static void TopUp(object comp, Map map, bool ignoreSettings)
    {
        if (!AutoReloadBridge.WantsAutoReload(comp))
        {
            return;
        }

        // The original logic ran right before this postfix; re-check so we only
        // top up what it could not satisfy (never double-fill).
        if (!AutoReloadBridge.NeedsReload(comp) || !AutoReloadBridge.CanReloadNow(comp))
        {
            return;
        }

        var ammoDef = AutoReloadBridge.GetAmmoDef(comp);
        if (ammoDef == null)
        {
            return;
        }

        float multiplier = AutoReloadBridge.GetFuelMultiplier(comp);
        if (multiplier <= 0f)
        {
            return;
        }

        float missingFuel = AutoReloadBridge.GetMissingFuel(comp);
        int want = Mathf.CeilToInt(missingFuel / multiplier);
        if (want <= 0)
        {
            return;
        }

        object settings = AutoReloadBridge.GetSettings();

        if (!ignoreSettings)
        {
            float maxWaste = settings != null ? AutoReloadBridge.GetMaxWastePercentage(settings) : 0.2f;
            float totalNeed = want * multiplier;
            float wasteRatio = (totalNeed - missingFuel) / totalNeed;
            if (multiplier > 1.01f && wasteRatio > maxWaste)
            {
                return;
            }
        }

        // Lazy-load guard: MagicStorageBridge must not be JITed when Magic
        // Storage is absent, otherwise the assembly resolution would throw.
        if (!ModsConfig.IsActive("mjcg.magicstorage"))
        {
            return;
        }

        int reserve = 0;
        if (!ignoreSettings && settings != null && MsarMod.Settings != null && MsarMod.Settings.ReservePerSource)
        {
            reserve = AutoReloadBridge.GetMinAmmoCount(settings, ammoDef.defName);
        }

        // take = min(want, available - reserve); a negative usable count means
        // the reserve alone is not covered, so nothing is withdrawn (treated as 0).
        long available = MagicStorageBridge.CountAvailable(map, ammoDef);
        long usable = available - reserve;
        long take = Math.Min((long)want, usable);

        if (take <= 0)
        {
            return;
        }

        bool crossMap = MsarMod.Settings != null && MsarMod.Settings.AllowCrossMap;
        int got = MagicStorageBridge.Withdraw(map, ammoDef, (int)take, crossMap);
        if (got <= 0)
        {
            return;
        }

        AutoReloadBridge.AddFuel(comp, got);

        if (MsarMod.Settings != null && MsarMod.Settings.VerboseLog)
        {
            Log.Message("[MagicStorageAutoReload] Topped up " + ammoDef.defName + " x" + got + " from Magic Storage.");
        }
    }
}
