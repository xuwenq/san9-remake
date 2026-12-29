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
