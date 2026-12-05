# DSP 突变因子 0.2.0 —— 源码重建说明

本目录原来只剩编译产物（`DSPMutators.dll`、`manifest.json`、`icon.png`、玩家说明）。本文件记录
**如何从 0.2.0 编译产物把源码重建回来**、重建结果与原始产物的等价性核验数据，以及它与设计文档的对应关系。

- 原始产物：`reference/DSPMutators-0.2.0-original.dll`（75,776 B，v0.2.0，MVID `30ee11d6-…`）
- 重建产物：`bin\Release\DSPMutators.dll`（76,800 B，同名、同版本、同 9 个程序集引用）
- 构建：`build.ps1`（离线，无需联网）
- 反编译 / 比对工具：`..\tools\decomp`、`..\tools\ilcompare`

> 一句话结论：重建源码可编译出与原版**语义等价**的程序集——程序集级信息完全一致，242 个共有方法中
> 其余差异全部来自编译器生成类的编号与等价指令重排；把重建产物反编译回来，2971 行里只有 5 行不同
> （且是同一处多一个临时变量）。

---

## 1. 重建方法

1. **带完整引用的反编译**。直接把 DLL 丢给反编译器和「先把游戏 `Managed`、`BepInEx\core`
   复制到 DLL 同级目录再反编译」差别很大：前者 417 处 `//IL_` 噪声、枚举全是数字、`[BepInDependency]`
   参数解不出；后者降到 0 处 IL 噪声、枚举恢复成 `TextAnchor.MiddleCenter` 这类名字、
   `BepInDependency.DependencyFlags.SoftDependency` 也能正常还原。
2. **按用途切分**。整模块反编译结果是 4 个类型、2971 行。按设计文档的分类（经济/物流/战斗/环境/机甲/规则）
   把 1860 行的 `FactorHooks` 拆成 6 个 `partial` 文件 + 1 个补给舱文件，其余类型各自成文件，
   并在每个文件头、每个安装器上方标注对应的因子编号与文档出处。
3. **等价性核验**。三层：
   - 程序集级：名称 / 版本 / 程序集引用 / 模块特性逐项比对；
   - 成员级：用 `tools\ilcompare` 逐类型、逐字段、逐方法、逐条 IL 比较；
   - 源码级：把重建产物再反编译一次，与原版反编译结果逐行比对（反编译器会把 IL 形态差异归一化，
     剩下的才是真语义差异）。

重建过程中的两处「差点静默出错」值得记下：

- **类上方的特性行**：`[BepInPlugin]` / `[BepInDependency]` 在反编译输出里位于 `class Plugin` 的**上一行**。
  按「从类声明行开始切片」会把它们丢掉，产物依然能编译通过，但 BepInEx 根本不会加载它。是第三层
  （反编译比对）抓到了这个问题。
- **SDK 自动生成的程序集特性**：`dotnet build` 默认会注入 `TargetFrameworkAttribute` 和
  `AssemblyCompany/Configuration/FileVersion/…`，原版都没有。需要 `GenerateAssemblyInfo=false` +
  `GenerateTargetFrameworkAttribute=false`，版本号改由 `Properties/AssemblyInfo.cs` 提供。

---

## 2. 目录结构与设计文档的对应

设计文档 §5.1 给的是**40 条因子的全量版**目录（`DSP-MutatorProtocol/` 下 Core / Factors / Patches /
World / Persistence / Localization / Config）。0.2.0 实际交付的是精简实现，因此本目录按「实际实现」
落地，同时保持与文档分类同名：

| 本目录 | 设计文档 §5.1 对应 | 内容 |
|---|---|---|
| `Plugin.cs` | `Plugin.cs` | BepInEx 入口、环境校验、词条挂载/卸载、生命周期 |
| `Core/Catalog.cs` | `Core/MutatorRegistry.cs` | 18 条已接因子（黑雾 6 + 伊卡洛斯 12）与名称表 |
| `Core/Patch.cs` | `Patches/`（公共部分） | 按精确签名取方法 |
| `Core/FactorHooks.cs` | `Patches/`（公共部分） | 共享状态、Harmony 安装表、IL 重写工具 |
| `Factors/EconomyFactors.cs` | `Factors/EconomyMutators.cs` | E01 |
| `Factors/LogisticsFactors.cs` | `Factors/LogisticsMutators.cs` | L01 / L02 / L03 |
| `Factors/CombatFactors.cs` | `Factors/CombatMutators.cs` | C04 / C06 / C10 / C15 / C19 |
| `Factors/EnvironmentFactors.cs` | `Factors/EnvironmentMutators.cs` | P02 / P06 / P07 |
| `Factors/MechaFactors.cs` | `Factors/MechaMutators.cs` | M01 / M02 / M03 / M05 |
| `Factors/RuleFactors.cs` | `Factors/RuleMutators.cs` | R03 |
| `Supply/SupplyCapsule.cs` | `World/ResourceCache.cs` | 补给舱生成 / 右键领取（E01 与 R05 共用） |
| `Progression/Progression.cs` | `Core/MutationRuntime.cs` + `Persistence/` | 经验、等级、三选一、黑雾等级解锁、存档 |
| `Progression/ProgressionUi.cs` | `UI/` | 经验环、词条侧栏、三选一窗口 |

`FactorHooks` 之所以拆成多个 `partial`，是因为它按类别装的就是那一组因子的补丁；
`partial` 是编译期合并，**不改变任何 IL**。

---

## 3. 因子 → 安装器 → 文件

黑雾 6 条（按最高进化等级解锁）：

| 等级 | 因子 | 安装器 | 文件 |
|---|---|---|---|
| 1 | C15 超频突袭 | `InstallRaiders` | `Factors/CombatFactors.cs` |
| 5 | C06 临界自爆 | `InstallDetonation` | `Factors/CombatFactors.cs` |
| 5 | C10 超视距 | `InstallOverwatch` | `Factors/CombatFactors.cs` |
| 10 | C04 相位屏障 | `InstallBarrier` | `Factors/CombatFactors.cs` |
| 10 | C19 隐匿行军 | `InstallUnseen` | `Factors/CombatFactors.cs` |
| 15 | R03 时间压力 | `InstallCountdown` | `Factors/RuleFactors.cs` |

伊卡洛斯 12 条（每 3 级三选一，**数组顺序 = 存档位图索引**）：

| 索引 | 因子 | 安装器 | 文件 |
|---|---|---|---|
| 0 | E01 贫矿协议 | `InstallLeanVeins` | `Factors/EconomyFactors.cs` |
| 1 | L01 物流迟滞 | `InstallLogistics` | `Factors/LogisticsFactors.cs` |
| 2 | L02 电网超频 | `InstallGrid` | `Factors/LogisticsFactors.cs` |
| 3 | L03 燃料饥荒 | `InstallFuelFamine` | `Factors/LogisticsFactors.cs` |
| 4 | M01 星图迷雾 | `InstallStarFog` | `Factors/MechaFactors.cs` |
| 5 | M02 短视 | `InstallMyopia` | `Factors/MechaFactors.cs` |
| 6 | M03 机甲过载 | `InstallOverdrive` | `Factors/MechaFactors.cs` |
| 7 | M05 双刃剑 | `InstallDoubleEdged` | `Factors/MechaFactors.cs` |
| 8 | P02 永夜 | `InstallNight` | `Factors/EnvironmentFactors.cs` |
| 9 | P07 恒星耀斑 | `InstallFlare` | `Factors/EnvironmentFactors.cs` |
| 10 | R05 轨道补给 | `InstallSupply` | `Supply/SupplyCapsule.cs` |
| 11 | P06 潮汐锁定（草案） | `InstallTidal` | `Factors/EnvironmentFactors.cs` |

维护注意：

- `Catalog.Icarus` 的**数组顺序就是存档里 `acquired` 位图的位序**，调整顺序会让老存档的词条错位。
  要加新词条请**追加到末尾**（上限等级会随可用词条数自动重算：`(可用数 - 3 + 1) * 3`）。
- P06 是否进奖励池由配置 `Draft/AllowDraftP06` 控制；关闭时上限 27 级，开启后 30 级。
- `Catalog.Names` 里保留 40 条的名称，未接入的 22 条只有名字没有实现。

---

## 4. 构建与打包

```powershell
# 只构建
powershell -NoProfile -ExecutionPolicy Bypass -File Dot-DSPMutators\build.ps1

# 构建并打成与原 0.2.0 一致的扁平包（manifest.json / icon.png / README.md / DSPMutators.dll 在根）
powershell -NoProfile -ExecutionPolicy Bypass -File Dot-DSPMutators\build.ps1 -Package
```

- 离线：`nuget.config` 已清空在线源，`build.ps1` 把 `NUGET_PACKAGES` 指向 `..\tools\nuget-packages`，
  .NET SDK 用 `..\tools\dotnet-sdk`（也可用系统 `dotnet`）。
- 引用优先级：本机已安装的游戏（`DSPGAME_Data\Managed` + `BepInEx\core`）→ 工作区快照
  （`..\tools\refs` + `..\tools\bepinex-lib`）。设 `DSP_GAME_DIR` 可覆盖游戏路径。
- 目标框架 net472（与原版一致：`mscorlib 4.0.0.0`、`System.Core 4.0.0.0`）。
- 确定性构建：`Deterministic=true`，连续两次 `-t:Rebuild` 的产物字节完全一致
  （SHA256 `5F4F8C94CD9D6EDE32B87A40134FF17B686006FB16B949AD7B03A303C7DFADA8`）。

---

## 5. 等价性核验结果

### 5.1 程序集级

| 项目 | 原版 | 重建 |
|---|---|---|
| 程序集名 / 版本 | `DSPMutators` / `0.2.0.0` | 一致 |
| AssemblyReference | 9 个（mscorlib、System.Core、Assembly-CSharp、UnityEngine.CoreModule、UnityEngine.UI、UnityEngine.TextRenderingModule、UnityEngine.UIModule、BepInEx 5.4.17.0、0Harmony 2.5.5.0） | 9 个，完全一致 |
| 程序集特性 | `CompilationRelaxations(8)`、`RuntimeCompatibility`、`Debuggable(2)` | 一致 |
| 模块特性 | `RefSafetyRules(11)` | 一致 |
| `[BepInPlugin]` / `[BepInDependency]` | 有 | 有（`SoftDependency`） |

### 5.2 成员 / IL 级（`tools\ilcompare`）

```
共有类型=28（A=35, B=35），逐条比较 IL 的共有方法=242
ASSEMBLY_MATCHED=1   TYPES_ONLY_A=7   TYPES_ONLY_B=7
TYPE_ATTR_DIFF=0     SIGNATURE_DIFF=0   RESOURCE_DIFF=0   ERRORS=0
FIELD_DIFF=18        METHOD_ONLY_A=4  METHOD_ONLY_B=5
IL_DIFF=44           ATTR_DIFF=3
```

这些计数的来源已逐条核对，全部是**编译器生成物**：

- `TYPES_ONLY`：`<>c__DisplayClass17_0`、`<NightSunDir>d__55` 这类闭包/迭代器类。类名里的序号由成员在
  类型内的声明次序决定，文件拆分改变了顺序，因此编号从 `d__55` 变成 `d__66`——同一角色、不同编号。
- `FIELD_DIFF` / `METHOD_ONLY` / `ATTR_DIFF`：`<>9__52_0`、`<Absorb>b__52_0`、`IteratorStateMachineAttribute(d__55)`
  等，同样只是把上面的编号写进了名字。
- `IL_DIFF`：`ldsfld <>O::<0>__TidalFactor` → `<3>__TidalFactor` 这类引用改名；以及少数
  `brtrue`/`brfalse` + 两块交换、临时变量槽位不同的**等价重排**（`tools\ilcompare\README.md`
  已把这两类列为已知误报）。

### 5.3 源码级（把重建产物反编译回来，与原版反编译结果逐行比）

```
原版 2971 行 / 重建 2983 行；差异 5 行（0.17%）
```

唯一一处差异在 `Progression.ReleaseWorld()` 尾部：重建版多一个临时变量，赋值对象与顺序完全相同。

```
原版:  Catalog.Factor[] pendingChoices = (IcarusFactors = array);  PendingChoices = pendingChoices;
重建:  Catalog.Factor[] array3 = array;  array = (IcarusFactors = array3);  PendingChoices = array;
```

这是编译器版本对「链式赋值到属性」的临时变量处理不同，行为一致。

**复验方式**（任何改动后都能重跑）：

```powershell
$env:DOTNET_ROLL_FORWARD='Major'
& tools\ilcompare\bin\Release\net9.0\ilcompare.exe Dot-DSPMutators\DSPMutators.dll Dot-DSPMutators\bin\Release\DSPMutators.dll
# 源码级：把 bin\Release\DSPMutators.dll 连同游戏 Managed + BepInEx 引用放进一个目录，再
& tools\decomp\bin\Debug\net9.0\decomp.exe <该目录>\DSPMutators.dll - _analysis\rebuilt.cs
```

---

## 6. 与设计文档的差异

设计文档（`..\docs\戴森球计划-异变协议-设计方案.md`）描述的是 40 条因子的完整方案，0.2.0 只落地了
成长与解锁这一层。差异如下（**按实际实现重建，未按文档补写**）：

| 文档 | 0.2.0 实际 | 说明 |
|---|---|---|
| 40 条因子 | 18 条 | 黑雾 6 + 伊卡洛斯 12；其余 22 条只在 `Catalog.Names` 留名 |
| §5.6 `.dsv` 尾块（`CMUT` + CRC32） | `GameHistoryData.SetFeatureValue` 四个负 ID 槽（-2046010001..4） | 随存档天然持久化，不用改存档文件；也避开了 `JsonUtility` 丢嵌套 `List` 的坑 |
| §5.7 CommonAPI 本地化（`CM_NAME_E01` 等） | 中文硬编码 + 运行时挑含中文字形的字体 | 因此本 MOD **不依赖 CommonAPI**（程序集引用里没有它） |
| §5.1 `World/AnchorRegistry` 对账 | 补给舱以植被实体存在，无需锚点对账 | 实体随存读档自动走原版序列化 |
| §2 三种模式 / 威胁预算 / 失败条件 | 未实现 | 只有成长与解锁 |
| §5.2 Scheduler（1 Hz / 0.2 Hz） | 直接挂 `GameLogic.LogicFrame` + 插件 `Update` | 黑雾等级每 60 tick 扫一次 |

以下与文档**一致**并已核对到常量级：C15 移速 +50% / 间隔 -20% / 新单位生命 -20%；C06 2 米、30% 最大生命；
C10 射程 +50% / 索敌 +100%；C04 护盾 100+等级×50、5 秒、可被高爆发击穿；C19 隐藏威胁与袭击提示；
R03 ×3；E01 采集 -50% + 每 5 分钟补给；L02 发电 +50% + 每 10 分钟跳闸 30 秒；L03 容量 ×2 / 消耗 ×2；
M02 炮塔射程 -30% / 索敌 -50% / 机甲射程 -30%；M03 能量上限 ×2 / 回复减半；M05 双向 ×2；
P02 光伏归零 + 永夜；P06 自转 ×3 / 公转 ×2；P07 容量 ×2 + 每 45 分钟耀斑 30 秒（每秒 5% 最大生命）；
R05 每 2 分钟补给；经验 100/科研、5/击杀、每级 +35、3 级起每 3 级三选一。

---

## 7. 阅读提示

- 局部变量名 `num` / `num2` / `flag` 是反编译产物（IL 里没有局部变量名），含义可自由重命名，不影响行为。
- 文件头、安装器上方的中文注释是重建时按设计文档补的，原始产物里没有（注释不进编译结果）。
- `FactorHooks.Installers` 是唯一入口表：`词条 ID → 安装方法`。要加新词条，在这里登记并在对应
  `Factors/*.cs` 里写安装器即可。
- 每个词条一个独立 Harmony 实例（`dot.dsp.mutators.<ID>`），失败只影响该词条，并在日志里报出来。
- 热路径（`ScaleReads` / `PatchReaders` 生成的转译器）只读字段、不加锁；需要主线程副作用的
  （C06 自爆伤害、R05 补给投放）都排队到 `GameLogic.LogicFrame`。

## 8. 重建中看到的既有问题（原样保留，未改动）

- `Progression.QueueKill()` 里 `(int)lastCaster.type == 0` 写了两次。`ETargetType` 中 `None` 与
  `Entity` 同为 0，因此这是冗余而非错误（实际条件 = 玩家击杀，或 `id>0` 且目标为实体/舰船），
  推测是删掉过某个目标类型后留下的。
- `FactorHooks.ScaleReads()` 对 `int` 字段只接受倍率 `0.8`（攻击间隔），否则抛异常；这是刻意的防御，
  防止以后把倍率误用到不支持的字段类型上。

---

## 9. 后续开发（0.3.0）

本文件记录的是「从 0.2.0 编译产物还原源码」这一步。完成还原后，在同一份源码上继续实现了设计清单里
剩余的 22 条因子，全部 40 条已在游戏 0.10.35.29462 上完成全量挂载回归（40/40、0 补丁失败）。
逐轮实现细节、验证数据与已知偏差见仓库根目录的 [DEVLOG.md](DEVLOG.md)。
