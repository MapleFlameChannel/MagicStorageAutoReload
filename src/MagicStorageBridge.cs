using System.Collections.Generic;
using MagicStorage;
using Verse;

namespace MagicStorageAutoReload;

/// <summary>
/// The only class in this assembly that touches MagicStorage types. It is JITed
/// lazily: Patches.TopUp checks ModsConfig.IsActive("mjcg.magicstorage") before
/// the first call, so the mod still loads when Magic Storage is absent.
///
/// Withdrawal contract (all public MagicStorage 1.7 API, nothing internal):
/// - units are enumerated from the map lister (Building_StorageUnit is a
///   spawned Building, therefore present in map.listerThings.AllThings);
/// - each network is visited once (deduped by StorageNetwork reference) because
///   StorageNetwork.GetStacks already aggregates every unit of that network;
/// - items leave the StorageThingOwner via StorageNetwork.TryTransferTo, whose
///   internal StorageTransfer.Move finally-block refreshes the source unit's
///   inventory index; counting therefore never drifts;
/// - never SplitOff/Destroy inside a StorageThingOwner: partial Take does not
///   trigger NotifyRemoved and would leave counts[def] inflated;
/// - only r.Transferred (the amount actually moved) is credited as fuel, so a
///   shortage in the network results in a partial, correct top-up.
/// </summary>
internal static class MagicStorageBridge
{
    public static long CountAvailable(Map map, ThingDef def)
    {
        long total = 0;
        foreach (var unit in EnumerateUnits(map))
        {
            total += unit.Inventory.GetTotalCount(def);
        }

        return total;
    }

    public static int Withdraw(Map map, ThingDef def, int want, bool allowCrossMap)
    {
        int moved = 0;
        var seenNetworks = new HashSet<StorageNetwork>();
        foreach (var unit in EnumerateUnits(map))
        {
            if (moved >= want)
            {
                break;
            }

            var net = unit.Network;
            if (net == null || !net.CanWork)
            {
                continue; // topology rebuilding or no/multiple cores: retry next cycle
            }

            if (!seenNetworks.Add(net))
            {
                continue; // already handled this network via another unit
            }

            var stacks = new List<Thing>();
            net.GetStacks(def, stacks);
            foreach (var stack in stacks)
            {
                if (moved >= want)
                {
                    break;
                }

                if (stack == null || stack.stackCount <= 0)
                {
                    continue;
                }

                if (!allowCrossMap && !IsHeldOnMap(stack, map))
                {
                    continue;
                }

                int need = want - moved;
                if (need > stack.stackCount)
                {
                    need = stack.stackCount;
                }

                if (need <= 0)
                {
                    break;
                }

                var staging = new ThingOwner<Thing>();
                try
                {
                    var result = net.TryTransferTo(stack, need, staging, merge: false);
                    if (result.Transferred <= 0)
                    {
                        continue; // reserved / invalid source / no capacity: try next stack
                    }

                    // The items are now outside the StorageThingOwner; consuming
                    // them here matches AutoReload's SplitOff/Destroy semantics.
                    staging.ClearAndDestroyContents(DestroyMode.Vanish);
                    moved += result.Transferred;
                }
                finally
                {
                    if (staging.Any)
                    {
                        staging.Clear(); // safety net: never leak items into a detached owner
                    }
                }
            }
        }

        return moved;
    }

    private static IEnumerable<Building_StorageUnit> EnumerateUnits(Map map)
    {
        foreach (Thing t in map.listerThings.AllThings)
        {
            if (t is Building_StorageUnit unit)
            {
                yield return unit;
            }
        }
    }

    private static bool IsHeldOnMap(Thing stack, Map map)
    {
        var holderUnit = stack.holdingOwner?.Owner as Building_StorageUnit;
        return holderUnit != null && holderUnit.Map == map;
    }
}
