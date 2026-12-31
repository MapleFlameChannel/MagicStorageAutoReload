# 游戏内实跑验证记录

日期：2026-12-31。环境：RimWorld 1.7.5041 rev1065（Waylith 版），405 个启用模组，Harmony 3.0.0.0-rc.11，Turret Auto Reload 1.7（net472）与 [DR] Magic Storage 1.7（net10.0）。

## 安装

- 把 `build\MagicStorageAutoReload` 整个复制到 `D:\SteamLibrary\steamapps\common\RimWorld\Mods\MagicStorageAutoReload`。
- `ModsConfig.xml` 先备份为 `ModsConfig.xml.bak-20261231-msar-install`（改前 MD5 7373190086AFB473612445CE582C2CFE），在 `activeMods` 末尾追加 `local.magicstorageautoreload`（索引 404，位于 trigger.turretautoreload 365 与 mjcg.magicstorage 370 之后）。改后 404→405 条，无删除，knownExpansions 5 条与版本号未变。

## 第一次实跑：发现并修复 LoadFolders 缺陷

- 现象：游戏日志报 `Mod Magic Storage Auto Reload did not load any content. Following load folders were used: - ...\Mods\MagicStorageAutoReload`，没有 Patched 消息。
- 根因：`Assets/LoadFolders.xml` 的 `<v1.7>` 只写了 `<li>/</li>`，没有 `<li>1.7</li>`；程序集在 `1.7\Assemblies` 下，于是只挂了根目录、加载不到程序集。
- 修复：补上 `<li>1.7</li>`（与工作区 TinyTestMod 模板一致），重新打包并重装。团队内走的是返工任务 + 复审（verdict pass）。
- 教训：编译、补丁目标、反射成员、About.xml 依赖这些静态检查都发现不了「打包目录挂载不到程序集」，只有真机加载才会暴露。

## 第二次实跑：启动级验证通过

Player.log（2026-12-31 00:46:25）：

```
[MagicStorageAutoReload] Patched AutoReloadManager.ProcessAutoReload and CompAutoReload.TryReload; turrets can now top up from Magic Storage networks.
```

没有 `did not load any content`，也没有补丁相关报错。

## 第三次实跑：端到端补弹

做法：把最新自动存档 `Autosave-3.rws` 原样复制成 `autostart.rws`（内容哈希一致，未改动），临时把 `Prefs.xml` 的 `devMode` 设为 True（原版 `SaveGameFilesUtility.GetAutostartSaveFile()` 只在开发模式下认 `autostart.rws`），并给补丁写了一份 `verboseLog=True` 的设置文件。启动后游戏自动加载殖民地。

测试对象（从存档统计）：29 个 `MagicStorage.Building_StorageUnit`、1 个核心、2 个网络；39 座炮塔（KT 系列 mod 炮塔）。其中 `KT381MMCANNON` 的燃料是 `ComponentSpacer`，地面/容器里只有 174，魔法存储里有 5557，而自动装填对该弹种的预留是 500——原版逻辑 `174 − 500 < 0` 会直接放弃，正是补丁该起作用的场景。

Player.log（2026-12-31 00:52:11，殖民地加载后约 40 秒）：

```
[MagicStorageAutoReload] Topped up Steel x60 from Magic Storage.
[MagicStorageAutoReload] Topped up Steel x33 from Magic Storage.
[MagicStorageAutoReload] Topped up Steel x44 from Magic Storage.
[MagicStorageAutoReload] Topped up Steel x232 from Magic Storage.
[MagicStorageAutoReload] Topped up Steel x189 from Magic Storage.
[MagicStorageAutoReload] Topped up Steel x216 from Magic Storage.
[MagicStorageAutoReload] Topped up ComponentSpacer x4 from Magic Storage.
```

结论：补丁在真实游戏里成功从魔法存储网络取料并给炮塔补弹；`map.listerThings.AllThings` 包含存储单元这一点也从推断变为实测成立。

## 收尾与还原

- 关闭游戏进程；`Prefs.xml` 从备份还原（MD5 与原始一致，`devMode` 回到 False）。
- 删除 `autostart.rws` 与补丁的 `verboseLog` 设置文件（`Mod_MagicStorageAutoReload_MsarMod.xml`），补丁恢复默认设置。
- 5 个用户自动存档的 SHA256 与测试前一致（0 变化）；测试前另在 `.tmp\msar-saves-backup` 留了备份，核对后已清理。
- `ModsConfig.xml` 与启用后一致（MD5 075C19419B0A6F206A077D5B917CFB35），补丁保持安装并启用。

## 待测试：长期库存计数一致性

本次实跑只观察到加载后的首轮补弹（7 条记录），没有覆盖同一批存储堆被反复部分取走后的索引一致性。该项标记为**待测试**，测试设计见 `docs/pending-tests.md`：在临时探针模组里连续触发数百到上千轮补弹，逐轮比较 `StorageInventory.GetTotalCount(def)` 与实际 `GetDirectlyHeldThings()` 堆叠总数、网络聚合计数、初始与取出量的守恒关系，并对比读档前后的索引值。

## 仍未验证

- Combat Extended 分支（本机未装 CE）。
- 跨地图取料（`AllowCrossMap`）与网络拓扑重建期间的时序。
- 预留量两种模式在长期游玩中的手感、多炮塔同弹药竞争。
