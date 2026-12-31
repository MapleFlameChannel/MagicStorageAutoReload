# MagicStorageAutoReload（魔法存储自动装填补丁）

作者：MapleFlame_official

Steam 创意工坊：[魔法存储自动装填补丁](https://steamcommunity.com/sharedfiles/filedetails/?id=3867246208) · GitHub Releases：[v1.0.0 可安装包](https://github.com/963853763z-design/MagicStorageAutoReload/releases/tag/v1.0.0)

一个独立的 RimWorld **1.7** 兼容补丁模组：让 **Turret Auto Reload**（炮塔自动装填，工坊 3663690804）的自动装填与手动装填，在地面堆放区不够补时，能从 **[DR] Magic Storage**（魔法存储，工坊 3825011982）的存储网络里取弹药/燃料。

**它实现了什么：**地面库存够时照旧走原版装填；不够的那部分改从魔法存储补，按实际取到的数量装填，不凭空生成物品。原版的补弹阈值、预留量、浪费检查全部保留。

**它怎么做到：**用两个 Harmony postfix 挂在自动装填主循环 `AutoReloadManager.ProcessAutoReload()` 和手动路径 `CompAutoReload.TryReload(bool)` 执行完之后，只给仍缺弹的炮塔补料。AutoReload 是 net472 程序集，补丁通过反射读取它的组件与设置而不编译期引用；魔法存储侧在 `ModsConfig.IsActive` 守卫之后调用 1.7 的公开接口，枚举当前地图的存储单元、按存储网络去重，用 `StorageNetwork.TryTransferTo` 把弹药搬到中转容器再销毁，按返回的 `Transferred` 实际数量调用虚方法 `AddFuel` 补燃料。两个上游模组与游戏程序集**零改动**（见 `docs/baseline-manifest.txt` 的 SHA256 基线与校验方式）。

## 接入点

只打两个 Harmony postfix，不写 transpiler、不用 prefix 替换，不改原逻辑（阈值、预留量、浪费检查、CE 分支全部保留）：

| # | 目标方法 | 可见性 | 补丁类型 | 作用 |
|---|---|---|---|---|
| 1 | `AutoReload.AutoReloadManager.ProcessAutoReload()` | private 实例方法（每 300 tick 主取料循环） | postfix | 原逻辑跑完后，对仍缺弹的炮塔从魔法存储补足 |
| 2 | `AutoReload.CompAutoReload.TryReload(bool ignoreSettings)` | public 非 virtual（炮塔开关触发的手动路径） | postfix | 同上；`ignoreSettings == true` 时不扣预留、不做浪费检查，与原语义一致 |

两个目标类型都用字符串全名（`AccessTools.TypeByName`）解析，**不编译期引用 AutoReload.dll** —— 它是 net472 且引用本机不存在的 `UnityEngine.CoreModule`（Waylith 用 UnityStubs 顶替），net10.0 工程无法安全引用。找不到类型/成员时只打一次警告并整体停用，不抛异常。

补料算法与 AutoReload 原逻辑严格对齐（全部经反射读取其设置）：`GetAmmoDef()`（虚方法，CE 的 `CompAutoReload_CE` 自动生效）、`GetMissingFuel()`、`GetFuelMultiplier()`、浪费检查（`maxWastePercentage`）、预留量（`GetMinAmmoCount(defName)`）、`AddFuel()`（虚方法）。

## 从魔法存储取料的正确姿势

- 单元枚举：`map.listerThings.AllThings` 里筛 `MagicStorage.Building_StorageUnit`（public）。
- 网络：`unit.Network`，`CanWork == false`（拓扑重建中 / 无核心 / 多核心）时本轮放弃，300 tick 后自动重试；不主动触发重建（`EnsureCurrent` 是 internal），不缓存网络对象。
- 去重：按 `StorageNetwork` 引用去重——`net.GetStacks(def, list)` 是按网络聚合的，同一网络的多个单元重复枚举会把同一批物品数两遍。
- 跨地图：默认关闭（设置项）；开启后允许消耗其它地图单元。
- **扣库存**：用 public 的 `StorageNetwork.TryTransferTo(stack, need, staging, merge: false)` 把物品搬进一个临时 `ThingOwner` 中转容器，然后对中转容器里的物品 `Destroy(DestroyMode.Vanish)`。**绝不在 `StorageThingOwner` 内部原地 SplitOff/Destroy**——`ThingOwner.Take` 的部分取走分支不触发 `NotifyRemoved`，会让 MagicStorage 的 `counts[def]` 长期虚高；而 `TryTransferTo` 内部的 `StorageTransfer.Move` 会在 finally 里 `RefreshStack` 修正索引。
- 记账：只按 `result.Transferred`（实际搬运量）补燃料。存储不足时按实际数量装填，不凭空生成物品。预留下单机制（`TryWithdrawReserved` 等 internal API）不使用；`TryTransferTo` 内部已自动避让 incoming/outgoing 预留。
- **取料公式**（与 `docs/interface-analysis.md` §「补丁实际取料公式」一致）：`usable = available - reserve`，`take = min(want, usable)`，`take <= 0` 时本轮不取（负数可用量按 0 处理），其中 `available` = 本地图所有储存单元 `Inventory.GetTotalCount(def)` 之和，`reserve` = `ignoreSettings==true` 或设置 `ReservePerSource==false` 时为 0，否则为 AutoReload 的 `GetMinAmmoCount(defName)`。边界行为：默认设置且 `available >= want + reserve` 时取满 `want`；`available == reserve` 时一件不取；`available < want + reserve` 时只取 `available - reserve`。

## 依赖

- `brrainz.harmony`（Harmony 3.x，编译期引用工坊 1.7 版 0Harmony.dll，`Private=false`）
- `mjcg.magicstorage`（[DR] Magic Storage 1.7，编译期引用 1.7 版 net10.0 的 MagicStorage.dll，`Private=false`；运行时用 `ModsConfig.IsActive` 守卫 + 桥接类隔离，缺模组时补丁静默不工作）
- `trigger.TurretAutoReload`（Turret Auto Reload；类型/成员全部字符串+反射定位，缺模组时补丁静默不工作）

三者均写入 `Assets/About/About.xml` 的 `modDependencies` 与 `loadAfter`，同时列在 Steam 创意工坊条目的必需物品（Required Items）里，创意工坊简介不再重复依赖段。本补丁只声明支持 1.7（MagicStorage 1.6 是 net472，net10.0 补丁在 1.6 无法加载）。

## 模组设置（模组设置页 "Magic Storage Auto Reload"）

| 设置 | 默认 | 说明 |
|---|---|---|
| ReservePerSource | 开 | 魔法存储侧也保留一份 AutoReload 的 `minAmmoCount` 预留（每个来源各留一份，保守）。关掉则地面+魔法存储视为一个池子（此时只有原逻辑对地面扣的那份预留生效，补丁无法追溯扩大原逻辑的池子，见"已知限制"） |
| AllowCrossMap | 关 | 允许炮塔消耗其它地图的魔法存储单元 |
| VerboseLog | 关 | 每次成功从魔法存储取料都打日志 |

## 编译方式

一键（Windows PowerShell 5.1 兼容，退出码 0 = 成功）：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

仓库里的 `LocalPaths.props` 被 `.gitignore` 忽略。克隆后把 `LocalPaths.props.example` 复制为 `LocalPaths.props`，按自己的 RimWorld 安装目录改 `GameDir`；`src\MagicStorageAutoReload.csproj` 里 Harmony、Magic Storage 与 UnityStubs 的引用路径默认指向 `D:\SteamLibrary\steamapps\workshop\content\294100` 与 `D:\SteamLibrary\steamapps\common\RimWorld`，安装位置不同时按本机路径修改即可。

脚本做四件事：`dotnet build src/MagicStorageAutoReload.csproj -c Release -p:GameVersion=1.7 -p:Deploy=false`（SlavRim.ModSdk 0.5.1 / net10.0 / refPackage 1.7.5028，与工作区 TinyTestMod 模板同套约定）→ 把 DLL（含 pdb/xml）落到 `build\MagicStorageAutoReload\1.7\Assemblies\` → 拷贝 `Assets\` 进包 → 校验全部 XML 可解析且 About.xml 元数据齐全。`-p:Deploy=false` 是刻意的：ModSdk 在已知 GameDir 时默认会把模组镜像进游戏 Mods 目录，本补丁为了保持游戏安装目录零改动而关闭它。

手工编译：`dotnet build src\MagicStorageAutoReload.csproj -c Release -p:GameVersion=1.7 -p:Deploy=false`。安装为可玩模组时，把 `build\MagicStorageAutoReload\` 目录整个放进（或链接到）游戏 Mods 目录——这是玩家/使用者的主动安装动作，不属于本补丁构建的一部分。

打包目录结构（与 `Assets/LoadFolders.xml` 的挂载声明一一对应）：`About\About.xml` 在包根（由 `<li>/</li>` 挂载）、程序集在 `1.7\Assemblies\`（由 `<li>1.7</li>` 挂载）。`<v1.7>` 必须同时包含 `<li>/</li>` 与 `<li>1.7</li>` 两项——只写 `<li>/</li>` 会让游戏只挂根目录、加载不到 1.7 下的程序集（日志报 "did not load any content"），这与工作区 TinyTestMod 模板的 LoadFolders 写法一致。

## 已知限制

1. **预留量口径**：默认"每来源各留一份"（地面一份 + 魔法存储一份），比单池保守但绝不会把地面库存吃穿。"共享池"模式只对魔法存储侧生效，原逻辑已跑完、无法追溯修改它对地面的预留计算。
2. **网络未就绪时静默等待**：拓扑重建 / 无核心期间取不到料，属正常现象，下一轮自动重试。
3. **跨地图默认关闭**：开启后若搬运失败，`StorageTransfer.Move` 的兜底会把物品掉在**源单元所在地图**，可能出现在玩家当前不在的地图上。
4. **并发抢单**：不走 MagicStorage 的预留下单机制（internal），两个取料方（如玩家从核心取货 + 本补丁）理论上可能抢同一堆；`TryTransferTo` 每次是原子的，只会让一方少拿、不会复制物品。单人游戏影响可忽略。
5. **CE 未实测**：本机未安装 Combat Extended，CE 分支（`CompAutoReload_CE`）的兼容性来自静态反编译推理（补丁只用虚方法 + patch 非 virtual 的 `TryReload`，理论上自动覆盖 CE）。
6. **上游更新**：AutoReload 更新若改名成员/类型，补丁会停用并打一次警告（不会崩游戏）。

## 已验证 / 未验证

**已验证（反编译 + 编译，见 `docs/interface-analysis.md`，其中所有结论均标注【已验证】/【未验证】）：**

- 两个补丁目标方法在真实 AutoReload.dll 里存在且签名相符（`TryReload(Boolean)` public 非虚、`ProcessAutoReload()` private）。
- 魔法存储物品不在 `map.listerThings`（三条独立证据链），因此必须替换取料源而非 patch `StoreUtility.IsInAnyStorage`。
- `TryTransferTo` → `StorageTransfer.Move` 的 finally 会 `RefreshStack` 修正源单元索引；`ThingOwner.Take` 部分取走不触发 `NotifyRemoved` 的坑已确认并规避。
- 本机编译通过、产物落在 `build\MagicStorageAutoReload\1.7\Assemblies\`、About.xml 校验通过（`build.ps1` 退出码 0）。
- 两个上游模组目录与游戏安装目录零改动（与 `docs/baseline-manifest.txt` 基线比对）。

**已在游戏内实跑（2026-12-31，见 `docs/in-game-verification.md`）：**

- 补丁装进游戏 Mods 并启用后，日志出现 `[MagicStorageAutoReload] Patched AutoReloadManager.ProcessAutoReload and CompAutoReload.TryReload`，没有 `did not load any content`。
- 加载真实殖民地存档后，炮塔自动从魔法存储补弹成功：7 条 `Topped up ... from Magic Storage`（Steel ×60/33/44/232/189/216，ComponentSpacer ×4）。
- `map.listerThings.AllThings` 包含 `Building_StorageUnit` 已实测成立（能取到料即说明单元枚举非空）。
- 实跑中发现并修复了一个静态检查查不出的缺陷：`LoadFolders.xml` 原先只挂根目录、加载不到 `1.7\Assemblies`，见上文「打包目录结构」。

**待测试（尚未执行）：**

- 长期库存计数一致性。首次实跑只观察到首轮补弹，没有验证同一批存储堆被反复部分取走后的索引是否仍与真实堆叠总数相等。测试方法见 `docs/pending-tests.md`。

**仍未验证：**

- CE 安装时的分支行为（本机未装 CE）。
- 跨地图取料（`AllowCrossMap`）与网络拓扑重建期间的时序。
- 预留量两种模式在长期游玩中的手感（阈值、多炮塔同弹药竞争）。
