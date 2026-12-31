using UnityEngine;
using Verse;

namespace MagicStorageAutoReload;

public sealed class MsarSettings : ModSettings
{
    /// <summary>
    /// Keep AutoReload's minAmmoCount reserve inside Magic Storage as well
    /// (one reserve per source, matching how AutoReload treats the ground
    /// storage as a single source). Turn off to treat ground + Magic Storage
    /// as one shared pool (only the ground reserve from the original logic
    /// applies).
    /// </summary>
    public bool ReservePerSource = true;

    /// <summary>Allow turrets to withdraw from Magic Storage units on other maps.</summary>
    public bool AllowCrossMap = false;

    /// <summary>Log every successful withdrawal from Magic Storage.</summary>
    public bool VerboseLog = false;

    public override void ExposeData()
    {
        base.ExposeData();
        Scribe_Values.Look(ref ReservePerSource, "reservePerSource", true);
        Scribe_Values.Look(ref AllowCrossMap, "allowCrossMap", false);
        Scribe_Values.Look(ref VerboseLog, "verboseLog", false);
    }

    public void DoWindowContents(Rect inRect)
    {
        var list = new Listing_Standard();
        list.Begin(inRect);
        list.CheckboxLabeled(
            "Keep AutoReload's minAmmoCount reserve in Magic Storage too (one reserve per source)",
            ref ReservePerSource);
        list.CheckboxLabeled(
            "Allow turrets to withdraw from Magic Storage units on other maps",
            ref AllowCrossMap);
        list.CheckboxLabeled(
            "Verbose log for every Magic Storage withdrawal",
            ref VerboseLog);
        if (Current.ProgramState == ProgramState.Playing)
        {
            list.Gap(4f);
            GUI.color = Color.gray;
            list.Label("Changes apply immediately; reserve and waste thresholds come from Turret Auto Reload's own settings.");
            GUI.color = Color.white;
        }
        list.End();
    }
}
