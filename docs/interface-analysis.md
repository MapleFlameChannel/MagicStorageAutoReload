# [DR] Magic Storage x Turret Auto Reload —— RimWorld 1.7 接口分析与补丁接入点

> 分析对象：RimWorld 1.7（Waylith 定制版 1.7.5041 rev1065，.NET 10 / `RimWorld.exe`）+ `mjcg.magicstorage`（[DR] Magic Storage）+ `trigger.TurretAutoReload`（Turret Auto Reload）
> 产出时间：2026-12-30　　分析工具：反编译 MCP（IL 指令 + 反编译源码）、rimsage MCP（RimWorld 源码）、PowerShell（PE 字节串 / SHA256 / 文件树）
> 标注约定：**【已验证】** = 我本人读过该成员的反编译源码或 IL 指令；**【未验证】** = 由元数据、命名或上下文推断，未逐行确认。
> 本文只做只读分析，没有修改任何模组或游戏文件。

---

## 0. 一页结论（TL;DR）

1. **自动装填的取料源头是 `map.listerThings.ThingsOfDef(ammoDef)`**，再过 `ForbidUtility.IsForbidden(t, Faction.OfPlayer)` 与 `StoreUtility.IsInAnyStorage(t)` 两个过滤；扣减方式是 `thing.SplitOff(n).Destroy(DestroyMode.Vanishing)`。**【已验证：读 `AutoReload.AutoReloadManager.ProcessAutoReload` / `AutoReload.CompAutoReload.TryReload` 反编译源码 + IL】**
2. **魔法存储里的物品根本不在 `map.listerThings` 里**，所以只 patch `StoreUtility.IsInAnyStorage` 一定无效。证据链见 §3.4（三条独立证据）。**【已验证】**
3. **推荐落点：Harmony postfix `AutoReload.AutoReloadManager.ProcessAutoReload()`**（主循环，每 300 tick）+ **postfix `AutoReload.CompAutoReload.TryReload(bool)`**（手动开关路径），在原逻辑跑完之后，从魔法存储补足缺口。详见 §5。**【已验证：两个方法均为非虚方法，postfix 不改原逻辑，CE 子类行为由虚方法分派自然继承】**
4. **AutoReload 侧一律走反射，不要编译期引用**。原因：`AutoReload.dll` 的 TFM 是 `.NETFramework,Version=v4.7.2`，而补丁按 `net10.0` 编译；它的元数据引用 `UnityEngine.CoreModule` 等本机根本不存在的程序集（Waylith 用 `UnityStubs.dll` 顶替），编译期引用会撞 CS0012/MSB3277。详见 §4.2。**【已验证：PE 字节串 + 目录清单 + `RimWorld.runtimeconfig.json`】**
5. **MagicStorage 1.7 版是 `.NETCoreApp,Version=v10.0`**，与 `net10.0` 补丁天然同代，可以编译期直引；但建议把 MagicStorage 相关代码隔离进单独类并用 `ModsConfig.IsActive` 守卫，使补丁在缺 MagicStorage 时仍可加载。**【已验证：PE 字节串】**
6. **AutoReload 完全不使用 Harmony**：两个 DLL（`AutoReload.dll` 与 `AutoReload_CE.dll`）里字符串 `Harmony` 出现次数均为 **0**，`AutoReloadPatcher` 只是普通静态类（名字有误导性）。所以不存在 “AutoReload 的 Harmony 2.x 补丁在 Harmony 3.0 下挂不上” 的问题——补丁模组是这套里唯一的 Harmony 使用者。**【已验证：PE 字节串计数 + 反编译源码】**

---

## 1. 验证环境

| 项 | 值 | 证据 |
|---|---|---|
| 游戏 | `D:/SteamLibrary/steamapps/common/RimWorld` | — |
| 运行时 | `net10.0`，`Microsoft.NETCore.App 10.0.15-waylithclr.dev` | `RimWorld.runtimeconfig.json` 【已验证】 |
| 游戏程序集 | `Assembly-CSharp.dll`（15,657,984 B，16,229 类型 / 77,468 方法） | 反编译器 `load_assembly` 【已验证】 |
| Unity 替身 | `UnityStubs.dll`（**没有** UnityEngine.dll） | 目录清单 + `RimWorld.runtimeconfig.json` 的 `AssemblyNameRedirects`：`UnityEngine*=UnityStubs` 【已验证】 |
| Harmony | `D:/SteamLibrary/steamapps/workshop/content/294100/2009463077/1.7/Assemblies/0Harmony.dll`，TFM `.NETCoreApp,Version=v10.0` | PE 字节串 【已验证；captain 亦独立复核】 |
| AutoReload | `.../3663690804/1.7/Assemblies/AutoReload.dll`（22,016 B），TFM `.NETFramework,Version=v4.7.2` | PE 字节串 【已验证；captain 亦独立复核】 |
| MagicStorage 1.7 | `.../3825011982/1.7/Assemblies/MagicStorage.dll`（950,272 B），TFM `.NETCoreApp,Version=v10.0` | PE 字节串 【已验证；captain 亦独立复核】 |
| MagicStorage 1.6 | `.../3825011982/1.6/Assemblies/MagicStorage.dll`（946,688 B），TFM `.NETFramework,Version=v4.7.2` | PE 字节串 【已验证；captain 亦独立复核】 |

---

## 2. AutoReload 侧（`trigger.TurretAutoReload`）

### 2.1 程序集与装载行为

**文件结构**【已验证：目录清单】

```
3663690804/
  About/About.xml            packageId=trigger.TurretAutoReload, supportedVersions=1.6,1.7, loadAfter=ceteam.combatextended
  LoadFolders.xml            <v1.6> -> / , 1.6 , CE (IfModActive=CETeam.CombatExtended)
  1.6/Assemblies/AutoReload.dll        22016 B
  1.7/Assemblies/AutoReload.dll        22016 B
  1.7/Patches/Patch_AutoReload.xml     空补丁（组件改为 C# 注入）
  CE/Assemblies/AutoReload_CE.dll      8704 B   (TFM net472)
```

**1.6 与 1.7 的 AutoReload.dll 是同一个文件**：SHA256 均为 `39AF3160DFF0D8B4997E3673513174053476AE79B2D524DCE189ACF04925FEC9`。**【已验证】**

**装载规则（1.7 下到底加载哪个文件夹）**：RimWorld 的 `Verse.ModContentPack.InitLoadFolders()` 逻辑（rimsage 源码 `Source/Assembly-CSharp/Verse/ModContentPack.cs`）**【已验证：读过源码】**

- 若 `LoadFolders.xml` 存在且定义了版本：先取 `LoadFoldersForVersion(CurrentVersionString)`；取不到则取 **所有已定义版本里 `<= CurrentVersion` 的最高者**；再取不到才用 `default`。
- 若 `LoadFolders.xml` 不存在：直接用 `RootDir/<CurrentVersionStringWithoutBuild>`（即 `1.7`）；该目录不存在时才回退到 `<= CurrentVersion` 的最高版本目录；最后再叠加 `Common` 目录与根目录。

代入本次两个模组：

- **AutoReload**：`LoadFolders.xml` 只定义了 `v1.6`。1.7 下 `LoadFoldersForVersion("1.7")` 为空 → 回退规则选中 `1.6` → 挂载 `RootDir`、`1.6`、以及（装了 Combat Extended 时）`CE`。**结论：AutoReload 的 `1.7` 文件夹在 1.7 里根本不会被挂载，`1.7/Assemblies/AutoReload.dll` 与 `1.7/Patches/Patch_AutoReload.xml` 都是死文件。**因为两个 AutoReload.dll 字节相同，功能上无差异。
- **MagicStorage**：**没有** `LoadFolders.xml` → 1.7 下挂载 `1.7` + 根目录 → 只加载 `1.7/Assemblies/MagicStorage.dll`（net10.0）。**1.6 版的 net472 DLL 不会在 1.7 被加载。**

### 2.2 类型与成员全表

命名空间只有一个：`AutoReload`。共 7 个公开类型（反编译器 `search_types`）。**【已验证】**

```csharp
// AutoReload/CompProperties_AutoReload.cs   (public class CompProperties_AutoReload : CompProperties)
public class CompProperties_AutoReload : CompProperties
{
    public CompProperties_AutoReload() { compClass = typeof(CompAutoReload); }
}

// AutoReload/CompAutoReload.cs   (public class CompAutoReload : ThingComp)
public class CompAutoReload : ThingComp
{
    public bool autoReload = true;                  // 逐炮塔开关，Scribe 键名 "autoReload"
    protected CompRefuelable refuelableComp;
    public CompProperties_AutoReload Props { get; }

    public virtual float CurrentFuel { get; }        // 覆写点：CE 版改成 CurMagCount
    public virtual bool  HasRefuelableLogic();       // 覆写点
    public virtual bool  NeedsReload();               // 覆写点
    public virtual bool  CanReloadNow();              // 覆写点
    public virtual ThingDef GetAmmoDef();             // 覆写点：CE 版返回 SelectedAmmo
    public virtual float  GetMissingFuel();           // 覆写点
    public virtual float  GetFuelMultiplier();        // 覆写点：CE 版恒为 1f
    public virtual void   AddFuel(float amount);      // 覆写点：CE 版填弹匣

    public override void PostSpawnSetup(bool respawningAfterLoad);
    public override void PostDeSpawn(Map map, DestroyMode mode);
    public override void PostExposeData();
    public override IEnumerable<Gizmo> CompGetGizmosExtra();
    public void TryReload(bool ignoreSettings = false);   // 注意：非 virtual
}

// AutoReload/AutoReloadManager.cs   (public class AutoReloadManager : MapComponent)
public class AutoReloadManager : MapComponent
{
    private List<CompAutoReload> registeredComps = new List<CompAutoReload>();  // 私有字段，反射可取
    private bool initialReportDone;
    private Dictionary<ThingDef, List<CompAutoReload>> cachedRequests;
    private List<Thing> cachedInventory = new List<Thing>();

    public void Register(CompAutoReload comp);
    public void Deregister(CompAutoReload comp);
    public override void MapComponentTick();          // 每 300 tick 调 ProcessAutoReload
    private void ProcessAutoReload();                 // 私有，主取料循环
}

// AutoReload/AutoReloadPatcher.cs   (public static class，名字有误导性：它不是 Harmony patcher)
[StaticConstructorOnStartup]
public static class AutoReloadPatcher
{
    public static void ApplyPatches();   // 扫描 ThingDef，给带 CompRefuelable 的炮塔注入 CompProperties_AutoReload
}

// AutoReload/AutoReloadSettings.cs   (public class AutoReloadSettings : ModSettings)
public class AutoReloadSettings : ModSettings
{
    public float maxWastePercentage = 0.2f;
    public float refillThreshold = 0.7f;
    public bool  showLogs = true;
    public Dictionary<string,int> minAmmoCounts = new Dictionary<string,int>();
    public override void ExposeData();
    public int  GetMinAmmoCount(string defName);   // 无记录时："Steel" -> 1000，其余 -> 500
    public void Reset();
}

// AutoReload/AutoReloadMod.cs   (public class AutoReloadMod : Mod)
public class AutoReloadMod : Mod
{
    public static AutoReloadSettings Settings;                                   // public static，可直读
    public static Dictionary<ThingDef, List<string>> ExternalAmmoToTurretNames;    // 外部模组登记弹药->炮塔名
    public static Action OnRefreshAmmoCache;                                     // 扩展点：刷新弹药缓存时回调
    public static string  CEStatusText;                                          // CE 模式状态文案
    public override string SettingsCategory();
    public override void DoSettingsWindowContents(Rect inRect);
}

// AutoReload/LogUtil.cs   (public static class LogUtil)
public static void Message(string); public static void Warning(string); public static void Error(string);
```

以上全部 **【已验证：逐个类型读过反编译源码】**。

### 2.3 主取料循环 `AutoReloadManager.ProcessAutoReload()`

调用链：`MapComponentTick()` → `if (Find.TickManager.TicksGame % 300 == 0) ProcessAutoReload();`。**【已验证：源码 + IL】**

流程（**【已验证：反编译源码 + IL 指令流】**）：

1. 首次运行打印一次 `AutoReload_MapLoadedReport`（已注册数 / 需补弹数）。
2. 清空 `cachedRequests` 的每个 value 列表。
3. 遍历 `registeredComps`，筛掉 `!autoReload || !NeedsReload() || !CanReloadNow()`；`GetAmmoDef()` 非 null 时按 ammoDef 分桶进 `cachedRequests`。
4. 对每个 ammoDef 桶：
   - 同一 ammoDef 的多个炮塔按 `CurrentFuel` 升序排序（先补最空的）。
   - `List<Thing> list = map.listerThings.ThingsOfDef(ammoDef);`  ← **唯一的物品来源**
   - 过滤：`if (!ForbidUtility.IsForbidden(val, Faction.OfPlayer) && StoreUtility.IsInAnyStorage(val))` 才收进 `cachedInventory`，并累加 `num3 += val.stackCount`。
   - `int minAmmoCount = AutoReloadMod.Settings.GetMinAmmoCount(ammoDef.defName);`
   - `int num5 = num3 - minAmmoCount;`（**预留量**）；`num5 <= 0` 则跳过该弹药。
   - 对每个炮塔：
     - `fuelMultiplier = comp.GetFuelMultiplier()`；`<= 0` 跳过。
     - `missingFuel = comp.GetMissingFuel()`；`num7 = Mathf.CeilToInt(missingFuel / fuelMultiplier)` = 需要的**物品个数**。
     - **浪费检查**：`num8 = num7 * fuelMultiplier; num9 = num8 - missingFuel; num10 = num9 / num8;` 若 `fuelMultiplier > 1.01f` 且 `num10 > AutoReloadMod.Settings.maxWastePercentage` 则跳过该炮塔。
     - `num11 = Mathf.Min(num7, num5)`（受可用量与预留量限制）。
     - **扣减**：从 `cachedInventory` 尾部（`num6` 从末尾往前）取堆：`int num13 = Mathf.Min(val2.stackCount, num12);`
       - 若 `num13 == val2.stackCount`（整堆取完）：`val2.Destroy(DestroyMode.Vanishing); num6--;`
       - 否则：`val2.SplitOff(num13).Destroy(DestroyMode.Vanishing);`
       - `num12 -= num13; num5 -= num13;`
     - `int num14 = num11 - num12;`（实际吃到的件数）；`if (num14 > 0) comp.AddFuel(num14);`

**关键 IL 锚点**（`ProcessAutoReload` 方法体内字节偏移，用于 transpiler）：**【已验证：IL 指令流】**

| 偏移(hex) | 偏移(dec) | 指令 | 目标 |
|---|---|---|---|
| 0x1BA | 437 | `ldfld` | `Verse.Map.listerThings` |
| 0x1C1 | 449 | `callvirt` | `Verse.ListerThings.ThingsOfDef` |
| 0x1DD | 477 | `call` | `RimWorld.Faction.get_OfPlayer` |
| 0x1E2 | 482 | `call` | `RimWorld.ForbidUtility.IsForbidden` |
| 0x1EB | 491 | `call` | `RimWorld.StoreUtility.IsInAnyStorage` |

### 2.4 手动路径 `CompAutoReload.TryReload(bool ignoreSettings = false)`

**非 virtual，public**，由炮塔 gizmo 的开关在打开自动装填时调用一次。**【已验证：源码 + IL】**

控制流（**【已验证】**）：

1. `parent.Map == null || !NeedsReload() || !CanReloadNow()` → 直接 return。
2. `ammoDef = GetAmmoDef()`，null → return。
3. `minAmmoCount = Settings.GetMinAmmoCount(ammoDef.defName)`，`maxWastePercentage = Settings.maxWastePercentage`。
4. `List<Thing> list = parent.Map.listerThings.ThingsOfDef(ammoDef).Where(t => !ForbidUtility.IsForbidden(t, Faction.OfPlayer) && StoreUtility.IsInAnyStorage(t)).ToList();` ← **同样的取料源**
5. `int num = list.Sum(t => t.stackCount) - (ignoreSettings ? 0 : minAmmoCount);` `num <= 0` → return。
6. `num2 = Mathf.CeilToInt(missingFuel / fuelMultiplier)`；`ignoreSettings == false` 时做**浪费检查**（同 §2.3，CE 的 multiplier 恒为 1 所以不会触发）。
7. `num5 = Mathf.Min(num2, num)`；逐堆 `item.SplitOff(num7).Destroy(DestroyMode.Vanishing);`（注意这里**总是 SplitOff**，不整堆 Destroy）。
8. `AddFuel(num5 - num6);`

`TryReload` 的 IL 锚点：**【已验证】** `0x50`(80) `ldfld Verse.Map.listerThings`、`0x56`(86) `callvirt ListerThings.ThingsOfDef`、`0xBB`(187) `GetFuelMultiplier`、`0xC3`(195) `GetMissingFuel`、`0xCF`(207) `Mathf.CeilToInt`、`0x103`(259) `Mathf.Min`。

### 2.5 `StoreUtility.IsInAnyStorage` 到底是什么

**【已验证：游戏程序集反编译源码】**

```csharp
// RimWorld.StoreUtility（注意在 RimWorld 命名空间，不在 Verse）
public static bool IsInAnyStorage(this Thing t)          // 扩展方法
{
    return CurrentHaulDestinationOf(t) != null;
}

public static IHaulDestination CurrentHaulDestinationOf(Thing t)
{
    if (t.Spawned)
        return t.Map.haulDestinationManager.SlotGroupParentAt(t.Position);  // 地面堆放区/储存区
    return t.ParentHolder as IHaulDestination;                              // 容器型储存点（如冷藏箱）
}

所以 “在任意储存中” = **站在堆放区/储存区格子上**，或者是**放在实现了 IHaulDestination 的容器里**。它是一个**位置/父容器语义**，不是 “属于某个储存网络” 的语义。

### 2.6 CE 集成（`AutoReload_CE.dll`，`AutoReload.CE` 命名空间）

**【已验证：反编译源码 + PE 字节串】**

- `AutoReloadPatcher_CE`（`[StaticConstructorOnStartup]` 静态类）：
  - `PatchAllCE()`：读 `Controller.settings.EnableAmmoSystem` / `GenericAmmo` 决定写 `AutoReloadMod.CEStatusText`（`AutoReload_CEMode_Disabled` / `_Simple` / `_Standard`）；给所有 `Building_Turret` 且炮塔有 `CompAmmoUser` 的建筑注入 `new CompProperties_AutoReload { compClass = typeof(CompAutoReload_CE) }`。
  - `SyncCEAmmoMapping()`：把 CE 的 `AmmoSet.ammoTypes` 映射写进 `AutoReloadMod.ExternalAmmoToTurretNames`，并 `AutoReloadMod.OnRefreshAmmoCache += SyncCEAmmoMapping`。
- `CompAutoReload_CE : CompAutoReload`，覆写 `CurrentFuel`（= `CurMagCount`）、`HasRefuelableLogic`（= `ammoUser.UseAmmo`）、`NeedsReload`（弹匣比 < refillThreshold，或当前弹种 ≠ 选中弹种则先卸弹）、`GetAmmoDef`（= `ammoUser.SelectedAmmo`）、`GetMissingFuel`（弹种不符时 = `MagSize`，否则 = `MagSize - CurMagCount`）、`GetFuelMultiplier`（恒 1f）、`AddFuel`（`CurMagCount += RoundToInt(amount)`，上限 `MagSize`）。
- **`AutoReload_CE.dll` 同样不含任何 `Harmony` 字符串**（计数 0），TFM 仍是 net472，引用 `CombatExtended` 与 `UnityEngine.*`。
- **本机未安装 Combat Extended**（工坊目录里没有 `packageId=ceteam.combatextended` 的模组），所以 CE 分支在这台机器上无法实测。**【已验证：扫描全部工坊 About.xml】**

**对补丁的意义**：CE 分支完全走 `CompAutoReload` 的 **virtual** 方法，所以补丁只要调用 `GetAmmoDef()` / `GetMissingFuel()` / `GetFuelMultiplier()` / `AddFuel()` 这几个虚方法，CE 与原版自动共用同一条代码路径，无需为 CE 单独写逻辑。**【已验证】**

### 2.7 AutoReload 侧现成的可扩展点汇总

| 扩展点 | 类型 | 可用性 | 备注 |
|---|---|---|---|
| `CompAutoReload.GetAmmoDef()` 等 8 个 virtual 成员 | virtual 方法/属性 | 可覆写 | 但**不能**用来注入取料源，取料源写死在 `ProcessAutoReload` / `TryReload` 里 |
| `AutoReloadMod.ExternalAmmoToTurretNames` | public static Dictionary | 可写 | 只是给设置界面登记 “该弹药被哪些炮塔用”，**不影响取料逻辑** |
| `AutoReloadMod.OnRefreshAmmoCache` | public static Action | 可 `+=` | 弹药缓存刷新回调 |
| `AutoReloadMod.CEStatusText` | public static string | 可写 | 设置界面顶部状态文案 |
| `AutoReloadMod.Settings` | public static | 可读 | `maxWastePercentage` / `refillThreshold` / `GetMinAmmoCount(defName)` 都可读，补丁应沿用同一套阈值 |
| `AutoReloadManager.Register/Deregister` | public | 可调用 | 想自己接管注册时机可用 |
| **`AutoReloadManager.ProcessAutoReload()`** | private 实例方法 | **Harmony 可 patch** | 主取料循环；私有但 Harmony 可 patch |
| **`CompAutoReload.TryReload(bool)`** | public 实例方法（非 virtual） | **Harmony 可 patch** | 手动路径 |
| **`AutoReloadManager.registeredComps`** | private 字段 | 反射可读 | 想在 postfix 里枚举炮塔时需要 |

**结论：AutoReload 没有提供任何 “换取料源” 的官方扩展点**，必须用 Harmony。**【已验证】**

---

## 3. MagicStorage 侧（`mjcg.magicstorage`）

### 3.1 规模与结构

命名空间只有 `MagicStorage`；**732 个类型 / 3,487 个方法**（反编译器 `load_assembly` 统计）。**【已验证】**

它不是 “一个箱子装东西” 的小模组，而是一套 **存储网络（Storage Network）** 系统：

```
Building_StorageCore      网络核心（一个网络必须恰好一个 core，CanWork 才为 true）
Building_StorageUnit       储存单元：真正装物品的箱体，内部持有 StorageInventory
Building_StorageConnector  / Conduit / Receiver / SupplyShelf / CaravanTeleporter 等
CompStorageNode            ThingComp：挂在 Core/Unit/Conduit 等上面，负责入网
MapComponent_StorageNetworks   每地图一个：维护 nodes / units / cores 网格
GameComponent_StorageNetworks   全局一个：维护跨地图的网络拓扑与重建
```

### 3.2 物品存放的数据结构

**【已验证：反编译源码】**

```csharp
public sealed class Building_StorageUnit : Building, IThingHolder, IThingHolderTickable, ISuspendableThingHolder
{
    private StorageInventory inventory;
    public StorageInventory Inventory => inventory ?? (inventory = new StorageInventory(this));   // PUBLIC
    public StorageNetwork  Network   => GetComp<CompStorageNode>()?.Network;                     // PUBLIC
    public int  SlotCapacity => MagicStorageMod.Settings.StorageUnitSlots;
    public bool ShouldTickContents => false;
    public bool IsContentsSuspended => true;
}

public sealed class StorageInventory : IExposable
{
    private StorageThingOwner contents;
    private readonly Dictionary<ThingDef, List<Thing>> byDef = new ...;
    private readonly Dictionary<ThingDef, long>         counts = new ...;

    public long GetTotalCount(ThingDef def);                 // PUBLIC：按 def 统计总数
    public void GetStacks(ThingDef def, List<Thing> result); // PUBLIC：取出该 def 的所有堆（真实 Thing）
    public int  UsedSlots  { get; }                          // PUBLIC
    public long TotalCount { get; }                          // PUBLIC
    public int  SlotCapacity{ get; }                          // PUBLIC
}

public sealed class StorageThingOwner : ThingOwner<Thing>     // PUBLIC
{
    public StorageThingOwner(Building_StorageUnit unit)
        : base(unit, false, LookMode.Contents, true) { dontTickContents = true; }
}

public sealed class StorageNetwork
{
    public bool CanWork => Status == StorageNetworkStatus.Ready;
    public StorageNetworkStatus Status => current ? (cores.Count==0 ? NoCore : cores.Count>1 ? MultipleCores : Ready) : Rebuilding;
    public Building_StorageCore Core => cores.Count == 1 ? cores[0] : null;
    public int UnitCount { get; }

    public long GetTotalCount(ThingDef def);                 // PUBLIC（要求 current）
    public void GetStacks(ThingDef def, List<Thing> result); // PUBLIC（要求 current）
    public StorageTransferResult TryTransferTo(Thing item, int count, ThingOwner destination, bool merge = true); // PUBLIC
    public StorageTransferResult TryStore(ThingOwner source, Thing item, int count);                            // PUBLIC
}

public enum StorageNetworkStatus { Rebuilding, NoCore, MultipleCores, Ready }
public enum StorageFailure { None, NetworkUnavailable, InvalidSource, FilterRejected, InsufficientCapacity, Reserved }

public struct StorageTransferResult
{
    public readonly int Requested; public readonly int Transferred; public readonly StorageFailure Failure;
    public bool Complete => Requested > 0 && Requested == Transferred;
}
```

### 3.3 跨程序集可用性清单

**这是本节的核心：哪些能直接编译期调用，哪些必须反射。**

#### ✅ 公开可用的（public，可直接编译期引用）

| 成员 | 签名 | 说明 |
|---|---|---|
| `MagicStorage.Building_StorageUnit` | `public sealed class : Building` | 类型 public |
| `MagicStorage.Building_StorageUnit.Inventory` | `public StorageInventory Inventory { get; }` | **已验证** |
| `MagicStorage.Building_StorageUnit.Network` | `public StorageNetwork Network { get; }` | **已验证** |
| `MagicStorage.StorageInventory` | `public sealed class : IExposable` | 类型 public |
| `MagicStorage.StorageInventory.GetTotalCount` | `public long GetTotalCount(ThingDef def)` | **已验证** |
| `MagicStorage.StorageInventory.GetStacks` | `public void GetStacks(ThingDef def, List<Thing> result)` | **已验证** |
| `MagicStorage.StorageInventory.UsedSlots` / `TotalCount` / `SlotCapacity` | `public` 属性 | **已验证** |
| `MagicStorage.StorageNetwork` | `public sealed class` | 类型 public |
| `MagicStorage.StorageNetwork.GetTotalCount` | `public long GetTotalCount(ThingDef def)` | **已验证**，要求 `current` |
| `MagicStorage.StorageNetwork.GetStacks` | `public void GetStacks(ThingDef def, List<Thing> result)` | **已验证**，要求 `current` |
| `MagicStorage.StorageNetwork.TryTransferTo` | `public StorageTransferResult TryTransferTo(Thing item, int count, ThingOwner destination, bool merge = true)` | **已验证**，见 §3.5 |
| `MagicStorage.StorageNetwork.TryStore` | `public StorageTransferResult TryStore(ThingOwner source, Thing item, int count)` | **已验证** |
| `MagicStorage.StorageNetwork.CanWork` / `Status` / `Core` / `UnitCount` | `public` 属性 | **已验证** |
| `MagicStorage.CompStorageNode` | `public sealed class : ThingComp` | 类型 public |
| `MagicStorage.CompStorageNode.Network` | `public StorageNetwork Network { get; internal set; }` | **已验证**（getter public） |
| `MagicStorage.MapComponent_StorageNetworks` | `public class : MapComponent` | 类型 public |
| `MagicStorage.StorageThingOwner` | `public sealed class : ThingOwner<Thing>` | 类型 public |
| `MagicStorage.StorageTradeApi` | `public static class` | 交易窗口 API（见 §3.6） |

#### ❌ 内部可见（internal，跨程序集不可直接调用）

| 成员 | 签名 | 影响 |
|---|---|---|
| `MapComponent_StorageNetworks.StorageUnits` | `internal IReadOnlyList<Building_StorageUnit> StorageUnits => units;` | **拿不到 “本地图所有储存单元” 的官方列表**，需改走 §3.5 的枚举法或反射 |
| `MapComponent_StorageNetworks.Networks` | `internal IReadOnlyCollection<StorageNetwork> Networks` | 同上 |
| `MapComponent_StorageNetworks.StorageCores` | `internal IReadOnlyList<Building_StorageCore> StorageCores` | 同上 |
| `MapComponent_StorageNetworks.EnsureCurrent()` | `internal void EnsureCurrent()` | **网络拓扑重建是 internal**，补丁不能主动触发；只能等 `MapComponentTick` 里的 `Topology.TickMap` 自然重建 |
| `GameComponent_StorageNetworks.EnsureCurrent` / `Rebuild` / `TickMap` | `internal` / `private` | 同上 |
| `StorageNetwork.TryWithdrawReserved` | `internal StorageTransferResult TryWithdrawReserved(object owner, Thing item, int count, ThingOwner destination, out Thing received)` | 正规取料走的是 “预留 + 取出” 两段式，**这两段都是 internal** |
| `StorageNetwork.ReserveOutgoing` | `internal int ReserveOutgoing(object owner, Thing item, int count, Thing endpoint, IStorageReservationClient client, Func<bool> usable)` | 同上 |
| `StorageNetwork.GetWithdrawalCandidates` | `internal bool GetWithdrawalCandidates(ThingDef def, int needed, List<Thing> result)` | 同上 |
| `StorageNetwork.GetAllStacks` / `EnumerateStacksForTransfer` / `GetUnindexedItems` | `internal` | 同上 |
| `StorageNetwork.Members` / `Maps` / `SupplyShelves` / `NodeCount` / `Transferring` | `internal` 属性 | — |
| `MagicStorage.StorageTransfer` | `internal static class`：`Move(ThingOwner source, ThingOwner destination, Thing item, int count, Map recoveryMap, IntVec3 recoveryCell, bool merge, Thing mergeTarget)` | **底层搬运函数不可直调** |
| `MagicStorage.StorageMaterialTransaction` | `internal class` | 内部事务封装不可直调 |
| `MagicStorage.StorageWithdrawal` | `internal static class`（含 `Execute(Building_StorageCore, StorageNetwork, IList<StorageItemRow>, bool forbid)`） | 正规 “从核心取货” 流程不可直调 |
| `MagicStorage.StorageItemRow` / `StorageMaterialSources` / `StorageIncomingReservations` / `StorageOutgoingReservations` | `internal` | 预留体系不可直调 |

### 3.4 为什么自动装填看不到魔法存储（三条独立证据）

**证据 1：地图的 `listerThings` 只收录走过 `Thing.SpawnSetup` 的东西。**
**【已验证：游戏程序集 `find_callers`（scope=assembly, searchedContexts=msar-game）】**
`Verse.ListerThings.Add(Thing t)` 的调用者只有两个：
- `Verse.Thing.SpawnSetup`（offset 438）—— 这才是 Map 的 listerThings 的入口；
- `Verse.RegionListersUpdater.RegisterInRegions`（offset 60）—— 面向 `Region.ListerThings`，不是 Map 的 lister。

**证据 2：存入魔法存储的物品不会走 `SpawnSetup`。**
**【已验证：`Verse.ThingOwner<T>.TryAdd` / `StorageThingOwner.TryAdd` / `StorageTransfer.Move` 反编译源码】**
`ThingOwner.TryAdd` 只做 `item.holdingOwner = this; innerList.Add(item2); NotifyAdded(item2);`，**没有任何 SpawnSetup 调用**；`StorageTransfer.Move` 走的是 `source.Take(...)` + `destination.TryAdd(...)`，同样不 SpawnSetup。
更强的旁证：`StorageThingOwner.TryAdd` 开头就写死
```csharp
if (item == null || item.Spawned || item.stackCount > item.def.stackLimit || GetCountCanAccept(...) < item.stackCount)
    return false;      // 已 Spawned 的东西根本不允许入库
```
即 **魔法存储只接受 “未 Spawned” 的物品**，反过来证明了入库物品必然不在地图 lister 里。

**证据 3：就算强行把它塞进列表，`StoreUtility.IsInAnyStorage` 也会把它过滤掉。**
**【已验证：`StoreUtility.CurrentHaulDestinationOf` 源码 + `Building_StorageUnit` 的接口列表】**
未 Spawned → 走 `t.ParentHolder as IHaulDestination`；`ParentHolder` 就是 `Building_StorageUnit`，而它实现的是 `IThingHolder, IThingHolderTickable, ISuspendableThingHolder`，**不是 `IHaulDestination`** → 返回 null → `IsInAnyStorage == false`。

**结论：只 patch `StoreUtility.IsInAnyStorage` 是无效的（qa 的判断正确）。必须整体替换取料源。**

### 3.5 正确的取料调用序列（public API 可完成）

**目标**：从某地图的魔法存储里，取出 N 个 `ThingDef` 为 X 的物品，交给炮塔。

```csharp
// 1) 枚举本地图的储存单元（MapComponent_StorageNetworks.StorageUnits 是 internal，改走公开枚举）
foreach (Thing t in map.listerThings.AllThings)          // public List<Thing> AllThings => listsByGroup[2](Everything)
{
    if (t is MagicStorage.Building_StorageUnit unit)
    {
        // 2) 单元自己的库存（不依赖网络是否 current）
        long have = unit.Inventory.GetTotalCount(ammoDef);      // public

        // 3) 取料必须走网络（TryTransferTo 是网络的方法）
        MagicStorage.StorageNetwork net = unit.Network;          // public
        if (net == null || !net.CanWork) continue;              // CanWork = current && 恰好一个 core

        List<Thing> stacks = new List<Thing>();
        net.GetStacks(ammoDef, stacks);                         // public；要求 current

        // 4) 搬运：把堆从 StorageThingOwner 挪到一个中转容器
        ThingOwner dest = new ThingOwner();                     // 无 owner 的空容器，仅作中转
        //   或者 map.GetComponent<MapComponent_StorageNetworks>().GetDirectlyHeldThings()（public）
        MagicStorage.StorageTransferResult r = net.TryTransferTo(stack, count, dest, merge: false);
        //   r.Transferred = 实际搬走的件数；r.Failure 见 StorageFailure 枚举
    }
}
```

**`TryTransferTo` 的前置条件（已逐条读源码）【已验证】**：

```csharp
public StorageTransferResult TryTransferTo(Thing item, int count, ThingOwner destination, bool merge = true)
{
    if (!CanWork || transferring) return StorageTransferResult.Failed(count, StorageFailure.NetworkUnavailable);
    if (item != null && count > 0 && destination != null && !(destination.Owner is Building_StorageUnit))
    {
        if (item.holdingOwner?.Owner is Building_StorageUnit unit && nodes.Contains(unit))
        {
            if (incoming.IsStackReserved(item)) return StorageTransferResult.Failed(count, StorageFailure.Reserved);
            int num = Math.Min(count, Math.Min(outgoing.Available(item), destination.GetCountCanAccept(item, merge)));
            if (num <= 0) return StorageTransferResult.Failed(count, StorageFailure.InsufficientCapacity);
            transferring = true;
            try { num2 = StorageTransfer.Move(unit.Inventory.Contents, destination, item, num, unit.Map, unit.Position, merge); }
            finally { transferring = false; }
            return new StorageTransferResult(count, num2, num2 != count ? StorageFailure.InsufficientCapacity : StorageFailure.None);
        }
    }
    return StorageTransferResult.Failed(count, StorageFailure.InvalidSource);
}
```

要点：

- `destination.Owner` **不能**是 `Building_StorageUnit`（否则直接失败）。
- `outgoing.Available(item)` 会扣掉别人已预留的量——这是 MagicStorage 的预留机制，**我们拿不到预留接口，但 `TryTransferTo` 内部已经替我们避让了**。
- `incoming.IsStackReserved(item)`：若该堆正被 “入庫” 预留，返回 `StorageFailure.Reserved`，此时应跳过换下一个堆。
- `StorageTransfer.Move` 的 finally 段会在搬运失败时把物品退回源容器，退不动就 `MapComponent_StorageNetworks.PreserveLooseThing(val, recoveryCell)` 掉在地图上——**不会凭空消失**，但会留垃圾，所以补丁应尽量避免搬运失败。
- `StorageTransfer.Move` 内部会 `source.Take(item, num)` 然后 `destination.TryAdd(val, merge)`，并刷新两侧 `StorageInventory.RefreshStack`，**索引与计数会自动维护**。**【已验证】**

**数量不足时的正确处理**：`TryTransferTo` 返回 `Transferred < Requested` 是正常情况（`Failure == InsufficientCapacity`）。补丁应按 `r.Transferred` 实际搬运件数来 `AddFuel`，而不是按请求量。

### 3.6 `StorageTradeApi` 评估（不推荐用于本补丁）

**【已验证：反编译源码】** `public static class StorageTradeApi`，`ApiVersion = 2`，两个入口：
- `StorageTradeInventoryResult CreateInventory(StorageTradeOptions options)`
- `StorageTradeOpenResult Open(StorageTradeOptions options)`

`Validate` 要求 `options.Negotiator`（一个 Pawn）与 `options.Trader`（ITrader）都非空，且 Ground/Orbital 模式下 Negotiator 必须已 Spawned。**这是 “开一个交易窗口” 的 API，需要一个可用的交易者 Pawn 与货船/派系商人**，不适合做 “炮塔每 300 tick 自动补弹” 这种无人的后台流程。**结论：不采用。**

---

## 4. 编译前提

### 4.1 与工作区现有模板（`rimmod/TinyTestMod`）的对照

模板实测可用（captain 提供）：`msbuild SDK SlavRim.ModSdk 0.5.1`、`TFM net10.0`、`versions.json` 里 `refPackage 1.7.5028`、`managedSubdir` 为空、Harmony 走工坊 `0Harmony.dll` 显式 `<Reference>`。**【已验证：读了模板的 versions.json / global.json / LocalPaths.props / src/TinyTestMod.csproj / Generated/*.g.props / build-info.json】**

| 前提 | 模板 | 本补丁是否适用 | 依据 |
|---|---|---|---|
| TFM | `net10.0` | **适用** | 游戏的 `RimWorld.runtimeconfig.json` 是 `net10.0`；MagicStorage 1.7 是 `net10.0`；Harmony 1.7 是 `net10.0` |
| `refPackage` | `1.7.5028` | **适用** | 与本机游戏 1.7.5041 rev1065 同大版本；**注意本机是 Waylith 定制版，`Assembly-CSharp` 里没有 UnityEngine 类型，模板如果引用了 UnityEngine 程序集需要核对** |
| `managedSubdir` | 空 | **适用** | 本机程序集确实在安装根目录，没有 `RimWorldWin64_Data/Managed`（目录清单已确认） |
| Harmony 引用 | 工坊 `0Harmony.dll` 显式 `<Reference>` + `<Private>false</Private>` | **适用** | 工坊 1.7 版 `0Harmony.dll` 是 `net10.0`，与补丁同代 |
| 引用 `AutoReload.dll` | — | **不适用（建议不引用）** | 它是 net472，见 §4.2 |
| 引用 `MagicStorage.dll` | — | **适用（有条件）** | 1.7 版是 net10.0，见 §4.3 |

### 4.2 问题一：net472 的 `AutoReload.dll` 怎么引用最稳

**结论：不要编译期引用，全部走反射。**

**依据（已验证）**：

1. `AutoReload.dll` 的 `TargetFrameworkAttribute` 是 `.NETFramework,Version=v4.7.2`（PE 字节串），captain 独立复核一致。
2. 它的元数据里引用了 `UnityEngine.CoreModule` / `UnityEngine.IMGUIModule` / `UnityEngine.TextRenderingModule`（PE 字节串）。**本机游戏目录里没有 `UnityEngine*.dll`**，Waylith 用 `UnityStubs.dll` 顶替（`RimWorld.runtimeconfig.json` 的 `AssemblyNameRedirects: UnityEngine*=UnityStubs`）。
3. `AutoReloadMod` 的字段类型里出现 `UnityEngine.Texture`、`Vector2`（反编译源码可见 `Texture icon = ContentFinder<Texture2D>.Get(...)`）。只要补丁在编译期碰到 `AutoReloadMod` 这个类型，编译器就要解析 `UnityEngine.Texture2D` 的签名 → 需要一个名为 `UnityEngine.CoreModule` 的引用 → **本机没有**，只能手工塞一个假的同名程序集，否则 **CS0012（类型定义在未引用的程序集中）**。
4. 即使塞了假程序集，`net10.0` 项目引用 `net472` 程序集仍会得到 **CS1701 / MSB3277** 警告（“程序集针对 .NET Framework 4.7.2”），并且 .NET Framework 侧的 `mscorlib` / `System.Core` 依赖需要在 net10.0 项目里靠 facade 兜住，脆。
5. **运行时**其实没问题：net10.0 CLR 加载 net472 程序集是允许的，Waylith 的 `LaxAssemblyBinding` / `SkipAccessChecks` / `LaxMemberSignatures` 也放得很宽——AutoReload 自己就是 net472 却在 1.7 里正常跑。**所以风险只集中在编译期。**

**具体做法**：用 Harmony 自带的 `AccessTools` 做全部定位，不生成任何对 `AutoReload` 命名空间的编译期依赖：

```csharp
Type  tMgr  = AccessTools.TypeByName("AutoReload.AutoReloadManager");
Method mProc = AccessTools.Method(tMgr, "ProcessAutoReload");
Field  fComp = AccessTools.Field(tMgr, "registeredComps");

Type  tComp = AccessTools.TypeByName("AutoReload.CompAutoReload");
Method mGetAmmoDef      = AccessTools.Method(tComp, "GetAmmoDef");
Method mNeedsReload     = AccessTools.Method(tComp, "NeedsReload");
Method mCanReloadNow    = AccessTools.Method(tComp, "CanReloadNow");
Method mGetMissingFuel  = AccessTools.Method(tComp, "GetMissingFuel");
Method mGetFuelMult     = AccessTools.Method(tComp, "GetFuelMultiplier");
Method mAddFuel         = AccessTools.Method(tComp, "AddFuel");
Method mTryReload       = AccessTools.Method(tComp, "TryReload");

// 设置项也走反射（AutoReloadSettings 是 public，但类型在 net472 程序集里）
Type tSettings = AccessTools.TypeByName("AutoReload.AutoReloadSettings");
Field fSettings = AccessTools.Field(AccessTools.TypeByName("AutoReload.AutoReloadMod"), "Settings");
object settings = fSettings.GetValue(null);
Method mGetMinAmmo = AccessTools.Method(tSettings, "GetMinAmmoCount");
Field fMaxWaste = AccessTools.Field(tSettings, "maxWastePercentage");
Field fThreshold = AccessTools.Field(tSettings, "refillThreshold");
```

**额外好处**：AutoReload 更新时类型名/成员名变了，补丁会 “找不到目标 -> 跳过并打日志”，而不是在加载期崩掉整个游戏。

### 4.3 问题二：AutoReload 引用的是哪个 0Harmony 版本

**结论：它根本不引用 Harmony。**

- `AutoReload.dll` 中字符串 `Harmony` 出现次数 = **0**（PE 字节串计数，已验证）。
- `AutoReload_CE.dll` 中字符串 `Harmony` 出现次数 = **0**（同上，已验证）。
- `AutoReload.AutoReloadPatcher` 虽然叫 “Patcher”，但它是 `[StaticConstructorOnStartup] public static class`，`ApplyPatches()` 只是遍历 `DefDatabase<ThingDef>.AllDefs` 注入 `CompProperties_AutoReload`，**没有任何 `Harmony` 命名空间引用**（反编译源码已验证）。

**因此**：不存在 “AutoReload 的 Harmony 2.x 补丁在 Harmony 3.0 下挂不上” 的风险。补丁模组是这套里**唯一**使用 Harmony 的组件，用工坊 1.7 的 `0Harmony.dll`（net10.0，Harmony 3.x）即可。

**需要注意的是 Harmony 3.x 的 API 变化**（`HarmonyPatch` 目标解析、`AccessTools` 签名），按 3.x 写即可；本机只有 3.x 可用，无 2.x 兼容负担。

### 4.4 问题三：MagicStorage 侧能不能编译期直引

**可以，但建议隔离。**

- 1.7 版 `MagicStorage.dll` 是 `.NETCoreApp,Version=v10.0`，与补丁同代，编译期引用 **不会有 CS0012/CS1701**。
- 但编译期引用意味着 **补丁的 DLL 硬依赖 MagicStorage.dll**。RimWorld 用 `Assembly.LoadFrom` 加载模组程序集；只要补丁程序集里有一个方法在 JIT 时需要 `MagicStorage` 类型，而该程序集不存在，就会 `FileNotFoundException` / `TypeLoadException`。
- **规避办法（推荐）**：把所有 MagicStorage 类型的使用集中到一个独立类 `MagicStorageBridge`，并用 `ModsConfig.IsActive("mjcg.magicstorage")` 守卫入口。.NET 的类型加载是 **按需（lazy）** 的：只要不触碰 `MagicStorageBridge` 这个类型，程序集就不会被解析，补丁在缺 MagicStorage 时依然能加载。

```csharp
// 入口（无条件安全）
if (!ModsConfig.IsActive("mjcg.magicstorage")) return;
MagicStorageBridge.ReloadFromStorage(comp, ammoDef, want);   // 只有走到这里才会 JIT 桥接类
```

- 若追求 “零硬依赖”，可把 MagicStorage 侧也改成反射（成员名已在 §3.3 全部列出，逐一反射即可）。**本补丁推荐折中：AutoReload 全反射 + MagicStorage 编译期直引但隔离在桥接类。**

### 4.5 建议的编译参数

```xml
<!-- src/MagicStorageAutoReload.csproj -->
<Project Sdk="SlavRim.ModSdk">
  <PropertyGroup>
    <ModName>MagicStorageAutoReload</ModName>
    <RootNamespace>MagicStorageAutoReload</RootNamespace>
    <PackageId>mjcg.magicstorageautorereload</PackageId>
    <TargetFramework>net10.0</TargetFramework>          <!-- 与模板一致 -->
    <LangVersion>latest</LangVersion>
    <Nullable>disable</Nullable>
    <AllowUnsafeBlocks>false</AllowUnsafeBlocks>
    <GenerateDocumentationFile>false</GenerateDocumentationFile>
    <EnableDefaultCompileItems>true</EnableDefaultCompileItems>
  </PropertyGroup>

  <ItemGroup>
    <!-- Harmony 3.x（net10.0），与模板一致；不复制到输出目录 -->
    <Reference Include="0Harmony">
      <HintPath>D:/SteamLibrary/steamapps/workshop/content/294100/2009463077/1.7/Assemblies/0Harmony.dll</HintPath>
      <Private>false</Private>
    </Reference>

    <!-- MagicStorage 1.7（net10.0），可直引；不复制到输出目录 -->
    <Reference Include="MagicStorage">
      <HintPath>D:/SteamLibrary/steamapps/workshop/content/294100/3825011982/1.7/Assemblies/MagicStorage.dll</HintPath>
      <Private>false</Private>
    </Reference>

    <!-- 故意不要引 AutoReload.dll：net472，见 4.2 -->
  </ItemGroup>
</Project>
```

配套要点：

- `versions.json` / `global.json` / `LocalPaths.props` / `Generated/*.g.props` **直接照抄 TinyTestMod**（`refPackage 1.7.5028`、`managedSubdir` 空、`SlavRim.ModSdk 0.5.1`、SDK `10.0.100`）。
- `<Private>false</Private>` 必须加：不要把 Harmony / MagicStorage 的 DLL 复制进模组输出，否则会和工坊模组里的同名程序集打架。
- **不要**引用 `UnityEngine.*`：Waylith 下没有这些程序集；模板若已通过 SDK 隐式带上了 UnityEngine 引用，需要在 `LocalPaths.props` 里改指向 `D:/SteamLibrary/steamapps/common/RimWorld/UnityStubs.dll` 或直接剔除。**【未验证：需要实际跑一次 TinyTestMod 的构建看 SDK 默认带了什么引用】**
- 补丁模组自身需要 `About.xml` 里声明 `modDependencies`：`brrainz.harmony`、`mjcg.magicstorage`、`trigger.TurretAutoReload`（是否硬依赖 `trigger.TurretAutoReload` 取决于 §5 选的是 postfix 还是自建调度器）。

---

## 5. 推荐补丁方案

### 5.1 落点选择

| 候选 | 评价 |
|---|---|
| patch `StoreUtility.IsInAnyStorage` | **无效**。魔法存储的物品不在 `map.listerThings` 里（§3.4），根本不会被枚举到 |
| transpiler 改写 `ProcessAutoReload` 的枚举/过滤块 | 能做，但要把 `ThingsOfDef` + `IsForbidden` + `IsInAnyStorage` + 扣减循环四段一起换掉，IL 偏移随 AutoReload 更新即失效，脆 |
| prefix 整个替换 `ProcessAutoReload` | 要重写 AutoReload 的全部阈值/预留/浪费逻辑，容易和上游行为漂移 |
| **postfix `ProcessAutoReload()`** | **推荐主落点**。原逻辑照跑（先吃地面堆放区），跑完后再从魔法存储补足；不改原行为、不依赖 IL 偏移 |
| **postfix `CompAutoReload.TryReload(bool)`** | **推荐副落点**。覆盖 “玩家手动打开自动装填开关” 的即时补弹路径 |

**最终建议：postfix × 2（主 + 副），不写 transpiler。**

### 5.2 具体 patch 目标（精确签名）

```csharp
// 目标 1（主循环，每 300 tick / 地图）
//   声明位置：AutoReload.AutoReloadManager（public class AutoReloadManager : MapComponent）
//   方法：private void ProcessAutoReload()      —— 无参、实例方法
[HarmonyPatch]
static class Patch_AutoReloadManager_ProcessAutoReload
{
    static void Postfix(AutoReloadManager __instance) { ... }   // 类型名在源码里写字符串，见下
}

// 目标 2（手动路径）
//   声明位置：AutoReload.CompAutoReload（public class CompAutoReload : ThingComp）
//   方法：public void TryReload(bool ignoreSettings = false)
```

因为 `AutoReload` 走反射，**Harmony 的 `[HarmonyPatch]` 目标类型要用字符串指定**，或干脆不写特性、直接在 `Mod` 的构造函数里 `Harmony.Patch(...)`：

```csharp
var harmony = new Harmony("mjcg.magicstorageautorereload");
harmony.Patch(
    AccessTools.Method(AccessTools.TypeByName("AutoReload.AutoReloadManager"), "ProcessAutoReload"),
    postfix: new HarmonyMethod(typeof(Patch_AutoReloadManager_ProcessAutoReload), "Postfix"));
harmony.Patch(
    AccessTools.Method(AccessTools.TypeByName("AutoReload.CompAutoReload"), "TryReload"),
    postfix: new HarmonyMethod(typeof(Patch_CompAutoReload_TryReload), "Postfix"));
```

**注意**：`ProcessAutoReload` 是 **private**，`TryReload` 是 **public 非 virtual**；Harmony 两者都能 patch。**【已验证：元数据 accessibility 已核对】**

### 5.3 postfix 的补料算法（与 AutoReload 原逻辑严格对齐）

```csharp
// 反射拿到 AutoReload 的 private registeredComps
var comps = (System.Collections.IEnumerable)fRegisteredComps.GetValue(__instance);

foreach (object comp in comps)
{
    // 1) 与原逻辑同样的前置条件
    if (!(bool)fAutoReload.GetValue(comp)) continue;                        // autoReload 开关
    if (!(bool)mNeedsReload.Invoke(comp, null)) continue;                   // NeedsReload()
    if (!(bool)mCanReloadNow.Invoke(comp, null)) continue;                  // CanReloadNow()

    // 2) 弹药 def（虚方法，CE 分支自动生效）
    ThingDef ammoDef = (ThingDef)mGetAmmoDef.Invoke(comp, null);
    if (ammoDef == null) continue;

    // 3) 需要多少件（与 AutoReload 相同算法）
    float multiplier = (float)mGetFuelMult.Invoke(comp, null);
    if (multiplier <= 0f) continue;
    float missingFuel = (float)mGetMissingFuel.Invoke(comp, null);
    int want = Mathf.CeilToInt(missingFuel / multiplier);

    // 4) 浪费检查（与 AutoReload 相同）
    float waste = (want * multiplier - missingFuel) / (want * multiplier);
    float maxWaste = (float)fMaxWaste.GetValue(settings);
    if (multiplier > 1.01f && waste > maxWaste) continue;

    // 5) 预留量（与 AutoReload 相同，读 AutoReloadSettings.GetMinAmmoCount）
    int minKeep = (int)mGetMinAmmo.Invoke(settings, new object[]{ ammoDef.defName });

    // 6) 从魔法存储取料（见 §3.5）
    int got = MagicStorageBridge.Take(ammoDef, want, out int availableTotal);
    if (got <= 0) continue;

    // 7) 补燃料（虚方法，CE 分支自动生效）
    mAddFuel.Invoke(comp, new object[]{ (float)got });
}
```

**关于预留量的语义差异（重要）**：AutoReload 的 `minAmmoCount` 是对 **该弹药总库存** 的保留（地面 + 我们新加的魔法存储）。
原逻辑只统计地面堆放区，所以 `num5 = 地面总量 - minAmmoCount`。
补丁追加时若也用 “魔法存储总量 - minAmmoCount”，两次各扣一次预留，等于 **双重预留**。
**建议**：补丁侧改成 “地面已预留 + 魔法存储可用量 合计后只保留一份 minAmmoCount”，即把魔法存储视为同一个池子。最简做法是 **先让原逻辑跑完**（它已经扣掉了地面的预留量），补丁侧再用 **同一个池子** 的口径判断：

```csharp
// 补丁侧：魔法存储可用量 already 扣掉 minAmmoCount 后再取
int magicAvailable = MagicStorageBridge.Count(ammoDef);   // 魔法存储里的总件数
// 地面那边原逻辑已经用掉 (地面总量 - minAmmoCount)
// 补丁只需要在 “魔法存储 + 地面剩余” 这个大池子里再留 minAmmoCount
```

由于补丁拿不到 “地面剩余量” 的精确值（那是原逻辑的局部变量），**最稳妥的简化是：把 minAmmoCount 当作 “魔法存储侧的保留线” 单独再留一份**，即补丁取用量上限 = `min( want, 魔法存储总量 - minAmmoCount )`。
这与 AutoReload 自身对单一来源的语义一致（它对地面堆放区也是留一份），只是跨了两个来源。**【未验证：这是策略选择，不是代码事实；建议在实现时同时提供 “共享预留池” 与 “各自预留” 两种模式，由模组设置切换，默认共享池】**。

### 5.4 从魔法存储扣减的正确调用（含数量不足处理）

```csharp
// MagicStorageBridge 内部（编译期直引 MagicStorage.dll）
public static int Take(ThingDef def, int want, out int availableTotal)
{
    int moved = 0;
    availableTotal = 0;
    if (want <= 0) return 0;

    Map map = Find.CurrentMap;   // 由调用方传入更稳
    foreach (Thing t in map.listerThings.AllThings)          // public：包含建筑
    {
        if (!(t is MagicStorage.Building_StorageUnit unit)) continue;
        MagicStorage.StorageNetwork net = unit.Network;
        if (net == null || !net.CanWork) continue;           // 网络没建好/没 core 就跳过

        availableTotal += (int)unit.Inventory.GetTotalCount(def);

        List<Thing> stacks = new List<Thing>();
        net.GetStacks(def, stacks);                           // public，要求 current

        foreach (Thing stack in stacks)
        {
            if (moved >= want) break;
            int need = Math.Min(want - moved, stack.stackCount);

            // 中转容器：不能是 Building_StorageUnit（TryTransferTo 会拒绝）
            ThingOwner dest = new ThingOwner();
            MagicStorage.StorageTransferResult r = net.TryTransferTo(stack, need, dest, merge: false);
            if (r.Transferred <= 0) continue;                 // Reserved / InvalidSource / 容量不足 -> 换下一个堆

            // r.Transferred 件已经在 dest 里；按 AutoReload 的语义把它们销毁（弹药被“消耗”）
            foreach (Thing got in dest) got.Destroy(DestroyMode.Vanishing);
            moved += r.Transferred;
        }
    }
    return moved;
}
```

**要点**：

1. **必须用 `r.Transferred`（实际搬运量），不能用请求量**——`TryTransferTo` 可能因为预留、容量、并发而少搬。
2. **`r.Failure` 要分类处理**：`Reserved` → 跳过这个堆试下一个；`InsufficientCapacity` → 中转容器满了/被预留；`InvalidSource` → 这个堆不属于网络（拓扑刚变），刷新后重试；`NetworkUnavailable` → 网络在重建，本轮放弃。
3. **销毁方式要对齐 AutoReload**：AutoReload 用 `Destroy(DestroyMode.Vanishing)`（不产生掉落物）。
4. **中转容器**：用 `new ThingOwner()`（无 owner）最干净；`MapComponent_StorageNetworks.GetDirectlyHeldThings()` 也是 public，但那是地图的 “散落物” 容器，用完必须清空，否则会留垃圾。
5. **`StorageTransfer.Move` 的 finally 兜底**：搬运失败时物品会被退回源容器或 `PreserveLooseThing` 掉在地图上，不会凭空消失，但可能留可见物——补丁应尽量避免触发。
6. **不要直接调 `StorageTransfer.Move` / `TryWithdrawReserved`**：它们是 internal，只能反射，而 `TryTransferTo` 已经是 public 的等价封装且内部已处理预留避让。

### 5.5 网络 “不可用” 的处理

`StorageNetwork.CanWork` 要求 `Status == Ready`，即 **拓扑已重建（`current == true`）且恰好一个 StorageCore**。**【已验证：`StorageNetwork.Status` / `FinishRebuild` / `Invalidate` 源码】**

拓扑重建由 `MapComponent_StorageNetworks.MapComponentTick()` → `Topology.TickMap(...)` 驱动，**`EnsureCurrent()` 是 internal，补丁无法主动触发**。
因此补丁必须接受 “网络尚未就绪 → 本轮取不到料”，并在下一轮（300 tick 后）重试。**不要抛异常、不要刷屏日志。**

另外 `StorageInventory.GetTotalCount` 是 **按单元** 的，不依赖 `current`，所以 **计数永远可用**，只是 **取料** 需要网络就绪。**【已验证】**

---

## 6. 风险清单

| # | 风险 | 等级 | 依据 | 规避 |
|---|---|---|---|---|
| R1 | **Harmony 版本**：AutoReload 自带 Harmony 补丁在 3.0 下失效 | — | **不成立**。两个 AutoReload DLL 里 `Harmony` 计数为 0 | — |
| R2 | **net472 / net10.0 混编**：编译期引用 AutoReload.dll 导致 CS0012/MSB3277 | **高** | AutoReload.dll TFM=net472，引用 `UnityEngine.CoreModule` 等本机不存在的程序集 | **全部改反射**（§4.2） |
| R3 | **MagicStorage 缺失时补丁加载失败** | 中 | 编译期引用 MagicStorage.dll | 隔离桥接类 + `ModsConfig.IsActive` 守卫（§4.4） |
| R4 | **1.6 / 1.7 差异**：MagicStorage 两个版本 API 不同 | **高** | 1.6 是 net472、1.7 是 net10.0；本补丁只保证 1.7 | 补丁只声明支持 1.7；About.xml `supportedVersions` 写 `1.7` |
| R5 | **AutoReload 的 `1.7` 文件夹在 1.7 下不被挂载** | 低 | `LoadFolders.xml` 只定义 `v1.6`，回退规则选中 1.6（§2.1） | 无影响（两 DLL 字节相同）；但若上游以后只更新 `1.7/` 目录，补丁会看到旧代码 → 补丁应按 **类型名/成员名** 定位而非版本号 |
| R6 | **CE 分支**：`CompAutoReload_CE` 覆写了所有取料相关虚方法 | 中 | 见 §2.6 | 补丁只用虚方法（`GetAmmoDef` / `GetMissingFuel` / `GetFuelMultiplier` / `AddFuel`），天然兼容；**本机未装 CE，无法实测** |
| R7 | **CE 未安装**：`AutoReload_CE.dll` 不加载，`CompAutoReload` 用原版语义 | 低 | `LoadFolders.xml` 的 `IfModActive="CETeam.CombatExtended"` | 补丁不区分 CE/非 CE |
| R8 | **预留量双重扣减** | 中 | §5.3 | 提供 “共享预留池 / 各自预留” 开关 |
| R9 | **网络未就绪导致静默不补弹** | 中 | `EnsureCurrent` 是 internal，补丁无法主动重建 | 每 300 tick 自动重试；日志限频 |
| R10 | **`TryTransferTo` 被预留/容量拒绝** | 中 | `incoming.IsStackReserved` / `outgoing.Available` | 换下一个堆；按 `Transferred` 记账 |
| R11 | **搬运失败留下可见物** | 低 | `StorageTransfer.Move` finally → `PreserveLooseThing` | 尽量不失败；必要时清理 `GetDirectlyHeldThings()` |
| R12 | **AutoReload 更新改成员名** | 中 | 上游是独立模组 | 反射定位 + 找不到就跳过并打一次性警告，不崩游戏 |
| R13 | **Waylith 特有**：UnityEngine 被 UnityStubs 顶替 | 中 | `RimWorld.runtimeconfig.json` | 补丁 **不要** 引用任何 UnityEngine 程序集；只用 Verse/RimWorld 类型 |
| R14 | **postfix 与原逻辑重复补弹** | 低 | 原逻辑与补丁都算 `want` | 补丁以 “原逻辑跑完后仍 `NeedsReload()`” 为准入条件 |

---

## 7. 对 qa 预验证结论的逐条复核

> **复核状态说明**：下表每一行我都 **亲自复核过**（读反编译源码或 IL），没有 “未复核、采信 qa 报告” 的条目。凡 qa 未覆盖而我额外查证的，标为「补充」。

| qa 的说法 | 复核结论 | 证据 |
|---|---|---|
| AutoReload 侧有 `CompAutoReload.TryReload(bool)`、`GetAmmoDef()`、`AddFuel(float)`、`NeedsReload()`、`CanReloadNow()`、`GetMissingFuel()`、`GetFuelMultiplier()` | **成立** | 逐个读过反编译源码 |
| `AutoReload.AutoReloadManager.ProcessAutoReload()` 为 private | **成立** | 元数据 accessibility=Private |
| `AutoReload.AutoReloadPatcher.ApplyPatches()` 存在 | **成立**，但它 **不是 Harmony patcher**，只是注入 comp 的静态类 | 反编译源码 + `Harmony` 字符串计数 0 |
| 取料走 `map.listerThings.ThingsOfDef(ammoDef)` + `RimWorld.StoreUtility.IsInAnyStorage(t)` | **成立** | IL：offset 449 `callvirt ListerThings.ThingsOfDef`、offset 491 `call RimWorld.StoreUtility.IsInAnyStorage` |
| `StoreUtility` 在 `RimWorld` 命名空间 | **成立** | `RimWorld.StoreUtility.IsInAnyStorage(this Thing t)` |
| `Building_StorageUnit.Inventory` → `public sealed class StorageInventory`，含 public `GetStacks`/`GetTotalCount`/`UsedSlots`/`TotalCount` | **成立** | 反编译源码 |
| `StorageNetwork` 有 public `GetStacks`/`GetTotalCount`/`UnitCount`/`Core`/`Status` | **成立**（`UnitCount` 确为 public 属性，qa 正确） | 元数据 + 源码 |
| `StorageThingOwner : ThingOwner<Thing>`，`TryAdd` public，`Remove` 走 Verse ThingOwner | **成立** | `public sealed class StorageThingOwner : ThingOwner<Thing>` |
| 魔法存储物品挂在 StorageThingOwner，不在 `map.listerThings` 里，所以只 patch `IsInAnyStorage` 无效，必须换取料来源 | **成立**，并给出三条独立证据链 | §3.4 |
| （qa 未覆盖）`MapComponent_StorageNetworks.StorageUnits` 是 internal | **补充并修正** | `internal IReadOnlyList<Building_StorageUnit> StorageUnits => units;` |
| （qa 未覆盖）正规取料路径 `TryWithdrawReserved`/`ReserveOutgoing` 是 internal | **补充** | 元数据 accessibility=Internal |
| （qa 未覆盖）`StorageNetwork.TryTransferTo` 是 public，可作取料入口 | **补充** | 源码 + 元数据 |

---

## 8. 仍需后续验证的事项（诚实清单）

1. **【未验证】** SlavRim.ModSdk 0.5.1 在 net10.0 下默认带了哪些引用（是否隐式引用 UnityEngine）。需要实际跑一次模板构建看 `obj/project.assets.json` 或编译器参数；若带 UnityEngine 引用，必须在 `LocalPaths.props` 里改成 `UnityStubs.dll` 或剔除。
2. **【未验证】** Waylith 的 `UnityStubs.dll` 是否提供了 `Texture2D` / `ContentFinder<Texture2D>` 等签名，足以让 **AutoReload.dll 里的 UnityEngine 引用** 在运行时解析成功。AutoReload 现在能跑说明至少是够的，但补丁如果也碰 Unity 类型需另行确认。
3. **【未验证】** `MagicStorage` 的 `map.listerThings.AllThings` 是否包含 `Building_StorageUnit`。`AllThings => listsByGroup[2]`（`ThingRequestGroup.Everything`），`EverListable` 对建筑返回 true —— **推断包含**，但未在游戏内实测。补丁若要更稳，可改用 `MapComponent_StorageNetworks.StorageUnits`（internal，反射）或 `CompStorageNode` 遍历。
4. **【未验证】** CE（Combat Extended）分支的实际行为——本机未安装 CE，§2.6 的结论全部来自静态反编译。
5. **【未验证】** 补丁上线后真实的库存/预留语义（尤其 §5.3 的预留池选择）需要在游戏内验证。
6. **【未验证】** `ModFolders` 回退规则在 **1.7.5041 rev1065** 这版 Waylith 上是否与 1.6 源码一致——rimsage 提供的 RimWorld 源码版本未标注；结论基于 `ModContentPack.InitLoadFolders()` 源码逻辑，**已验证源码**，但未在 1.7 二进制里逐行复核。

---

## 9. 对 developer 已对齐的实现口径的复核（2026-12-30 追加）

developer 与 qa 已对齐的口径共五条：

1. AutoReload 侧用字符串解析目标类型（两处都 patch）
2. MagicStorage 侧编译期引用 1.7 版 net10.0 程序集
3. 按 Network 去重
4. 弹药 def 走虚方法 `GetAmmoDef()`
5. 消费用 SplitOff/Destroy 记账，不用 internal 的 `TryWithdrawReserved`

### 9.0 逐条结论

| # | 口径 | 复核结论 |
|---|---|---|
| 1 | 字符串解析目标类型、两处都 patch | **未发现推翻理由**，与本文 §5 建议一致（postfix `ProcessAutoReload` + postfix `TryReload`） |
| 2 | 编译期引用 MagicStorage 1.7 | **未发现推翻理由**，但必须加一条护栏（§9.2） |
| 3 | 按 Network 去重 | **未发现推翻理由**，实现上正确且更高效；但有一个跨地图语义待确认（§9.3） |
| 4 | 弹药 def 走虚方法 `GetAmmoDef()` | **未发现推翻理由**，CE 分支自动继承（§2.6） |
| 5 | 消费用 SplitOff/Destroy 记账 | **口径成立，但有一个会被推翻的边界条件**（§9.1）——这是本次唯一需要澄清的点 |

### 9.1 口径 5 的边界条件（唯一需要修正/澄清的点）

**结论先行**：口径 5 本身 **不推翻**。但 “SplitOff/Destroy” 这个动作 **必须发生在物品已经离开 `StorageThingOwner` 之后**；若在 owner 内部原地 SplitOff，MagicStorage 的库存计数会漂移。

**证据链（全部已验证）**：

**(a) `Verse.ThingOwner.Take(Thing thing, int count)`**（游戏程序集 `Assembly-CSharp` 反编译源码）：

```csharp
public Thing Take(Thing thing, int count)
{
    if (!Contains(thing)) { Log.Error("Tried to take " + thing.ToStringSafe() + " but it's not here."); return null; }
    if (count > thing.stackCount) { Log.Error(...); count = thing.stackCount; }
    if (count == thing.stackCount)
    {
        Remove(thing);          // -> NotifyRemoved -> RefreshStack  (计数正确)
        return thing;
    }
    Thing thing2 = thing.SplitOff(count);
    thing2.holdingOwner = null;
    return thing2;              // <== 部分取走：不触发 NotifyRemoved，counts 不会立刻修正
}
```

**(b) `MagicStorage.StorageThingOwner.NotifyRemoved`**（反编译源码）：

```csharp
protected override void NotifyRemoved(Thing item)
{
    try { base.NotifyRemoved(item); }
    finally { unit.Inventory.RefreshStack(item); }   // counts[def] 索引靠这一行维护
}
```

**(c) `MagicStorage.StorageInventory.RefreshStack`** 的差值修正逻辑：

```csharp
int num = item.stackCount - value.Count;   // 与索引里记录的旧数量求差
value.Count = item.stackCount;
RefreshPartial(item, value);
if (num != 0) ChangeCount(item, value.Def, num);   // 修正 counts[def]
```

**(d) `MagicStorage.StorageTransfer.Move` 的 finally**（反编译源码）：

```csharp
finally
{
    ... 搬运失败时退回源容器或 PreserveLooseThing ...
    (source.Owner as Building_StorageUnit)?.Inventory.RefreshStack(item);      // <== 显式补救
    (destination.Owner as Building_StorageUnit)?.Inventory.RefreshStack(mergeTarget ?? val);
}
```

**推导**：

- **整堆取走**（count == stackCount）：`Take` → `Remove` → `NotifyRemoved` → `RefreshStack` → 计数正确。
- **部分取走**（count < stackCount）：`Take` 走 `SplitOff` 分支 → **不触发 `NotifyRemoved`** → `counts[def]` **不会立刻修正，会虚高 n 件**；`byDef` / `partialStacks` 索引也可能与实际堆不同步（直到该单元发生别的增删触发 `RefreshStack` 才自愈）。
- **但** public 的 `StorageNetwork.TryTransferTo` 内部走的是 `StorageTransfer.Move`，其 finally **显式调用 `RefreshStack(item)`**，所以 **只要走 `TryTransferTo`，索引一定被修正**。

**给 developer 的具体要求**：

1. 取料动作 = 先 `net.TryTransferTo(stack, count, dest, merge:false)` 把物品 **搬出** `StorageThingOwner`，再对 `dest` 里取到手的成品 `Destroy(DestroyMode.Vanishing)` 记账。
2. **不要**在 `StorageThingOwner` 内部对原堆原地 `SplitOff(n).Destroy()`。
3. 若确实要在 owner 内部取（性能考虑），必须补一步 `unit.Inventory.RefreshStack(stack)`（`internal`，需反射）—— **不推荐**。
4. 顺带说明：AutoReload 原逻辑对地面堆放区用的就是 `SplitOff(n).Destroy(DestroyMode.Vanishing)`（§2.3/§2.4），补丁若照抄到 owner 内部就会踩上面这个坑。

### 9.2 口径 2 的护栏（编译期引用 MagicStorage）

- 编译期引用本身 **没问题**：1.7 版 `MagicStorage.dll` 是 `.NETCoreApp,Version=v10.0`，与 net10.0 补丁同代，不会出 CS0012/CS1701。
- **必须二选一**：
  - (i) 在 `About.xml` 的 `modDependencies` 里硬依赖 `mjcg.magicstorage`（模组管理器会阻止缺依赖时启用），则可直接引用；
  - (ii) 想让补丁在缺 MagicStorage 时仍能加载，则把所有 MagicStorage 类型的使用隔离进单独类（如 `MagicStorageBridge`），并只在 `ModsConfig.IsActive("mjcg.magicstorage")` 为真时触碰它 —— .NET 的类型加载是按需（lazy）的，不触碰就不会解析该程序集。
- **不要**把 MagicStorage 类型出现在 `Mod` 主类的字段/方法签名上。

### 9.3 口径 3 的待确认语义：StorageNetwork 可能跨地图

**已验证事实**：

- `StorageNetwork` 有 `internal IEnumerable<Map> Maps` 与 `internal bool ContainsMap(Map map)`，后者实现为 `current && maps.Contains(map)` → **一个网络可以同时覆盖多个地图**。
- `StorageNetwork.GetStacks(def, result)` 遍历 `byDef[def]` 中 **该网络的所有单元**，**不区分地图**。
- 每个单元只属于一个网络（`Building_StorageUnit.Network => GetComp<CompStorageNode>()?.Network`），所以 **按 Network 去重不会漏单元**，且比按 unit 去重更高效 → **口径 3 成立**。

**待确认（产品语义）**：炮塔在 A 地图，是否允许消耗 B 地图的魔法存储？

- 技术上可行：`TryTransferTo` 内部用 `unit.Map` / `unit.Position` 作为 recovery 位置，跨地图搬运被支持。
- 副作用：搬运失败时 `StorageTransfer.Move` 的 finally 会把物品 `PreserveLooseThing(val, recoveryCell)` 掉在 **该单元所在地图**，可能落在玩家看不见的地图上。
- **保守默认建议**：默认 **只取当前地图的单元**（对 `net.GetStacks` 返回的堆再按 `((Building_StorageUnit)stack.holdingOwner.Owner).Map == map` 过滤一次），跨地图取料做成可选开关。

### 9.4 口径 1 的三点补充

1. `ProcessAutoReload` 的 postfix 里要枚举炮塔，必须反射 `AutoReload.AutoReloadManager` 的 **private 字段 `registeredComps`**（`List<CompAutoReload>`）。字符串解析目标类型时别漏了这个字段名。
2. `CompAutoReload.TryReload(bool ignoreSettings)` 的 `ignoreSettings == true` 分支在原逻辑里 **既不扣 `minAmmoCount` 也不做浪费检查**（§2.4 第 5/6 步）。补丁的 postfix 应读取这个实参并保持一致，否则手动路径与自动路径的预留语义会不一致。
3. 补丁侧从魔法存储取料时的 **预留量 `minAmmoCount` 口径**（§5.3）developer 的口径未覆盖，**待确认**（共享预留池 vs 各来源各留一份）。

### 9.5 汇总：待确认清单（交给 developer 按保守方案实现）

| # | 待确认项 | 保守默认 |
|---|---|---|
| C1 | SplitOff/Destroy 的执行位置 | 走 `TryTransferTo` 搬出后再 Destroy；**禁止**在 owner 内部原地 SplitOff |
| C2 | MagicStorage 缺失时的行为 | 硬依赖（About.xml 声明）或 lazy 隔离桥接类，二选一 |
| C3 | 是否允许跨地图取料 | 默认只取当前地图单元 |
| C4 | `minAmmoCount` 预留口径 | 各来源各留一份（与 AutoReload 对单一来源的语义一致），做成设置项 |
| C5 | `ignoreSettings == true` 时是否扣预留 | 不扣，与原逻辑一致 |
| C6 | 网络未就绪（`CanWork == false`） | 本轮放弃，300 tick 后自动重试，不报错不刷屏 |
| C7 | 补丁是否只声明支持 1.7 | 是（MagicStorage 1.6 是 net472，net10.0 补丁无法在 1.6 加载） |

---

## 附录 A：AutoReload 侧完整公开成员索引（便于反射实现时对照）

```
AutoReload.AutoReloadManager
  .ctor(Map)
  Register(CompAutoReload)              public
  Deregister(CompAutoReload)            public
  MapComponentTick()                    public override
  ProcessAutoReload()                   private  <- 主 patch 目标
  registeredComps                       private field (List<CompAutoReload>)
  cachedRequests                        private field
  cachedInventory                       private field
  initialReportDone                     private field

AutoReload.CompAutoReload
  .ctor()
  autoReload                            public field
  Props                                 public property
  CurrentFuel                           public virtual property
  refuelableComp                        protected field
  PostSpawnSetup/PostDeSpawn/PostExposeData/CompGetGizmosExtra   public override
  HasRefuelableLogic()                  public virtual
  NeedsReload()                         public virtual
  CanReloadNow()                        public virtual
  GetAmmoDef()                          public virtual
  GetMissingFuel()                      public virtual
  GetFuelMultiplier()                   public virtual
  AddFuel(float)                        public virtual
  TryReload(bool ignoreSettings=false)  public  <- 副 patch 目标

AutoReload.AutoReloadSettings
  maxWastePercentage / refillThreshold / showLogs / minAmmoCounts   public field
  ExposeData()                          public override
  GetMinAmmoCount(string)               public
  Reset()                               public

AutoReload.AutoReloadMod
  Settings                              public static field
  ExternalAmmoToTurretNames             public static field
  OnRefreshAmmoCache                    public static field (Action)
  CEStatusText                          public static field
  SettingsCategory() / DoSettingsWindowContents(Rect)                public override

AutoReload.LogUtil                      public static: Message/Warning/Error(string)
AutoReload.CompProperties_AutoReload   public : CompProperties
AutoReload.CE.CompAutoReload_CE        public : CompAutoReload
AutoReload.CE.AutoReloadPatcher_CE      public static class
```

## 补丁实际取料公式（repair round 2 追加，与 README『扣库存』一致）

本仓库补丁（rimmod/MagicStorageAutoReload/src/Patches.cs，TopUp）在 §5.3/§5.4 分析基础上按 §9.1/§9.5 的保守结论实现，最终取料公式为：

```
available = Σ (map 上每个 Building_StorageUnit.Inventory.GetTotalCount(def))   // 仅统计当前地图的单元
reserve   = 0                                                                  // 当 ignoreSettings==true 或设置 ReservePerSource==false
          或 AutoReloadSettings.GetMinAmmoCount(def.defName)                   // 否则（每来源各留一份，§9.5 C4）
usable    = available - reserve                                                // usable < 0 时按 0 处理（take<=0 守卫）
take      = min(want, usable)                                                  // want = CeilToInt(missingFuel / fuelMultiplier)，浪费检查沿用 AutoReload
```

边界行为：默认设置且 `available >= want + reserve` 时取满 `want`；`available == reserve` 时一件不取；`available < want + reserve` 时只取 `available - reserve`；`usable` 为负（存储量连预留都不够）时本轮不取。实际搬运量以 `TryTransferTo` 返回的 `Transferred` 为准（§3.5），不凭空生成物品。

## 附录 B：MagicStorage 侧取料相关公开成员索引

```
MagicStorage.Building_StorageUnit            public sealed class : Building
  Inventory                                  public StorageInventory
  Network                                    public StorageNetwork
  SlotCapacity                               public int
  GetDirectlyHeldThings()                    public ThingOwner

MagicStorage.StorageInventory                 public sealed class : IExposable
  GetTotalCount(ThingDef)                    public long
  GetStacks(ThingDef, List<Thing>)            public void
  UsedSlots / TotalCount / SlotCapacity      public

MagicStorage.StorageNetwork                   public sealed class
  GetTotalCount(ThingDef)                    public long     (需要 current)
  GetStacks(ThingDef, List<Thing>)            public void     (需要 current)
  TryTransferTo(Thing,int,ThingOwner,bool)   public StorageTransferResult
  TryStore(ThingOwner,Thing,int)             public StorageTransferResult
  CanWork / Status / Core / UnitCount         public
  ReserveOutgoing / TryWithdrawReserved /
  GetWithdrawalCandidates / GetAllStacks     internal  <- 不可直调

MagicStorage.CompStorageNode                  public sealed class : ThingComp
  Network                                    public StorageNetwork { get; internal set; }

MagicStorage.MapComponent_StorageNetworks     public class : MapComponent
  StorageUnits / Networks / StorageCores     internal  <- 不可直调
  EnsureCurrent()                            internal  <- 不可直调
  GetDirectlyHeldThings()                    public

MagicStorage.StorageThingOwner                public sealed class : ThingOwner<Thing>
  GetCountCanAccept(Thing,bool)              public override
  TryAdd(Thing,bool)                         public override

MagicStorage.StorageTransferResult            public struct
MagicStorage.StorageNetworkStatus             public enum
MagicStorage.StorageFailure                   public enum
MagicStorage.StorageTradeApi                  public static class (交易窗口 API，不用于本补丁)
```
