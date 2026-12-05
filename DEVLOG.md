# DSP 突变因子 · 开发日志

按轮次记录：每轮实现了哪些因子、挂到哪些游戏入口、验证了什么、还剩什么。
设计依据是工作区的 `docs/突变因子清单.csv`（40 条）与 `docs/戴森球计划-异变协议-设计方案.md`。
已发布 0.2.0 的 18 条因子按「已完成、不改动」处理，新增因子只做追加。

## 进度总览

| 项 | 数量 | 说明 |
|---|---:|---|
| 设计因子总数 | 40 | CSV / 设计方案 §3 |
| 已实现 | 30 | 0.2.0 的 18 条 + 第 1/2/4/5/6/7 轮各 2 条 |
| 待实现 | 10 | 见每轮「待办」与下表 |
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

---

## 2026-12-06 · 第 3 轮（运行环境打通）

### 本轮没有新增因子，解决的是「能不能在真游戏里验证」

#### 1. 环境变化：游戏被 Steam 更新了

| 项 | 之前（0.2.0 适配） | 现在 |
|---|---|---|
| 游戏版本 | 0.10.35.29151 | **0.10.35.29462**（截图右上角） |
| `Assembly-CSharp.dll` | 8,034,304 B | 8,199,168 B |
| SHA256 | `ef314425…` | `4b7be590…` |

模组的版本闸门因此直接拒绝加载（日志：`游戏程序集不匹配`）。这是设计内的保护，不是 bug。

#### 2. 代码改动（都在 `Plugin.cs` / `Catalog.cs`）

- 版本校验从「单哈希相等」改为**支持哈希列表** `Plugin.SupportedGameHashes`，追加 29462 的哈希；
  不匹配时日志会输出实际 SHA256，方便下次游戏更新后直接补一条。
- 新增 `[Dev] ForceFactors`（逗号分隔）：无视进度强制挂载指定词条，用于测试未解锁/未抽到的因子。
- 新增 `[Dev] SkipVersionCheck`（默认 false）：调试时放行版本校验与创世之书环境校验。
- 新增 `Catalog.Find(string id)`：按 ID 在两套池子里查定义。

#### 3. 运行时验证：新版游戏上 22 条因子的补丁全部成立

用 `tools\dev-loop.ps1 -Mode up` 拉起游戏（Steam `-applaunch 1366540`），桥接 `127.0.0.1:17890` 42 秒内就绪；
`ForceFactors` 填全部 22 条后重启，日志结果：

```
已挂载 E01/E04/L01/L02/L03/L05/M01/M02/M03/M05/C04/C06/C10/C12/C14/C15/C19/P02/P06/P07/R03/R05
补丁失败：0 条
```

其中包含按 IL 模式匹配的重写器（M02 短视、R03 时间压力、L01 物流、C06 自爆等），说明这些 transpiler
在 29462 上仍能匹配到目标指令序列——这是本轮最重要的回归结论。

**尚未做**：真实存档里的行为验证（当前只到主菜单演示档，桥接 `gameLoaded=false`）。行为验证需要载入/新建
存档，放到下一轮。

#### 4. 环境诊断：本机创世之书是「半安装」

- `BepInEx\patchers\HiddenCirno-GenesisBook\ProjectGenesis.Preloader.dll` 在生效（日志：`Patching [Assembly-CSharp]
  with [ProjectGenesis.Preloader]`，`EVeinType.Aluminum` 因此存在）；
- 主插件在 `BepInEx\暂不使用的MOD\HiddenCirno-GenesisBook`，没有加载。

模组的兼容闸门（「预加载已生效但主插件未就绪 → 跳过」）判定正确。要让模组在正常模式加载，需二选一：
装回 GenesisBook 3.2.4 主插件，或把 preloader 从 `patchers` 移走。

#### 5. 调试手段（下一轮直接用）

```powershell
tools\dev-loop.ps1 -Mode up -TimeoutSec 240      # 启动并等桥接
tools\dev-loop.ps1 -Mode shot -Foreground        # 截图（PrintWindow，非黑帧）
tools\dev-loop.ps1 -Mode click -X .. -Y ..       # 点击
tools\dev-loop.ps1 -Mode log -Lines 200          # 看日志
tools\dev-loop.ps1 -Mode down                    # 优雅关闭（拷贝 DLL 前必须先 down）
```

桥接读状态：`%LOCALAPPDATA%\DSPBridge\runtime.json` 取 port/token，再 `GET /state`。

#### 6. 待办

- 真实存档（或新开档）里验证 E04 矿脉嬗变、L05 仓储税、C12 殉爆、C14 焦土的实际表现。
- 游戏版本号 0.10.35.29151 → 29462 的文案（manifest / README）留到发布前统一改。
- 继续实现剩余 18 条因子。

#### 7. 下一轮计划

先做真实存档的行为验证（截图 + 桥接 `/state` + 日志），再继续实现战斗类因子（C01/C02/C18 共用
`PlanetFactory.CreateEnemyFinal`，已确认 6 参重载存在）。

---

## 2026-12-06 · 第 4 轮

### 本轮范围

新增 2 条（已实现 22 → 24）：

| 因子 | 类别 | 池位 | 实现要点 |
|---|---|---|---|
| C09 黑雾复生 | 战斗 | 黑雾 20 级 | `KillEnemyFinally` 前缀：首次死亡时把 `CombatStat.hp` 回满并返回 false 取消死亡处理 |
| P04 天基轰击 | 环境 | 伊卡洛斯池 | 每 80 秒 3 轮 × 3 发，落点围绕机甲 8–22 米，5 米内建筑受伤，15 秒预警；行星护盾有能量时优先承伤 |

### C09 设计取舍

- **只复活「非基地本体」**：`KillEnemyFinally` 内部对 `dfGBaseId` 有整套基地拆除逻辑（中继站离开、废墟、建造队列、
  广播），强行取消会留下半拆状态。本轮用 `EnemyData.dfGBaseId != 0` 排除基地本体，单位与黑雾建筑仍会被复活。
- **前缀顺序影响**：C06 自爆 / C14 焦土 / C12 殉爆都是同一入口的前缀。C09 返回 false 后其余前缀不再执行，
  被复活的单位因此不会触发自爆与焦土——这与「它没死」的语义一致，属于预期行为。

### P04 设计取舍

- 伤害数值（文档未给）：建筑 1500/发、机甲 150/发，`5 米` 与 `3×3` 按文档；数值集中在常量里方便调。
- **行星护盾承伤**：`PlanetFactory.planetATField.energy > 0` 时直接扣护盾能量，不伤建筑（对应设计「护盾存在时由护盾承伤」）。
- **简化**：机甲不在行星上时本轮不生成打击（设计原文是「全球随机」）；打击没有地面落点标记，只有弹窗预警。

### 实机验证（游戏 0.10.35.29462）

用 `dev-loop -Mode up` 拉起游戏，`[Dev] ForceFactors=C09,P04,C12,C14,E04,L05` + `SkipVersionCheck=true`：

```
已挂载 C09 黑雾复生 / P04 天基轰击 / C12 殉爆协议 / C14 焦土政策 / E04 矿脉嬗变 / L05 仓储税
补丁失败：0 条
```

游戏随后自动载入真实存档「郎位十二 - 3 号星」（327 科技、3 个工厂），模组右侧「突变因子」按钮正常显示，
说明 UI 与进度系统在真实存档里也工作。

**本轮未能完成的验证**：

| 项 | 原因 |
|---|---|
| P04 首次齐射 | 排程从挂载时刻 +4800 tick（80 秒）开始，截图窗口内未覆盖到落点瞬间 |
| C09 / C12 / C14 行为 | 需要黑雾战斗（击杀单位 / 摧毁基地）才能触发；该档地面黑雾基地为 0 |
| L05 | 该行星没有仓储建筑；`/state` 显示 consumerCount=11、demand 870 kW，没有出现 +1 MW |

环境观察：桥接 `/state` 在「自动读档」后仍报 `gameLoaded=false`（但 `factoryCount=3`、世界已加载、模组 UI 正常），
这个口径差异会在后续调试里留意；模组自身的判断用 `DSPGame.IsMenuDemo` / `GameMain.isRunning`，实测能通过。

### 待办

- 给事件类因子（P04 等）加 `[Dev] LogEvents`，把「排程 / 落地 / 伤害」打进日志，便于无人值守验证。
- C09 需要一次黑雾战斗验证「复活后不重复触发、第二次死亡正常」。
- L05 需要在有仓库/储液罐的星球验证 1 MW 负载确实进入电网。

### 下一轮计划

- 继续实现剩余 16 条：优先 C01 前置空降 / C02 战场重组（共用 `PlanetFactory.CreateEnemyFinal`），
  其次 E02 结晶壁垒、C03 亡语复仇。
- 补事件日志开关后，把 P04/C09/L05 的行为验证跑一遍。

---

## 2026-12-06 · 第 5 轮（空降 / 战场重组 + 事件类因子首次实机验证）

### 本轮范围

新增 2 条（已实现 24 → 26）：

| 因子 | 池位 | 实现 |
|---|---|---|
| C01 前置空降 | 黑雾 25 级 | 每 10 分钟向有矿机的矿区空降 4–8 个地面单位，领先 30 秒预警，最多 3 波并行 |
| C02 战场重组 | 黑雾 22 级 | 单位死亡后在残骸 4 米内孵化 2 只低 ForceID 单位，每 tick 预算 6 只 |

### 新增调试能力（`[Dev]` 段）

| 键 | 作用 |
|---|---|
| `LogEvents` | 事件类因子把排程/落地/伤害写进 BepInEx 日志 |
| `EventScale` | 事件周期缩放（0.02 = 10 分钟压成 12 秒），用于无人值守验证 |
| `IgnoreMenuDemo` | 存档已加载但 `DSPGame.IsMenuDemo` 仍为 true 时复位该标志 |

`IgnoreMenuDemo` 是本轮的关键发现：本机存档是通过 mod 的自动读档/标题屏直连进入的，`GameMain.isMenuDemo`
会一直保持 true，导致模组所有「菜单演示保护」把事件因子与进度全部挡掉。复位后：

- 伊卡洛斯进度真实运转（日志出现「伊卡洛斯 Lv.3 待选 L05、P07、M05」）
- C01 事件按 `EventScale` 触发

### 实机验证结果

```
C01 前置空降：30 秒后向矿区空降 7 个单位
C01 前置空降：实际降落 7 个单位
```

- 桥接 `/state`：`enemyCount` 13 → 21；截图可见矿区周围出现新的黑雾单位。
- `Player.log` 中不再出现 DSPMutators 异常栈。

### 修复的问题

1. **无主生成导致 NullReferenceException**：地面黑雾单位必须挂在某个基地下（`owner`），第一版传 `owner=0`
   会在 `CreateEnemyFinal` 的显示组件阶段空引用（`Player.log` 栈：`ExecuteDrop IL_00C2`）。
   修正：C01 每次空降前取本地行星第一个有效基地 id，没有基地就跳过并写日志；C02 用死亡单位的 `owner`。
   两处都加了 try/catch，失败只跳过当次、不刷异常。
2. **C01 找不到矿簇时静默**：矿区退化为「任意矿簇」，并补了「没有可用矿簇」的日志。

### 尚未验证

| 项 | 原因 |
|---|---|
| C02 行为 | 需要击杀黑雾单位才会触发；本轮 12 秒一波的测试窗口里没有被击杀的单位 |
| P04 实际落点 | 本轮测试只挂了 C01/C02；下一轮用 `EventScale` 把 80 秒压到 2 秒再验证 |
| C09 复活 | 同上，需要战斗 |

### 收尾

- 测试后恢复：模组 `[Dev]` 全部默认值、MechDawn `AutoLoadSave` 原值、11 个存档从备份还原（`_analysis\save-backup-r5`）。
- 游戏已优雅关闭。

### 下一轮计划

- 用 `EventScale=0.02` + 战斗场面验证 C02（孵化）、C09（复活）、P04（落点）。
- 继续实现剩余 14 条：E02 结晶壁垒（护盾核心）、C03 亡语复仇、C07 适应装甲、C05 电子瘟疫、C13/C16/C17/C18/C08/C11、M06、R04/R06/R07。

---

## 2026-12-06 · 第 6 轮

### 本轮范围

新增 2 条（已实现 26 → 28）：

| 因子 | 池位 | 实现 |
|---|---|---|
| C05 电子瘟疫 | 黑雾 30 级 | 约 33% 单位带菌（按 enemyId 哈希）；死亡时感染 15 米内最多 3 个建筑或机甲，每秒 1% 最大生命，150 秒，可刷新不叠加 |
| M06 震荡攻击 | 伊卡洛斯池 | 被敌方攻击命中时，`walkPower/walkSpeed/jumpSpeed` 压到 30%，0.1 秒后还原 |

### 实现依据

- **C05**：感染目标用 `GetEntitiesInArea` + `combatStatId > 0` 判定建筑；伤害走现成的 `DamageBuilding`；
  感染表按 `PlanetFactory` 分桶（`ConditionalWeakTable`），到点或实体消失自动清理。
- **M06**：`Mecha.walkPower/walkSpeed/jumpSpeed` 只在建机甲与读档时赋值（`Mecha.FreeMode`），运行期不重算，
  因此可以安全地临时缩放并在 0.1 秒后还原。触发点是 `SkillSystem.DamageObject` 前缀里
  `target.type == Player(15)`。

### 验证

| 检查 | 结果 |
|---|---|
| 编译 | 通过，0 警告 0 错误，产物 95,744 B |
| 挂载 | 实机强制挂载 C01/C05/M06 全部成功，0 条补丁失败 |
| 异常 | `Player.log` 中无 `at DSPMutators` 栈 |
| 行为 | **未验证**：本次启动停在菜单演示档（`localPlanet=null`，等了两轮共 4 分钟未自动读档），没有战斗场面 |

### 环境观察（重要）

MechDawn 的自动读档**不是每次都成功**：第 5 轮同一配置能进存档，第 6 轮反复停在演示档。
后续判断标准：`/state` 里 `localPlanet != null` 才算进档；否则重启或改用主菜单手动载入。
这也解释了为什么 `/state` 的 `gameLoaded` 一直是 false——它等价于 `GameMain.isMenuDemo`。

### 下一轮计划

- 进档后优先验证 C05（击杀带菌单位 → 感染日志 + 建筑掉血）与 C02/C09（战斗类），
  以及用 `EventScale` 验证 P04 落点。
- 继续剩余 12 条：E02、C03、C07、C08、C11、C13、C16、C17、C18、R04、R06、R07。

---

## 2026-12-06 · 第 7 轮

### 本轮范围

新增 2 条（已实现 28 → 30）：

| 因子 | 池位 | 实现 |
|---|---|---|
| R04 黑雾馈赠 | 伊卡洛斯池 | 每 5 游戏分钟在机甲附近投放 1 个货舱（复用补给舱实体）；30 秒内不拾取则被黑雾吸收，所有存活巢穴威胁 +20% |
| C07 适应装甲 | 黑雾 35 级 | ForceID 顶端一档的单位受伤时，若 12 米内有其他非精英单位，本次伤害只吃 10% |

### 实现要点

- **R04**：直接复用 `TryDropCapsule`（E01/R05 的世界实体通道），右键即可领取；超时判定看货舱实体是否还在，
  还在就 `RemoveVegeWithComponents` + 给每个存活巢穴 `evolve.threat += threat/5`。
- **C07**：黑雾没有现成「精英」标记，这里用 `EnemyProto.ForceID` 顶端一档定义（运行时缓存全局最大值）；
  伤害入口复用 `DamageGroundObjectByLocalCaster/ByRemoteCaster` 前缀，扫描 12 米内的非精英单位。

### 实机验证（0.10.35.29462，真实存档「郎位十二-3号星」）

`EventScale=0.05`（5 分钟→15 秒，30 秒超时→1.5 秒）下日志循环稳定：

```
R04 黑雾馈赠：货舱已投放（30 秒内拾取）
R04 黑雾馈赠：货舱超时未拾取，已被黑雾吸收（威胁 +20%）
（重复 3 轮，无异常）
```

`Player.log` 中无 `at DSPMutators` 栈；货舱模型在矿区落地（截图可辨）。

### 本轮踩的坑（已修）

- **自动读档配置被写坏**：上一轮用 `-replace 'AutoLoadSave = ', 'AutoLoadSave = dspMechDawntest'` 还原时
  前缀匹配把值写成了 `dspMechDawntestdspMechDawntest`，MechDawn 报「找不到存档」→ 连续两轮停在菜单演示档。
  已改为逐行匹配改写，`AutoLoadSave = dspMechDawntest`。
  **教训**：字符串还原要按整行处理，不要用前缀包含匹配。

### 尚未验证

- C07 适应装甲：需要精英单位 + 非精英邻居的战斗场面，本轮没造出来。
- 之前待验的 C05 / C02 / C09 / P04 仍未实机确认行为。

### 下一轮计划

- 继续实现剩余 10 条：E02、C03、C08、C11、C13、C16、C17、C18、R06、R07。
- 之后统一安排一次「战斗验证轮」：用 `EventScale` + 强制挂载 C01 造兵，再逐个验证 C02/C05/C07/C09/P04。
