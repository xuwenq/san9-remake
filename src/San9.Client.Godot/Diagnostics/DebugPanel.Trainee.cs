using Godot;
using San9.Application;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Client.Godot.Diagnostics;

/// <summary>
/// 「小兵提拔（调试）」段。旧做法是把这十几处字段与按钮直接 replace 进 DebugPanel.cs，上游每改一次面板就要逐条重锚；
/// 现在字段与成员都留在本 partial 文件，DebugPanel.cs 只保留两行锚点（<see cref="BuildTraineeDebug"/> 与
/// <see cref="RefreshTrainee"/>）。这是临时调试入口，入口正式化时整文件与那两行锚点一起删除。
/// </summary>
public partial class DebugPanel : PanelContainer
{
    private Label _traineeStatus = null!;
    private Button _traineeCreate = null!, _traineeMentor = null!, _traineeTeach = null!;
    private Button _traineeOpen = null!, _previewMentor = null!, _previewMain = null!, _previewDialog = null!, _previewReport = null!;
    private Button _tacticPreviewPrev = null!, _tacticPreviewNext = null!, _tacticPreviewFreeze = null!;
    private Label _tacticPreviewStatus = null!;
    private int _tacticPreviewIndex = -1;

    /// <summary>在 _Ready 里一次建好整段，位置沿用旧版：势力控制之后、地图预览之前。</summary>
    private void BuildTraineeDebug(VBoxContainer body)
    {
        body.AddChild(new HSeparator()); Heading(body, "小兵提拔（调试）");
        _traineeStatus = Text(body, "", muted: true);
        var traineeRow = new HBoxContainer(); body.AddChild(traineeRow);
        _traineeCreate = Action(traineeRow, "生成候选", CreateTrainee);
        _traineeCreate.TooltipText = "按原版第 1 类触发（击破敌军）为第一个玩家势力生成候选。";
        _traineeMentor = Action(traineeRow, "配师", AssignMentor);
        _traineeMentor.TooltipText = "激活（旬首掷骰通过）之后才配师；提前配师会让这条记录再也激活不了。";
        _traineeTeach = Action(traineeRow, "选菜单首项", TeachProject);
        _traineeTeach.TooltipText = "事件 25 菜单开出后，按第一个选项结算。";
        var openRow = new HBoxContainer(); body.AddChild(openRow);
        _traineeOpen = Action(openRow, "打开正式页面", () => TraineeEntry()?.Open());
        _traineeOpen.TooltipText = "按当前阶段打开玩家会看到的那一页（与 F4 等价）。";
        var previewRow = new HBoxContainer(); body.AddChild(previewRow);
        _previewMentor = Action(previewRow, "配师界面", () => TraineeEntry()?.PreviewMentorScreen());
        _previewMain = Action(previewRow, "主界面", () => TraineeEntry()?.PreviewMainScreen());
        _previewDialog = Action(previewRow, "事件弹窗", () => TraineeEntry()?.PreviewEventDialog());
        _previewReport = Action(previewRow, "出师报告", () => TraineeEntry()?.PreviewGraduationReport());
        foreach (var button in new[] { _previewMentor, _previewMain, _previewDialog, _previewReport })
            button.TooltipText = "用当前候选的真实数据打开该页，仅用于版式与数据自检。";
        var tacticPreviewRow = new HBoxContainer(); body.AddChild(tacticPreviewRow);
        _tacticPreviewPrev = Action(tacticPreviewRow, "上一战法演出", () => ShowTacticPreview(-1, false));
        _tacticPreviewNext = Action(tacticPreviewRow, "下一战法演出", () => ShowTacticPreview(1, false));
        _tacticPreviewFreeze = Action(tacticPreviewRow, "钉帧截图", () => ShowTacticPreview(0, true));
        _tacticPreviewNext.TooltipText = "按剧本战法顺序逐个播放内容包里真实存在的战法演出，便于逐项截图核对。";
        _tacticPreviewFreeze.TooltipText = "把当前战法演出停在 0.75 秒，方便稳定截图；不改写会话。";
        _tacticPreviewStatus = Text(body, "", muted: true);
    }

    /// <summary>
    /// The three rule buttons call the same session methods the screens call, so an in-game check never drives a second
    /// path; the row below only opens the real pages against whatever candidate the session already holds.
    /// </summary>
    private void RefreshTrainee()
    {
        var session = Host.Session;
        var records = session.Trainees;
        _traineeStatus.Text = records.IsEmpty ? "本会话尚无候选；点「生成候选」制造一位。" :
            string.Join("\n", records.Select(Describe));
        var playerForces = PlayerForces(session);
        var candidate = records.FirstOrDefault(t => playerForces.Contains(t.ForceId));
        bool idle = !Host.IsSwitching && !Host.IsBlocked && Host.Hud.CanQuickSave;
        _traineeCreate.Disabled = !idle || playerForces.Length == 0;
        _traineeMentor.Disabled = !idle || candidate is not { Stage: TraineeStage.Training, MentorId: null };
        _traineeTeach.Disabled = !idle || candidate is null || candidate.PendingMenu.IsEmpty;
        var entry = TraineeEntry();
        int[] tacticPreviewIds = TacticPreviewIds();
        foreach (var button in new[] { _traineeOpen, _previewMentor, _previewMain, _previewDialog, _previewReport })
            button.Disabled = entry is null;
        _previewMentor.Disabled = _previewMain.Disabled = _previewDialog.Disabled = _previewReport.Disabled =
            entry is null || candidate is null;
        _tacticPreviewPrev.Disabled = _tacticPreviewNext.Disabled = _tacticPreviewFreeze.Disabled =
            entry is null || candidate is null || tacticPreviewIds.Length == 0;
        _tacticPreviewStatus.Text = tacticPreviewIds.Length == 0
            ? "内容包没有可预览的战法演出。"
            : $"战法演出预览：{tacticPreviewIds.Length} 个可用；点「下一战法演出」开始。";
        // Say why the row is grey instead of letting it read as broken: while a page is open these buttons are
        // disabled by the same lock that dims the whole panel, which looks identical to "the feature does not work".
        if (Host.IsBlocked || !Host.Hud.CanQuickSave)
            _traineeStatus.Text += "\n（有页面或菜单打开时这几个按钮不可用：先按 Esc 关掉页面。）";
    }

    private int[] TacticPreviewIds()
    {
        var battle = Host.Content.Presentation.Battle;
        if (battle is null) return [];
        return [.. Host.Content.Scenario.Information.Tactics
            .Where(tactic => battle.Tactics.ContainsKey(tactic.Id))
            .OrderBy(tactic => tactic.Id).Select(tactic => tactic.Id)];
    }

    private void ShowTacticPreview(int step, bool freeze)
    {
        int[] ids = TacticPreviewIds();
        if (ids.Length == 0) { Feedback("内容包没有可预览的战法演出。", error: true); return; }
        if (TraineeEntry() is null) { Feedback("先进入一个已有小兵候选的会话。", error: true); return; }
        if (step != 0) _tacticPreviewIndex = (_tacticPreviewIndex + step + ids.Length) % ids.Length;
        else if (_tacticPreviewIndex < 0) _tacticPreviewIndex = 0;
        int id = ids[_tacticPreviewIndex];
        string name = Host.Content.Scenario.Information.Tactics.FirstOrDefault(t => t.Id == id)?.Name ?? id.ToString();
        TraineeEntry()?.PreviewTacticPerformance(id, freeze ? 0.75 : null);
        _tacticPreviewStatus.Text = $"正在预览 {_tacticPreviewIndex + 1}/{ids.Length}：{name}（#{id}）" +
            (freeze ? " · 钉帧 0.75s" : "");
    }

    private TraineeHudEntry? TraineeEntry() => Host.Hud.GetNodeOrNull<TraineeHudEntry>("TraineeEntry");

    private static int[] PlayerForces(GameSession session) => session.Snapshot.Simulation.Controls
        .Where(c => c.Kind == ControllerKind.Player).Select(c => c.ForceId).ToArray();

    private static string Describe(TraineeRecord candidate) =>
        $"候选 #{candidate.OfficerId} · 势力 {candidate.ForceId} · {StageName(candidate.Stage)} · 倒计时 {candidate.Countdown}/{TraineeRecord.InitialCountdown}" +
        $" · 导师 {(candidate.MentorId is int mentor ? mentor.ToString(System.Globalization.CultureInfo.InvariantCulture) : "未定")}" +
        $"\n  {candidate.Base.War}/{candidate.Base.Intelligence}/{candidate.Base.Politics}/{candidate.Base.Leadership}" +
        $"（上限 {candidate.Caps.War}/{candidate.Caps.Intelligence}/{candidate.Caps.Politics}/{candidate.Caps.Leadership}）" +
        $"\n  已学兵法 {candidate.LearnedTactics.Count} · 精通类 {candidate.MasteredCategories.Length} · 评价 {candidate.Evaluation} · 触发路径 {candidate.TriggerCode}" +
        (candidate.PendingMenu.IsEmpty ? "" : $"\n  事件 25 待选 [{string.Join(",", candidate.PendingMenu)}]");

    private static string StageName(TraineeStage stage) => stage switch
    {
        TraineeStage.WaitingForActivation => "候命（未配师）",
        TraineeStage.Training => "培养中",
        TraineeStage.Completed => "已出师",
        _ => "未知"
    };

    private TraineeRecord? FirstPlayerRecord()
    {
        var playerForces = PlayerForces(Host.Session);
        return Host.Session.Trainees.FirstOrDefault(t => playerForces.Contains(t.ForceId));
    }

    private void CreateTrainee()
    {
        var playerForces = PlayerForces(Host.Session);
        if (playerForces.Length == 0) return;
        int forceId = playerForces[0];
        Run(() => Host.Session.TryCreateTraineeCandidate(forceId)
            ? $"{forceId} 号势力已生成提拔候选。"
            : $"{forceId} 号势力未能生成候选（无发现的武将或姓名池为空）。");
    }

    private void AssignMentor()
    {
        if (FirstPlayerRecord() is not { Stage: TraineeStage.Training, MentorId: null } candidate) return;
        var mentors = Host.Session.MentorChoices(candidate.ForceId);
        if (mentors.IsEmpty) { Feedback("本势力没有合格的指导武将。", error: true); return; }
        Run(() =>
        {
            Host.Session.ChooseMentor(candidate.OfficerId, mentors[0].OfficerId, 0);
            return $"候选 #{candidate.OfficerId} 已配师 {mentors[0].OfficerId}，方针均衡。";
        });
    }

    private void TeachProject()
    {
        if (FirstPlayerRecord() is not { PendingMenu: { IsEmpty: false } menu } candidate) return;
        Run(() =>
        {
            var outcome = Host.Session.ChooseTeachingProject(candidate.OfficerId, menu[0]);
            return outcome.Accepted ? $"候选 #{candidate.OfficerId} 已选项目 {outcome.Project}，习得 {outcome.Learned.Length} 项兵法。"
                : "该项目被拒绝，菜单保持开启。";
        });
    }

    private void Run(Func<string> action)
    {
        try { Feedback(action(), error: false); }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException)
        { Feedback(error.Message, error: true); }
        RefreshControl();
    }

    private void Feedback(string text, bool error)
    {
        _feedback.Show(); _feedback.Modulate = error ? Error : Accent; _feedback.Text = text; ResizePanel();
    }
}
