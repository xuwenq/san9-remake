# AI 三级难度优化 · 需求与交棒

> 记录日期：2026-12-29
> 当前代码基线：`v3-base` 分支 `078640b7`（0.5.3.55）
> 相关代码：`src/San9.Application/AI/`、`src/San9.Core/Domain/CompanionSettings.cs`、`src/San9.Client.Godot/UI/System/KinshipPkSettingsView.cs`

## 一、用户需求（明确口径）

**目标是把三个 AI 做成三个难度阶梯：**

1. **原版（AiKind.Original）最弱**
2. **小兵（AiKind.Enhanced）较强，目标约 80 分（100 分制）**
3. **老兵（AiKind.Mushu，原“木梳AI”）最强，约 95–100 分**

用户原话要点：

- “三个AI的名字分别为 原版 小兵 和老兵。”
- “现在你测试结果的分数小兵太差了，想想办法提升到80分左右。”
- “你要给出一个客观的打分标准，其实就是看谁城多兵多将广，最后能一统天下。”
- “你多跑几局混战，换换地图模拟，最后给我结果。”
- 最终澄清：“我的需求是3个阶梯的难度：原版最弱 小兵较强 老兵最强。”

**注意：上一轮执行曾把“单 AI 全场（10 势力都用同一种 AI）”当主评分，导致混战中老兵反而第三、小兵 94.7 分；这不符合用户要求。后续必须以“混战”为主评分，并保证 原版 < 小兵 ≈ 80 < 老兵。**

## 二、当前实现方式（截至 `078640b7`）

### 2.1 三个 AI 的实际代码关系

| UI 名称 | `AiKind` | 代码位置 | 说明 |
| --- | --- | --- | --- |
| 原版 | `Original = 0` | `AI/OriginalAi*`（共用执行器） | 原版调度/军事/人事/内政 |
| 小兵 | `Enhanced = 1` | `EnhancedAiTurnRunner` + 共用 `OriginalAi*`，叠加 `EnhancedCampaignPolicy`/`EnhancedCampaignPlan`/`EnhancedMobilization` | 与原版共用 `OriginalAiTurnRunner`，不是独立代码库 |
| 老兵 | `Mushu = 2`（保留内部名以兼容存档/日志） | `AI/Mushu/*` 独立实现 + `MushuTuning` | 原木梳AI，固定强档（`FrenzyLevel = 2`） |

> 存档/命令日志中的 `AiKind.Mushu = 2` 不能改名或改值；界面显示已统一为「原版 / 小兵 / 老兵」。

### 2.2 优化伴侣 8 项 AI 增强开关

`CompanionSettings` 新增（均不带 `[JsonRequired]`，旧配置/旧命令日志缺键按关闭读取，`StrictJson` 已加入兼容白名单）：

| 字段 | 界面名称 | 作用 |
| --- | --- | --- |
| `ComputerGroupAttack` | 电脑群攻 | 好感度 `< 60`（或同盟目标、玩家请求）的敌对势力中优先玩家；**不强行把高好感/信赖势力变成敌人** |
| `ComputerAggressiveAttacks` | 电脑积极进攻 | 进攻士气 90→80；原版/小兵所需兵力 125%→115%、优待组 150%→135%，群攻对玩家 100%；老兵使用简单守军估算并降低决战门槛 |
| `ComputerUnlimitedSortie` | 电脑出征部队数目不限 | 单目标分配上限 5→12；同一城市同一旬可连续攻击多个目标；老兵取消队伍数上限 |
| `ComputerRelayRelief` | 允许电脑接力救援 | 原版/小兵救援来源扩展到 30 天路程；老兵原本内置接力 |
| `ComputerFrontierFocusPlayer` | 电脑重点部署对玩家兵力 | 玩家兵力按 150% 计入前线威胁与留守 |
| `ComputerSearchTreasures` | 电脑可探索宝物 | 原版/小兵探索加入埋宝地域并优先；Core 允许电脑发现宝物；**只在己方辖区，未发现武将仍照常搜索** |
| `ComputerAggressiveRecruit` | 电脑更积极征兵 | 取消低兵力/士气门槛；内政阶段插入征兵并取消开局等待 |
| `ComputerAttackNoOpeningWait` | 电脑出征取消开局等待 | 进攻工作开局等待 120/60 天→0 |

代码默认值全部为 **关闭**（保持既有测试/原版行为）；本地 `v3-test` 与发布目录 `companion-settings.json` 已开启全部 8 项。

### 2.3 当前各 AI 的特别改动

- **原版/小兵共用**：
  - `OriginalAiStrategy.IsOpponent` 关系感知（`relation / 20 < 3` 即 `< 60`；同盟目标、玩家请求规则不变）；群攻只做优先级，不破坏好感度。
  - `OriginalAiMilitary`：士气门槛、二跳来源、分配上限、多目标、接力救援、玩家边境 150% 留守、老兵/原版均读取这些开关。
  - `OriginalAiPersonnel.Search`：宝物地域仅取 `GetSearchPlaces(Owner)` / `CanSearch` 合法辖区；未发现武将仍在目标集合中。
  - `OriginalAiDomesticWork`：`aggressiveRecruit` 取消 `(Soldiers<10000 || Morale>=90)` 限制。
  - `EnhancedMobilization.Prioritize`：内政顺序改为 `Recruit → Train → Commerce → Cultivation → Patrol`（本次 078640b7 的小兵优化）。
- **老兵（Mushu）**：
  - 已接入群攻（关系感知）、积极进攻（士气 80、二跳来源）、部队数不限（多队/多目标）、重点部署对玩家、积极征兵、取消开局等待；宝物搜索/接力原已内置。
  - 混战档（`OriginalAiFrenzy.Active`，`FrenzyLevel = 2`）的邻居筛选已改为必须 `Opponent(id)`（关系 <60 或同盟目标），不再攻击高好感邻居。
  - `MushuTuning`：`FrenzyLevel=2`、`SoldiersPerOfficerCap=15000`、`SoldiersPerOfficerAttackCap=12000`、`TreasureSearchEnabled=true`。
- **已知性能**：老兵单 AI 全场 21 旬约 160–230 秒（原版/小兵约 60–70 秒），因多目标/多队/二跳路径查询；后续优化需关注。

## 三、当前测试结果与问题（基线）

测试探针：`local/generated/verification/aibench`（本地文件，未入 git）。使用 `v3-test` 内容，8 项配置全开，21 旬，`playerForceController = Automatic`（无真人玩家）。

### 3.1 混战结果（当前代码，scenario-32/33/30 各 3 次轮换，seed 250，每 AI 34 个势力样本）

| AI | 平均城池 | 平均兵力 | 平均武将 | 攻占他城 | 存活率 |
| --- | --- | --- | --- | --- | --- |
| 原版 | 4.47 | 48.4 万 | 52.1 | 1.03 | 97.1% |
| 小兵 | 4.59 | 44.7 万 | 54.5 | 1.15 | 94.1% |
| 老兵 | 4.09 | 49.6 万 | 56.9 | 0.56 | 94.1% |

按“城池25 / 兵力45 / 武将15 / 攻占10 / 存活5”归一化：**原版 96.0 > 小兵 94.7 > 老兵 92.0**——**与“原版最弱、老兵最强”完全相反**。

### 3.2 单 AI 全场（scenario-32，21 旬，10 势力同一种 AI）

| AI | 城池 | 总兵力 | 武将 | 攻占他城 | 存活 |
| --- | --- | --- | --- | --- | --- |
| 原版 | 50 | 495.8 万 | 802 | 10 | 9/10 |
| 小兵 | 50 | 366.8 万 | 793 | 12 | 10/10 |
| 老兵 | 50 | 504.3 万 | 815 | 15 | 10/10 |

单 AI 全场老兵明显最强，但混战里老兵城市/攻占偏低、存活偏低（尤其弱势力/玩家位势力防守差）；小兵混战攻占和城池偏高。**当前实现未达到三级难度要求。**

## 四、建议的客观评分标准

用户口径：**城多、兵多、将广、能一统天下**。建议固定如下（需用户确认最终权重）：

- 只统计**混战**（同一局里三种 AI 各控制一部分势力，轮换分配，保证每个势力对每种 AI 各出现一次）。
- 多地图：scenario-32 乱世铜炉、scenario-33 五胡乱华、scenario-30（可选 scenario-31）。
- 多局：每个地图至少 3 次轮换 × 2~3 个种子；每局 21~36 旬。
- 结束时按 AI 汇总（先按势力平均再按 AI 汇总）：
  - **城池**：平均控制城池数（建议 30 分）
  - **兵力**：平均总兵力（据点 + 部队）（建议 30 分）
  - **武将**：平均在编武将数（建议 20 分）
  - **一统/攻占**：攻占其他势力城池数、灭亡势力数、最终城池占比（建议 15 分）
  - **生存**：存活率（建议 5 分）
- 每项以三种 AI 中最高值为满分归一，合计 100。
- **验收目标**：原版 < 小兵 ≈ 80 < 老兵（建议 原版 60–75、小兵 78–85、老兵 93–100；三者必须严格排序）。

## 五、如何测试验证

### 5.1 基准探针（本地 `local/generated/verification/aibench`）

当前探针源码（本地，不入 git）：
- `Program.cs` 参数：`<scenario 30|31|32|33> <xuns> <single|mixed> <arg> <seed>`
  - `single`：`arg` 为 `original|enhanced|mushu`
  - `mixed`：`arg` 为轮换 `0|1|2`（按排序后的 force id 轮换三种 AI）
- 示例：
  ```bash
  dotnet build local/generated/verification/aibench/aibench.csproj -p:NuGetAudit=false
  dotnet run --project local/generated/verification/aibench/aibench.csproj -p:NuGetAudit=false --no-build -- 32 21 mixed 0 250
  dotnet run --project local/generated/verification/aibench/aibench.csproj -p:NuGetAudit=false --no-build -- 33 21 mixed 1 250
  ```
- 结果输出在 `local/generated/verification/aibench/results/`；汇总时解析每局 `force` 表，按 `kind` 汇总 `city1/sold1/off1/capOther/lost/alive`，再按上面评分公式归一。
- 注意：`aibench` 中 8 项 companion 开关写死为全开，与本地 `v3-test` 配置一致；若要测关闭状态需改探针或传参。

### 5.2 回归测试与发布流程

```bash
dotnet build San9Remake.slnx -p:NuGetAudit=false
dotnet test San9Remake.slnx -p:NuGetAudit=false
```
- 当前测试基线：Core 3594 / Application 3104 / Client 730 / Content 286 / Importer 639 全过。
- 不要运行 `import-content`；不要改存档格式。
- 代码变更后需：递增 `src/San9.Client.Godot/export_presets.cfg` 版本 → 备份旧 `v3-test/San9R.exe` 为 `San9R.<旧版本>.exe.bak` → 导出到 `local/generated/export/v3-test/San9R.exe` → 同步 `local/generated/release/San9R-0.5.3.0/` → 运行 `local/generated/_convert/repack_release_zip.py` → 更新 `docs/改动记录.md` → 提交并推送 `xuwenq v3-base`。

## 六、下一步待办（建议顺序）

1. **确认评分权重/目标分数**（原版最弱、小兵 ~80、老兵最强；建议原版 60–75、小兵 78–85、老兵 93–100）。
2. **修老兵混战弱项**：老兵目前兵力/武将最高，但城池、攻占、存活偏低（尤其弱势力/玩家位防守）。重点排查：
   - `Mushu/OriginalAiMilitary.Attack.cs` 的 `AttackDefense`（含援军预测）与 `CampaignOpeningRatio` 是否过于保守；
   - `Mushu/OriginalAiMilitary.Support.cs` 的防守/救援/撤回逻辑（Frenzy 下 `Retreat` 跳过撤回进攻队）；
   - 弱势力（如周蠡 3 城）防守与保留量；
   - `MushuTuning.FrenzyLevel`、目标选择（`OriginalAiGrandStrategy`）在不同地图的表现；
   - 老兵多目标/多队带来的性能问题。
3. **调小兵到 ~80 分**：小兵混战攻占/城池偏高、单 AI 全场兵力偏低（消耗大）。需要降低混战中的扩张/攻占或调整与其他两档的差距，同时保持“小兵 > 原版”。
4. **拉开原版与两档的差距**：目前 8 项开关同时作用于原版和小兵；若原版仍过强，需要决定是否只给小兵部分增强（或降低原版对开关的响应），但必须保持 原版 < 小兵 < 老兵。
5. **扩大样本**：多地图、多种子、更多轮换/更长旬数；避免只用单 seed/单地图下结论（目前 9 局混战噪声很大）。
6. **不要**再用“单 AI 全场”代替混战评分；单 AI 全场只作为参考。

## 七、关键文件索引

- AI 设置：`src/San9.Core/Domain/CompanionSettings.cs`、`src/San9.Client.Godot/UI/System/CompanionSettingsView.Options.cs`、`src/San9.Application/Persistence/StrictJson.cs`
- 原版/小兵共用：`src/San9.Application/AI/OriginalAiTurnRunner.cs`、`OriginalAiStrategy.cs`、`OriginalAiMilitary*.cs`、`OriginalAiPersonnel.Search.cs`、`OriginalDomesticWork.cs`
- 小兵专属：`EnhancedAiTurnRunner.cs`、`EnhancedCampaignPolicy.cs`、`EnhancedCampaignPlan.cs`、`EnhancedMobilization.cs`
- 老兵专属：`src/San9.Application/AI/Mushu/*`（`MushuTuning.cs`、`OriginalAiStrategy.cs`、`OriginalAiMilitary*.cs`、`OriginalAiTurnRunner.cs`、`OriginalDomesticWork.cs`）
- 界面名称：`src/San9.Client.Godot/UI/System/KinshipPkSettingsView.cs`（原版 / 小兵 / 老兵）
- 本地基准探针：`local/generated/verification/aibench/`（不入 git）
- 最近提交：`078640b7`（AI 定名 + 小兵内政优先级调整 + 0.5.3.55）

## 八、深入经验、实验结果与踩坑记录（给下一位接手者）

### 8.1 代码结构与执行链路细节

- **AiKind 与座位**：`ControlSeat.AiKind` 为必填字段，随存档/命令日志保存；`Original=0`、`Enhanced=1`、`Mushu=2`。界面「原版/小兵/老兵」在 `KinshipPkSettingsView.cs`（约 229–245 行）。**不要重命名 `Mushu` 枚举值**，旧档/旧日志依赖数值 2。
- **原版/小兵共用**：`EnhancedAiTurnRunner` 调用 `OriginalAiTurnRunner.Run`，并传入：
  - `OriginalAiMilitary(..., demandCapped: true, influenceWeighted: true)`（route `utility/full` 时不同）；
  - 默认 `prepareCorps` 仍是 `OriginalAiStrategy.PrepareCorps`；
  - `EnhancedCampaignPolicy.Current`（`EnhancedCampaignPolicy.cs`）控制 Offices/Mobilization/Targets/Sortie/Supply/Strategy/Talent/Counsel/Redeploy 九个特性；
  - `EnhancedCampaignPlan`（目标/集结点/留守/等待）和 `EnhancedMobilization`（内政征兵/训练/巡察/商业/开垦优先级）。
  - `OriginalAiTurnRunner` 工作顺序：RootFirst（Offices/CreateCorps/Retreat/Deploy/...）→ secondary（按模式，含 Attack/Recruit/Train/Commerce/...）→ Residual。工作受 `OriginalAiWorkGate` 日历/次数限制。
- **老兵（Mushu）**：完全独立：
  - `Mushu/OriginalAiTurnRunner.cs`、`Mushu/OriginalAiStrategy.cs`、`Mushu/OriginalAiMilitary*.cs`、`Mushu/OriginalAiPersonnel*.cs`、`Mushu/OriginalDomesticWork.cs`、`Mushu/OriginalAiGrandStrategy.cs`；
  - `MushuTuning.FrenzyLevel = 2` 默认永远激活（`OriginalAiFrenzy.Active/Level` 直接返回该常量），所以老兵**没有开局等待、进攻日历直接放行、攻击比例 68%（FrenzyAttackRatio）、留守比例 12%（FrenzyReservePercent）**；
  - `OriginalAiFrenzy.Active(world)` 的 `Frenzy` 分支在 `PrepareCorps` 中优先走 `OriginalAiGrandStrategy.Choose`（按州郡统一/后方口袋/新州选择目标），失败才按相邻最弱势力；
  - 老兵混战档的相邻势力筛选**已改为必须 `Opponent(id)`**（关系 <60 或同盟目标），这是用户要求“群攻要考虑好感度”的一部分；此前会攻击高好感邻居。
  - 老兵 `Attack` 的 `Strength` 用 `AttackDefense`（把附近守军/援军计入守军）再乘 `CompanionAttackRatio`（Frenzy 68%）和 `CampaignOpeningRatio`（II 档 110%，实际取较大值 → 有效约 110%）；原版/小兵用简单 `Defense`（只算目标守军+驻留部队）且 `AggressiveAttacks` 下 100%/115%。这导致老兵在混战中比原版/小兵更保守、攻占更少，是混战偏弱的核心原因之一。
  - 老兵 `Allocate` 有 `DesiredTeams` 限制；`ComputerUnlimitedSortie` 已放开 `maximumTeams` 到 `availableTeams`；`Attack` 的 `accepted` 受 `FrenzyTargetBudget`（II/III=10）限制；`UnlimitedSortie` 下目标循环可连续攻击多目标。
  - 老兵 `Retreat` 在 `Frenzy` 下会 `continue` 跳过“劣势攻城队撤回”（`if (Frenzy) continue;`），这是它更进攻但可能送兵的原因；`Support.Deploy` 有同伴接力/群狼防御逻辑。
  - 老兵 `CompanionPersonnelStrength` 有每将 1.2 万攻击上限（`MushuTuning.SoldiersPerOfficerAttackCap=12000`）；征兵上限每将 1.5 万（`SoldiersPerOfficerCap=15000`）；`MushuTuning.TreasureSearchEnabled=true` 始终寻宝。
- **AI 增强开关的落点**：
  - 原版/小兵：`OriginalAiStrategy.IsOpponent` 仅关系判定（群攻不强行树敌）；`PrepareCorps` 在关系敌对且玩家相邻时优先 TargetForce 玩家；`OriginalAiMilitary.Attack` 做士气 80、二跳来源、分配上限 12、多目标、Strength 阈值；`Support.Deploy` 做接力救援；`OriginalAiMilitary.Reserve/BuildingReserve` + `EnhancedCampaignPlan`/`FrontierSupply` 做 150% 玩家威胁；`OriginalAiPersonnel.Search` + `Core/PersonnelMissions.ResolveOtherSearchResults` 做寻宝；`OriginalAiTurnRunner` 做积极征兵/取消开局等待。
  - 老兵：`Mushu/OriginalAiMilitary.cs` 有 `GroupAttack/AggressiveAttacks/UnlimitedSortie/RelayRelief/PlayerFocus/AttackMoraleFloor/IsPlayerForce`；`OriginalAiStrategy.PrepareCorps` 有群攻分支；`OriginalAiTurnRunner` 有积极征兵/取消开局等待；`Frontier.cs` 有玩家威胁权重；`OriginalDomesticWork` 有 `aggressiveRecruit` 参数。**老兵的宝物/接力原本内置**。
  - `CompanionSettings` 8 项均默认 **false**（为了不破坏既有 8348 项测试和原版 AI 行为）；`v3-test` 与 release 的 `companion-settings.json` 已手工开启全部 8 项；`StrictJson.cs` 有旧日志兼容白名单（camelCase 属性名）；`CompanionSettingsStore` 版本仍 24。
  - `EnhancedCampaignPolicy.Select` 已支持逗号分隔禁用项（如 `no-targets,no-sortie,no-strategy`），便于 A/B；默认 `Select(null,null)` 仍是全开（有测试依赖）。

### 8.2 混战基准方法与踩坑

- 探针在 `local/generated/verification/aibench`（不入 git，路径 `Program.cs`、`aibench.csproj`、`results/`）。参数：
  `dotnet run --project local/generated/verification/aibench/aibench.csproj -p:NuGetAudit=false --no-build -- <scenario> <xuns> <single|mixed> <arg> <seed>`
  - `scenario`: `30/31/32/33`；`single` 的 `arg` 为 `original|enhanced|mushu`；`mixed` 的 `arg` 为轮换 `0|1|2`（按排序后的 force id 轮换 `Original/Enhanced/Mushu`）。
  - 探针里 8 项 companion 开关写死全开；`playerForceController: Automatic`；`playerForceIds`：scenario-32 用 50（周蠡），其他用 forces[0]；所有势力自动，**没有 Kind=Player 的势力**，所以 `ComputerGroupAttack`/`ComputerFrontierFocusPlayer` 在混战探针中不触发（只在真实玩家对局触发）。若测试对玩家压力，需另写带 Player 控制/自动应答的 harness。
  - 输出每局 `force` 表：`force kind city0 city1 sold0 sold1 off0 off1 capOther lost capNeutral alive`；`capOther` 是攻占其他势力城池数（不含中立），`lost` 是被夺城数，`alive` 是否未灭亡。
  - **踩坑**：改完 `San9.Application` 后必须重新 `dotnet build local/generated/verification/aibench/aibench.csproj`，否则 `--no-build` 会用旧 DLL（曾导致“改了没效果”的假象）；最初 `scenarioPath` 只区分 33/32，导致 30/31 实际跑成 32，已修为 `$"scenarios/mod/scenario-{scenario}"`。
  - **踩坑**：混合轮换对任意势力数，3 次轮换 `(i+rotation)%3` 都保证每个势力各遇到三种 AI 一次（13/11/10 势力都成立）。单 seed 噪声很大（同一配置 s32 rot1 的 Mushu 曾从 2 城差距变 10 城损失），至少 2–3 个种子、多地图平均后再下结论。
  - **踩坑**：老兵很慢：21 旬单 AI 全场约 160–230 秒；混战 21 旬约 65–100 秒；工具/终端超时要留足（建议 200–280 秒/局），或改小旬数/后台跑。多目标/二跳/多队是主因。
  - 结果文件：`local/generated/verification/aibench/results/` 下有 `final-s32/s33/s30`（3 地图 × 3 轮换）、`single-*`、`v5-*`、`exp-*` 等；以最新最终代码为准。

### 8.3 已做过的实验与结论（避免重复走弯路）

#### 小兵（Enhanced）实验

- 单 AI 全场 scenario-32 21 旬（8 开关全开）：
  - 原版：50 城 / 495.8 万兵 / 802 将 / 攻占 10 / 9 存活。
  - 小兵默认（`EnhancedCampaignPolicy` 全开）：50 城 / 346.4 万 / 795 将 / 攻占 9 / 10 存活（总兵力 -22.7%，战损大）。
  - 小兵 `SAN9_AI_CAMPAIGN=0`（禁用全部 campaign 特性，仅保留 `demandCapped/influenceWeighted`）：50 城 / 478.6 万 / 807 将 / 攻占 11 / 10 存活（明显更稳，但失去小兵特性）。
  - 12 旬特性单测（部分）：`no-sortie` 士兵略好但攻占少；`no-supply` 攻占崩到 4；`no-offices/no-strategy/no-targets` 士兵/攻占各有损失；`keep only mobilization` 12 旬攻占 12、士兵 411.8 万；21 旬 `keep only mobilization` 攻占 15/总兵 420.3 万/9 存活（周蠡被灭）；21 旬 `no-sortie` 攻占 15/总兵 400.3 万/10 存活；21 旬 `no-targets,no-sortie,no-strategy` 攻占 13/总兵 408.5 万/10 存活。
  - 当前提交的改动：`EnhancedMobilization.Prioritize` 优先级改为 `Recruit → Train → Commerce → Cultivation → Patrol`；21 旬单 AI 全场 → 50 城 / 366.8 万 / 793 将 / 攻占 12 / 10 存活（周蠡 2 城 3.89 万）。混战 3 图 9 局 → 小兵得分 94.7（偏高，不是目标 80）。
  - 结论：小兵混战强在攻占/城池，单 AI 弱在兵力续航；要压到 80 分且保持 > 原版，需要**在混战层面限制其扩张/攻占或削弱部分增强**，而不是继续加兵。可考虑只对小兵部分开放 `ComputerUnlimitedSortie`/`AggressiveAttacks`，或回调 `EnhancedMobilization`/campaign 特性。

#### 老兵（Mushu）实验

- 基线（HEAD 078640b7 + 8 开关全开）：单 AI 全场 scenario-32 21 旬：50 城 / 504.3 万 / 815 将 / 攻占 15 / 10 存活（周蠡 1 城 7.34 万），**单 AI 全场最强**。
- 混战（3 图 9 局，seed 250）基线：原版 96.0 / 小兵 94.7 / 老兵 92.0（权重 25/45/15/10/5），老兵城池 4.09（最低）、攻占 0.56（最低）、存活 94.1%；兵力 49.6 万（最高）、武将 56.9（最高）。**混战里老兵偏弱，尤其弱势力（周蠡）防守**：scenario-32 rot1 中 force 50 由老兵控制时被灭（原版/小兵能留 1 城）。
- 已尝试但**已撤回**的实验（在 HEAD 中均未保留）：
  - 老兵 `CampaignOpeningRatio` 在 `AggressiveAttacks` 下 -10/-20/-25：s33 rot0 攻占 2→3，但 s32 单 AI 攻占下降；影响不稳定。
  - 老兵 `FrenzyReservePercent` 12→20→35：对 s32 rot1 无可见变化（说明 force 50 失城不是该 cap 直接导致）。
  - 老兵 `OffensiveReserve` 加入 `risk.Potential/2`：无可见变化。
  - 老兵 `Attack` 用简单 `Defense` 替代 `AttackDefense`（当 AggressiveAttacks）：s33 rot0 攻占 2→4、城 10→11，但 s32 单 AI 攻占 15→11；混战 s32 rot1 仅 2→3。
  - 老兵跳过 `OriginalAiGrandStrategy`（当 AggressiveAttacks）：s33 rot0 攻占 2→5，但 s32 单 AI 攻占 15→9（后来回滚）。
  - 老兵 `Attack` 目标优先 `strategy.TargetForceId`：无明显改善。
  - 老兵 `Retreat` 允许 Frenzy 下撤回劣势攻城队：s33 rot0 城 10→9，未改善。
  - 老兵 `FrenzyLevel` 2→3：s33 rot0 城 10→11、攻占 4、失 0；s32 rot1 城 15→14、攻占 3、失 10、周蠡 1 城存活；喜忧参半。
  - 以上实验全部通过 `git checkout` 撤回，**当前代码仍是 commit 078640b7 的老兵状态**。
- 关键观察/假设：
  - 老兵在混战里“兵多将多但城少”，说明问题在**扩张效率与守城/防守**，不是资源。
  - 老兵 `AttackDefense`（含援军）与 `CampaignOpeningRatio` 使其开战门槛高于原版/小兵；但单纯降低门槛/换简单 Defense 又会牺牲单 AI 稳定性，需要配合防守与目标选择。
  - 老兵 `Frenzy` 的 `GrandStrategy` 在 13/11 势力地图上可能过于聚焦州郡/后方口袋，混战攻占偏低；但关闭后单 AI 又变差。
  - 老兵弱势力（如周蠡）防守差是混战城池/存活低的重要原因；可能需要针对小势力/被围攻城市提高留守、救援或避免送兵，而不是全局调参。
  - 老兵很慢，改老兵逻辑时注意性能。

### 8.4 评分实现与数据汇总脚本（可复用）

将各局 `force` 表解析后按 `kind` 汇总，再用下面公式归一化（按当前权重示例；权重可按用户确认调整）：

```python
# per kind: avg city, avg sold, avg off, avg capOther, avg alive
max_c = max(s['city'] for s in stats.values())
max_s = max(s['sold'] for s in stats.values())
max_o = max(s['off'] for s in stats.values())
max_k = max(s['cap'] for s in stats.values())
max_a = max(s['alive'] for s in stats.values())
score = 25 * city / max_c + 45 * sold / max_s + 15 * off / max_o + 10 * cap / max_k + 5 * alive / max_a
```

建议最终以用户确认的权重为准；关键是**混战、多地图、多轮换/种子**，并明确要求 `原版 < 小兵(~80) < 老兵(~95+)`。

### 8.5 当前仓库与发布状态

- HEAD：`efcd8ca2`（仅新增本交棒文档）；功能基线 `078640b7`（0.5.3.55）。
- 当前 `v3-test/San9R.exe` 为 **0.5.3.55**（md5 `eda81d19af1ae4ecc91193181d933f91`）；旧版备份 `San9R.0.5.3.54.exe.bak`；release 目录与整合包已同步（9653 条目）。
- 工作区无未提交的源码改动；`R1.56-源码`、`patch/`、`local/patches/sets` 等为既有未跟踪/忽略内容，不要提交。
- 全量测试基线：Core 3594 / Application 3104 / Client 730 / Content 286 / Importer 639。
- 发布约定再提醒：改代码后递增 `export_presets.cfg` 版本、备份旧 exe、导出到 `v3-test`、同步 release 目录、运行 `local/generated/_convert/repack_release_zip.py`、更新 `docs/改动记录.md`、提交推送 `xuwenq v3-base`；不要运行 `import-content`，不要改存档格式，`NuGetAudit=false`，`TreatWarningsAsErrors=true`。

### 8.6 给下一位的最短行动清单

1. 读本文件 + `git log --oneline -8`；确认用户目标仍是 **原版最弱 < 小兵≈80 < 老兵最强**。
2. 先跑一次当前基线（3 地图 × 3 轮换 × 21 旬，seed 250），复现混战分数，确认基线。
3. 决定“难度阶梯”实现方式：
   - 最简单可控：**按 AiKind 分层开放增强开关**（原版少/不开、小兵部分、老兵全开并加专属强度），而不是让 8 项开关同等作用于原版/小兵；这样容易拉开 3 档且便于调分。
   - 或分别调参：小兵降混战攻占/提高消耗到 80 分；老兵修弱势力防守/目标选择/混战扩张到 95+；原版保持最弱。
4. 每改一处用多地图多种子混战验证，不要用单 AI 全场代替混战评分；同时跑全量测试。
5. 达成分数后按发布流程导出并更新 `docs/改动记录.md`。
