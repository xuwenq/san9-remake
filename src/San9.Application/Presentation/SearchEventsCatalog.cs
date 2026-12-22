using System.Collections.Immutable;
using San9.Content.Interface;
using San9.Content.Scenarios;
using San9.Content.Text;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Presentation;

/// <summary>One special search / commemoration event instance shown in the functions-menu journal.</summary>
public sealed record SearchEventRow(
    string Key,
    string EventId,
    string SiteKey,
    int PlaceId,
    string Category,
    string Name,
    string Effect,
    string PlaceName,
    bool InTerritory,
    bool Searchable,
    string Condition,
    string Status,
    bool Executed,
    bool Repeatable);

/// <summary>
/// Builds the per-session journal of special exploration events (commemorations, ceremonies, scholars,
/// visits, mystic books, divine beasts, hidden-force activation) with requirements and execution status.
/// </summary>
public static class SearchEventsCatalog
{
    public static ImmutableArray<SearchEventRow> Read(GameSession session, TextCatalog texts, CommandPresentation presentation) =>
        new Builder(session, texts, presentation).Read();

    private sealed class Builder
    {
        private readonly GameSession _session;
        private readonly TextCatalog _texts;
        private readonly Dictionary<string, string> _subjects;
        private readonly ScenarioInitialState _content;
        private readonly WorldSnapshot _world;
        private readonly StrategySnapshot _view;
        private readonly ImmutableArray<SearchEventExecution> _executions;
        private readonly HashSet<string> _consumed;
        private readonly HashSet<string> _presetConsumed;
        private readonly HashSet<int> _playerForces;
        private readonly ImmutableArray<int> _playerForceIds;
        private readonly Dictionary<int, ForceState> _forces;
        private readonly Dictionary<int, OfficerState> _officers;
        private readonly Dictionary<int, SettlementState> _settlements;
        private readonly Dictionary<int, TreasureState> _treasures;
        private readonly Dictionary<int, string> _tactics;
        private readonly Dictionary<int, string> _treasureNames;
        private readonly Dictionary<int, string> _ranks;
        private readonly Dictionary<int, string> _officerNames = [];
        private readonly Dictionary<int, string> _forceNames = [];
        private readonly Dictionary<int, string> _placeNames = [];

        public Builder(GameSession session, TextCatalog texts, CommandPresentation presentation)
        {
            _session = session;
            _texts = texts;
            _subjects = presentation.Decisions.Subjects;
            _content = session.ScenarioContent;
            _world = session.Snapshot;
            _view = session.View;
            _executions = _world.Simulation.SearchEventExecutions;
            _consumed = _world.Simulation.ConsumedEventKeys.Select(key => key.Value).ToHashSet(StringComparer.Ordinal);
            _presetConsumed = _content.ConsumedEventKeys.Select(key => key.Value).ToHashSet(StringComparer.Ordinal);
            _playerForceIds = _world.Simulation.Controls.Where(control => control.Kind == ControllerKind.Player)
                .Select(control => control.ForceId).Distinct().Order().ToImmutableArray();
            _playerForces = _playerForceIds.ToHashSet();
            _forces = _world.Forces.ToDictionary(force => force.Id);
            _officers = _world.Officers.ToDictionary(officer => officer.Id);
            _settlements = _world.Settlements.ToDictionary(settlement => settlement.Id);
            _treasures = _world.Treasures.ToDictionary(treasure => treasure.Id);
            _tactics = _view.Information.Tactics.ToDictionary(tactic => tactic.Id, tactic => tactic.Name);
            _treasureNames = _view.Information.Treasures.ToDictionary(treasure => treasure.Id, treasure => treasure.Name);
            _ranks = _view.Information.Ranks.ToDictionary(rank => rank.Id, rank => rank.Name);
        }

        public ImmutableArray<SearchEventRow> Read()
        {
            var rows = ImmutableArray.CreateBuilder<SearchEventRow>();
            foreach (var definition in _content.SearchEvents)
            {
                switch (definition)
                {
                    case CommemorationSearchEventDefinition commemoration:
                        foreach (var site in commemoration.Sites) rows.Add(CommemorationRow(commemoration, site));
                        break;
                    case ImperialCeremonySearchEventDefinition ceremony:
                        rows.Add(CeremonyRow(ceremony));
                        break;
                    case TreasureMonumentSearchEventDefinition monument:
                        rows.Add(MonumentRow(monument));
                        break;
                    case ScholarReturnSearchEventDefinition scholar:
                        rows.Add(ScholarReturnRow(scholar));
                        break;
                    case ScholarPunishmentSearchEventDefinition punishment:
                        foreach (var site in punishment.Sites) rows.Add(PunishmentRow(punishment, site));
                        break;
                    case ForceActivationSearchEventDefinition activation:
                        rows.Add(ActivationRow(activation));
                        break;
                    case BeastSearchEventDefinition beast:
                        foreach (var site in beast.Sites) rows.Add(BeastRow(beast, site));
                        break;
                    case WomenVisitSearchEventDefinition women:
                        foreach (var site in women.Sites) rows.Add(WomenRow(women, site));
                        break;
                    case SageVisitSearchEventDefinition sage:
                        rows.Add(SageRow(sage));
                        break;
                    case PhysicianVisitSearchEventDefinition physician:
                        foreach (var site in physician.Sites) rows.Add(PhysicianRow(physician, site));
                        break;
                    case MysticBookOfferSearchEventDefinition offer:
                        rows.Add(MysticOfferRow(offer));
                        break;
                    case MysticBookReturnSearchEventDefinition bookReturn:
                        rows.Add(MysticReturnRow(bookReturn));
                        break;
                    case ScholarInsultSearchEventDefinition insult:
                        rows.Add(InsultRow(insult));
                        break;
                    case LongevitySearchEventDefinition longevity:
                        rows.Add(LongevityRow(longevity));
                        break;
                    case DivinerVisitSearchEventDefinition diviner:
                        rows.Add(DivinerRow(diviner));
                        break;
                }
            }
            return rows.ToImmutable();
        }

        // ----- rows -----

        private SearchEventRow CommemorationRow(CommemorationSearchEventDefinition d, CommemorationSite site)
        {
            string subject = Subject(d.Id, site.PlaceId, "");
            string name = d.Id switch
            {
                "monument" => subject.Length > 0 ? $"碑文祭祀·{subject}" : "碑文祭祀",
                "homecoming-sacrifice" => subject.Length > 0 ? $"故地祭典·{subject}" : "故地祭典",
                _ => subject.Length > 0 ? $"{d.Id}·{subject}" : d.Id
            };
            string ability = AbilityName(site.RewardAbility);
            string effect = $"{ability}+{d.AbilityReward}、习得兵法（{TacticList(site.RewardTacticIds)} 中第一个未学）、信望+{d.TrustReward}";
            var conditions = new List<string>();
            if (site.RequiredTreasureId is int treasure) conditions.Add($"需搜索武将持有「{TreasureName(treasure)}」");
            if (d.ChanceDivisor is int divisor) conditions.Add($"{AbilityName(d.ChanceAbility)}/{divisor} 概率");
            if (d.MinimumTrustExclusive >= 0) conditions.Add($"信望>{d.MinimumTrustExclusive}");
            if (d.MaximumTrustExclusive < 1000) conditions.Add($"信望<{d.MaximumTrustExclusive}");
            if (d.MinimumMoneyExclusive is uint money) conditions.Add($"资金>{money}");
            conditions.Add($"花费{d.Cost}两");
            if (!d.Months.IsEmpty) conditions.Add($"限{d.Months.Length}个月份");
            var (status, executed) = GlobalStatus(d.Id, site.PlaceId, site.ConsumptionKey.Value, site.ConsumptionKey.Value);
            if (!executed)
            {
                string? hint = CommemorationHint(d, site);
                if (hint is not null) status = $"{status}（{hint}）";
            }
            return Row($"{d.Id}.{site.PlaceId}", d.Id, site.ConsumptionKey.Value, site.PlaceId, "祭祀", name, effect,
                string.Join("；", conditions), status, executed, repeatable: false);
        }

        private string? CommemorationHint(CommemorationSearchEventDefinition d, CommemorationSite site)
        {
            if (!SearchableByPlayer(site.PlaceId)) return "非可探索地域";
            if (_playerForces.Count == 0) return "无玩家势力";
            if (site.RequiredTreasureId is int treasure && !PlayerHoldsTreasure(treasure)) return $"未持有「{TreasureName(treasure)}」";
            if (_playerForceIds.Length == 1 && _forces.TryGetValue(_playerForceIds[0], out var force))
            {
                if (force.BaseTrust <= d.MinimumTrustExclusive) return $"信望不足（需>{d.MinimumTrustExclusive}）";
                long money = _view.Forces.FirstOrDefault(view => view.Id == force.Id)?.Money ?? 0;
                if (d.MinimumMoneyExclusive is uint minimum && money <= minimum) return $"资金不足（需>{minimum}）";
            }
            return null;
        }

        private SearchEventRow CeremonyRow(ImperialCeremonySearchEventDefinition d)
        {
            string name = Subject(d.Id, d.PlaceId, "封禅");
            string effect = $"全能力+{d.AbilityReward}、在职武将忠诚+{d.LoyaltyReward}、信望+{d.BaseTrustReward}";
            var conditions = new List<string> { $"需君主亲自探索", $"爵位≥{RankName(d.RequiredRankId)}", "需玩家势力" };
            var (status, executed) = GlobalStatus(d.Id, d.PlaceId, d.ConsumptionKey.Value, d.ConsumptionKey.Value);
            if (!executed && !SearchableByPlayer(d.PlaceId)) status = $"{status}（非可探索地域）";
            return Row($"{d.Id}.{d.PlaceId}", d.Id, d.ConsumptionKey.Value, d.PlaceId, "祭祀", name, effect,
                string.Join("；", conditions), status, executed, repeatable: false);
        }

        private SearchEventRow MonumentRow(TreasureMonumentSearchEventDefinition d)
        {
            string name = Subject(d.Id, d.PlaceId, "铜雀台");
            string effect = $"花费{d.Cost}两建造铜雀台，信望+{d.BaseTrustReward}";
            var conditions = new List<string>
            {
                $"需本势力拥有{PlaceName(d.PlaceId)}", $"爵位≥{RankName(d.MinimumRankId)}",
                $"资金>{d.MinimumMoneyExclusive}（另需花费{d.Cost}）", $"需本势力在职武将持有「{TreasureName(d.TreasureId)}」",
                "搜索者非君主"
            };
            var (status, executed) = GlobalStatus(d.Id, d.PlaceId, d.ConsumptionKey.Value, d.ConsumptionKey.Value);
            if (!executed)
            {
                string? hint = null;
                if (!InTerritory(d.PlaceId)) hint = "非本势力城池";
                else if (!PlayerHoldsTreasure(d.TreasureId)) hint = $"未持有「{TreasureName(d.TreasureId)}」";
                else if (_playerForceIds.Length == 1 && _forces.TryGetValue(_playerForceIds[0], out var force) &&
                    force.RankId is int rank && _view.Information.Ranks.FirstOrDefault(r => r.Id == rank) is { } current &&
                    _view.Information.Ranks.FirstOrDefault(r => r.Id == d.MinimumRankId) is { } minimum &&
                    current.Precedence < minimum.Precedence) hint = $"爵位不足（需{minimum.Name}）";
                if (hint is not null) status = $"{status}（{hint}）";
            }
            return Row($"{d.Id}.{d.PlaceId}", d.Id, d.ConsumptionKey.Value, d.PlaceId, "特殊", name, effect,
                string.Join("；", conditions), status, executed, repeatable: false);
        }

        private SearchEventRow ScholarReturnRow(ScholarReturnSearchEventDefinition d)
        {
            string scholar = OfficerName(d.ScholarOfficerId);
            string name = Subject(d.Id, d.PlaceId, $"赎回{scholar}");
            string effect = $"智力+{d.IntelligenceReward}，习得兵法（{TacticList(d.RewardTacticIds)} 中第一个未学），否则政治+{d.FallbackPoliticsReward}；信望+{d.BaseTrustReward}";
            var conditions = new List<string>
            {
                $"{d.EarliestDate.Year}年{d.EarliestDate.Month}月～{d.LatestDate.Year}年{d.LatestDate.Month}月",
                $"信望>{d.MinimumTrustExclusive}", $"资金>{d.MinimumMoneyExclusive}",
                $"政治/{d.PoliticsChanceDivisor} 概率", $"{scholar}存活"
            };
            if (d.MaximumBaseTrustExclusive < 1000) conditions.Insert(2, $"基础信望<{d.MaximumBaseTrustExclusive}");
            var (status, executed) = GlobalStatus(d.Id, d.PlaceId, d.ConsumptionKey.Value, d.ConsumptionKey.Value);
            if (!executed)
            {
                string? hint = null;
                if (!SearchableByPlayer(d.PlaceId)) hint = "非可探索地域";
                else if (_world.Clock.DayNumber < d.EarliestDate.DayNumber || _world.Clock.DayNumber > d.LatestDate.DayNumber) hint = "不在可触发年月内";
                else if (_officers.TryGetValue(d.ScholarOfficerId, out var officer) && officer.Status == OfficerStatus.Dead) hint = $"{scholar}已故";
                if (hint is not null) status = $"{status}（{hint}）";
            }
            return Row($"{d.Id}.{d.PlaceId}", d.Id, d.ConsumptionKey.Value, d.PlaceId, "学者", name, effect,
                string.Join("；", conditions), status, executed, repeatable: false);
        }

        private SearchEventRow PunishmentRow(ScholarPunishmentSearchEventDefinition d, ScholarPunishmentSite site)
        {
            string scholar = OfficerName(site.ScholarOfficerId);
            string name = Subject(d.Id, site.PlaceId, $"学者事件·{scholar}");
            string effect = $"容许：习得兵法（{TacticList(site.RewardTacticIds)} 中第一个未学）、信望+{d.TrustReward}；斩杀：执行者受伤{d.DefeatInjury}、信望-{d.TrustPenalty}、{scholar}离开";
            var conditions = new List<string>
            {
                $"信望>{d.MinimumBaseTrustExclusive}", $"执行者受伤<{d.MaximumInjuryExclusive}",
                $"{AbilityName(d.ChanceAbility)}/{d.ChanceDivisor} 概率", "每势力限一次", $"{scholar}存活"
            };
            bool withdrawn = _consumed.Contains(site.WithdrawalKey.Value);
            if (withdrawn) conditions.Add("学者已离开，无法触发");
            var (status, executed) = ForceHistoryStatus(d.Id, site.PlaceId, site.HistoryKey.Value, site.HistoryKey.Value,
                withdrawn ? "学者已离开" : null);
            if (withdrawn && !executed) executed = true;
            return Row($"{d.Id}.{site.PlaceId}", d.Id, site.HistoryKey.Value, site.PlaceId, "学者", name, effect,
                string.Join("；", conditions), status, executed, repeatable: false);
        }

        private SearchEventRow ActivationRow(ForceActivationSearchEventDefinition d)
        {
            string targetForce = ForceName(d.ForceId);
            string city = PlaceName(d.CityId);
            string name = Subject(d.Id, d.PlaceId, "望蓬莱");
            string effect = $"激活隐藏势力「{targetForce}」（{city}，兵力{d.CitySoldiers}），信望+{d.BaseTrustReward}";
            bool dormant = _forces.TryGetValue(d.ForceId, out var force) && force.IsDormant &&
                _settlements.TryGetValue(d.CityId, out var settlement) && settlement.IsDormant;
            var conditions = new List<string>
            {
                $"信望≥{d.MinimumTrust}", $"控制州数≥{d.MinimumProvinces}", $"目标势力「{targetForce}」休眠",
                $"{city}无部队", "需玩家势力"
            };
            if (!dormant) conditions.Add("目标势力已存在（未休眠），无法触发");
            var (status, executed) = GlobalStatus(d.Id, d.PlaceId, d.ConsumptionKey.Value, d.ConsumptionKey.Value);
            if (!executed && !dormant) status = $"{status}（目标势力未休眠）";
            return Row($"{d.Id}.{d.PlaceId}", d.Id, d.ConsumptionKey.Value, d.PlaceId, "特殊", name, effect,
                string.Join("；", conditions), status, executed, repeatable: false);
        }

        private SearchEventRow BeastRow(BeastSearchEventDefinition d, BeastSearchSite site)
        {
            string name = Subject(d.Id, site.PlaceId, $"神兽·{PlaceName(site.PlaceId)}");
            string effect = $"武力+{d.WarReward}、信望+{d.BaseTrustReward}；习得兵法（{TacticList(site.RewardTacticIds)} 中第一个未学）";
            var conditions = new List<string>
            {
                $"需武力（概率 武力/{d.WarChanceDivisor}）",
                $"战斗需习得{TacticList(d.BattleTacticIds)}之一（否则无法取胜）",
                $"战败受伤{d.DefeatInjury}{(d.ReduceLifespanOnDefeat ? "并降寿命档" : "")}"
            };
            string key = site.ConsumptionKey?.Value ?? $"{d.Id}.{site.PlaceId}";
            var (status, executed) = GlobalStatus(d.Id, site.PlaceId, key, key);
            if (!executed && !SearchableByPlayer(site.PlaceId)) status = $"{status}（非可探索地域）";
            return Row($"{d.Id}.{site.PlaceId}", d.Id, key, site.PlaceId, "神兽", name, effect,
                string.Join("；", conditions), status, executed, repeatable: false);
        }

        private SearchEventRow WomenRow(WomenVisitSearchEventDefinition d, WomenVisitSite site)
        {
            string visitor = OfficerName(site.VisitorOfficerId);
            string name = Subject(d.Id, site.PlaceId, $"{visitor}来访");
            string effect = $"习得兵法（{TacticList(site.RewardTacticIds)} 中第一个未学）";
            var conditions = new List<string>
            {
                $"基础信望>{d.MinimumBaseTrustExclusive}",
                $"政治/{d.PoliticsChanceDivisor} 概率", $"{visitor}存活"
            };
            if (d.MaximumTrustExclusive < 1000) conditions.Insert(1, $"信望<{d.MaximumTrustExclusive}");
            if (!site.RequiredLeaderIds.IsEmpty)
                conditions.Add($"君主须为{string.Join("/", site.RequiredLeaderIds.Select(OfficerName))}");
            if (site.RequiredWorldKey is PersistentEventKey required)
                conditions.Add($"需已触发「{WorldKeyName(required.Value)}」");
            if (site.EarliestScenarioStart is GameClock earliest)
            {
                string alternative = site.AlternativeForceHistoryKey is PersistentEventKey history ? $"或已触发「{WorldKeyName(history.Value)}」" : "";
                conditions.Add($"开局在{earliest.Year}年{earliest.Month}月后{alternative}");
            }
            string siteKey = $"{d.Id}.{site.PlaceId}";
            var records = PlayerExecutions(d.Id, site.PlaceId, siteKey);
            bool executed = false;
            string status = "未执行";
            if (records.Count > 0)
            {
                int learned = records.Where(record => record.LearnedTacticId is not null)
                    .Select(record => record.LearnedTacticId!.Value).Distinct().Count();
                int total = site.RewardTacticIds.Length;
                var last = records[^1];
                executed = total > 0 && learned >= total;
                status = executed
                    ? $"已学全（{learned}/{total}）：{ExecutorLabel(last)}"
                    : $"已学 {learned}/{total}：最近 {ExecutorLabel(last)}";
            }
            if (!SearchableByPlayer(site.PlaceId) && !executed) conditions.Add("当前非可探索地域");
            return Row($"{d.Id}.{site.PlaceId}", d.Id, siteKey, site.PlaceId, "访问", name, effect,
                string.Join("；", conditions), status, executed, repeatable: true);
        }

        private SearchEventRow SageRow(SageVisitSearchEventDefinition d)
        {
            string sage = OfficerName(d.SageOfficerId);
            string name = Subject(d.Id, d.PlaceId, $"{sage}来访");
            string recommended = string.Join("、", d.RecommendedOfficerIds.Select(OfficerName));
            string effect = $"推荐武将（{recommended}）中忠诚≤{d.MaximumRecipientLoyaltyInclusive}者忠诚+{d.LoyaltyReward}";
            var conditions = new List<string>
            {
                $"基础信望>{d.MinimumBaseTrustExclusive}", $"政治/{d.PoliticsChanceDivisor} 概率", $"{sage}存活（仙人）"
            };
            string siteKey = $"{d.Id}.{d.PlaceId}";
            var records = PlayerExecutions(d.Id, d.PlaceId, siteKey);
            string status = records.Count > 0 ? $"已执行 {records.Count} 次：最近 {ExecutorLabel(records[^1])}" : "未执行";
            if (!SearchableByPlayer(d.PlaceId)) conditions.Add("当前非可探索地域");
            return Row($"{d.Id}.{d.PlaceId}", d.Id, siteKey, d.PlaceId, "访问", name, effect,
                string.Join("；", conditions), status, executed: false, repeatable: true);
        }

        private SearchEventRow PhysicianRow(PhysicianVisitSearchEventDefinition d, PhysicianVisitSite site)
        {
            string physician = OfficerName(site.PhysicianOfficerId);
            string treasure = TreasureName(site.TreasureId);
            string name = Subject(d.Id, site.PlaceId, $"名医赠书·{physician}");
            string effect = $"获得宝物「{treasure}」";
            var conditions = new List<string>
            {
                $"基础信望>{d.MinimumBaseTrustExclusive}", $"政治/{d.PoliticsChanceDivisor} 概率",
                $"{physician}存活（仙人）且持有「{treasure}」"
            };
            string siteKey = $"{d.Id}.{site.PlaceId}";
            var record = LastPlayerExecution(d.Id, site.PlaceId, siteKey);
            bool available = _officers.TryGetValue(site.PhysicianOfficerId, out var physicianState) &&
                physicianState.Status == OfficerStatus.Special &&
                _treasures.TryGetValue(site.TreasureId, out var treasureState) && treasureState.HolderId == site.PhysicianOfficerId;
            string status;
            bool executed;
            if (record is not null) { status = $"已执行：{ExecutorLabel(record)}"; executed = true; }
            else if (!available) { status = $"不可触发（{UnavailableTreasureReason(site.TreasureId, site.PhysicianOfficerId, physician)}）"; executed = true; }
            else { status = "未执行"; executed = false; }
            if (!SearchableByPlayer(site.PlaceId) && !executed) conditions.Add("当前非可探索地域");
            return Row($"{d.Id}.{site.PlaceId}", d.Id, siteKey, site.PlaceId, "访问", name, effect,
                string.Join("；", conditions), status, executed, repeatable: false);
        }

        private SearchEventRow MysticOfferRow(MysticBookOfferSearchEventDefinition d)
        {
            string mystic = OfficerName(d.MysticOfficerId);
            string treasure = TreasureName(d.TreasureId);
            string name = Subject(d.Id, d.PlaceId, $"{mystic}传书");
            string effect = $"花费{d.AcceptCost}两获得「{treasure}」（拒绝则花费{d.DeclineCost}两）";
            var conditions = new List<string>
            {
                $"资金>{d.MinimumMoneyExclusive}", $"统率/{d.LeadershipChanceDivisor} 概率",
                $"{mystic}存活（仙人）且持有「{treasure}」"
            };
            string siteKey = $"{d.Id}.{d.PlaceId}";
            var records = PlayerExecutions(d.Id, d.PlaceId, siteKey);
            var success = records.LastOrDefault(record => record.Result == EventResult.Succeeded);
            bool available = _officers.TryGetValue(d.MysticOfficerId, out var mysticState) &&
                mysticState.Status == OfficerStatus.Special &&
                _treasures.TryGetValue(d.TreasureId, out var treasureState) && treasureState.HolderId == d.MysticOfficerId;
            string status;
            bool executed;
            if (success is not null) { status = $"已执行：{ExecutorLabel(success)}"; executed = true; }
            else if (!available) { status = $"不可触发（{UnavailableTreasureReason(d.TreasureId, d.MysticOfficerId, mystic)}）"; executed = true; }
            else if (records.Count > 0) { status = $"未执行（曾拒绝 {records.Count} 次：{ExecutorLabel(records[^1])}）"; executed = false; }
            else { status = "未执行"; executed = false; }
            if (!SearchableByPlayer(d.PlaceId) && !executed) conditions.Add("当前非可探索地域");
            return Row($"{d.Id}.{d.PlaceId}", d.Id, siteKey, d.PlaceId, "异书", name, effect,
                string.Join("；", conditions), status, executed, repeatable: false);
        }

        private SearchEventRow MysticReturnRow(MysticBookReturnSearchEventDefinition d)
        {
            string mystic = OfficerName(d.MysticOfficerId);
            string treasure = TreasureName(d.TreasureId);
            string name = Subject(d.Id, d.PlaceId, $"{mystic}索书");
            string effect = $"归还「{treasure}」；拒绝则习得兵法（{TacticList(d.RewardTacticIds)} 中第一个未学）";
            var conditions = new List<string>
            {
                $"需持有「{treasure}」且尚有未学兵法", $"统率/{d.LeadershipChanceDivisor} 概率", $"{mystic}存活（仙人）"
            };
            string siteKey = $"{d.Id}.{d.PlaceId}";
            var records = PlayerExecutions(d.Id, d.PlaceId, siteKey);
            int total = d.RewardTacticIds.Length;
            string status = "未执行";
            bool executed = false;
            if (records.Count > 0)
            {
                var last = records[^1];
                if (last.Result == EventResult.Succeeded) { status = $"已归还：{ExecutorLabel(last)}"; executed = true; }
                else
                {
                    int learned = records.Where(record => record.LearnedTacticId is not null)
                        .Select(record => record.LearnedTacticId!.Value).Distinct().Count();
                    executed = total > 0 && learned >= total;
                    status = executed ? $"已学全（{learned}/{total}）：最近 {ExecutorLabel(last)}" : $"已学 {learned}/{total}：最近 {ExecutorLabel(last)}";
                }
            }
            else if (!PlayerHoldsTreasure(d.TreasureId)) status = $"未执行（尚未持有「{treasure}」）";
            if (!SearchableByPlayer(d.PlaceId) && !executed) conditions.Add("当前非可探索地域");
            return Row($"{d.Id}.{d.PlaceId}", d.Id, siteKey, d.PlaceId, "异书", name, effect,
                string.Join("；", conditions), status, executed, repeatable: true);
        }

        private SearchEventRow InsultRow(ScholarInsultSearchEventDefinition d)
        {
            string scholar = OfficerName(d.ScholarOfficerId);
            string name = Subject(d.Id, 0, $"{scholar}无礼");
            string effect = $"无视：智力+{d.IntelligenceReward}（智力已满则信望+{d.BaseTrustReward}）；处斩：受伤{d.RetaliationInjury}、信望-{d.BaseTrustPenalty}";
            var conditions = new List<string>
            {
                "需本势力辖区", $"基础信望<{d.MaximumBaseTrustExclusive}", $"执行者受伤<{d.MaximumInjuryExclusive}",
                $"智力/{d.IntelligenceChanceDivisor} 概率", $"{scholar}存活"
            };
            // The insult event has no authored site: it can trigger in any owned region, so show it once without a fixed place.
            string siteKey = d.Id;
            // Records use the actual search place; match by event id only for this site-less event.
            var records = _executions.Where(e => e.EventId == d.Id && (_playerForces.Count == 0 || _playerForces.Contains(e.ForceId))).ToList();
            string status = records.Count > 0 ? $"已执行 {records.Count} 次：最近 {ExecutorLabel(records[^1])}" : "未执行";
            return Row(d.Id, d.Id, siteKey, 0, "学者", name, effect,
                string.Join("；", conditions), status, executed: false, repeatable: true);
        }

        private SearchEventRow LongevityRow(LongevitySearchEventDefinition d)
        {
            string diviner = OfficerName(d.DivinerOfficerId);
            string name = Subject(d.Id, d.PlaceId, "南山延寿");
            string effect = $"花费{d.Cost}两，寿命档提升至{d.MinimumLifespanTier}（延寿）";
            bool allowed = d.LifespanChangesAllowed && !_session.Companion.InfiniteLifespan;
            var conditions = new List<string>
            {
                $"需先触发「{WorldKeyName(d.RequiredHistoryKey.Value)}」（{diviner}指点）",
                $"资金>{d.MinimumMoneyExclusive}", $"智力/{d.IntelligenceChanceDivisor} 概率", $"{diviner}存活（仙人）"
            };
            if (!d.LifespanChangesAllowed) conditions.Add("本剧本未开启寿命变动，无法触发");
            if (_session.Companion.InfiniteLifespan) conditions.Add("已开启无限寿命，无法触发");
            string siteKey = d.Id;
            var records = PlayerExecutions(d.Id, d.PlaceId, siteKey);
            string status = records.Count > 0 ? $"已执行：{ExecutorLabel(records[^1])}" : allowed ? "未执行" : "未执行（无法触发）";
            return Row($"{d.Id}.{d.PlaceId}", d.Id, siteKey, d.PlaceId, "访问", name, effect,
                string.Join("；", conditions), status, executed: records.Count > 0, repeatable: false);
        }

        private SearchEventRow DivinerRow(DivinerVisitSearchEventDefinition d)
        {
            string diviner = OfficerName(d.DivinerOfficerId);
            string name = Subject(d.Id, d.PlaceId, $"{diviner}来访");
            string effect = $"获得「{WorldKeyName(d.HistoryKey.Value)}」（解锁桂阳南山「延寿」事件）";
            var conditions = new List<string>
            {
                $"信望>{d.MinimumTrustExclusive}", $"政治/{d.PoliticsChanceDivisor} 概率", $"{diviner}存活（仙人）", "每势力限一次"
            };
            var (status, executed) = ForceHistoryStatus(d.Id, d.PlaceId, d.HistoryKey.Value, d.HistoryKey.Value);
            if (!SearchableByPlayer(d.PlaceId) && !executed) conditions.Add("当前非可探索地域");
            return Row($"{d.Id}.{d.PlaceId}", d.Id, d.HistoryKey.Value, d.PlaceId, "访问", name, effect,
                string.Join("；", conditions), status, executed, repeatable: false);
        }

        // ----- shared helpers -----

        private SearchEventRow Row(string key, string eventId, string siteKey, int placeId, string category, string name,
            string effect, string condition, string status, bool executed, bool repeatable)
        {
            return new SearchEventRow(key, eventId, siteKey, placeId, category, name, effect,
                placeId > 0 ? PlaceName(placeId) : "任意本势力辖区", InTerritory(placeId), SearchableByPlayer(placeId),
                condition, status, executed, repeatable);
        }

        private string Subject(string eventId, int placeId, string fallback)
        {
            if (_subjects.TryGetValue($"{eventId}.{placeId}", out var specific) && !string.IsNullOrWhiteSpace(specific)) return specific;
            if (_subjects.TryGetValue(eventId, out var general) && !string.IsNullOrWhiteSpace(general)) return general;
            return fallback;
        }

        private string SafeResolve(string key)
        {
            try { return _texts.Resolve(key); }
            catch (InvalidDataException) { return key; }
        }

        private string OfficerName(int id)
        {
            if (_officerNames.TryGetValue(id, out var cached)) return cached;
            string name;
            try { name = _texts.Resolve(_view.MessageSpeaker(id).NameKey); }
            catch (Exception error) when (error is InvalidOperationException or KeyNotFoundException or InvalidDataException)
            {
                name = $"武将{id}";
            }
            return _officerNames[id] = name;
        }

        private string ForceName(int id)
        {
            if (_forceNames.TryGetValue(id, out var cached)) return cached;
            string? key = _view.Forces.FirstOrDefault(force => force.Id == id)?.NameKey ??
                _content.Forces.FirstOrDefault(force => force.Id == id)?.NameKey;
            return _forceNames[id] = key is not null ? SafeResolve(key) : $"势力{id}";
        }

        private string PlaceName(int placeId)
        {
            if (_placeNames.TryGetValue(placeId, out var cached)) return cached;
            string name = _view.RegionNameKeys.TryGetValue(placeId, out var key) ? SafeResolve(key) : $"地点{placeId}";
            return _placeNames[placeId] = name;
        }

        private string TreasureName(int id) => _treasureNames.GetValueOrDefault(id, $"宝物{id}");
        private string RankName(int id) => _ranks.GetValueOrDefault(id, $"爵位{id}");
        private string TacticList(IEnumerable<int> ids) => string.Join("、", ids.Select(id => _tactics.GetValueOrDefault(id, $"兵法{id}")));

        private static string AbilityName(CommunityAbility ability) => ability switch
        {
            CommunityAbility.Leadership => "统率",
            CommunityAbility.War => "武力",
            CommunityAbility.Intelligence => "智力",
            CommunityAbility.Politics => "政治",
            _ => ability.ToString()
        };

        private static string AbilityName(ConflictChanceAbility ability) => ability switch
        {
            ConflictChanceAbility.Leadership => "统率",
            ConflictChanceAbility.War => "武力",
            ConflictChanceAbility.Intelligence => "智力",
            ConflictChanceAbility.Politics => "政治",
            _ => ability.ToString()
        };

        private static string WorldKeyName(string key) => key switch
        {
            "qiao-marriage" => "二乔",
            "cai-yan.returned" => "蔡琰归汉",
            "guan-lu.visited" => "管辂指点",
            _ => key
        };

        private static string ResultText(EventResult result) => result switch
        {
            EventResult.Succeeded => "成功",
            EventResult.Declined => "未接受",
            EventResult.Escaped => "逃走",
            EventResult.NoReward => "无收获",
            EventResult.Defeated => "失败",
            _ => result.ToString()
        };

        private string ExecutorLabel(SearchEventExecution execution) =>
            $"{OfficerName(execution.OfficerId)}（{ForceName(execution.ForceId)}，{execution.Clock.Year}年{execution.Clock.Month}月）";

        private int? PlaceOwner(int placeId)
        {
            if (_settlements.TryGetValue(placeId, out var settlement) && settlement.OwnerId is int owner) return owner;
            if (_view.RegionCityIds.TryGetValue(placeId, out int city) && _settlements.TryGetValue(city, out var cityState)) return cityState.OwnerId;
            return null;
        }

        private bool InTerritory(int placeId) => placeId > 0 && PlaceOwner(placeId) is int owner && _playerForces.Contains(owner);

        private bool SearchableByPlayer(int placeId)
        {
            if (placeId <= 0) return true;
            if (_settlements.TryGetValue(placeId, out var place) && place.IsDormant) return false;
            int? owner = PlaceOwner(placeId);
            if (owner is int value) return _playerForces.Contains(value);
            if (_view.RegionCityIds.TryGetValue(placeId, out int city) && _settlements.TryGetValue(city, out var cityState) && cityState.IsDormant) return false;
            return true;
        }

        private bool PlayerHoldsTreasure(int treasureId) =>
            _treasures.TryGetValue(treasureId, out var treasure) && treasure.HolderId is int holder &&
            _officers.TryGetValue(holder, out var officer) && officer.OwnerId is int owner && _playerForces.Contains(owner) &&
            (officer.IsServing || officer.Status == OfficerStatus.Captive);

        private SearchEventExecution? LastExecution(string eventId, int placeId, string siteKey, int? forceId = null)
        {
            for (int i = _executions.Length - 1; i >= 0; i--)
            {
                var execution = _executions[i];
                if (execution.EventId == eventId && execution.PlaceId == placeId && execution.SiteKey == siteKey &&
                    (forceId is null || execution.ForceId == forceId.Value)) return execution;
            }
            return null;
        }

        private SearchEventExecution? LastPlayerExecution(string eventId, int placeId, string siteKey)
        {
            if (_playerForces.Count == 0) return LastExecution(eventId, placeId, siteKey);
            for (int i = _executions.Length - 1; i >= 0; i--)
            {
                var execution = _executions[i];
                if (execution.EventId == eventId && execution.PlaceId == placeId && execution.SiteKey == siteKey &&
                    _playerForces.Contains(execution.ForceId)) return execution;
            }
            return null;
        }

        private List<SearchEventExecution> PlayerExecutions(string eventId, int placeId, string siteKey) =>
            _executions.Where(execution => execution.EventId == eventId && execution.PlaceId == placeId &&
                execution.SiteKey == siteKey && (_playerForces.Count == 0 || _playerForces.Contains(execution.ForceId))).ToList();

        private string UnavailableTreasureReason(int treasureId, int holderOfficerId, string holderName)
        {
            if (!_treasures.TryGetValue(treasureId, out var treasure)) return "宝物不存在";
            string name = TreasureName(treasureId);
            bool special = _officers.TryGetValue(holderOfficerId, out var officer) && officer.Status == OfficerStatus.Special;
            if (!special) return $"{holderName}已不在";
            if (treasure.HolderId is int holder)
                return holder == holderOfficerId ? $"{holderName}未持有「{name}」" : $"「{name}」已被{OfficerName(holder)}持有";
            if (treasure.RegionId is int region) return $"「{name}」埋藏于{PlaceName(region)}";
            return $"「{name}」不在{holderName}手中";
        }

        private (string Status, bool Executed) GlobalStatus(string eventId, int placeId, string siteKey, string consumptionKey)
        {
            var record = LastExecution(eventId, placeId, siteKey);
            bool consumed = _consumed.Contains(consumptionKey);
            if (record is not null)
            {
                return record.Result == EventResult.Succeeded
                    ? ($"已执行：{ExecutorLabel(record)}", true)
                    : ($"已结束：{ExecutorLabel(record)}（{ResultText(record.Result)}）", true);
            }
            if (!consumed) return ("未执行", false);
            return _presetConsumed.Contains(consumptionKey)
                ? ("剧本预设已结束（不可触发）", true)
                : ("已执行（旧存档，执行人未知）", true);
        }

        private (string Status, bool Executed) ForceHistoryStatus(string eventId, int placeId, string siteKey, string historyKey,
            string? unavailableReason = null)
        {
            string StatusFor(int forceId)
            {
                bool has = _forces.TryGetValue(forceId, out var force) && force.EventHistory.Any(key => key.Value == historyKey);
                var record = LastExecution(eventId, placeId, siteKey, forceId);
                if (has)
                {
                    if (record is not null)
                        return record.Result == EventResult.Succeeded
                            ? $"已执行：{ExecutorLabel(record)}"
                            : $"已结束：{ExecutorLabel(record)}（{ResultText(record.Result)}）";
                    bool preset = _content.Forces.FirstOrDefault(initial => initial.Id == forceId)?.EventHistory.Any(key => key.Value == historyKey) == true;
                    return preset ? "剧本预设已执行" : "已执行（旧存档，执行人未知）";
                }
                if (record is not null)
                    return record.Result == EventResult.Succeeded
                        ? $"已执行：{ExecutorLabel(record)}"
                        : $"已结束：{ExecutorLabel(record)}（{ResultText(record.Result)}）";
                return unavailableReason is null ? "未执行" : $"未执行（{unavailableReason}）";
            }
            if (_playerForceIds.IsEmpty)
            {
                var any = LastExecution(eventId, placeId, siteKey);
                return any is null ? ("未执行", false) : ($"已执行：{ExecutorLabel(any)}", true);
            }
            if (_playerForceIds.Length == 1)
            {
                int forceId = _playerForceIds[0];
                bool has = _forces.TryGetValue(forceId, out var force) && force.EventHistory.Any(key => key.Value == historyKey);
                return (StatusFor(forceId), has);
            }
            bool anyExecuted = _playerForceIds.Any(forceId =>
                _forces.TryGetValue(forceId, out var force) && force.EventHistory.Any(key => key.Value == historyKey));
            return (string.Join("；", _playerForceIds.Select(forceId => $"{ForceName(forceId)}：{StatusFor(forceId)}")), anyExecuted);
        }
    }
}
