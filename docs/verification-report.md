# MagicStorageAutoReload 补丁模组 —— 独立验证报告（t3）

- 验证者：qa（独立于实现者）
- 验证时间：2026-12-31
- 验证对象：`D:\AAAAAAAi\deepseekh\rimmod\MagicStorageAutoReload`（磁盘现状，未修改任何源码）
- 结论：**通过**（编译、目标存在性、API 真实性、依赖声明、零改动五项全部通过；运行时行为类项目标注「未验证」）

## 0. 验证方法与工具

| 手段 | 用途 | 说明 |
|---|---|---|
| decompiler MCP（别名 qa-ar / qa-ms / qa-game / qa-h） | 读取真实程序集元数据与源码 | 直接加载 `AutoReload.dll`、`MagicStorage.dll`、`Assembly-CSharp.dll`、`0Harmony.dll` 本体 |
| ilspycmd 11.3.0.10298（ICSharpCode.Decompiler） | 第二独立来源交叉验证 | 对同一批真实 DLL 反编译取签名，与上表互为独立证据 |
| System.Reflection.Metadata 小工具（临时，用后已删） | 读取产物 DLL 的真实元数据 | 输出 AssemblyRefs / TypeRefs / TFM |
| Node `crypto` SHA256 | 基线哈希比对 | 逐文件重算 |

所有临时脚本（`docs/_qa_tmp_check*.ps1`、临时 C# 工程）已在写报告前删除，见 §7。

## 1. 干净重编译 —— 通过

**执行方式**：先删除 `build\`、`bin\`、`src\bin\`、`src\obj\`、`obj\`（含 NuGet 还原资产），再跑固定入口 `build.ps1`。

### 1.1 第一次（仅删产物，保留 obj）

```
[MSAR build] Building MagicStorageAutoReload (Release)...
  正在确定要还原的项目...
  所有项目均是最新的，无法还原。
  MagicStorageAutoReload | game 1.7 | net10.0 | Release | refs: local game assemblies
  MagicStorageAutoReload -> D:\AAAAAAAi\deepseekh\rimmod\MagicStorageAutoReload\bin\1.7\Release\MagicStorageAutoReload.dll
  Packaged MagicStorageAutoReload 1.7 -> D:\AAAAAAAi\deepseekh\rimmod\MagicStorageAutoReload\build/MagicStorageAutoReload/1.7/

已成功生成。
    0 个警告
    0 个错误

已用时间 00:00:03.11
[MSAR build] OK: packageId=local.magicstorageautoreload, xmlFiles=3, output=...\build\MagicStorageAutoReload\1.7\Assemblies
EXITCODE=0
```

### 1.2 第二次（连 obj 与还原资产一并删除，完整从零）

```
[MSAR build] Building MagicStorageAutoReload (Release)...
  正在确定要还原的项目...
  已还原 D:\AAAAAAAi\deepseekh\rimmod\MagicStorageAutoReload\src\MagicStorageAutoReload.csproj (用时 170 毫秒)。
  MagicStorageAutoReload | game 1.7 | net10.0 | Release | refs: local game assemblies
  MagicStorageAutoReload -> ...\bin\1.7\Release\MagicStorageAutoReload.dll
  Packaged MagicStorageAutoReload 1.7 -> ...\build/MagicStorageAutoReload/1.7/

已成功生成。
    0 个警告
    0 个错误

已用时间 00:00:02.81
[MSAR build] OK: packageId=local.magicstorageautoreload, xmlFiles=3, output=...\build\MagicStorageAutoReload\1.7\Assemblies
EXITCODE=0
```

- **警告清单：0 条；错误清单：0 条**；两次 `build.ps1` 退出码均为 **0**。
- 产物：`build\MagicStorageAutoReload\1.7\Assemblies\MagicStorageAutoReload.dll`（+ .pdb、.xml），以及 `About\About.xml`、`LoadFolders.xml`、`1.7\build-info.json`。
- 备注：首次直接 `& build.ps1` 被本机 PowerShell 执行策略拦截（`AuthorizationManager 检查失败`），改用 `powershell.exe -NoProfile -ExecutionPolicy Bypass -File build.ps1` 正常执行；这是本机环境策略，与补丁本身无关。

## 2. Harmony 补丁目标解析 —— 通过

补丁用字符串解析 + `AccessTools.TypeByName` / `AccessTools.Method` 定位目标（AutoReload.dll 为 net472，无法编译期引用）。逐条在**真实程序集**上核对：

| # | 目标类型全名 | 目标方法 | 真实程序集 | 真实签名（ilspycmd / decompiler 一致） | 判定 |
|---|---|---|---|---|---|
| 1 | `AutoReload.AutoReloadManager` | `ProcessAutoReload` | `3663690804\1.7\Assemblies\AutoReload.dll` | `private void ProcessAutoReload()`（由 `MapComponentTick` 每 300 tick 调用） | 存在 |
| 2 | `AutoReload.CompAutoReload` | `TryReload` | 同上 | `public void TryReload(bool ignoreSettings = false)` | 存在 |

补充证据：

- 产物 DLL 反编译（ilspycmd）确认补丁实际下的是字符串目标，且 postfix 绑定参数名与原方法一致：
  - `AccessTools.TypeByName("AutoReload.AutoReloadManager")` → `AccessTools.Method(type, "ProcessAutoReload")` → `harmony.Patch(methodInfo, null, new HarmonyMethod(typeof(Patches), "ProcessAutoReloadPostfix"), null, null)`
  - `AccessTools.TypeByName("AutoReload.CompAutoReload")` → `AccessTools.Method(type2, "TryReload")` → `harmony.Patch(methodInfo2, null, new HarmonyMethod(typeof(Patches), "TryReloadPostfix"), null, null)`
- postfix 形参：`public static void ProcessAutoReloadPostfix(MapComponent __instance)`（`AutoReloadManager : MapComponent`，`__instance` 可赋值 ✓）；`public static void TryReloadPostfix(ThingComp __instance, bool ignoreSettings)`——原方法参数名正是 `ignoreSettings`，Harmony 按名绑定 ✓。
- 类型解析路径可行：`AccessTools.TypeByName` 实现为「先 `Type.GetType` → 再遍历所有已加载程序集按 `FullName` 匹配 → 最后按简单名兜底」，"AutoReload.AutoReloadManager" / "AutoReload.CompAutoReload" 为全名限定，无歧义 ✓（补丁也只用了全名）。
- 解析失败时 `Log.WarningOnce(..., 8101)` 后静默跳过，不会刷屏、不会抛异常 ✓。

## 3. 反射成员（AutoReloadBridge）逐个解析 —— 通过

对照 captain 指定的清单，在 `AutoReload.dll`（1.7）真实程序集上独立复核（ilspycmd 与 decompiler 双向一致）：

| 补丁中的绑定写法 | 真实成员 | 真实签名 | 判定 |
|---|---|---|---|
| `AccessTools.Field(tManager, "registeredComps")` | `AutoReload.AutoReloadManager.registeredComps` | `private List<CompAutoReload> registeredComps = new List<CompAutoReload>()` | 存在（private 字段，AccessTools.Field 可取） |
| `AccessTools.Field(tComp, "autoReload")` | `AutoReload.CompAutoReload.autoReload` | `public bool autoReload = true;` | 存在 |
| `AccessTools.Field(tMod, "Settings")` | `AutoReload.AutoReloadMod.Settings` | `public static AutoReloadSettings Settings;` | 存在（**是静态字段，不是属性**，`AccessTools.Field` 可用） |
| `AccessTools.Field(tSettings, "maxWastePercentage")` | `AutoReload.AutoReloadSettings.maxWastePercentage` | `public float maxWastePercentage = 0.2f;` | 存在（字段，非属性） |
| `AccessTools.Method(tSettings, "GetMinAmmoCount")` | `AutoReload.AutoReloadSettings.GetMinAmmoCount` | `public int GetMinAmmoCount(string defName)` | 存在（单参数 string，调用处传 `ammoDef.defName` 一致 ✓） |
| `AccessTools.Method(tComp, "NeedsReload")` | `AutoReload.CompAutoReload.NeedsReload` | `public virtual bool NeedsReload()` | 存在 |
| `AccessTools.Method(tComp, "CanReloadNow")` | `AutoReload.CompAutoReload.CanReloadNow` | `public virtual bool CanReloadNow()` | 存在 |
| `AccessTools.Method(tComp, "GetAmmoDef")` | `AutoReload.CompAutoReload.GetAmmoDef` | `public virtual ThingDef GetAmmoDef()` | 存在 |
| `AccessTools.Method(tComp, "GetMissingFuel")` | `AutoReload.CompAutoReload.GetMissingFuel` | `public virtual float GetMissingFuel()` | 存在 |
| `AccessTools.Method(tComp, "GetFuelMultiplier")` | `AutoReload.CompAutoReload.GetFuelMultiplier` | `public virtual float GetFuelMultiplier()` | 存在 |
| `AccessTools.Method(tComp, "AddFuel")` | `AutoReload.CompAutoReload.AddFuel` | `public virtual void AddFuel(float amount)` | 存在（调用处传 `float` 一致 ✓） |
| `AccessTools.TypeByName("AutoReload.AutoReloadSettings")` | `AutoReload.AutoReloadSettings` | `public class AutoReloadSettings : ModSettings` | 存在 |
| `AccessTools.TypeByName("AutoReload.AutoReloadMod")` | `AutoReload.AutoReloadMod` | `public class AutoReloadMod : Mod` | 存在 |

补充：`AutoReloadBridge.Init()` 对 11 个成员逐一判空，任一缺失即 `Log.WarningOnce(..., 8002)` 并整体停用（不会半绑定）；`GetRegisteredComps` 读取的 `registeredComps` 是 `List<CompAutoReload>`，作为 `IEnumerable` 遍历 ✓。

**CE（Combat Extended）路径**：`AutoReload_CE.dll` 的 `CompAutoReload_CE : CompAutoReload` 只覆写了 `CurrentFuel / HasRefuelableLogic / NeedsReload / GetAmmoDef / GetMissingFuel / GetFuelMultiplier / AddFuel`，**`TryReload` 未被覆写且 base 中非 virtual** → 对 `CompAutoReload.TryReload` 的补丁同样覆盖 CE 炮塔；补丁取弹药 def 走虚方法 `GetAmmoDef()`（CE 返回 `CompAmmoUser.SelectedAmmo`）✓。

## 4. MagicStorage 公开成员真实性 —— 通过

补丁编译期直引 `MagicStorage.dll`（1.7，net10.0），编译成功本身已证明成员存在且签名匹配；再用 ilspycmd / decompiler 在真实 DLL 上独立复核：

| 补丁用法 | 真实成员与签名 | 判定 |
|---|---|---|
| `unit.Inventory` | `public StorageInventory Inventory => inventory ?? (inventory = new StorageInventory(this));`（`Building_StorageUnit`） | 存在 |
| `unit.Network` | `public StorageNetwork Network => GetComp<CompStorageNode>()?.Network;` | 存在（可能为 null，补丁已判空） |
| `unit.Inventory.GetTotalCount(def)` | `public long GetTotalCount(ThingDef def)`（`StorageInventory`） | 存在 |
| `net.CanWork` | `public bool CanWork => Status == StorageNetworkStatus.Ready;` | 存在 |
| `net.GetStacks(def, stacks)` | `public void GetStacks(ThingDef def, List<Thing> result)`（`StorageNetwork`） | 存在 |
| `net.TryTransferTo(stack, need, staging, merge: false)` | `public StorageTransferResult TryTransferTo(Thing item, int count, ThingOwner destination, bool merge = true)` | 存在（参数顺序与可选参数一致 ✓） |
| `result.Transferred` | `public readonly int Transferred;`（`StorageTransferResult` 为 struct，字段 `Requested / Transferred / Failure` + `Complete`） | 存在 |
| `stack.holdingOwner?.Owner as Building_StorageUnit` | `ThingOwner.Owner`（public，IThingHolder）+ `Building_StorageUnit` 实现 `IThingHolder` | 存在 |
| `staging.Any` / `staging.Clear()` / `staging.ClearAndDestroyContents(DestroyMode.Vanish)` | `Verse.ThingOwner.Any`、`Clear()`、`ClearAndDestroyContents(DestroyMode mode)` 均 public | 存在 |
| `map.listerThings.AllThings` | `public List<Thing> AllThings => listsByGroup[2];` | 存在 |
| `ModsConfig.IsActive("mjcg.magicstorage")` | `public static bool IsActive(string id)` | 存在 |

**产物 DLL 真实元数据**（System.Reflection.Metadata 直读）：

```
AssemblyRefs:
  System.Private.CoreLib | 10.0.0.0
  Assembly-CSharp      | 1.7.9846.31964
  MagicStorage         | 1.0.0.0
  UnityStubs           | 1.0.0.0
  0Harmony             | 3.0.0.0
```

- TypeRefs 中出现 `MagicStorage.Building_StorageUnit / StorageNetwork / StorageInventory / StorageTransferResult` 与 `HarmonyLib.Harmony / HarmonyMethod / AccessTools` ✓。
- **没有任何 `AutoReload` 程序集引用或类型引用** → 印证 AutoReload 侧确为纯反射实现，无编译期耦合 ✓。
- 产物 DLL 目标框架：原始字节扫描命中 `.NETCoreApp,Version=v10.0`（`System.Private.CoreLib 10.0.0.0` 佐证）→ **TFM = net10.0** ✓。

### 4.1 captain 指定的两点复核

1. **1.7 的 `DestroyMode` 是 `Vanish`（没有 `Vanishing`）** —— 已在 `Assembly-CSharp.dll` 真实枚举中确认：`public enum DestroyMode : byte { Vanish, WillReplace, KillFinalize, ... }`；补丁源码使用的是 `DestroyMode.Vanish` ✓ 正确。
2. **`ThingsOfTypeBuilding<T>` 在本机程序集不存在** —— 在 `Assembly-CSharp.dll` 中按该名字搜索结果为「NOT FOUND」；补丁源码取料走的是 `map.listerThings.AllThings` + `is Building_StorageUnit` 模式匹配，**未使用 `ThingsOfTypeBuilding<T>`** ✓ 不依赖不存在的类型。

## 5. About.xml 依赖与 loadAfter —— 通过

| 声明项 | 补丁 About.xml 写的值 | 真实模组 About.xml 的 packageId | 判定 |
|---|---|---|---|
| Magic Storage | `mjcg.magicstorage` | `3825011982\About\About.xml` → `mjcg.magicstorage` | 一致 |
| Turret Auto Reload | `trigger.TurretAutoReload` | `3663690804\About\About.xml` → `trigger.TurretAutoReload` | 一致 |
| Harmony | `brrainz.harmony` | `2009463077\About\About.xml` → `brrainz.harmony` | 一致 |

- `modDependencies` 含上述三项并各带 `steamWorkshopUrl`（分别指向 3825011982 / 3663690804 / 2009463077）✓；`loadAfter` 同样列出这三项 ✓；`supportedVersions` = `1.7` ✓；`packageId` = `local.magicstorageautoreload`（与 csproj `PackageId` 一致）✓。
- `LoadFolders.xml`：`v1.7 → /`，与工作区 TinyTestMod 约定一致 ✓。
- `build.ps1` 内置断言：packageId、supportedVersions、两个必需依赖与 loadAfter 缺失即 throw —— 本次构建全部通过 ✓。

## 6. 零改动核对 —— 通过

以 `docs\baseline-manifest.txt`（实现开始前记录的 196 条 sha256/长度/mtime）为基准，构建后重算：

```
记录总数 : 196
哈希+长度+mtime 全部一致 : 196 / 196
缺失文件 : 0    哈希不符 : 0    mtime 变化 : 0
```

- 目录级全量枚举：`3825011982` 共 176 个文件、`3663690804` 共 17 个文件，**新增/多余文件 0 个**（与 manifest 记录的 176 / 17 完全吻合）。
- `Assembly-CSharp.dll`、`RimWorld.dll`、`0Harmony.dll` 三个游戏程序集哈希一致（包含在 196 条内）✓。
- `D:\SteamLibrary\steamapps\common\RimWorld\Mods` 内**没有** MagicStorageAutoReload 目录（补丁未部署进游戏），现有条目仍为 `CommunityTranslationPack / RimGas / TinyTestMod / _3534748687_ / _Link_3852487907` ✓。
- 本次验证只读：仅删除了 `build/ bin/ src/bin src/obj obj` 构建产物目录并重新生成，**未修改任何源码或两个原模组目录**。

## 7. 临时检查脚本清理 —— 通过

| 临时物 | 位置 | 状态 |
|---|---|---|
| `_qa_tmp_check.ps1` | `MagicStorageAutoReload\docs\` | 已删除 |
| `_qa_tmp_check2.ps1` | `MagicStorageAutoReload\docs\` | 已删除 |
| `_qa_tmp_check3.ps1` | `MagicStorageAutoReload\docs\` | 已删除 |
| 元数据读取小工具（`qa_refdump` 临时 C# 工程） | `%TEMP%\qa_refdump` | 已删除 |

## 8. 未验证项（明确标注，不以推断充数）

| 项目 | 状态 | 原因 |
|---|---|---|
| 游戏内实跑：炮塔是否真的能从魔法存储取到弹药并装填 | **未验证** | 本次为静态验证，无游戏运行环境与存档 |
| Harmony 补丁在游戏内是否成功挂上（对 net472 程序集的 private 方法 `ProcessAutoReload` 打补丁） | **未验证** | 目标方法已确认存在，但未在运行时验证补丁生效 |
| `AllowCrossMap = true` 的跨地图取料分支 | **未验证** | 仅静态读码 |
| Combat Extended 炮塔实际装填行为 | **未验证** | 静态确认 `TryReload` 会被覆盖，运行时未验 |
| 魔法存储物品移出后的库存计数长期一致性 | **未验证（静态推断支持）** | 静态依据：`StorageThingOwner.NotifyRemoved` → `StorageInventory.RefreshStack`；`TryTransferTo` 内部 `StorageTransfer.Move` 的 finally 亦显式 `RefreshStack`。但运行时未做长时计数比对 |
| `minAmmoCount` 预留（`ReservePerSource`）口径是否与 AutoReload 地面储备口径一致 | **未验证** | 属行为一致性，需实跑对照 |

## 9. 观察项（不构成 t3 判定，交 reviewer）

- **`src/Patches.cs` `TopUp` 中的取料量计算**：现状为 `take = (long)want - reserve;`，随后仅在 `available < take` 时才收缩为 `available`。这意味着预留量会被从「需求」里扣而不是从「可用量」里扣，当 `available` 介于 `want-reserve` 与 `want` 之间时，实际取料量会小于「需求减预留」的期望值。按 captain 指示，本次按磁盘现状验证、**不修改源码、也不据此判定 t3 失败**，作为实现缺陷线索移交 t4 评审。

## 10. 总表

| # | 验收项 | 判定 |
|---|---|---|
| 1 | 清理产物后重新编译成功，附完整编译输出与警告清单 | 通过（两次干净编译，0 警告 0 错误，退出码 0） |
| 2 | 每个 Harmony 补丁目标方法在目标程序集解析成功，逐条列出证据 | 通过（2/2，见 §2） |
| 3 | 补丁引用的 MagicStorage 与 AutoReload 成员全部存在且签名一致，无凭空 API | 通过（见 §3、§4） |
| 4 | About.xml 依赖与 loadAfter 声明正确；两个原模组目录与游戏安装目录零改动 | 通过（见 §5、§6） |
| 5 | 验证报告逐条标注通过/不通过/未验证，临时脚本已清理 | 通过（本报告 §1–§9、§7） |

**t3 判定：通过（verification pass）。**