using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Content.Text;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application;

public sealed partial class GameSession
{
    /// <summary>Promotion reports owed to the player; narration, not state, so it is not saved.</summary>
    private readonly List<DomainEvent> _traineeReports = [];

    internal ScenarioSessionDefinition ScenarioDefinition => _definition;
    internal San9.Application.Personnel.TraineeNamePools? TraineeNames { get; private set; }
    private bool _suppressNextStrategyOrderPrompt;

    /// <summary>
    /// Queues the promotion events a view still owes the player, and hands them over once. Drained by the HUD entry
    /// that plays the dialogues; the queue is not part of the save, because an unread speech is narration rather than
    /// state — a reload replays the record, not the conversation.
    /// </summary>
    internal void QueueTraineeReports(IReadOnlyList<DomainEvent> events)
    {
        foreach (var resolved in events)
        {
            if (!Presentation.TraineeDialogues.Consumes(resolved)) continue;
            _traineeReports.Add(resolved);
            // The xun's fixed 「请下令」 narration and a trainee speech can be queued for one boundary. The trainee
            // queue wins: otherwise the generic prompt covers the wooden speech box on screen.
            _suppressNextStrategyOrderPrompt = true;
        }
    }

    /// <summary>Takes everything queued since the last call; empty when the player already saw it.</summary>
    public IReadOnlyList<DomainEvent> TakeTraineeReports()
    {
        if (_traineeReports.Count == 0) return [];
        var taken = _traineeReports.ToArray();
        _traineeReports.Clear();
        return taken;
    }

    /// <summary>
    /// Consumes the one-boundary suppression flag for the fixed strategy order prompt. Read once by the entrance
    /// publication so a trainee speech from this xun cannot be buried under 「大人，请下令」.
    /// </summary>
    internal bool ConsumeSuppressNextStrategyOrderPrompt()
    {
        bool suppress = _suppressNextStrategyOrderPrompt;
        _suppressNextStrategyOrderPrompt = false;
        return suppress;
    }

    /// <summary>
    /// Finishes a graduation that a restored save had already marked but not converted. Restores stay deterministic;
    /// the only events replayed to the UI are the promotion's own graduation lines.
    /// </summary>
    internal void CompletePendingGraduationsOnRestore()
    {
        if (_simulation.Snapshot.Simulation.Boundary != SimulationBoundary.Stable) return;
        var events = _simulation.CompleteTraineeGraduations(id =>
            _definition.Definitions.Officers.FirstOrDefault(p => p.Id == id)?.Surname);
        if (events.Count == 0) return;
        PublishTraineeGraduations(events);
        QueueTraineeReports(events);
        HasUnsavedChanges = true;
    }

    /// <summary>
    /// The 出师 report card for a graduation the operation just performed. Graduation is the one promotion step that
    /// destroys its own subject — the record is gone and the candidate now stands in the officer list — so the name,
    /// the transparent portrait and the posting are read from the live view while the growth numbers come from the
    /// event's own summary. Null when the event does not name an officer.
    /// </summary>
    public Presentation.TraineeGraduationReport? TraineeGraduation(TraineeGraduatedEvent graduated)
    {
        ArgumentNullException.ThrowIfNull(graduated);
        // The candidate's own entry lives in the session definitions (appended the moment he appeared), so his name
        // and transparent portrait survive graduation even though neither the record nor a scenario entry remains.
        var person = Definitions.Officers.FirstOrDefault(p => p.Id == graduated.OfficerId);
        var settled = View.Settlements.FirstOrDefault(s => s.Id == graduated.SettlementId);
        var state = Snapshot.Officers.FirstOrDefault(o => o.Id == graduated.OfficerId);
        return Presentation.TraineeScreens.GraduationReport(graduated, state,
            person?.NameKey, person?.PortraitKey, settled?.NameKey, TraineeTacticCategories(), state?.MasteredCategories);
    }

    /// <summary>
    /// Tactic id -&gt; 0..8 category, from the scenario's own rules. The graduation card groups learned tactics the
    /// same way the officer detail page does; the category is rule data, not a field on the graduation event.
    /// </summary>
    public IReadOnlyDictionary<int, int> TraineeTacticCategories()
    {
        var tactics = ScenarioDefinition.Content.Military?.Tactics ?? [];
        return tactics.ToDictionary(t => t.Id, t => t.Category ?? 0);
    }


    private static readonly string[] TraineeSurnames =
        "赵 钱 孙 李 周 吴 郑 王 冯 陈 褚 卫 蒋 沈 韩 杨 朱 秦 尤 许 何 吕 施 张 孔 曹 严 华 金 魏 陶 姜 谢 邹 喻 柏 窦 章 云 潘 葛 奚 范 彭 郎 韦 鲁 马 苗 凤 花 方 俞 任 袁 柳 鲍 史 唐 薛 雷 贺 倪 汤 殷 罗 毕 郝 安 常 傅 齐 齐 伍 余 顾 孟 黄 萧 尹 姚 邵 汪 祁 毛 禹 狄 米 戴 宋 庞 熊 纪 舒 屈 项 祝 董 梁 杜 阮 蓝 闵 席 贾 江 童 颜 郭 梅 盛 林 徐 魏 邓 高 蔡 田 胡 霍 虞 万 裴 陆 翟 于 应 宗 宣 丁 邢 龚 程 邴 邱 钟 诸 费 甘 申 邾 文 廖 谭 滕 许 司马 夏侯 诸葛 公孙 皇甫 司徒 令狐 公羊 羊舌".Split(' ').Distinct(StringComparer.Ordinal).ToArray();
    private static readonly string[] TraineeMaleNames =
        "衡 肃 澄 绍 忠 定 弘 简 谦 昭 朗 宁 毅 毓 昕 睿 修 奂 章 俭 祐 照 邕 亮 恭 劭 泰 延 穆 礼 逊 达 焕 远 斌 靖 俨 恺 夷 忱 雍 迪 启 绰 邵 巽 琛 琨 琰 瑾 琮 璋 珣 瑜 环 敦 观 颖 彦 隆 宽 贞 朔 秉 谅 诠 翼 卓 纵 继 宣 珪 宏 览 瑁 顗 暄 轨 韶 翊 璠 珩 淳 攸 粲 蔚 蒙 昱 威 铎 锐 璞 伯 仲 叔 季 元 正 方 平 成 坚 康 健 义 勇 武 文 德 诚 信 敬 慎 温 廉 恕 敏 捷 雄 杰 英 荣 昌 盛 兴 显 明 光 景 晟 晖 曜 曦 晏 曼 懿 允 章勤 允恭 守正 怀仁 思齐 思贤 敬之 承业 承志 文德 文远 文恭 德明 德昭 子安 子平 子诚 子敬 士安 士衡 士元 士坚 仲明 仲恭 仲达 仲文 伯安 伯平 伯敬 伯和 叔达 叔明 季安 季和 景明 景文 景安 景仁 怀德 怀信 允文 允武 维忠 云长 元直 玄成 茂先".Split(' ');
    private static readonly string[] TraineeFemaleNames =
        "琬 琰 琳 琼 瑶 瑜 瑛 珠 璧 珮 瑗 瑾 琦 琇 嫣 娴 婉 姝 媛 媖 婕 娥 姣 娟 媚 芳 兰 蕙 芷 芸 芮 莲 薇 茹 苓 萱 英 华 韶 素 皎 曦 晏 昭 月 嘉 贞 静 惠 慧 淑 仪 容 宜 德 和 安 宁 清 雅 妙 丽 令 君 娇 绮 黛 霜 云 露 雪 韵 采 珍 珑 珊 芬 馨 蘅 荃 蓉 茜 菱 蓁 荷 苕 芙 芊 葳 芩 菁 菀 芳华 兰英 兰心 兰若 蕙心 蕙兰 芷兰 芳仪 芬芳 清芬 清兰 清扬 清漪 清和 静姝 静好 静仪 静娴 淑华 淑仪 淑容 淑英 淑惠 贞仪 贞静 婉华 婉容 婉清 婉仪 婉静 婉娴 婉贞 雅容 雅仪 雅静 雅言 令仪 令德 令容 嘉言 嘉仪 嘉宁 嘉容 柔嘉 柔仪 柔惠 温玉 佩兰 佩玉 怀瑾 握瑜 瑶华 妙仪 安容 安宁 明珠 玉英 玉华 玉仪 玉容".Split(' ');

    /// <summary>Use independent names and keep the active content catalogue as the collision list.</summary>
    public void ConfigureTraineeNames(TextCatalog texts)
    {
        ArgumentNullException.ThrowIfNull(texts);
        if (_executing || Snapshot.Simulation.Boundary != SimulationBoundary.Stable)
            throw new InvalidOperationException("Configuring trainee names requires an idle stable session.");
        var used = ScenarioDefinition.Content.OfficerCatalog.Values.Concat(Definitions.Officers)
            .Select(person => person.Name).Where(name => !string.IsNullOrWhiteSpace(name))
            .Concat(texts.Entries.Where(entry => entry.Key.StartsWith("officer.", StringComparison.Ordinal))
                .Select(entry => entry.Value))
            .ToImmutableHashSet(StringComparer.Ordinal);
        TraineeNames = new(TraineeSurnames, TraineeMaleNames, TraineeFemaleNames, used);
    }

    /// <summary>Promotion records of the running world; each force holds at most one.</summary>
    public ImmutableArray<TraineeRecord> Trainees => _simulation.Trainees;

    public void AddTrainee(TraineeRecord record)
    {
        RequireIdleForTrainees();
        _simulation.AddTrainee(record);
    }

    public void ReplaceTrainee(TraineeRecord record)
    {
        RequireIdleForTrainees();
        _simulation.ReplaceTrainee(record);
    }

    public void RemoveTrainee(int officerId)
    {
        RequireIdleForTrainees();
        _simulation.RemoveTrainee(officerId);
    }

    private void RequireIdleForTrainees()
    {
        if (_executing || Snapshot.Simulation.Boundary != SimulationBoundary.Stable || _originalAi.Continuation is not null)
            throw new InvalidOperationException("Changing promotion records requires an idle stable session.");
    }

    internal ulong TraineeRandomState(int forceId) => _simulation.TraineeRandomState(forceId);

    internal IReadOnlyList<DomainEvent> ActivateTrainees()
    {
        RequireIdleForTrainees();
        return _simulation.ActivateTrainees();
    }

    /// <summary>Runs the full trainee xun pipeline on demand; <paramref name="trace"/> is a test-only phase probe.</summary>
    internal IReadOnlyList<DomainEvent> RunTraineeXun(Action<string>? trace = null)
    {
        RequireIdleForTrainees();
        return _simulation.RunTraineeXun(trace);
    }

    /// <summary>Assigns the chosen mentor and policy to a training candidate.</summary>
    public void AssignTraineeMentor(int officerId, int mentorId, int policy)
    {
        RequireIdleForTrainees();
        _simulation.AssignTraineeMentor(officerId, mentorId, policy);
    }

    /// <summary>
    /// The promotion page for one force: stage, countdown, the candidate's own numbers, the mentor and the policy.
    /// Null means this force trains nobody right now. A force the player does not control is refused outright —
    /// the promotion is a private stream, so reading someone else's would leak their dice.
    /// </summary>
    public Personnel.TraineeOverview? Trainee(int forceId)
    {
        RequirePlayerForce(forceId);
        return Personnel.TraineePanel.Overview(Snapshot, View, ScenarioDefinition.Definitions, forceId);
    }

    /// <summary>Convenience for a single-seat session: the first player force's promotion, if any.</summary>
    public Personnel.TraineeOverview? Trainee()
    {
        var forceId = View.PlayerForceId;
        return forceId is int force ? Trainee(force) : null;
    }

    /// <summary>
    /// Who may mentor this force's candidate. The list comes from Core's own candidate rule, so the page offers
    /// exactly what <see cref="ChooseMentor"/> will accept.
    /// </summary>
    public ImmutableArray<Personnel.TraineeMentorOption> MentorChoices(int forceId)
    {
        RequirePlayerForce(forceId);
        return Personnel.TraineePanel.Mentors(Snapshot, View, forceId,
            _simulation.TraineeMentorCandidates(forceId));
    }

    /// <summary>
    /// The initial mentor conversation: pick the guide and the policy in one step. A mentor outside the candidate
    /// list — another force's officer, a captive, somebody who does not exist — is refused before anything is written.
    /// </summary>
    public void ChooseMentor(int officerId, int mentorId, int policy)
    {
        if (policy is < 0 or > 2) throw new ArgumentOutOfRangeException(nameof(policy));
        var record = RequirePlayerTrainee(officerId);
        if (!_simulation.TraineeMentorCandidates(record.ForceId).Contains(mentorId))
            throw new ArgumentException("The mentor must be a serving officer of the candidate's force.",
                nameof(mentorId));
        // Goes through the request pipeline so the decision is replayable: a command log can only carry operations.
        Apply(Request(new TraineeMentorOperation(officerId, mentorId, policy)));
    }

    /// <summary>
    /// Answers event 25. The pending menu is the authority: a project the player was not offered is refused with no
    /// roll, no write and no report, and the menu stays open for a legitimate answer.
    /// </summary>
    public TraineeTeachingOutcome ChooseTeachingProject(int officerId, int project)
    {
        RequirePlayerTrainee(officerId);
        var result = Apply(Request(new TraineeTeachingOperation(officerId, project)));
        if (result.Disposition == SessionDisposition.Rejected)
            return new(false, project, [], []);
        return new(true, project, [.. result.Events.OfType<TraineeTacticLearnedEvent>().Select(e => e.TacticId)],
            result.Events);
    }

    /// <summary>The record of a player-owned candidate, or an error when the id is unknown or not the player's.</summary>
    private TraineeRecord RequirePlayerTrainee(int officerId)
    {
        RequireIdleForTrainees();
        var record = Trainees.FirstOrDefault(t => t.OfficerId == officerId)
            ?? throw new ArgumentException("Unknown promotion candidate.", nameof(officerId));
        RequirePlayerForce(record.ForceId);
        return record;
    }

    private void RequirePlayerForce(int forceId)
    {
        if (!Snapshot.Simulation.Controls.Any(c => c.ForceId == forceId && c.Kind == ControllerKind.Player))
            throw new InvalidOperationException("Promotion belongs to a player-controlled force.");
    }

    internal IReadOnlyList<DomainEvent> RepairTraineeMentors()
    {
        RequireIdleForTrainees();
        return _simulation.RepairTraineeMentors();
    }

    /// <summary>
    /// Forces a teaching evaluation: ordinary conversation events step it, dedicated events write the extremes.
    /// Exposed so the interaction layer and tests can drive a specific evaluation without waiting for a roll.
    /// </summary>
    public IReadOnlyList<DomainEvent> SetTraineeEvaluation(int officerId, int evaluation)
    {
        RequireIdleForTrainees();
        return _simulation.SetTraineeEvaluation(officerId, evaluation);
    }

    /// <summary>Applies one ordinary evaluation step (better or worse).</summary>
    public IReadOnlyList<DomainEvent> AdjustTraineeEvaluation(int officerId, bool improve)
    {
        RequireIdleForTrainees();
        return _simulation.AdjustTraineeEvaluation(officerId, improve);
    }

    /// <summary>
    /// Debug seam used by the in-game panel: creates this force's candidate as if its discoverer had just reported
    /// one, through the same gates and the same generator the event path uses. It exists so a manual check does not
    /// have to wait for a specific battle; it consumes the candidate's own stream, so it is not a free re-roll.
    /// </summary>
    public (bool Allowed, string Status) PromotionStatus(CompanionSettings settings)
    {
        var state = Snapshot.Simulation;
        if (!state.TraineePromotionEnabled) return (false, "人才培养已关闭，请在 PK设定 → 人才与亲属 中开启。");
        if (!CanEditWorld || View.PlayerForceId is not int force) return (false, "请在玩家势力的战略阶段操作。");
        var record = Trainees.FirstOrDefault(t => t.ForceId == force);
        int count = Personnel.TraineeTriggers.Count(Snapshot, force);
        string capacity = $"小兵 {count}/{San9.Core.Domain.TraineeRecords.MaximumPerForce}　";
        if (record is null)
        {
            if (Personnel.TraineeTriggers.AtCapacity(Snapshot, force))
                return (false, capacity + "已达小兵上限，无法再提拔新人。");
            if (TraineeNames is not { IsUsable: true }) return (false, capacity + "姓名库未就绪。");
            if (Personnel.TraineeTriggers.Discoverer(Snapshot, force) is null) return (false, capacity + "没有在职推荐人。");
            bool pending = state.DeferredTraineeFacts is { IsDefaultOrEmpty: false } facts && facts.Any(t => t.ForceId == force);
            return (true, capacity + (pending ? "战斗触发待结算，可主动提拔。" : "暂无候选。击破部队、攻占据点、俘获武将或特定武力兵法加倍可触发。也可直接主动提拔。"));
        }
        string name = Definitions.Officers.FirstOrDefault(p => p.Id == record.OfficerId)?.Name ?? "身份缺失";
        string source = record.ManualRecruit == true ? "主动提拔" : record.TriggerCode switch
        {
            1 => "击破部队", 2 => "攻占据点", 3 => "俘获武将", _ => "武力兵法加倍"
        };
        string title = $"{capacity}{name} · 来源：{source}　";
        if (record.Stage == TraineeStage.Completed) return (false, title + "等待入仕，不能重复提拔。");
        if (record.Stage == TraineeStage.Training)
        {
            string stage = record.Flags.HasFlag(TraineeFlags.Away) ? "暂离" : !record.PendingMenu.IsEmpty ? "待选教学" :
                record.MentorId is null or -1 ? "待拜师" : "培养中";
            return (false, $"{title}{stage}，剩余 {record.Countdown}/{record.TrainingDuration} 旬。按 F4 查看。");
        }
        // PromoteNow also gates on an available person; surface the same refusal instead of failing the operation.
        if (Personnel.TraineeTriggers.Discoverer(Snapshot, force) is null) return (false, title + "没有在职推荐人，无法提拔。");
        return (true, title + "等待激活。" + (settings.TraineeEveryXun ? "每旬判定" : "上旬判定") +
            (settings.TraineeAlwaysActivate ? "，必定通过概率判定。" : "，仍需通过概率判定。"));
    }

    public bool TryCreateTraineeCandidate(int forceId)
    {
        RequireIdleForTrainees();
        RequirePlayerForce(forceId);
        if (Personnel.TraineeTriggers.Discoverer(Snapshot, forceId) is not int discoverer) return false;
        Personnel.TraineeTriggers.ProcessFacts(this, [new TraineeTriggerFact(forceId, 1, discoverer)]);
        return Trainees.Any(t => t.ForceId == forceId);
    }

    internal ImmutableArray<TraineeTriggerFact> RouteTraineeFacts(ImmutableArray<TraineeTriggerFact> facts) =>
        _simulation.RouteTraineeFacts(facts);

    internal void CommitTrainee(int forceId, Personnel.TraineeDraft draft, ulong randomState)
    {
        RequireIdleForTrainees();
        int id = draft.Record.OfficerId;
        if (draft.Definition.Id != id) throw new ArgumentException("Mismatched trainee identity.");
        // Validate the identity before committing the record. Publish both before notifying UI observers.
        var next = _definition.PrepareIdentity(draft.Definition, Definitions.Officers.Any(p => p.Id == id));
        _simulation.CommitTrainee(forceId, draft.Record, randomState);
        _definition.PublishIdentity(next);
        _simulation.ReserveOfficerId(id);
        RefreshDefinitions();
    }

    private void RepairMissingTraineeIdentities()
    {
        bool changed = false;
        foreach (var record in Trainees.OrderBy(t => t.OfficerId))
        {
            int id = record.OfficerId;
            if (Definitions.OfficerIds.Contains(id) || !OfficerIdentityRanges.Contains(OfficerIdentityRanges.Trainee, id)) continue;
            var used = Definitions.Officers.Concat(_definition.Content.OfficerCatalog.Values).Select(p => p.Name)
                .Concat(Snapshot.Simulation.VirtualChildren.Where(c => c.Named).Select(c => c.FullName)).ToHashSet();
            var names = record.IsFemale ? TraineeFemaleNames : TraineeMaleNames;
            int offset = id - OfficerIdentityRanges.Trainee;
            var pair = (from surname in TraineeSurnames
                        from i in Enumerable.Range(0, names.Length)
                        let name = surname + names[(i + offset) % names.Length]
                        where !used.Contains(name) select (surname, name)).First();
            int portrait = Personnel.TraineeGeneration.FirstCandidatePortrait + (record.IsFemale ? 35 + offset % 15 : offset % 35);
            _definition.Append(OfficerDefaults.Create(id) with
            {
                NameKey = $"created.{id}.name", Name = pair.name, Surname = pair.surname,
                PortraitKey = $"portrait/{portrait}", BloodlineId = null, IsFemale = record.IsFemale,
                BirthYear = record.BirthYear, Biography = "由兵士拔擢。旧档缺失的姓名和头像已重新分配。"
            });
            _simulation.ReserveOfficerId(id);
            changed = true;
        }
        if (!changed) return;
        HasUnsavedChanges = true;
        RefreshDefinitions();
    }

    /// <summary>
    /// Writes the graduation biography into the person's definition. Names, portraits and prose are display data, so
    /// the simulation never carries them: the rules hand over measurements, the session turns them into a sentence.
    /// </summary>
    internal void PublishTraineeGraduations(IReadOnlyList<DomainEvent> events)
    {
        bool changed = false;
        foreach (var graduated in events.OfType<TraineeGraduatedEvent>())
        {
            var person = _definition.Definitions.Officers.FirstOrDefault(p => p.Id == graduated.OfficerId);
            if (person is null) continue;
            _definition.Replace(person with
            {
                Biography = Personnel.TraineeGraduationText.Describe(graduated.Summary,
                    Snapshot.Officers.FirstOrDefault(officer => officer.Id == graduated.OfficerId)?.MasteredCategories ?? [])
            });
            changed = true;
        }
        if (changed) RefreshDefinitions();
    }

    /// <summary>Replaces the identity of a waiting candidate on an S-03 reroll, keeping its officer id.</summary>
    internal void ReplaceTraineeIdentity(OfficerDefaults person)
    {
        RequireIdleForTrainees();
        _definition.Replace(person);
        RefreshDefinitions();
    }

    private void RefreshDefinitions()
    {
        _capture = null;
        _snapshotSource = new(_definition.Content, _definition.Rules, _definition.Definitions);
        _view = _snapshotSource.Project(Snapshot, Companion);
        OfficerDefinitionsChanged?.Invoke();
    }
}
