using System;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace MagicStorageAutoReload;

public sealed class MsarMod : Mod
{
    public static MsarSettings Settings { get; private set; }

    public MsarMod(ModContentPack content) : base(content)
    {
        Settings = GetSettings<MsarSettings>();
        try
        {
            MsarBootstrap.Apply(new Harmony("local.magicstorageautoreload"));
        }
        catch (Exception e)
        {
            Log.ErrorOnce("[MagicStorageAutoReload] Bootstrap failed, patch disabled: " + e, 8000);
        }
    }

    public override string SettingsCategory() => "Magic Storage Auto Reload";

    public override void DoSettingsWindowContents(Rect inRect)
    {
        Settings?.DoWindowContents(inRect);
    }
}
