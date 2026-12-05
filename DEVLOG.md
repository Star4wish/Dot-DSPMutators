# DSP 突变因子 · 开发日志

按轮次记录：每轮实现了哪些因子、挂到哪些游戏入口、验证了什么、还剩什么。
设计依据是工作区的 `docs/突变因子清单.csv`（40 条）与 `docs/戴森球计划-异变协议-设计方案.md`。
已发布 0.2.0 的 18 条因子按「已完成、不改动」处理，新增因子只做追加。

## 进度总览

| 项 | 数量 | 说明 |
|---|---:|---|
| 设计因子总数 | 40 | CSV / 设计方案 §3 |
| 已实现 | 22 | 0.2.0 的 18 条 + 第 1 轮 2 条 + 第 2 轮 2 条 |
| 待实现 | 18 | 见每轮「待办」与下表 |
| 已发布 | 18 | 0.2.0（黑雾 6 + 伊卡洛斯 12） |

---

## 2026-12-06 · 第 1 轮

### 接入方式（本轮确定）

40 条因子继续沿用现版本的两套入口，不引入新的玩法面板：

- **战斗 / 黑雾类**（C 组为主）→ **黑雾等级池**：按 `Collection` 的 `FogLevel` 在黑雾进化到该等级时自动解锁并挂载。
- **其余类别**（经济 / 物流 / 环境 / 机甲 / 规则）→ **伊卡洛斯三选一池**：每 3 级从「尚未获得的词条」里随机抽 3 个。

理由：0.2.0 已发布并验证过这两套入口，扩展它们不需要改动已有 18 条因子的任何行为；
设计方案 §2 的「自由异变 + 威胁预算」面板作为后续独立功能，不与因子实现绑死。

**副作用（需要知道）**：伊卡洛斯池会自动扩容，等级上限由 `(可用词条数 - 3 + 1) × 3` 推导。
本轮未改动伊卡洛斯池，上限仍是 27 / 30 级；后续把 8 条非战斗因子并入后，上限会随池子增大。

### 本轮新增：C14 焦土政策

| 项 | 内容 |
|---|---|
| 效果 | 黑雾单位被击毁后，地面留下 6 米火场，持续 10 秒；范围内建筑与机甲每秒损失 2% 最大生命；不叠加 |
| 威胁值 / 难度 | 2 / A |
| 池位 | 黑雾等级 **2** 解锁 |
| 触发点 | `PlanetFactory.KillEnemyFinally(int, CombatStat&)` 的 **Prefix**（与 C06 同一死亡入口，两个 Harmony 实例各挂一个前缀） |
| 主线程结算 | `GameLogic.LogicFrame()` 的 **Postfix**：每秒（60 tick）结算一次范围伤害 |
| 伤害来源 | 建筑：`SkillSystem.HpMaxByModelIndex[modelIndex] × 2 / 100`（至少 1）；机甲：`mecha.hpMax × 2 / 100`（至少 1） |
| 实现要点 | 死亡事件可能不在主线程，先进 `ConcurrentQueue`；主线程再合并「1 米内同厂」的火场（刷新到期时间，不叠层）；每帧清理过期火场 |

### 本轮新增：C12 殉爆协议

| 项 | 内容 |
|---|---|
| 效果 | 黑雾基地被摧毁时核爆：3 秒预警后，30 米内建筑受到 2000 伤害 |
| 威胁值 / 难度 | 3 / A |
| 池位 | 黑雾等级 **8** 解锁 |
| 触发点 | `PlanetFactory.KillEnemyFinally(int, CombatStat&)` 的 **Prefix**：被击杀单位满足 `EnemyData.dfGBaseId > 0`，且 `bases[dfGBaseId].enemyId == enemyId`，即判定为「基地本体被打掉」 |
| 预警 | `UIRealtimeTip.Popup("殉爆协议：黑雾基地即将核爆，请远离 30 米。", 落点, true, 0)` |
| 主线程结算 | `GameLogic.LogicFrame()` 的 **Postfix**：到点（+180 tick）后对 30 米内实体逐个 `DamageBuilding(…, 2000)` |
| 去重 | `ConditionalWeakTable<EnemyDFGroundSystem, HashSet<int>>`，同一个基地只炸一次（防止重复调用/多段死亡流程） |

为什么不用 `EnemyDFGroundSystem.NotifyBaseKilled`：核对调用点时发现它**由 `KillEnemyFinally` 内部调用**，
时序上比我们能在前缀里拿到的信息更靠后，基地池/敌人池可能已被清理。改成在前缀里直接判定基地本体更稳。

### 池位安排（黑雾池现状）

| 等级 | 因子 |
|---:|---|
| 1 | C15 超频突袭 |
| 2 | **C14 焦土政策（本轮）** |
| 5 | C06 临界自爆、C10 超视距 |
| 8 | **C12 殉爆协议（本轮）** |
| 10 | C04 相位屏障、C19 隐匿行军 |
| 15 | R03 时间压力 |

### 验证

| 检查 | 结果 |
|---|---|
| 编译 | `build.ps1` 通过，0 警告 0 错误，产物 79,872 B |
| 目标签名 | `PlanetFactory.KillEnemyFinally(int, CombatStat&)`、`GameLogic.LogicFrame()`、`PlanetFactory.GetEntitiesInArea(Vector3, float, int[]&, int&, bool)`、`SkillSystem.HpMaxByModelIndex` 均按 Cecil 核对存在且 public |
| 新增引用字段 | `PlanetFactory.enemySystem`（public）、`EnemyData.dfGBaseId`（public int）、`DFGBaseComponent.id/enemyId`（public） |
| 死亡入口有效性 | C06 已用同一入口并随 0.2.0 发布，签名与调用链已知可用 |
| 运行时 | **未做**：需要一局黑雾基地达到对应等级的战斗存档，本轮只做编译期与 API 期验证 |

### 已知限制 / 待办

- **中继站殉爆**：设计里写的是「基地/中继站」，本轮只做地面基地。中继站在太空，`dfRelayId` 可识别，
  但「30 米内建筑伤害」在太空没有对象，需要先确认设计意图（是否改为打击其地面基地/行星）。
- **运行时验证**：两条因子都需要黑雾达到 2 / 8 级。后续考虑加一个仅调试用的配置强制解锁，用于实机冒烟测试。
- **玩家文档**：`README.md` 与 `DSP-突变因子-0.2.0-玩家说明.md` 仍按 0.2.0 的 18 条描述，
  等全部因子接完、版本号提升时统一更新。

### 下一轮计划

优先补战斗类里「事件驱动 + 现有基础设施可复用」的因子，按实现置信度排序：

1. **C09 黑雾复生**（死亡复活一次）——复用 `KillEnemyFinally` 前缀，需要确认取消死亡的正确方式
2. **C03 亡语复仇**（击杀给周围黑雾叠 buff）——需要 per-enemy 状态表与伤害/速度入口
3. **C07 适应装甲**（精英受伤减伤 90%）——需要「精英」判定与邻接查询
4. **C13 结构反击**（黑雾建筑被攻击时临时炮塔）

非战斗类先进 **E04 矿脉嬗变**（`VeinData.productId` 已是确认字段）与 **M06 震荡攻击**（`Mecha.walkSpeed`）。

---

## 2026-12-06 · 第 2 轮

### 本轮范围

伊卡洛斯池追加 2 条（12 → 14，等级上限按 `(可用数-3+1)*3` 自动变为 36）：

| 因子 | 类别 | 入口 | 说明 |
|---|---|---|---|
| E04 矿脉嬗变 | 经济 | `GameLogic.LogicFrame` 周期调度 | 每 30 游戏分钟挑一处有矿机的矿簇改产物，10 分钟后还原 |
| L05 仓储税 | 物流/电力 | `GameLogic.LogicFrame` 巡检 + `PowerSystem.NewConsumerComponent` | 无耗电仓储每座 1 MW |

### E04 矿脉嬗变

实现要点：

- **只改 `VeinData.productId`**：`MinerComponent.InternalUpdate` 在 `productCount < 50` 时会重新读
  `veinPool[].productId`（game_src `MinerComponent.cs` 380/486 行），矿机产物因此在下一个采矿周期自然切换，
  不需要逐个改 `MinerComponent.productId`（改它反而会与 `productCount` 记账冲突）。
- **同期只保留一处嬗变**：30 分钟一次、持续 10 分钟；只作用于本地行星（`GameMain.data.localPlanet`），
  不向未加载行星写字段。
- **同级分档**（自定义）：固体矿两档——常见（铁/铜/石/煤）、稀有（硅/钛/金刚石/分形/晶格/石墨烯/竹/磁石）；
  石油与火冰有专属采矿逻辑，不参与。
- **首轮延迟**：`nextTransmuteTick` 初始为 0，进游戏第一帧会立即触发，已改为首次调度时推迟一个周期。
- **还原**：逐条记录原始 `productId`，到时写回；行星卸载时按 `factory == null` 兜底。

已知偏差：

- 只改产物不改 `VeinData.type`，矿簇**模型与图标仍是原矿**（游戏用 `type` 查 `LDB.veins` 决定显示）。
  设计文档未要求改模型，但玩家会看到「铁矿产出硅矿」，下一轮评估是否加 HUD 提示。
- CSV 只写「同级另一种资源」，没有给精确分档；本轮按常见/稀有二分，可再调成配置。

### L05 仓储税

实现要点：

- 每 5 秒巡检已加载行星的实体池：对 `storageId > 0 || tankId > 0` 且 `powerConId == 0` 的建筑调用
  `PowerSystem.NewConsumerComponent(entityId, 1 MW, 1 MW)`。
- `NewConsumerComponent` 内部会写 `entityPool[entityId].powerConId` 并调用 `OnConsumerAdded` 接入电网，
  不需要额外接线；容量不足自动扩容（game_src `PowerSystem.cs` 622 行）。
- 同一次巡检负责回收：实体被拆或换成别的建筑后调用 `RemoveConsumerComponent`，避免消费者泄漏。

已知偏差：

- **已耗电建筑不重复计税**：物流塔、装配机等本来就有消费者（`powerConId != 0`），本轮直接跳过。
  文档写的是「每个仓库/物流塔/储液罐耗电 1 MW」，物流塔那部分（额外 +1 MW 还是并入原有功率）待确认后再补。
- 储液罐走 `tankId`，与仓库一起计税。

### 验证

| 检查 | 结果 |
|---|---|
| 编译 | `build.ps1` 通过，0 警告 0 错误，产物 83,968 B |
| 字段/方法 | `VeinData.productId/type/groupIndex/minerCount`、`LDB.veins.Select(int)`、`EntityData.storageId/tankId/powerConId`、`PowerSystem.NewConsumerComponent/RemoveConsumerComponent/consumerPool/consumerCursor` 均由编译期绑定确认 |
| 游戏逻辑依据 | 矿机读 `veinPool[].productId`（game_src 行 380/486）；`NewConsumerComponent` 自动接网（game_src 行 622–697） |
| 运行时 | **未做**：需要在有矿机/仓库的存档里实测 |

### 待办

- E04：HUD 提示「该矿簇产物已被改写」；分档改成可配置。
- L05：物流塔计税方式待定；上万实体规模下的巡检性能待实测。
- 两条都需要实机冒烟测试。

### 下一轮计划

- 先做 **CreateEnemyFinal 类因子**的可行性验证（C01 前置空降 / C02 战场重组 / C18 空间裂隙），
  这是战斗类剩余因子中最大的一块公共技术。
- 同时补 **M06 震荡攻击**（需要确认伊卡洛斯移动控制器里速度的最终读取点）。
