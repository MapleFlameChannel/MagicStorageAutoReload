# 待测试项：长期库存计数一致性

状态：待测试（尚未执行）。首次真机实跑只观察到加载后的首轮补弹，没有覆盖同一批存储堆被反复部分取走后的索引一致性。

## 要验证什么

魔法存储的 `StorageInventory.GetTotalCount(def)`（补丁 `CountAvailable` 读取的索引计数）与存储单元实际持有的堆叠总数，在几百到上千次取料之后是否仍相等。单看日志里的 `Topped up` 只证明那一轮搬运成功。风险在于每次部分取走都会拆堆，索引依赖 `StorageTransfer.Move` 的 finally 调用 `RefreshStack` 维护；若长期维护出错，可能表现为核心显示的存量虚高、补丁以为有料但 `TryTransferTo` 拿不出，或者物品凭空减少、增加。

## 测试对象

仍选两座 `KT381MMCANNON`。它们烧 `ComponentSpacer`，地面只有 174、低于预留 500，原版取地面这一步必然放弃，每次补弹只能走魔法存储。存储里有 5557，预留 500，有 5057 枚可被反复取。

## 怎么造出“长期”

殖民地不打仗时炮塔不掉燃料，补弹一轮就会停。

- 粗测：打开 `VerboseLog`，正常打几场硬仗，结束后统计日志。控制不了取料次数和是否每次都是部分拆堆。
- 严格测试：写一个只用于测试的临时探针模组（不进入正式补丁交付）。每轮把炮塔燃料压低到阈值以下，让 Harmony 后的 `TryReload` 或每 300 tick 的 `ProcessAutoReload` 真正从魔法存储取一次料，连续跑几百到上千轮，并逐轮记录下面的指标。

## 每轮核对的不变量

1. 单元级：对每个 `Building_StorageUnit`、每种被取过的弹药，`unit.Inventory.GetTotalCount(def)` 应等于直接遍历 `unit.GetDirectlyHeldThings()` 得到的该 def 所有堆的 `stackCount` 之和。不能只拿 `GetTotalCount` 与 `GetStacks` 互相对，它们可能都读索引。
2. 网络级：`net.GetTotalCount(def)` 等于该网络所有单元索引之和；`net.GetStacks(def, list)` 返回的每个堆都真实存在且 `stackCount` 对得上。
3. 守恒：初始真实总数减去各轮 `StorageTransferResult.Transferred` 之和，等于结束时真实总数。补丁的 `CountAvailable` 每轮都不应大于实际可取量。
4. 取法覆盖：`need < stackCount` 的部分取走与 `need >= stackCount` 的整堆取走两条路径都要撞到；两座炮塔同一 tick 抢同一种料也要覆盖。
5. 读档前后对比：读档时 `RebuildIndex` 按存档里的真实内容重建索引。应在读档之前记录 `GetTotalCount`，读档后再记录一次；运行期索引若已漂移，读档后会掉回真实值。

## 通过标准

跑够预定轮数后每一轮索引与真实值的偏差均为 0，存量从不为负，实际取出总数与库存减少量严格相等，读档前后数值一致，日志里没有补丁或魔法存储抛出的异常。
