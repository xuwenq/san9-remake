using System.Collections.Immutable;
using San9.Application.Presentation;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application;

/// <summary>Project committed facts into independent, persistent force histories.</summary>
internal static class ChronicleHistory
{
    internal static ImmutableList<ChronicleFact> Initialize(StrategySnapshot view)
    {
        var builder = new Builder(view, view);
        foreach (var force in view.World.Forces.Where(f => !f.IsEliminated && !f.IsDormant && f.LeaderId is not null))
        {
            var leader = view.World.Officers.Single(p => p.Id == force.LeaderId);
            if (leader.SettlementId is int place)
            {
                var rank = view.Information.Ranks.SingleOrDefault(r => r.Id == force.RankId && !r.IsUnranked);
                builder.Add(view.World.Clock, force.Id, rank is null ? "rule" : "rule-ranked", place: place,
                    nameRank: rank?.Id);
            }
            if (force.AdviserId is int adviser)
                builder.Add(view.World.Clock, force.Id, "adviser", actor: adviser);
        }
        return builder.Facts.ToImmutableList();
    }

    internal static ImmutableList<ChronicleFact> Append(ImmutableList<ChronicleFact> history, IReadOnlyList<ChronicleFact> additions)
    {
        if (additions.Count == 0) return history;
        var pending = additions.Select(f => f.ForceId).ToHashSet();
        var last = new Dictionary<int, ChronicleFact>();
        for (int index = history.Count - 1; index >= 0 && pending.Count > 0; index--)
            if (pending.Remove(history[index].ForceId)) last[history[index].ForceId] = history[index];
        // A persistent tree shares old history with pending operations and checkpoints.
        // Duplicate-only batches retain the exact committed root; a batch with new facts appends in one AddRange so a
        // thirty-year run does not copy the whole history once per batch.
        List<ChronicleFact>? added = null;
        foreach (var fact in additions)
        {
            if (last.TryGetValue(fact.ForceId, out var previous) && previous.Clock == fact.Clock && previous.Role == fact.Role &&
                previous.ForceColorCode == fact.ForceColorCode &&
                (previous.Participants ?? []).SequenceEqual(fact.Participants ?? []) &&
                (previous.Crew ?? []).SequenceEqual(fact.Crew ?? []) &&
                previous.Merit == fact.Merit &&
                previous.Values.Count == fact.Values.Count && previous.TextKeys.Count == fact.TextKeys.Count &&
                previous.Values.All(p => fact.Values.TryGetValue(p.Key, out var value) && value == p.Value) &&
                previous.TextKeys.All(p => fact.TextKeys.TryGetValue(p.Key, out var value) && value == p.Value)) continue;
            (added ??= []).Add(fact); last[fact.ForceId] = fact;
        }
        return added is null ? history : history.AddRange(added);
    }

    internal static IReadOnlyList<ChronicleFact> Read(StrategySnapshot before, StrategySnapshot after, IReadOnlyList<DomainEvent> events, TerminalDefinition? terminal = null)
    {
        var b = new Builder(before, after);
        // 势力灭亡要等本批事件走完再写：劝降／合并的原因事件在 Retire 之后才发，
        // 立刻写“灭亡”会让年表先抹掉势力、再补解释。
        var eliminations = new List<(GameClock Clock, int ForceId)>();
        for (int index = 0; index < events.Count; index++)
        {
            var fact = events[index];
            if (fact is SettlementTransferredEvent first)
            {
                var transfers = new List<SettlementTransferredEvent> { first };
                while (index + 1 < events.Count && events[index + 1] is SettlementTransferredEvent next &&
                    next.Clock == first.Clock && next.PreviousOwnerId == first.PreviousOwnerId && next.OwnerId == first.OwnerId)
                    transfers.Add((SettlementTransferredEvent)events[++index]);
                foreach (var group in transfers.GroupBy(e => b.IsCity(e.SettlementId)))
                    b.Add(first.Clock, first.OwnerId, group.Key ? group.Count() > 1 ? "cities-surrendered" : "city-surrendered"
                        : group.Count() > 1 ? "facilities-surrendered" : "facility-surrendered",
                        place: group.First().SettlementId, otherNameForce: first.PreviousOwnerId);
                continue;
            }
            switch (fact)
            {
                // 换军师走单独口径，否则"任命军师"这一句读不出换了人。
                case AdviserAppointedEvent { PreviousOfficerId: int replaced } e:
                    b.Add(e.Clock, e.ForceId, "adviser-replaced", actor: e.OfficerId, other: replaced); break;
                case AdviserAppointedEvent e:
                    b.Add(e.Clock, e.ForceId, "adviser-appointed", actor: e.OfficerId); break;
                // The promoted soldier is both the subject and the actor of the line the original prints.
                case TraineeGraduatedEvent e:
                    b.Add(e.Clock, e.ForceId, "soldier-promoted", actor: e.OfficerId, place: e.SettlementId); break;
                case TraineeActivatedEvent e when b.IsPlayer(e.ForceId):
                    b.Add(e.Clock, e.ForceId, "trainee-found", actor: e.OfficerId); break;
                case FacilityDemolishedEvent e:
                    b.Facility(e.Clock, e.ForceId, e.FacilityTypeId, e.DestinationCityId, "demolition", e.SettlementId); break;
                case FacilityConstructionChangedEvent { Phase: "completed" } e:
                    var occurrence = e.Occurrence ?? throw new InvalidDataException("Completed construction has no occurrence context.");
                    b.Facility(e.Clock, occurrence.ForceId, occurrence.FacilityTypeId, occurrence.CityId, "construction"); break;
                // A player capture lists every participating friendly unit; an enemy capture against the player is
                // projected into the player's own history.
                case SettlementCapturedEvent { Destroyed: false, Source.ForceId: int winner } e:
                {
                    bool city = b.IsCity(e.SettlementId);
                    var participants = b.SiegeParticipants(e.SettlementId, winner);
                    if (b.IsPlayer(winner))
                        b.Add(e.Clock, winner, city ? "city-stormed" : "facility-stormed", place: e.SettlementId,
                            otherNameForce: e.PreviousOwnerId, participants: participants);
                    else if (e.PreviousOwnerId is int defender && b.IsPlayer(defender))
                        b.Add(e.Clock, defender, city ? "city-stormed-lost" : "facility-stormed-lost", place: e.SettlementId,
                            otherNameForce: winner, colorForce: winner, participants: participants);
                    else
                    {
                        // AI-to-AI captures keep the existing wording so only the basic line is retained.
                        b.Add(e.Clock, winner, city ? e.PreviousOwnerId is null ? "city-captured" : "city-attacked"
                            : e.PreviousOwnerId is null ? "facility-captured" : "facility-attacked", place: e.SettlementId, nameForce: e.PreviousOwnerId);
                        if (e.PreviousOwnerId is int loser)
                            b.Add(e.Clock, loser, city ? "city-lost" : "facility-lost", place: e.SettlementId, nameForce: winner, colorForce: winner);
                        // 天下大势：AI 之间城池／据点的易手很少，玩家年表也记一条第三方视角。
                        // 无主占领同样记，守方落“无主”（“曹操攻占了无主的许昌”）。
                        // 只写给玩家势力，AI 自己的历史不因此膨胀。
                        foreach (int audience in b.PlayerForceIds())
                            b.Add(e.Clock, audience, city ? "world-captured" : "world-facility-captured", place: e.SettlementId,
                                nameForce: e.PreviousOwnerId, nameText: e.PreviousOwnerId is null ? "无主" : null,
                                otherNameForce: winner, colorForce: winner);
                    }
                    break;
                }
                case FacilityDestroyedEvent e when e.PreviousOwnerId is int ruined && b.IsPlayer(ruined):
                    b.Add(e.Clock, ruined, "facility-ruined", place: e.SettlementId, nameForce: e.Source.ForceId); break;
                // Sorties are recorded for the player and for an AI force marching on the player.
                case UnitDeployedEvent e:
                {
                    var unit = b.Unit(e.UnitId);
                    if (unit?.CommanderId is not int commander || unit.EffectiveOrder is not { } order) break;
                    (int Place, int? Owner)? goal = order.Kind switch
                    {
                        MilitaryOrderKind.AttackSettlement when order.SettlementId is int place => (place, b.PlaceOwner(place)),
                        MilitaryOrderKind.AttackUnit when order.UnitId is int target && b.Unit(target) is { } marched
                            => (marched.ServicePlaceId ?? -1, marched.OwnerId),
                        _ => null
                    };
                    if (goal is not { Place: > 0 } destination || destination.Place == e.SettlementId) break;
                    // 出征记全员：只写主将会漏掉副将。
                    var crew = b.UnitCrew(e.UnitId);
                    if (b.IsPlayer(unit.OwnerId))
                        b.Add(e.Clock, unit.OwnerId, "sortie", actor: commander, place: e.SettlementId,
                            targetPlace: destination.Place, soldiers: unit.Soldiers, crew: crew);
                    else if (destination.Owner is int defending && b.IsPlayer(defending))
                        // 模板说的是“<敌军>军派出军队…”，所以进攻方势力要落在 other-name 上，而不是本方 name。
                        b.Add(e.Clock, defending, "enemy-sortie", actor: commander, place: e.SettlementId,
                            targetPlace: destination.Place, soldiers: unit.Soldiers, otherNameForce: unit.OwnerId, crew: crew);
                    break;
                }
                // 改令出征没有建队事件，只有部队仍在出发城市（ServicePlaceId 非空）时才写得成“从某地出发”，
                // 否则整行会缺 place 降级成占位文字，不如不记。
                case UnitOrderChangedEvent e when b.Unit(e.UnitId) is { CommanderId: int marching, ServicePlaceId: int from } unit &&
                    e.Reason is "ordered" && unit.EffectiveOrder is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int target } &&
                    e.PreviousOrder?.Kind != MilitaryOrderKind.AttackSettlement:
                    if (b.IsPlayer(unit.OwnerId))
                        b.Add(e.Clock, unit.OwnerId, "sortie", actor: marching, place: from, targetPlace: target,
                            soldiers: unit.Soldiers, crew: b.UnitCrew(e.UnitId));
                    break;
                case UnitDefeatedEvent e when e.Target is { IsSettlement: false } defeated && defeated.ForceId is int defeatedOwner:
                {
                    bool routed = e.Reason == UnitTerminationReason.MoraleCollapsed;
                    int? sourceForce = e.Source?.ForceId;
                    if (b.IsPlayer(defeatedOwner) && e.Source?.CommanderId is int enemy && sourceForce is int enemyForce)
                        b.Add(e.Clock, defeatedOwner, routed ? "unit-routed" : "unit-lost", actor: defeated.CommanderId,
                            other: enemy, otherNameForce: enemyForce, colorForce: enemyForce);
                    else if (sourceForce is int ours && b.IsPlayer(ours) && e.Source?.CommanderId is int victor &&
                        defeated.CommanderId is int victim)
                        b.Add(e.Clock, ours, routed ? "unit-routed-enemy" : "unit-destroyed", actor: victor,
                            other: victim, otherNameForce: defeatedOwner, colorForce: ours);
                    break;
                }
                case ForceLeaderChangedEvent { PreviousId: int previous } e:
                    b.ChangeLeader(e.ForceId, e.OfficerId);
                    b.Broadcast(e.Clock, "succession", e.ForceId, actor: previous, other: e.OfficerId); break;
                case OfficerDiedEvent e when e.Cause is OfficerDeathCause.Natural or OfficerDeathCause.Duel or OfficerDeathCause.Sniping or OfficerDeathCause.Melee:
                {
                    string role = e.Cause switch { OfficerDeathCause.Duel => "duel-death", OfficerDeathCause.Sniping => "sniping-death", OfficerDeathCause.Melee => "melee-death", _ => "natural-death" };
                    int? killer = e.Cause == OfficerDeathCause.Natural ? null : b.Killer(events, e);
                    int? killerForce = killer is int slayer ? b.PersonOwner(slayer) : null;
                    if (killer is int victor && killerForce is int victorForce && victorForce != e.PreviousForceId)
                    {
                        if (e.PreviousForceId is int victimForce)
                            b.Add(e.Clock, victimForce, "officer-killed", actor: e.OfficerId, other: victor,
                                nameForce: victorForce, colorForce: victorForce);
                        if (b.IsPlayer(victorForce))
                            b.Add(e.Clock, victorForce, "officer-slain", actor: victor, other: e.OfficerId,
                                otherNameForce: e.PreviousForceId, colorForce: victorForce);
                        // 君主阵亡是势力灭亡的常见前因；第三方玩家也要读得到，否则只剩一句“势力灭亡”。
                        if (e.PreviousStatus == OfficerStatus.Ruler && e.PreviousForceId is int fallen)
                            foreach (int audience in b.PlayerForceIds())
                                if (audience != fallen && audience != victorForce)
                                    b.Add(e.Clock, audience, "world-ruler-fallen", actor: e.OfficerId, colorForce: victorForce);
                        break;
                    }
                    if ((e.PreviousStatus == OfficerStatus.Ruler || before.World.Forces.FirstOrDefault(f => f.Id == e.PreviousForceId)?.LeaderId == e.OfficerId) && e.Cause == OfficerDeathCause.Natural)
                        b.Broadcast(e.Clock, role, e.PreviousForceId, actor: e.OfficerId);
                    else if (e.PreviousForceId is int owner) b.Add(e.Clock, owner, role, actor: e.OfficerId);
                    break;
                }
                case PrisonerExecutedEvent e:
                {
                    if (e.Occurrence.Path == PrisonerExecutionPath.CapturedRulerDisposition)
                        b.Broadcast(e.Clock, "execution", e.ExecutingForceId, actor: e.OfficerId, other: e.Occurrence.ExecutingRulerId);
                    else
                    {
                        // 受害方那句「我方某被处斩」和动手方那句「我军处斩了某」不是同一条，两边都要留。
                        if (e.Occurrence.PreviousForceId is int owner)
                            b.Add(e.Clock, owner, "execution-local", actor: e.OfficerId, other: e.Occurrence.ExecutingRulerId, colorForce: e.ExecutingForceId);
                        if (b.IsPlayer(e.ExecutingForceId))
                            b.Add(e.Clock, e.ExecutingForceId, "officer-executed", actor: e.OfficerId,
                                otherNameForce: e.Occurrence.PreviousForceId);
                    }
                    break;
                }
                case ForceEliminatedEvent e:
                    b.Eliminate(e.ForceId);
                    eliminations.Add((e.Clock, e.ForceId)); break;
                case ForceSurrenderedEvent e:
                    b.Add(e.Clock, e.RecipientId, "force-absorbed", nameForce: e.ForceId);
                    b.Add(e.Clock, e.ForceId, "force-surrendered", nameForce: e.RecipientId, colorForce: e.RecipientId); break;
                case SettlementDefectedEvent e:
                    b.Add(e.Clock, e.PreviousForceId, b.IsCity(e.SettlementId) ? "city-defected" : "facility-defected", place: e.SettlementId, nameForce: e.ForceId, colorForce: e.ForceId);
                    b.Add(e.Clock, e.ForceId, b.IsCity(e.SettlementId) ? "city-surrendered" : "facility-surrendered", place: e.SettlementId, otherNameForce: e.PreviousForceId); break;
                case UnitDefectedEvent e when b.IsPlayer(e.ForceId) || b.IsPlayer(e.PreviousForceId):
                    if (b.IsPlayer(e.ForceId))
                        b.Add(e.Clock, e.ForceId, "defected-in", actor: e.CommanderId, nameForce: e.PreviousForceId, colorForce: e.PreviousForceId);
                    else
                        b.Add(e.Clock, e.PreviousForceId, "defected-out", actor: e.CommanderId, nameForce: e.ForceId, colorForce: e.ForceId);
                    break;
                // A recruited officer also emits an affiliation change; only the personnel line is kept.
                case PersonAffiliationChangedEvent { IsDefection: true, PreviousForceId: int from, ForceId: int to } e
                    when from != to && !events.OfType<RecruitmentResolvedEvent>().Any(r => r.TargetOfficerId == e.OfficerId):
                    if (b.IsPlayer(to))
                        b.Add(e.Clock, to, "defected-in", actor: e.OfficerId, nameForce: from, colorForce: from);
                    else if (b.IsPlayer(from))
                        b.Add(e.Clock, from, "defected-out", actor: e.OfficerId, nameForce: to, colorForce: to);
                    break;
                // 流放：只记我方动手的那一方；同批的脱籍事件由下面 officer-left 的过滤挡掉，不重复记成「下野」。
                case OfficerExiledEvent e when b.IsPlayer(e.ForceId):
                    b.Add(e.Clock, e.ForceId, "officer-exiled", actor: e.OfficerId, place: e.DestinationId);
                    break;
                // 下野：脱籍、但不是倒戈/流放/释放。被俘和挖角各有自己的事件，不会走到这里。
                case PersonAffiliationChangedEvent { IsDefection: false, PreviousForceId: int quit, ForceId: null } e
                    when b.IsPlayer(quit) &&
                        !events.OfType<OfficerExiledEvent>().Any(x => x.OfficerId == e.OfficerId) &&
                        !events.OfType<PrisonerReleasedEvent>().Any(x => x.OfficerId == e.OfficerId):
                    b.Add(e.Clock, quit, "officer-left", actor: e.OfficerId);
                    break;
                // 探索发现宝物：句子里点名宝物，功勋另由 MeritAwards 记在同一位武将头上。
                case SearchResolvedEvent { Result: SearchResultKind.Treasure, TreasureId: int found } e
                    when b.PersonOwner(e.OfficerId) is int foundBy && b.IsPlayer(foundBy):
                    b.Add(e.Clock, foundBy, "treasure-found", actor: e.OfficerId, place: e.PlaceId, treasure: found);
                    break;
                case RecruitmentResolvedEvent { Success: true } e:
                {
                    // 「谁在挖角」只由事件自己说了算：PersistentTask 携着发起方（Occurrence.ForceId），
                    // 被挖者事件前的所属也在 Occurrence.Target 里。旧写法拿快照前所属当发起方，
                    // 我方被挖时会算成「我军从我军挖角」，方向整个反过来。
                    int hired = e.Occurrence.ForceId;
                    int? previous = e.Occurrence.Target.ForceId;
                    if (previous == hired) break;
                    if (b.IsPlayer(hired))
                        b.Add(e.Clock, hired, previous is null ? "recruited" : "poached", actor: e.OfficerId,
                            other: e.TargetOfficerId, otherNameForce: previous);
                    else if (previous is int lost && b.IsPlayer(lost))
                        b.Add(e.Clock, lost, "poached-away", actor: e.TargetOfficerId, other: e.OfficerId, nameForce: hired);
                    break;
                }
                case SwornBrotherhoodFormedEvent e when b.IsPlayer(e.ForceId):
                    b.Add(e.Clock, e.ForceId, "sworn-brothers", actor: e.RulerId, other: e.TargetId); break;
                case MarriageFormedEvent e when b.IsPlayer(e.ForceId):
                    b.Add(e.Clock, e.ForceId, "married", actor: e.RulerId, other: e.SpouseId); break;
                // The naming event only carries the child; the parents live on the virtual-child record.
                // 模板是「我军{mother}为{father}诞下…」，句首必须是母亲；曾经把父亲填在 actor 上，读成父亲生子。
                case ChildNamedEvent e when b.IsPlayer(e.ForceId):
                {
                    var child = after.World.Simulation.VirtualChildren.FirstOrDefault(c => c.Id == e.ChildId)
                        ?? before.World.Simulation.VirtualChildren.FirstOrDefault(c => c.Id == e.ChildId);
                    b.Add(e.Clock, e.ForceId, e.IsFemale ? "child-daughter" : "child-son", actor: child?.MotherId,
                        other: child?.FatherId, nameText: e.Surname + e.GivenName);
                    break;
                }
                case WarDeclaredEvent { DeclaredWar: true } e when b.IsPlayer(e.AttackerForceId) || b.IsPlayer(e.DefenderForceId):
                    b.Add(e.Clock, b.IsPlayer(e.AttackerForceId) ? e.AttackerForceId : e.DefenderForceId, "war-declared",
                        nameForce: e.AttackerForceId, otherNameForce: e.DefenderForceId); break;
                case FoodExhaustedEvent e when b.IsPlayer(e.ForceId):
                    b.Add(e.Clock, e.ForceId, "food-exhausted", nameForce: e.ForceId); break;
                case PersonnelTerritoryTransferredEvent e:
                    b.Add(e.Clock, e.ForceId, b.IsCity(e.PlaceId) ? "city-enticed" : "facility-enticed", actor: e.OfficerId, place: e.PlaceId, nameForce: e.PreviousForceId);
                    b.Add(e.Clock, e.PreviousForceId, b.IsCity(e.PlaceId) ? "city-enticed-lost" : "facility-enticed-lost", place: e.PlaceId, nameForce: e.ForceId, colorForce: e.ForceId); break;
                case ForceFoundedEvent e:
                    b.Activate(e.ForceId, e.FounderId);
                    b.Broadcast(e.Clock, "founding", e.ForceId, actor: e.FounderId, place: e.SettlementId, everyone: true); break;
                case CityIndependenceEvent e:
                    b.Activate(e.ForceId, e.FounderId);
                    b.Broadcast(e.Clock, "independence", e.ForceId, actor: e.FounderId, place: e.SettlementId, nameForce: e.PreviousForceId, everyone: true); break;
                case ForceActivatedBySearchEvent e:
                    b.Activate(e.ActivatedForceId, after.World.Forces.Single(f => f.Id == e.ActivatedForceId).LeaderId);
                    b.Broadcast(e.Clock, "wa-discovered", e.SearchingForceId, actor: e.SearchingOfficerId, everyone: true); break;
                case ForcesConsolidatedEvent e:
                    // 只写统合后的那一方；第三方玩家由下面的 world-consolidated 解释，避免同一天两句话。
                    b.Add(e.Clock, e.SurvivorId, "consolidation", nameForce: e.SurvivorId, otherNameForce: e.AbsorbedId); break;
                case AttackRequestEstablishedEvent e:
                    b.Request(e.Clock, e.Request, "request-accepted", "request-promised"); break;
                case AttackRequestEndedEvent e:
                    b.RequestEnded(e); break;
                case AllianceFormedEvent e:
                    b.AllianceFormed(e); break;
                case AllianceVictoryEvent e:
                    b.Broadcast(e.Clock, "alliance-victory", e.VictorForceId, actor: b.Leader(e.TargetForceId), nameForce: e.VictorForceId); break;
                case AllianceEndedEvent e:
                    b.AllianceEnded(e); break;
                case AllianceMemberRemovedEvent e:
                    b.Broadcast(e.Clock, e.Reason == AllianceRemovalReason.Betrayal ? "alliance-member-expelled" : "alliance-member-left",
                        e.ForceId, actor: b.Leader(e.Alliance.TargetForceId), nameForce: e.ForceId);
                    break;
                case PeerageChangedEvent e:
                    b.Peerage(e); break;
                case EmperorTransferResolvedEvent { Invalidated: false } e:
                    b.Broadcast(e.Clock, e.Choice == EmperorTransferChoice.Support ? "emperor-supported" : "emperor-deposed", e.ForceId,
                        actor: b.Leader(e.ForceId), other: e.EmperorId, everyone: true); break;
                case EmperorDeathEvent { PreviousEmperorId: int previous, CurrentEmperorId: not null } e:
                    b.Broadcast(e.Clock, "emperor-succession", null, actor: previous, other: e.CurrentEmperorId, everyone: true); break;
                case ChainedPlotEvent { Step: ChainedPlotStep.Prelude or ChainedPlotStep.Coup } e:
                    b.Broadcast(e.Clock, e.Step == ChainedPlotStep.Prelude ? "chained-prelude" : "chained-coup", e.ForceId); break;
                case ThreeVisitsEvent e when e.Step != ThreeVisitsStep.Expired:
                    if (b.PersonOwner(e.RulerId) is int visitsOwner)
                        b.Add(e.Clock, visitsOwner, e.Step switch { ThreeVisitsStep.Recommendation => "visits-recommendation", ThreeVisitsStep.FirstVisit => "visits-first", _ => "visits-recruited" });
                    break;
                case ImperialCeremonyResolvedEvent e:
                    b.Add(e.Clock, e.ForceId, "ceremony", actor: e.RulerId); break;
                case ShanyangGongEvent e:
                    b.Broadcast(e.Clock, e.Protected ? "abdication-han" : "emperor-killed", e.ForceId, actor: b.Leader(e.ForceId), other: e.EmperorId, everyone: true); break;
                case ExpeditionMemorialEvent e:
                    b.Add(e.Clock, e.ForceId, "memorial"); break;
                case FiveTigersRecognizedEvent e:
                    b.Add(e.Clock, e.ForceId, "five-tigers"); break;
                case QiaoMarriageEvent e:
                    b.Add(e.Clock, e.ForceId, "qiao-marriage"); break;
                case SunMarriageEvent e:
                    b.Add(e.Clock, e.RecipientForceId, "sun-marriage"); break;
                case GuanduEvent e:
                    b.Add(e.Clock, e.ForceId, "guandu-won", nameForce: e.OpposingForceId);
                    b.Add(e.Clock, e.OpposingForceId, "guandu-lost", nameForce: e.ForceId); break;
                case RedCliffsEvent e:
                    b.Add(e.Clock, e.ForceId, "red-cliffs-won", nameForce: e.OpposingForceId);
                    b.Add(e.Clock, e.OpposingForceId, "red-cliffs-lost", nameForce: e.ForceId); break;
                case SimulationEndedEvent e when e.Reason == "conquest":
                    if (TerminalEvaluation.Evaluate(after.World, terminal).WinningForceId is int winning)
                        b.Add(e.Clock, winning, "unified", nameForce: winning);
                    break;
                case SimulationEndedEvent e when e.Reason == "time-limit":
                    b.Broadcast(e.Clock, "story-ended", null, everyone: true); break;
            }
        }
        foreach (var (clock, forceId) in eliminations) b.Elimination(clock, forceId, events);
        b.Facts.AddRange(MeritAwards.Read(before, after, events));
        return b.Facts.OrderBy(f => f.Clock.DayNumber).ToArray();
    }

    private sealed class Builder(StrategySnapshot before, StrategySnapshot after)
    {
        internal List<ChronicleFact> Facts { get; } = [];
        private readonly Dictionary<int, ForceState> _changed = [];
        private ForceState? Force(int? id) => id is int force && _changed.TryGetValue(force, out var current) ? current
            : before.World.Forces.FirstOrDefault(f => f.Id == id) ?? after.World.Forces.FirstOrDefault(f => f.Id == id);
        internal void ChangeLeader(int id, int leader) => _changed[id] = Force(id)! with { LeaderId = leader };
        internal void Eliminate(int id) => _changed[id] = Force(id)! with { IsEliminated = true };
        // 势力消失必须能读出为什么：劝降、统合、城池尽失、无人可用各一句，再写“灭亡”本身。
        // 只补给第三方玩家；当事双方各有自己的第一人称叙述（受降方“并吞”、投降方“投降”）。
        internal void Elimination(GameClock clock, int forceId, IReadOnlyList<DomainEvent> events)
        {
            var surrendered = events.OfType<ForceSurrenderedEvent>().FirstOrDefault(e => e.ForceId == forceId);
            var consolidated = events.OfType<ForcesConsolidatedEvent>().FirstOrDefault(e => e.AbsorbedId == forceId);
            // 最后一座城被攻占本批已有“攻占了某地”，不必再解释一遍；被系统清空说明是人没了。
            bool captured = events.OfType<SettlementCapturedEvent>().Any(e => e.PreviousOwnerId == forceId);
            bool cleared = events.OfType<SettlementNeutralizedEvent>().Any(e => e.PreviousOwnerId == forceId);
            // 守将举城献降也会让最后一个城易手，但这既不是“被攻占”，也不是“麾下无人”：
            // 只看 captured/hadCity 会把这种灭亡写成「麾下已无人可用」（2 号存档的刘备就是这样）。
            bool ceded = events.OfType<SettlementDefectedEvent>().Any(e => e.PreviousForceId == forceId && IsCity(e.SettlementId)) ||
                events.OfType<SettlementTransferredEvent>().Any(e => e.PreviousOwnerId == forceId && IsCity(e.SettlementId));
            bool hadCity = before.World.Settlements.Any(s => s.OwnerId == forceId && s.Kind == SettlementKind.City &&
                !s.IsDestroyed && !s.IsDormant);
            foreach (int audience in PlayerForceIds())
            {
                if (audience == forceId) continue;
                if (surrendered is { } s && audience != s.RecipientId)
                    this.Add(clock, audience, "world-absorbed", nameForce: s.RecipientId, otherNameForce: forceId, colorForce: s.RecipientId);
                else if (consolidated is { } c && audience != c.SurvivorId)
                    this.Add(clock, audience, "world-consolidated", nameForce: c.SurvivorId, otherNameForce: forceId, colorForce: c.SurvivorId);
                else if (surrendered is null && consolidated is null && !captured)
                    this.Add(clock, audience, ceded ? "world-city-ceded" : cleared || hadCity ? "world-people-lost" : "world-territory-lost",
                        nameForce: forceId, colorForce: forceId);
            }
            this.Broadcast(clock, "eliminated-named", forceId, nameForce: forceId);
        }
        internal void Activate(int id, int? leader) => _changed[id] = after.World.Forces.Single(f => f.Id == id) with { LeaderId = leader, IsDormant = false, IsEliminated = false };
        private IEnumerable<ForceState> ActiveForces() => before.World.Forces.Select(f => f.Id).Concat(_changed.Keys).Distinct()
            .Select(id => Force(id)!).Where(f => !f.IsEliminated && !f.IsDormant && f.LeaderId is not null);
        internal int? Leader(int? force) => Force(force)?.LeaderId;
        internal int? PersonOwner(int person) => before.World.Officers.FirstOrDefault(p => p.Id == person)?.OwnerId ?? after.World.Officers.Single(p => p.Id == person).OwnerId;
        internal bool IsCity(int place) => (before.World.Settlements.FirstOrDefault(s => s.Id == place) ?? after.World.Settlements.Single(s => s.Id == place)).Kind == SettlementKind.City;
        internal UnitState? Unit(int id) => after.World.Units.FirstOrDefault(u => u.Id == id) ?? before.World.Units.FirstOrDefault(u => u.Id == id);
        internal int? PlaceOwner(int place) => (before.World.Settlements.FirstOrDefault(s => s.Id == place) ?? after.World.Settlements.FirstOrDefault(s => s.Id == place))?.OwnerId;
        internal bool IsPlayer(int? force) => force is int id &&
            before.World.Simulation.Controls.Any(c => c.ForceId == id && c.Kind == ControllerKind.Player);
        // 天下大势只写给玩家看的势力；AI 势力之间不互投，避免每个势力都背一份全局流水。
        internal IEnumerable<int> PlayerForceIds() => before.World.Simulation.Controls
            .Where(c => c.Kind == ControllerKind.Player).Select(c => c.ForceId).Distinct();
        internal ImmutableArray<int> SiegeParticipants(int settlementId, int force)
        {
            var place = before.World.Settlements.FirstOrDefault(s => s.Id == settlementId) ?? after.World.Settlements.FirstOrDefault(s => s.Id == settlementId);
            if (place?.SiegeContributions is not { } ledger || !ledger.TryGetValue(force, out var contribution)) return [];
            return contribution.Units.Keys.OrderByDescending(id => contribution.Units[id])
                .Select(id => Unit(id)?.CommanderId).OfType<int>().Distinct().ToImmutableArray();
        }
        // 一支部队的全部随行武将。出发命令与建队可能在同一批里，前快照查不到时退到后快照。
        internal ImmutableArray<int> UnitCrew(int unitId)
        {
            var crew = before.World.Officers.Where(p => p.UnitId == unitId && p.IsServing).Select(p => p.Id).ToArray();
            if (crew.Length == 0)
                crew = after.World.Officers.Where(p => p.UnitId == unitId && p.IsServing).Select(p => p.Id).ToArray();
            return crew.OrderBy(id => id).ToImmutableArray();
        }
        // Duel and sniping name the survivor directly; a melee has no winner in the death event, so the unit that
        // dealt it the most losses stands in for the commander who finished it.
        internal int? Killer(IReadOnlyList<DomainEvent> events, OfficerDiedEvent e)
        {
            foreach (var fact in events)
                if (fact is DuelCompletedEvent duel && e.PreviousUnitId is int unit && duel.LosingUnitId == unit && duel.SurvivorId is int survivor)
                    return survivor;
                else if (fact is TacticSnipingResolvedEvent sniping && sniping.OfficerId == e.OfficerId)
                    return sniping.ActorId;
            if (e.PreviousUnitId is int target)
                return events.OfType<BattleDamageEvent>().Where(d => d.TargetUnitId == target && d.Source?.CommanderId is not null)
                    .GroupBy(d => d.AttackerId).OrderByDescending(g => g.Sum(d => (long)d.SoldierLoss))
                    .Select(g => g.First().Source?.CommanderId).FirstOrDefault();
            return null;
        }
        internal void Add(GameClock clock, int owner, string role, int? actor = null, int? other = null, int? place = null,
            int? nameForce = null, int? otherNameForce = null, Dictionary<string, string>? textKeys = null, int? colorForce = null, int? nameRank = null,
            int? targetPlace = null, long? soldiers = null, string? nameText = null, ImmutableArray<int> participants = default,
            ImmutableArray<int> crew = default, int? treasure = null)
        {
            var values = ImmutableDictionary.CreateBuilder<string, MessageBinding>();
            void Person(string key, int? id) { if (id is int person) values[key] = MessageBinding.Reference(San9.Content.Text.MessageEntityKind.Person, person); }
            Person("ruler", Leader(owner)); Person("actor", actor); Person("other", other);
            if (place is int building) values["place"] = MessageBinding.Reference(San9.Content.Text.MessageEntityKind.Settlement, building);
            if (targetPlace is int destination) values["target"] = MessageBinding.Reference(San9.Content.Text.MessageEntityKind.Settlement, destination);
            if (treasure is int item) values["treasure"] = MessageBinding.Reference(San9.Content.Text.MessageEntityKind.Treasure, item);
            if (soldiers is long count) values["soldiers"] = new(count);
            if (nameRank is int rank) values["name"] = MessageBinding.Reference(San9.Content.Text.MessageEntityKind.Rank, rank);
            var keys = (textKeys ?? []).ToImmutableDictionary().ToBuilder();
            void Name(string roleName, int? forceId)
            {
                if (keys.ContainsKey(roleName) || values.ContainsKey(roleName) || Force(forceId) is not { } force) return;
                if (force.CountryTitleId is int title) keys[roleName] = before.Information.CountryTitles.Single(t => t.Id == title).NameKey;
                else Person(roleName, force.LeaderId);
            }
            Name("name", nameForce ?? owner); Name("other-name", otherNameForce);
            if (nameText is { Length: > 0 } named) values["name"] = new(0, named);
            Facts.Add(new(clock, owner, role, Force(colorForce ?? owner)?.ColorCode, values.ToImmutable(), keys.ToImmutable())
            { Participants = participants.IsDefault ? [] : participants, Crew = crew.IsDefault ? [] : crew });
        }
        internal void Broadcast(GameClock clock, string role, int? sourceForce, int? actor = null, int? other = null, int? nameForce = null, int? otherNameForce = null, int? place = null, bool everyone = false)
        {
            foreach (var force in Audience(everyone, sourceForce, actor, other, nameForce, otherNameForce, place))
            {
                Add(clock, force.Id, role, actor, other, place: place, nameForce: nameForce, otherNameForce: otherNameForce, colorForce: sourceForce);
                if (sourceForce is null) Facts[^1] = Facts[^1] with { ForceColorCode = null };
            }
        }
        // Public facts used to be copied into every active force. Only the player, the forces named by the fact and
        // the owner of the place keep it; AI histories therefore stay near-empty except their own captures.
        private IEnumerable<ForceState> Audience(bool everyone, int? sourceForce, int? actor, int? other, int? nameForce, int? otherNameForce, int? place)
        {
            var active = ActiveForces().ToArray();
            if (everyone) return active;
            var keep = new HashSet<int>();
            void Keep(int? id) { if (id is int value) keep.Add(value); }
            void Party(int? person) { if (person is int id && PersonOwner(id) is int owner) keep.Add(owner); }
            Keep(sourceForce); Keep(nameForce); Keep(otherNameForce); Party(actor); Party(other);
            if (place is int building && PlaceOwner(building) is int holder) keep.Add(holder);
            foreach (var seat in before.World.Simulation.Controls.Where(c => c.Kind == ControllerKind.Player)) keep.Add(seat.ForceId);
            return active.Where(f => keep.Contains(f.Id));
        }
        internal void Facility(GameClock clock, int owner, int? type, int city, string role, int? namedFacility = null)
        {
            Add(clock, owner, role, place: city);
            Facts[^1] = Facts[^1] with { Values = Facts[^1].Values.Add("facility-name", type is int id ? new(id)
                : MessageBinding.Reference(San9.Content.Text.MessageEntityKind.Settlement, namedFacility!.Value)) };
        }
        internal void Request(GameClock clock, AttackRequestState request, string requesterRole, string requestedRole, int? requesterSource = null, int? requestedSource = null)
        {
            Add(clock, request.RequesterForceId, requesterRole, place: request.TargetSettlementId, nameForce: request.RequestedForceId, colorForce: requesterSource ?? request.RequestedForceId);
            Add(clock, request.RequestedForceId, requestedRole, place: request.TargetSettlementId, nameForce: request.RequesterForceId, colorForce: requestedSource ?? request.RequestedForceId);
        }
        internal void RequestEnded(AttackRequestEndedEvent e)
        {
            int? eliminated = e.Reason switch
            {
                AttackRequestEndReason.RequestedForceEliminated => e.Request.RequestedForceId,
                AttackRequestEndReason.RequesterForceEliminated => e.Request.RequesterForceId,
                AttackRequestEndReason.TargetForceEliminated => e.Request.TargetForceId,
                _ => null
            };
            if (eliminated is int lost)
            {
                Add(e.Clock, e.Request.RequesterForceId, "request-force-eliminated", place: e.Request.TargetSettlementId, nameForce: lost, colorForce: lost);
                Add(e.Clock, e.Request.RequestedForceId, "request-force-eliminated-peer", place: e.Request.TargetSettlementId, nameForce: lost, colorForce: lost);
                return;
            }
            string role = e.Reason switch
            {
                AttackRequestEndReason.Fulfilled => "request-fulfilled",
                AttackRequestEndReason.Expired => "request-expired",
                AttackRequestEndReason.Broken or AttackRequestEndReason.AllianceRealignment => "request-broken",
                AttackRequestEndReason.TargetDestroyed => "request-place-destroyed",
                AttackRequestEndReason.TargetOwnerChanged => "request-owner-changed",
                _ => throw new ArgumentOutOfRangeException(nameof(e))
            };
            int requesterSource = e.Reason == AttackRequestEndReason.Expired ? e.Request.RequesterForceId
                : e.LiableForceId ?? e.Request.RequestedForceId;
            int requestedSource = e.LiableForceId ?? e.Request.RequestedForceId;
            Request(e.Clock, e.Request, role, role + "-peer", requesterSource, requestedSource);
        }
        internal void AllianceFormed(AllianceFormedEvent e)
        {
            foreach (int force in e.Alliance.MemberForceIds)
                Add(e.Clock, force, force == e.Alliance.LeaderForceId ? "alliance-led" : "alliance-joined", actor: Leader(e.Alliance.TargetForceId), other: Leader(e.Alliance.LeaderForceId));
            Add(e.Clock, e.Alliance.TargetForceId, "alliance-formed", actor: Leader(e.Alliance.TargetForceId), other: Leader(e.Alliance.LeaderForceId));
        }
        internal void AllianceEnded(AllianceEndedEvent e)
        {
            if (e.Reason == AllianceEndReason.SubjugationSucceeded) return;
            var a = e.Alliance;
            if (e.Reason == AllianceEndReason.Betrayal && e.BetrayingForceId != a.LeaderForceId)
            {
                int betrayer = e.BetrayingForceId ?? throw new InvalidDataException("Alliance betrayal has no actor.");
                Broadcast(e.Clock, "alliance-member-left", betrayer, actor: Leader(a.TargetForceId), nameForce: betrayer);
                Broadcast(e.Clock, "alliance-empty", null, actor: Leader(a.TargetForceId));
                return;
            }
            string role = e.Reason switch { AllianceEndReason.Expired => "alliance-expired", AllianceEndReason.TargetEliminated => "alliance-target-eliminated",
                AllianceEndReason.LeaderEliminated => "alliance-leader-eliminated", AllianceEndReason.InsufficientMembers => "alliance-empty",
                AllianceEndReason.Betrayal => "alliance-betrayed", AllianceEndReason.LeaderDied => "alliance-leader-died", _ => "alliance-target-died" };
            int? source = e.Reason switch
            {
                AllianceEndReason.Expired or AllianceEndReason.InsufficientMembers => null,
                AllianceEndReason.TargetDied or AllianceEndReason.TargetEliminated => a.TargetForceId,
                _ => a.LeaderForceId
            };
            Broadcast(e.Clock, role, source, actor: Leader(a.TargetForceId), other: Leader(a.LeaderForceId),
                nameForce: e.Reason == AllianceEndReason.TargetEliminated ? a.TargetForceId : a.LeaderForceId);
        }
        internal void Peerage(PeerageChangedEvent e)
        {
            _changed[e.ForceId] = Force(e.ForceId)! with { RankId = e.RankId, CountryTitleId = e.CountryTitleId };
            if (e.Kind is PeerageChangeKind.ShanyangGong or PeerageChangeKind.HanzhongKing) return;
            var rank = before.Information.Ranks.Single(r => r.Id == e.RankId);
            var keys = new Dictionary<string, string>();
            bool emperor = e.Kind is PeerageChangeKind.Abdication or PeerageChangeKind.Proclamation;
            if (!emperor)
                Add(e.Clock, e.ForceId, e.Kind == PeerageChangeKind.Investiture ? "rank-appointed" : "rank-proclaimed", nameRank: rank.Id);
            else
            {
                string role = e.Kind == PeerageChangeKind.Abdication ? "emperor-abdication" : "emperor-proclamation";
                if (e.CountryTitleId is int title) keys["name"] = before.Information.CountryTitles.Single(t => t.Id == title).NameKey;
                else role += "-untitled";
                foreach (var force in ActiveForces())
                    Add(e.Clock, force.Id, role, actor: Leader(e.ForceId), textKeys: keys, colorForce: e.ForceId, nameRank: e.CountryTitleId is null ? rank.Id : null);
            }
        }
    }
}
