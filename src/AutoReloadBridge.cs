using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace MagicStorageAutoReload;

/// <summary>
/// All access to the Turret Auto Reload assembly happens through reflection:
/// AutoReload.dll targets .NET Framework 4.7.2 and its UnityEngine metadata
/// cannot be resolved by a net10.0 compiler, so a compile-time reference is
/// impossible. Any binding failure degrades to "feature unavailable" plus one
/// log line; it never throws.
/// </summary>
internal static class AutoReloadBridge
{
    private static bool initTried;
    private static bool available;

    private static FieldInfo fRegisteredComps;   // AutoReloadManager.registeredComps (private List<CompAutoReload>)
    private static FieldInfo fAutoReload;        // CompAutoReload.autoReload (public bool)
    private static FieldInfo fSettings;          // AutoReloadMod.Settings (public static field)
    private static FieldInfo fMaxWastePercentage; // AutoReloadSettings.maxWastePercentage (public float)
    private static MethodInfo mNeedsReload;      // CompAutoReload.NeedsReload() (public virtual)
    private static MethodInfo mCanReloadNow;     // CompAutoReload.CanReloadNow() (public virtual)
    private static MethodInfo mGetAmmoDef;       // CompAutoReload.GetAmmoDef() (public virtual)
    private static MethodInfo mGetMissingFuel;   // CompAutoReload.GetMissingFuel() (public virtual)
    private static MethodInfo mGetFuelMultiplier;// CompAutoReload.GetFuelMultiplier() (public virtual)
    private static MethodInfo mAddFuel;          // CompAutoReload.AddFuel(float) (public virtual)
    private static MethodInfo mGetMinAmmoCount;  // AutoReloadSettings.GetMinAmmoCount(string) (public)

    public static bool Available => available;

    public static bool Init()
    {
        if (initTried)
        {
            return available;
        }

        initTried = true;
        try
        {
            var tManager = AccessTools.TypeByName("AutoReload.AutoReloadManager");
            var tComp = AccessTools.TypeByName("AutoReload.CompAutoReload");
            var tMod = AccessTools.TypeByName("AutoReload.AutoReloadMod");
            var tSettings = AccessTools.TypeByName("AutoReload.AutoReloadSettings");
            if (tManager == null || tComp == null || tMod == null || tSettings == null)
            {
                Log.WarningOnce("[MagicStorageAutoReload] Turret Auto Reload types not found; magic-storage top-up disabled.", 8001);
                return false;
            }

            fRegisteredComps = AccessTools.Field(tManager, "registeredComps");
            fAutoReload = AccessTools.Field(tComp, "autoReload");
            mNeedsReload = AccessTools.Method(tComp, "NeedsReload");
            mCanReloadNow = AccessTools.Method(tComp, "CanReloadNow");
            mGetAmmoDef = AccessTools.Method(tComp, "GetAmmoDef");
            mGetMissingFuel = AccessTools.Method(tComp, "GetMissingFuel");
            mGetFuelMultiplier = AccessTools.Method(tComp, "GetFuelMultiplier");
            mAddFuel = AccessTools.Method(tComp, "AddFuel");
            fSettings = AccessTools.Field(tMod, "Settings");
            fMaxWastePercentage = AccessTools.Field(tSettings, "maxWastePercentage");
            mGetMinAmmoCount = AccessTools.Method(tSettings, "GetMinAmmoCount");

            if (fRegisteredComps == null || fAutoReload == null || fSettings == null ||
                fMaxWastePercentage == null || mNeedsReload == null || mCanReloadNow == null ||
                mGetAmmoDef == null || mGetMissingFuel == null || mGetFuelMultiplier == null ||
                mAddFuel == null || mGetMinAmmoCount == null)
            {
                Log.WarningOnce("[MagicStorageAutoReload] Turret Auto Reload members not found (mod updated?); magic-storage top-up disabled.", 8002);
                return false;
            }

            available = true;
            return true;
        }
        catch (Exception e)
        {
            Log.WarningOnce("[MagicStorageAutoReload] Failed to bind Turret Auto Reload via reflection: " + e.Message, 8003);
            return false;
        }
    }

    public static IEnumerable GetRegisteredComps(object manager)
    {
        return (IEnumerable)fRegisteredComps.GetValue(manager);
    }

    public static bool WantsAutoReload(object comp)
    {
        return fAutoReload != null && comp != null && (bool)fAutoReload.GetValue(comp);
    }

    public static bool NeedsReload(object comp) => (bool)mNeedsReload.Invoke(comp, null);

    public static bool CanReloadNow(object comp) => (bool)mCanReloadNow.Invoke(comp, null);

    public static ThingDef GetAmmoDef(object comp) => (ThingDef)mGetAmmoDef.Invoke(comp, null);

    public static float GetMissingFuel(object comp) => (float)mGetMissingFuel.Invoke(comp, null);

    public static float GetFuelMultiplier(object comp) => (float)mGetFuelMultiplier.Invoke(comp, null);

    public static void AddFuel(object comp, float amount) => mAddFuel.Invoke(comp, new object[] { amount });

    public static object GetSettings() => fSettings.GetValue(null);

    public static float GetMaxWastePercentage(object settings) => (float)fMaxWastePercentage.GetValue(settings);

    public static int GetMinAmmoCount(object settings, string defName)
    {
        return (int)mGetMinAmmoCount.Invoke(settings, new object[] { defName });
    }
}
