using System.Collections.Immutable;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application;

/// <summary>UI 读的亲属快照：只读、可重建，不参与世界状态。</summary>
public sealed record KinshipPersonView(int Id, string Name, string? PortraitKey, bool IsFemale, int Loyalty,
    OfficerStatus Status, string? NameKey);

public sealed record KinshipChildView(int Id, string Name, string GivenName, string MotherName, bool Named, bool IsFemale,
    KinshipTalentType Talent, string TalentName, string PortraitKey, OfficerAbilities Initial,
    OfficerAbilities Current, int GrowthSteps, int BornXun, int NextTeachingXun, int AdultXun,
    int? MentorId, string? MentorName, string? MentorNameKey, KinshipAdultPreset Preset, bool IsWeak, bool IsAdult,
    int Injury, ImmutableArray<int> PendingTacticChoices, ImmutableArray<string> PendingTacticNames,
    string? MotherNameKey, int Policy, int AgeXun)
{
    public ImmutableArray<string> LearnedTacticNames { get; init; } = [];
    public ImmutableArray<int> LearnedTactics { get; init; } = [];
    public int? LastTrainingEvent { get; init; }
    public bool MentorAvailable { get; init; }
    public ChildTeachingPrompt? PendingTeaching { get; init; }
    public int Evaluation { get; init; }
}

public sealed record KinshipPregnancyView(int Id, int MotherId, string MotherName, int Progress, int CareChoice,
    int Remaining, string? MotherNameKey);

public sealed record KinshipCandidateView(int OfficerId, string Name, string? PortraitKey, bool Eligible,
    string Reason, string? NameKey);

public sealed record MarriageRankLimit(string Name, int Limit);

public sealed record KinshipOverview(int ForceId, int RulerId, string RulerName, string? RulerPortrait,
    bool RulerIsFemale, int FamilyKey, int SpouseCount, int SwornCount, int SwornRemaining,
    int SwornCost, int NextMarriageCost, ImmutableArray<KinshipPersonView> Spouses, ImmutableArray<KinshipPersonView> Sworn,
    ImmutableArray<KinshipChildView> Children, ImmutableArray<KinshipPregnancyView> Pregnancies,
    bool SwornEnabled, bool MarriageEnabled, bool ChildrenEnabled, bool TraineeEnabled,
    KinshipAdultPreset AdultPreset, bool PendingName, bool PendingCare, string? RulerNameKey,
    string RulerSurname, string? RulerCityKey)
{
    public ImmutableArray<KinshipPersonView> AuthoredChildren { get; init; } = [];
    public bool RulerCanAct { get; init; }
    public ImmutableArray<KinshipPersonView> LateSpouses { get; init; } = [];
    public int MarriageCostStep { get; init; }
    public int MarriageSpouseLimit { get; init; }
    public string MarriageRankName { get; init; } = "";
    public ImmutableArray<MarriageRankLimit> MarriageRankLimits { get; init; } = [];
    public int MarriageSpouseRemaining => Math.Max(0, MarriageSpouseLimit - Spouses.Length);
}

public sealed partial class GameSession
{
    private static bool IsPlayerForce(SimulationEngine candidate, int forceId) =>
        candidate.Snapshot.Simulation.Controls.Any(c => c.ForceId == forceId && c.Kind == ControllerKind.Player);

    private KinshipActionResult ApplyKinship(SessionOperation operation)
    {
        var result = Apply(Request(operation));
        return new(result.Disposition == SessionDisposition.Accepted ? CommandRejection.None :
            result.CommandRejection == CommandRejection.None ? CommandRejection.NotStable : result.CommandRejection,
            result.Events);
    }

    public KinshipActionResult SwearBrotherhood(int forceId, int rulerId, int targetId) =>
        ApplyKinship(new SwearBrotherhoodOperation(forceId, rulerId, targetId));

    public KinshipActionResult SwearBrotherhoodTogether(int forceId, int rulerId, IReadOnlyList<int> targetIds) =>
        ApplyKinship(new SwearBrotherhoodsOperation(forceId, rulerId, targetIds.ToImmutableArray()));

    public KinshipActionResult BreakBrotherhood(int forceId, int rulerId, int targetId) =>
        ApplyKinship(new BreakBrotherhoodOperation(forceId, rulerId, targetId));

    public KinshipActionResult Marry(int forceId, int rulerId, int targetId) =>
        ApplyKinship(new MarriageOperation(forceId, rulerId, targetId));

    public KinshipActionResult ChoosePrenatalCare(int forceId, int pregnancyId, bool rest) =>
        ApplyKinship(new PrenatalCareOperation(forceId, pregnancyId, rest));

    public KinshipActionResult NameChild(int forceId, int childId, string givenName) =>
        ApplyKinship(new NameChildOperation(forceId, childId, givenName));

    public KinshipActionResult ChooseChildTeaching(int forceId, int childId, int step, int project) =>
        ApplyKinship(new ChildTeachingOperation(forceId, childId, step, project));

    public KinshipActionResult ChooseChildTactic(int forceId, int childId, int tacticId) =>
        ApplyKinship(new ChildTacticOperation(forceId, childId, tacticId));

    public KinshipActionResult ChooseChildMentor(int forceId, int childId, int mentorId, int policy) =>
        ApplyKinship(new ChildMentorOperation(forceId, childId, mentorId, policy));

    public KinshipActionResult ChooseChildPortrait(int forceId, int childId, int portraitId) =>
        ApplyKinship(new ChildPortraitOperation(forceId, childId, portraitId));

    /// <summary>验证入口专用：追加一条已取名、已配导师的子嗣记录，并把显示身份写进会话定义。</summary>
    public VirtualChildRecord DiagnosticAddChild(int forceId, SimulationEngine.KinshipDiagnosticSeed seed)
    {
        if (!CanEditWorld) throw new InvalidOperationException("Diagnostic insertion requires an idle stable session.");
        var record = _simulation.DiagnosticAddChild(forceId, seed);
        _view = _snapshotSource.Project(Snapshot, Companion);
        AppendDefinition(KinshipDefinition(record));
        return record;
    }

    public KinshipActionResult DiagnosticRulerNaturalDeath(int forceId)
    {
        if (!CanEditWorld || View.PlayerForceId != forceId)
            return KinshipActionResult.Reject(CommandRejection.NotStable);
        var result = _simulation.DiagnosticRulerNaturalDeath(forceId);
        if (!result.Accepted) return result;
        _view = _snapshotSource.Project(Snapshot, Companion);
        _capture = null;
        HasUnsavedChanges = true;
        return result;
    }

    public bool SetPregnancyChanceDebug(int? permille)
    {
        if (!CanEditWorld || !_simulation.SetPregnancyChanceDebug(permille)) return false;
        _view = _snapshotSource.Project(Snapshot, Companion);
        return true;
    }

    public bool SetTrainingEventDebug(bool child, int officerId, int? eventId)
    {
        if (!CanEditWorld || !_simulation.SetTrainingEventDebug(child, officerId, eventId)) return false;
        _view = _snapshotSource.Project(Snapshot, Companion);
        return true;
    }

    public KinshipActionResult SetKinshipSettings(bool trainee, bool sworn, bool marriage, bool children,
        KinshipAdultPreset preset) =>
        ApplyKinship(new SetKinshipSettingsOperation(trainee, sworn, marriage, children, preset));

    /// <summary>出生/取名后把子女的显示身份写进会话定义，成年进武将列表时头像和姓名才不会退回占位符。</summary>
    private San9.Content.Scenarios.OfficerDefaults KinshipDefinition(VirtualChildRecord child)
    {
        var bloodline = Snapshot.Simulation.KinshipForces.FirstOrDefault(f => f.ForceId == child.ForceId)?.FamilyKey;
        return San9.Content.Scenarios.OfficerDefaults.Create(child.Id) with
        {
            NameKey = $"kinship.{child.Id}.name",
            Surname = child.Surname,
            Name = child.FullName,
            CourtesyName = null,
            Biography = ChildBiography(child),
            PortraitKey = child.PortraitKey,
            IsFemale = child.IsFemale,
            Affinity = child.Affinity,
            Personality = child.Personality,
            BirthYear = Snapshot.Clock.Year - 16,
            LifespanTier = child.LifespanTier,
            BloodlineId = bloodline is > 0 ? bloodline : null,
            Righteousness = 10,
            Ambition = 10,
            AgeAtScenarioStart = 16,
            AppearanceYear = Snapshot.Clock.Year
        };
    }

    private string ChildBiography(VirtualChildRecord child) => Personnel.OfficerBiographyText.Child(child, Name,
        id => _definition.Rules.Military?.Tactics.GetValueOrDefault(id)?.Category);

    internal void RepairMissingKinshipIdentities()
    {
        bool changed = false;
        foreach (var child in Snapshot.Simulation.VirtualChildren.Where(c => c.Named &&
            !Definitions.OfficerIds.Contains(c.Id)))
        {
            _definition.Append(KinshipDefinition(child));
            _simulation.ReserveOfficerId(child.Id);
            changed = true;
        }
        if (!changed) return;
        _capture = null; HasUnsavedChanges = true; RefreshDefinitions();
    }

    private void PublishKinshipIdentities(IReadOnlyList<DomainEvent> events)
    {
        var ids = events.Select(fact => fact switch
        {
            ChildNamedEvent named => named.ChildId,
            ChildPortraitChangedEvent portrait => portrait.ChildId,
            ChildGrewEvent { Step: 1 } grew => grew.ChildId,
            ChildAdultEvent adult => adult.ChildId,
            _ => (int?)null
        }).OfType<int>().Distinct().ToArray();
        if (ids.Length == 0) return;
        bool changed = false;
        foreach (var child in Snapshot.Simulation.VirtualChildren.Where(child => child.Named && ids.Contains(child.Id)))
        {
            var current = Definitions.Officers.FirstOrDefault(person => person.Id == child.Id);
            if (current is null)
            {
                _definition.Append(KinshipDefinition(child));
                changed = true;
            }
            else if (current.NameKey == $"kinship.{child.Id}.name")
            {
                string biography = ChildBiography(child);
                if (child.PortraitKey == current.PortraitKey && biography == current.Biography) continue;
                _definition.Replace(current with { PortraitKey = child.PortraitKey, Biography = biography });
                changed = true;
            }
        }
        if (changed) RefreshDefinitions();
    }

    public KinshipOverview Kinship(int forceId)
    {
        var world = Snapshot;
        var force = world.Forces.FirstOrDefault(f => f.Id == forceId);
        int rulerId = force?.LeaderId ?? -1;
        var ruler = world.Officers.FirstOrDefault(o => o.Id == rulerId);
        var state = world.Simulation.KinshipForces.FirstOrDefault(f => f.ForceId == forceId);
        int familyKey = state?.FamilyKey ?? ruler?.BloodlineId ?? 0;
        var spouses = ruler is null ? [] : LivingSpouses(world, ruler);
        var politics = _definition.Rules.Politics;
        var ranks = _definition.Content.Information.Ranks;
        var sworn = ruler is null ? [] : Persons(world, ruler.Relations?
            .Where(r => r.Kind == OfficerRelationKind.SwornBrother).Select(r => r.OtherId) ?? []);
        var children = world.Simulation.VirtualChildren.Where(c => c.ForceId == forceId)
            .OrderBy(c => c.BornXun).ThenBy(c => c.Id).Select(Child).ToImmutableArray();
        var pregnancies = world.Simulation.Pregnancies.Where(p => p.ForceId == forceId && !p.Completed)
            .OrderBy(p => p.Id).Select(p => new KinshipPregnancyView(p.Id, p.MotherId, Name(p.MotherId),
                p.ProgressXun, p.CareChoice, Math.Max(0, p.Duration - p.ProgressXun),
                NameKey(p.MotherId))).ToImmutableArray();
        int spouseCount = ruler?.Relations?.Count(r => r.Kind == OfficerRelationKind.Spouse) ?? 0;
        var marriageRank = KinshipRules.MarriageRank(politics, force?.RankId);
        int nextCost = KinshipRules.MarriageCost(spouseCount, marriageRank);
        return new(forceId, rulerId, Name(rulerId), Portrait(rulerId), ruler?.IsFemale ?? false, familyKey,
            spouseCount, sworn.Length, Math.Max(0, KinshipRules.SwornLimit - sworn.Length), KinshipRules.SwornCost, nextCost, spouses, sworn, children,
            pregnancies, world.Simulation.SwornBrotherhoodEnabled, world.Simulation.MarriageEnabled,
            world.Simulation.VirtualChildrenEnabled, world.Simulation.TraineePromotionEnabled,
            world.Simulation.AdultPreset, children.Any(c => !c.Named), false,
            NameKey(rulerId), ruler?.Surname ?? "", SeatKey(ruler))
        {
            AuthoredChildren = ruler is null ? [] : Persons(world, world.Officers
                .Where(p => p.ParentId == ruler.Id && !p.IsDormant &&
                    p.Status is not (OfficerStatus.NotAppeared or OfficerStatus.Dead) &&
                    !world.Simulation.VirtualChildren.Any(c => c.Id == p.Id))
                .OrderBy(p => p.Id).Select(p => p.Id)),
            RulerCanAct = ruler is { Status: OfficerStatus.Ruler, IsServing: true, Acted: false },
            LateSpouses = ruler is null ? [] : [.. (ruler.Relations ?? [])
                .Where(r => r.Kind == OfficerRelationKind.Spouse && world.Officers.Any(o => o.Id == r.OtherId && o.Status == OfficerStatus.Dead))
                .Select(r => new KinshipPersonView(r.OtherId, Name(r.OtherId), Portrait(r.OtherId), false, 0, OfficerStatus.Dead, NameKey(r.OtherId)))],
            MarriageCostStep = marriageRank?.MarriageCostStep ?? 1000,
            MarriageSpouseLimit = KinshipRules.MarriageSpouseLimit(politics, force?.RankId),
            MarriageRankName = ranks.FirstOrDefault(rank => rank.Id == force?.RankId && !rank.IsUnranked)?.Name ?? "无爵位",
            MarriageRankLimits = [new("无爵位", KinshipRules.MarriageSpouseLimit(politics, null)), .. ranks.Where(rank => !rank.IsUnranked)
                .OrderBy(rank => rank.Precedence).Select(rank =>
                    new MarriageRankLimit(rank.Name, KinshipRules.MarriageSpouseLimit(politics, rank.Id)))]
        };
    }

    // Only the oath page uses this projection. The sovereign and succession state do not change.
    public KinshipOverview OathOverview(int forceId, int actorId)
    {
        var overview = Kinship(forceId);
        var actor = Snapshot.Officers.FirstOrDefault(o => o.Id == actorId && o.OwnerId == forceId && o.IsServing);
        if (actor is null) return overview;
        var peers = Persons(Snapshot, (actor.Relations ?? []).Where(r => r.Kind == OfficerRelationKind.SwornBrother).Select(r => r.OtherId));
        return overview with { RulerId = actor.Id, RulerName = Name(actor.Id), RulerNameKey = NameKey(actor.Id),
            RulerPortrait = Portrait(actor.Id), RulerIsFemale = actor.IsFemale,
            RulerCanAct = !actor.Acted && !Snapshot.Simulation.Tasks.Any(t => t.OfficerId == actor.Id && t.Journey is not null),
            Sworn = peers, SwornCount = peers.Length, SwornRemaining = Math.Max(0, KinshipRules.SwornLimit - peers.Length) };
    }

    public ImmutableArray<KinshipCandidateView> KinshipCandidates(int forceId, string mode, int? actorId = null)
    {
        var world = Snapshot;
        var force = world.Forces.FirstOrDefault(f => f.Id == forceId);
        int rulerId = mode is "sworn" or "break" ? actorId ?? force?.LeaderId ?? -1 : force?.LeaderId ?? -1;
        var ruler = world.Officers.FirstOrDefault(o => o.Id == rulerId);
        if (ruler is null) return [];
        bool marriageFull = mode == "marriage" && LivingSpouses(world, ruler).Length >=
            KinshipRules.MarriageSpouseLimit(_definition.Rules.Politics, force?.RankId);
        var list = ImmutableArray.CreateBuilder<KinshipCandidateView>();
        var groupReason = mode == "sworn" ? KinshipSwornGroupReason(forceId, rulerId) : null;
        foreach (var officer in world.Officers.Where(o => o.OwnerId == forceId && o.IsServing && (o.Id != rulerId || mode == "mentor"))
            .OrderBy(o => o.Id))
        {
            string reason = mode switch
            {
                "sworn" => SwornReason(world, forceId, ruler, officer) is { Length: > 0 } restriction
                    ? restriction : groupReason!([officer.Id]),
                "marriage" => MarriageReason(world, ruler, officer, marriageFull),
                "break" when officer.Status == OfficerStatus.Ruler => "不能逐出君主",
                "break" => officer.Relations is { } rel && rel.Any(r => r.Kind == OfficerRelationKind.SwornBrother && r.OtherId == rulerId)
                    ? (officer.SettlementId == ruler.SettlementId && officer.SettlementId is not null ? "" : "不在同一据点")
                    : "不是义兄弟",
                "mentor" => officer.Status == OfficerStatus.Captive ? "俘虏不能担任导师" : "",
                _ => "未知操作"
            };
            list.Add(new(officer.Id, Name(officer.Id), Portrait(officer.Id), reason.Length == 0, reason,
                NameKey(officer.Id)));
        }
        if (mode is not ("sworn" or "marriage" or "mentor")) return list.ToImmutable();
        int Score(OfficerState officer) => mode == "mentor"
            ? Personnel.TraineePanel.MentorScore(officer.BaseAbilities, officer.Affinity, ruler.Affinity)
            : officer.BaseAbilities.Leadership + officer.BaseAbilities.War + officer.BaseAbilities.Intelligence + officer.BaseAbilities.Politics;
        var scores = world.Officers.ToDictionary(officer => officer.Id, Score);
        return list.OrderByDescending(candidate => candidate.Eligible)
            .ThenByDescending(candidate => scores[candidate.OfficerId])
            .ThenBy(candidate => candidate.OfficerId).ToImmutableArray();
    }

    public Func<int[], string> KinshipSwornGroupReason(int forceId, int? actorId = null)
    {
        var world = Snapshot;
        var officers = world.Officers.ToDictionary(officer => officer.Id);
        int? rulerId = actorId ?? world.Forces.FirstOrDefault(force => force.Id == forceId)?.LeaderId;
        if (rulerId is not int id || !officers.TryGetValue(id, out var ruler)) return _ => "君主不可用";
        return targets =>
        {
            var group = KinshipRules.SwornGroup(ruler, targets);
            foreach (int newcomer in targets)
                foreach (int member in group)
                    if (officers.TryGetValue(newcomer, out var first) && officers.TryGetValue(member, out var second) &&
                        KinshipRules.IsBloodKin(first, second, world.Simulation.VirtualChildren)) return $"与{Name(member)}有血缘";
            int? blocker = KinshipRules.SwornGroupBlocker(officers, group);
            return blocker is int person ? $"{Name(person)}名额已满" : "";
        };
    }

    private string SwornReason(WorldSnapshot world, int forceId, OfficerState ruler, OfficerState officer)
    {
        if (world.Simulation.Tasks.Any(task => task.OfficerId == officer.Id && task.Journey is not null)) return "正在途中";
        if (KinshipRules.IsBloodKin(ruler, officer, world.Simulation.VirtualChildren)) return "有血缘";
        if (officer.Relations is { } rel && rel.Any(r => r.Kind == OfficerRelationKind.SwornBrother && r.OtherId == ruler.Id))
            return "已经是义兄弟";
        if ((ruler.Relations?.Count(r => r.Kind == OfficerRelationKind.SwornBrother) ?? 0) >= KinshipRules.SwornLimit) return "组内名额已满";
        if (officer.Relations?.Any(r => r.Kind == OfficerRelationKind.SwornBrother) == true) return "已有义兄弟";
        return "";
    }

    private string MarriageReason(WorldSnapshot world, OfficerState ruler, OfficerState officer, bool marriageFull)
    {
        if (ruler.IsFemale) return "女性君主不开放婚姻";
        if (marriageFull) return "配偶名额已满";
        if (world.Simulation.Tasks.Any(task => task.OfficerId == officer.Id && task.Journey is not null)) return "正在途中";
        if (officer.IsFemale == ruler.IsFemale) return "性别相同";
        if ((officer.Relations?.Count(r => r.Kind == OfficerRelationKind.Spouse) ?? 0) != 0) return "已有配偶";
        if (KinshipRules.IsBloodKin(ruler, officer, world.Simulation.VirtualChildren)) return "有血缘";
        return "";
    }

    private static int AffinityDistance(int first, int second)
    {
        int distance = Math.Abs(first - second) % 150;
        return Math.Min(distance, 150 - distance);
    }

    private ImmutableArray<KinshipPersonView> LivingSpouses(WorldSnapshot world, OfficerState ruler) =>
        Persons(world, (ruler.Relations ?? []).Where(relation => relation.Kind == OfficerRelationKind.Spouse)
            .Select(relation => relation.OtherId));

    private ImmutableArray<KinshipPersonView> Persons(WorldSnapshot world, IEnumerable<int> ids)
    {
        var result = ImmutableArray.CreateBuilder<KinshipPersonView>();
        foreach (int id in ids)
        {
            var officer = world.Officers.FirstOrDefault(o => o.Id == id);
            if (officer is null || officer.Status == OfficerStatus.Dead) continue;
            result.Add(new(id, Name(id), Portrait(id), officer.IsFemale, officer.Loyalty, officer.Status, NameKey(id)));
        }
        return result.ToImmutable();
    }

    private KinshipChildView Child(VirtualChildRecord child) => new(child.Id, child.FullName, child.GivenName,
        Name(child.MotherId), child.Named, child.IsFemale, child.Talent, TalentName(child.Talent), child.PortraitKey, child.Initial,
        child.Current, child.GrowthSteps, child.BornXun, KinshipTraining.NextTeachingXun(child),
        KinshipTraining.AdultXun(child), child.MentorId,
        child.MentorId is int id ? Name(id) : null, child.MentorId is int mentorId ? NameKey(mentorId) : null,
        child.Preset, child.IsWeak, child.IsAdult, child.Injury,
        child.PendingTacticChoices.IsDefault ? [] : child.PendingTacticChoices,
        child.PendingTacticChoices.IsDefault
            ? []
            : child.PendingTacticChoices.Select(TacticName).ToImmutableArray(),
        NameKey(child.MotherId), child.Policy,
        (int)(Snapshot.Clock.DayNumber / 10) - child.BornXun)
    {
        LearnedTacticNames = child.LearnedTactics.Select(TacticName).ToImmutableArray(),
        LearnedTactics = child.LearnedTactics,
        MentorAvailable = KinshipTraining.HasAvailableMentor(child, Snapshot.Officers.FirstOrDefault(officer => officer.Id == child.MentorId)),
        PendingTeaching = child.PendingTeaching,
        Evaluation = child.Evaluation
    };

    private string TacticName(int id) =>
        View.Information.Tactics.FirstOrDefault(t => t.Id == id)?.Name ?? $"兵法 [{id}]";

    private string Name(int id)
    {
        if (id < 0) return "";
        var person = Definitions.Officers.FirstOrDefault(p => p.Id == id) ??
            _definition.Content.OfficerCatalog.GetValueOrDefault(id);
        return person?.Name ?? $"武将{id}";
    }

    private string? NameKey(int id) =>
        id < 0 ? null : View.Officers.FirstOrDefault(o => o.Id == id)?.NameKey;

    private string? Portrait(int id) =>
        Definitions.Officers.FirstOrDefault(p => p.Id == id)?.PortraitKey ??
        _definition.Content.OfficerCatalog.GetValueOrDefault(id)?.PortraitKey;

    /// <summary>君主所在据点的文案键；参考主页在家族名前显示「成都 · 刘氏家族」。</summary>
    private string? SeatKey(OfficerState? officer) =>
        officer?.SettlementId is int seat ? View.Settlements.FirstOrDefault(s => s.Id == seat)?.NameKey : null;

    public static string TalentName(KinshipTalentType talent) => talent switch
    {
        KinshipTalentType.Commander => "帅才",
        KinshipTalentType.Warrior => "猛将",
        KinshipTalentType.Strategist => "智将",
        KinshipTalentType.Advisor => "谋士",
        KinshipTalentType.Administrator => "能吏",
        _ => "通才"
    };
}
