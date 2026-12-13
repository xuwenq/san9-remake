using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Content.Text;

namespace San9.Application.Presentation;

/// <summary>
/// Built-in copy for the promotion screens. The original keeps its 285 lines in text slots 12618..12902 and those
/// strings are in the message library, but no <c>trainee.*</c> key aliases were imported with the content package,
/// so every view would resolve nothing. This table fills that gap.
///
/// Dialogue bodies and the report lines below are the original's own wording, copied from the slots named next to
/// them; project names follow RE-0149 §项目与菜单, and event titles follow the plan's §4.5 vocabulary — the original
/// has no event titles, so those two are ours. Policy wording is taken from slots 12618..12620, whose order is
/// strict / balanced / tactics-first rather than the record's 0 / 1 / 2.
///
/// It is presentation copy only, and a catalog that already carries the key wins, so importing real assets later
/// needs no code change.
/// </summary>
public static class TraineeTexts
{
    /// <summary>
    /// Event names indexed by the value a record's history slot stores. One table, two readers: the promotion pages
    /// print it through the catalog and the graduation biography prints it into the officer's 列传. They used to
    /// carry separate lists and the same event read 「争论」 on one screen and 「争执」 on the other.
    /// Wording follows RE-0149 §事件; 7 / 10 / 13 are outcome codes and get their own line rather than repeating
    /// the event that produced them. 25..27 are menu events and never reach a history slot.
    /// </summary>
    internal static readonly string[] EventTitles =
    [
        "", "仰慕激励", "仰慕消沉", "争论", "病倒休养",
        "延长培养", "学生请愿换师", "换师被拒", "导师辞任", "不堪指导",
        "勉强跟随", "返乡", "请求旅行", "未能成行", "师生冲突",
        "理解指导", "难以理解", "受到勉励", "受到斥责", "接近老师",
        "失去自信", "严训振作", "严训消沉", "疲劳不适", "身体好转",
        "选择训练", "共同领悟", "掌握传授"
    ];

    public static string TrainingEventTitle(int id) =>
        id > 0 && id < EventTitles.Length ? EventTitles[id] : $"事件 {id}";

    public static ImmutableDictionary<string, string> Entries { get; } = Build();

    /// <summary>Defaults under the catalog: a real translated asset always wins.</summary>
    public static TextCatalog Merge(TextCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (Entries.Keys.All(catalog.Entries.ContainsKey)) return catalog;
        var entries = new Dictionary<string, string>(catalog.Entries, StringComparer.Ordinal);
        foreach (var (key, value) in Entries) entries.TryAdd(key, value);
        return catalog with { Entries = entries };
    }

    /// <summary>
    /// The same merge plus the tactic names this scenario defines. Tactic names are content data, not text slots —
    /// the officer page prints them straight off the definition — but the promotion screens hold a key, so the key
    /// has to come from somewhere. Missing this step is invisible until a page renders: <c>Resolve</c> throws on a
    /// missing key, and a view that throws while building shows an empty card.
    /// </summary>
    public static TextCatalog Merge(TextCatalog catalog, IEnumerable<TacticCatalogDefinition> tactics)
    {
        var merged = Merge(catalog);
        ArgumentNullException.ThrowIfNull(tactics);
        var entries = new Dictionary<string, string>(merged.Entries, StringComparer.Ordinal);
        bool added = false;
        foreach (var tactic in tactics)
        {
            if (tactic is null || string.IsNullOrWhiteSpace(tactic.Name)) continue;
            string name = MessageMarkup.Escape(tactic.Name);
            added |= entries.TryAdd(TraineeTextKeys.Tactic(tactic.Id), name);
            added |= entries.TryAdd(TraineeDialogues.LearnedBodyKey(tactic.Id), $"太好了！「{name}」我练成了！");
            added |= entries.TryAdd(TraineeDialogues.MentorLearnedBodyKey(tactic.Id), $"嗯，我也学会了「{name}」。");
        }
        return added ? merged with { Entries = entries } : merged;
    }

    private static ImmutableDictionary<string, string> Build()
    {
        var entries = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [TraineeTextKeys.Notice] = "发现值得提拔的士兵。",

            // 训练结算：12864 演练 → 学生成/败（12865/12867）→ 导师回应（12872/12874/12878）。
            // 原版每句都是多行 + 随机变体，这里去换行取第一支；师徒同修时导师改说 12874。
            [TraineeTextKeys.TeachingDrill] = "将你的学习成果演练给我看吧！",
            [TraineeTextKeys.TeachingSuccess] = "完成了！总算学得了！",
            [TraineeTextKeys.TeachingMentorPraise] = "做得好！竟能有此表现，令我深深佩服……。",
            [TraineeTextKeys.TeachingMentorShared] = "记得挺熟的，看来我付出的苦心得到回报了。",
            [TraineeTextKeys.TeachingFailure] = "这次我还没领会其中诀窍，愿再下些功夫。",
            [TraineeTextKeys.TeachingMentorFailure] = "为何不行？难不成是我的教法不好？",
            [TraineeTextKeys.TeachingDrillCaption] = "战法习得",
            [TraineeTextKeys.TeachingMentorLearned] = "师傅也学会了「{0}」",
            [TraineeDialogues.MentorAcceptedBodyKey] = "此人可教。我会悉心指点，助其早日成材。",
            [TraineeDialogues.StudentAcceptedBodyKey] = "小子定当勤学苦练，早日为国效力。",
            [TraineeTextKeys.MentorScreen] = "选择指导武将",
            [TraineeTextKeys.MainScreen] = "人才培养",
            [TraineeTextKeys.ReportScreen] = "出师报告",
            [TraineeTextKeys.TabLabel] = "人才培养",
            [TraineeTextKeys.TabMentorPending] = "等待拜师",
            [TraineeTextKeys.TabEmpty] = "本势力目前没有培养中的士兵。",
            [TraineeTextKeys.HistoryEmpty] = "尚无记录",
            [TraineeTextKeys.Countdown] = "剩余旬数",
            [TraineeTextKeys.AptitudeLabel] = "资质",
            [TraineeTextKeys.Remaining] = "剩余",
            [TraineeTextKeys.Loyalty] = "忠诚",
            [TraineeTextKeys.Placement] = "安置",
            [TraineeTextKeys.PlacementNone] = "未定",
            ["trainee.field.mentor"] = "指导武将",
            [TraineeTextKeys.MentorNone] = "未定",
            [TraineeTextKeys.Status] = "状态",
            [TraineeTextKeys.MentorEmpty] = "此人无人可当导师。",
            [TraineeTextKeys.Personality(0)] = "莽撞",
            [TraineeTextKeys.Personality(1)] = "刚胆",
            [TraineeTextKeys.Personality(2)] = "冷静",
            [TraineeTextKeys.Personality(3)] = "慎重",
            // 三个记录旗标各自的说法。暂离 is the Away flag: the candidate is off the roster and the countdown stands
            // still that xun — not a pause the player may press.
            [TraineeTextKeys.StatusAway] = "暂离",
            [TraineeTextKeys.StatusExtended] = "已延长",
            [TraineeTextKeys.Injury] = "伤势",
            ["trainee.field.policy"] = "指导方针",
            ["trainee.field.age"] = "年龄",
            ["trainee.field.tactics"] = "已学兵法",
            ["trainee.field.evaluation"] = "评价",
            [TraineeTextKeys.Evaluation(0)] = "极佳",
            [TraineeTextKeys.Evaluation(1)] = "优良",
            [TraineeTextKeys.Evaluation(2)] = "普通",
            [TraineeTextKeys.Evaluation(3)] = "不佳",
            [TraineeTextKeys.Evaluation(4)] = "极差",
            ["trainee.field.initial"] = "起点",
            ["trainee.field.growth"] = "成长",
            [TraineeTextKeys.Final] = "最终",
            ["trainee.field.mastered"] = "精通类别",
            [TraineeTextKeys.MasteredNone] = "无",
            ["trainee.field.total"] = "合计",
            ["trainee.action.confirm"] = "决定",
            ["trainee.action.close"] = "关闭",
            ["trainee.action.acting"] = "听任指导武将发落",

            // Policy: record 0 balanced / 1 strict / 2 tactics-first; slots 12619 / 12618 / 12620.
            [TraineeTextKeys.Policy(0)] = "均衡锻炼",
            [TraineeTextKeys.Policy(1)] = "严加锻炼",
            [TraineeTextKeys.Policy(2)] = "兵法为主",

            [TraineeTextKeys.Aptitude(TraineeAptitude.Ordinary)] = "普通",
            [TraineeTextKeys.Aptitude(TraineeAptitude.Promising)] = "有望",
            [TraineeTextKeys.Aptitude(TraineeAptitude.Notable)] = "卓著",
            [TraineeTextKeys.Aptitude(TraineeAptitude.Outstanding)] = "杰出",

            [TraineeTextKeys.Ability(0)] = "武力",
            [TraineeTextKeys.Ability(1)] = "智力",
            [TraineeTextKeys.Ability(2)] = "政治",
            [TraineeTextKeys.Ability(3)] = "统率",

            // ① 提拔的三页对白。资质那句按档位分成四条，避免把数字拼进句子里——「资质 2」不是中文。
            [TraineeDialogues.ActivationBodyKey(1)] = "启禀主公，营中有一人勤于操练，颇见才具。请主公择将加以教导。",
            [TraineeDialogues.ActivationBodyKey(2)] = "小人愿为明公效死。",
            [TraineeDialogues.ActivationBodyKey(3)] = "此子可堪造就。",
            [TraineeDialogues.ActivationBodyKey(3, TraineeAptitude.Ordinary)] = "此子资质寻常，肯下苦功便有一用。",
            [TraineeDialogues.ActivationBodyKey(3, TraineeAptitude.Promising)] = "此子资质有望，教得好可当一任。",
            [TraineeDialogues.ActivationBodyKey(3, TraineeAptitude.Notable)] = "此子资质卓著，是个能带兵的。",
            [TraineeDialogues.ActivationBodyKey(3, TraineeAptitude.Outstanding)] = "此子资质杰出。明公若肯下本钱，将来可镇一方。",

            [TraineeDialogues.MidtermBodyKey] = "让我们检讨一下，至今指导的成果吧！",
            [TraineeDialogues.GraduateBodyKey] = "多亏您的关照，我才能成为独当一面的武将，真要感谢您。",
            [TraineeDialogues.ReturnBodyKey()] = "我后来静下来仔细思考后，觉得为大家带来困扰，我实在感到很抱歉。",
            [TraineeDialogues.ReturnBodyKey(11)] = "大人，返乡探亲之际给您添麻烦了。",
            [TraineeDialogues.ReturnBodyKey(12)] = "大人，流浪期间多方面自省之余，我领悟到自身的肤浅。",
            [TraineeDialogues.ReassignBodyKey] = "往后由我来指点。先看看你的功底，再定教法。",
            [TraineeDialogues.GoneBodyKey] = "承蒙至今的多方关照，就请忘了我这个人。"
        };

        // RE-0149 §项目与菜单: 0..14 are the training projects, 15 is 「听任指导武将发落」.
        string[] projects =
        [
            "发展兵法", "传授知识", "进行集中讲义", "实施特训", "参加教练",
            "学习简单的兵法", "学习困难的兵法", "锻练武术", "锻练弓术", "锻练马术",
            "学习操船", "学习铺设", "学习医术", "阐扬无为", "深山修行"
        ];
        for (int project = 0; project < projects.Length; project++)
            entries[TraineeTextKeys.Project(project)] = projects[project];
        entries[TraineeTextKeys.Project(15)] = "听任指导武将发落";

        // 只回答「这个项目让我学哪一类兵法」：收益、成算与递增惩罚都不进这一行——一行括号塞不下，
        // 塞进去也会把选择页变成说明书。措辞用玩家看得懂的动作句，不用「广学新知」这类四字概括。
        string[] hints =
        [
            "自学师傅不会的兵法", "师傅亲手传授", "集中讲授文系兵法", "集中操练武系兵法", "随教习操练武艺",
            "从最浅的学起", "直接挑战最深的", "苦练步战刀枪", "苦练弓弩连射", "苦练骑术冲阵",
            "操练水军战船", "学筑城与设陷", "专攻医术救人", "研习攻心与鼓舞", "入山修习奇术"
        ];
        for (int project = 0; project < hints.Length; project++)
            entries[TraineeTextKeys.ProjectHint(project)] = hints[project];
        entries[TraineeTextKeys.ProjectHint(15)] = "由师傅临场定夺";

        // Plan §4.5: seven special, fourteen ordinary and the three teaching events.
        for (int id = 1; id < EventTitles.Length; id++) entries[TraineeTextKeys.EventTitle(id)] = EventTitles[id];

        // ④ 事件正文：一条事件一句台词，说话人由 TraineeDialogues.SpokenByMentor 决定。15..24 是「训练成功/失败」
        // 那一族——它们不改史、只改评价，所以正文就是玩家能看到的唯一反馈，不能省。
        //
        // 全部取自原版事件文案 12633..12754，右列为槽号。原版一句一行（三行一屏），这里去掉换行交给分页器；
        // 句中内嵌的人名（{person.0.name} 蓝框）一并去掉——我们的对白框左上角已经写着说话人，句子里再念一遍
        // 只是重复。原版有若干句按性别分叉（<if person.0.gender-flag>），取不分支的那一支——那正是原版自己
        // 的通用措辞，独立槽位里用的也是它；随机择一（<or>）取第一支，因为我们是确定性系统，同一局不能因为
        // 多掷一次骰子就换一句话。
        string[] bodies =
        [
            "",
            "大人的教导非常合理，真是浅显易懂。",                                    // 1  仰慕激励   12633
            "大人的教法艰深难懂，恕在下不才，无法跟上学习进度。",                    // 2  仰慕消沉   12636
            "大人所说的，我觉得未必正确。",                                          // 3  争论       12662
            "大人，对不起……我好像发烧了，头晕目眩……",                              // 4  病倒休养   12678
            "为了不让你往后心存悔憾，要再多修行一会吗？",                            // 5  延长培养   12699
            "大人，有事想请您答应。我想在其它师父的门下学习。",                      // 6  请愿换师   12702
            "对不起，我会重新修行的。",                                              // 7  换师被拒   12710
            "深感自身能力不足，我无法继续指导下去。",                                // 8  导师辞任   12711
            "启禀大人，我实在跟不上指导了。",                                        // 9  不堪指导   12717
            "大人的做法太自我中心了，总是随意决定行事。",                            // 10 勉强跟随   12720
            "大人，我老家的父亲病倒了，我想回去照顾父亲。",                          // 11 返乡       12724
            "大人，可否容许我暂时出外旅行？",                                        // 12 请求旅行   12728
            "……对不起，我错了。请好好地锻练我吧！",                                // 13 未能成行   12739
            "我是什么地方做不好？我可是尽心尽力在修行。",                            // 14 师生冲突   12742
            "这般日益精进之下，要超越我也是迟早的问题。",                            // 15 理解指导   12648
            "我这么仔细教你，你居然还不懂……。",                                    // 16 难以理解   12638
            "感谢您的勉励。我会以此日日鞭策自己，以不辜负您的期望。",                // 17 受到勉励   12641
            "同样的话要我再说几次？给我聚精会神，认真修行！",                        // 18 受到斥责   12643
            "对大人的仰慕之情改变了我整个人，让我努力想与大人并驾齐驱。",            // 19 接近老师   12656
            "大人，不管如何练习，总觉得对自己毫无自信。",                            // 20 失去自信   12650
            "光这样还不行，看来修行之路还长哩！",                                    // 21 严训振作   12670
            "即使这么努力，也修行不成吗……？或许我的能力真的不够。",                // 22 严训消沉   12674
            "大人，我感觉有点不适。即使有心想修行，但身体跟不上来……",              // 23 疲劳不适   12675
            "托您的福，身体已经恢复得差不多了。",                                    // 24 身体好转   12683
            "大人，想请教您对指导兵法的意见。",                                      // 25 选择训练   12851
            "和你一同钻研的结果，连我也学得了兵法，实在感到很高兴。",                // 26 共同领悟   12688
            "……精彩极了，你确实学得兵法了。"                                      // 27 掌握传授   12695
        ];
        for (int id = 1; id < bodies.Length; id++) entries[TraineeDialogues.EventBodyKey(id)] = bodies[id];
        return entries.ToImmutableDictionary(StringComparer.Ordinal);
    }
}
