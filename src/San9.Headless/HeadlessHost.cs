using San9.Application.Diagnostics;
using San9.Core.Diagnostics;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using San9.Application;
using San9.Application.Persistence;
using San9.Content.Packages;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Headless;

public sealed class HeadlessHost
{
    private readonly TextWriter _output;
    private readonly TextWriter _error;
    private readonly HeadlessReport _report = new();
    private GameSession? _session;
    private string? _reportPath;
    private GameClock _started;

    private HeadlessHost(TextWriter output, TextWriter error) { _output = output; _error = error; }

    private readonly Dictionary<int, ForceOutcome> _outcomes = [];
    private readonly Dictionary<int, int> _forceKinds = [];
    private Func<int, bool> _groupA = id => false;

    /// <summary>Resolves the AI split options. Group A is the candidate side; the AI kind follows it unless control mode puts both sides on the original AI.</summary>
    private static (string Mode, bool Control, Func<int, bool> GroupA) ParseAiSplit(Dictionary<string, string> options, ScenarioInitialState definition)
    {
        string mode = options.GetValueOrDefault("ai-split", "none");
        bool control = options.ContainsKey("ai-control");
        HashSet<int> listed = [];
        if (options.TryGetValue("ai-split-forces", out var list))
        {
            if (mode != "ids") throw new UsageException("--ai-split-forces requires --ai-split ids.");
            foreach (string part in list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out int id))
                    throw new UsageException("Invalid force id in --ai-split-forces: " + part);
                listed.Add(id);
            }
            if (listed.Count == 0) throw new UsageException("--ai-split-forces needs at least one force id.");
        }
        else if (mode == "ids") throw new UsageException("--ai-split ids requires --ai-split-forces.");
        Func<int, bool> groupA = mode switch
        {
            "none" => id => false,
            "all" => id => true,
            "odd-even" => id => id % 2 != 0,
            "ids" => id => listed.Contains(id),
            "balanced" => BalancedGroups(definition),
            _ => throw new UsageException("Unknown --ai-split mode: " + mode)
        };
        if (control && mode is not ("odd-even" or "ids" or "balanced"))
            throw new UsageException("--ai-control needs a two-group split: --ai-split odd-even, --ai-split ids or --ai-split balanced.");
        return (mode, control, groupA);
    }

    private static Func<int, AiKind> KindSelector(Func<int, bool> groupA, bool control) =>
        control ? id => AiKind.Original : id => groupA(id) ? AiKind.Enhanced : AiKind.Original;


    /// <summary>
    /// Splits the active forces into two sides of comparable starting strength. A greedy pass seeds the split, then a
    /// deterministic local search moves one force at a time whenever that reduces the summed squared relative gap of
    /// soldiers, cities and officers. Only forces that receive a control seat take part, and neither side may end up
    /// empty. Strength comes from the authored opening state; the report's xun 0 table is what actually verifies it.
    /// </summary>
    private static Func<int, bool> BalancedGroups(ScenarioInitialState definition)
    {
        var soldiers = new Dictionary<int, long>();
        var cities = new Dictionary<int, long>();
        var officers = new Dictionary<int, long>();
        foreach (var place in definition.Settlements)
        {
            if (place.OwnerId is not int owner || place.IsDormant) continue;
            soldiers[owner] = soldiers.GetValueOrDefault(owner) + place.Soldiers;
            if (place.Kind == SettlementKind.City) cities[owner] = cities.GetValueOrDefault(owner) + 1;
        }
        foreach (var person in definition.Officers)
            if (person.State.OwnerId is int owner && !person.State.IsDormant)
                officers[owner] = officers.GetValueOrDefault(owner) + 1;
        int[] active = definition.Forces.Where(f => !f.IsDormant).Select(f => f.Id).OrderBy(id => id).ToArray();
        long totalSoldiers = active.Sum(id => soldiers.GetValueOrDefault(id));
        long totalCities = active.Sum(id => cities.GetValueOrDefault(id));
        long totalOfficers = active.Sum(id => officers.GetValueOrDefault(id));
        double Score(int id) => (totalSoldiers == 0 ? 0 : (double)soldiers.GetValueOrDefault(id) / totalSoldiers)
            + (totalCities == 0 ? 0 : (double)cities.GetValueOrDefault(id) / totalCities)
            + (totalOfficers == 0 ? 0 : (double)officers.GetValueOrDefault(id) / totalOfficers);
        HashSet<int> groupA = [];
        double left = 0, right = 0;
        foreach (int id in active.OrderByDescending(Score).ThenBy(id => id))
        {
            double score = Score(id);
            if (left <= right) { groupA.Add(id); left += score; }
            else right += score;
        }
        // Summed squared relative gap: 0 when both sides hold the same amount of every metric, 1 per metric at worst.
        double Gap()
        {
            long soldiersA = 0, soldiersB = 0, citiesA = 0, citiesB = 0, officersA = 0, officersB = 0;
            foreach (int id in active)
            {
                bool inA = groupA.Contains(id);
                soldiersA += inA ? soldiers.GetValueOrDefault(id) : 0;
                soldiersB += inA ? 0 : soldiers.GetValueOrDefault(id);
                citiesA += inA ? cities.GetValueOrDefault(id) : 0;
                citiesB += inA ? 0 : cities.GetValueOrDefault(id);
                officersA += inA ? officers.GetValueOrDefault(id) : 0;
                officersB += inA ? 0 : officers.GetValueOrDefault(id);
            }
            double gap = 0;
            foreach (var (first, second) in new[] { (soldiersA, soldiersB), (citiesA, citiesB), (officersA, officersB) })
            {
                double sum = first + second;
                if (sum == 0) continue;
                double relative = (first - second) / sum;
                gap += relative * relative;
            }
            return gap;
        }
        double gapBefore = Gap();
        for (int pass = 0; pass < 16; pass++)
        {
            bool improved = false;
            foreach (int id in active)
            {
                bool wasInA = groupA.Contains(id);
                if (wasInA ? groupA.Count == 1 : groupA.Count == active.Length - 1) continue;
                if (wasInA) groupA.Remove(id); else groupA.Add(id);
                double after = Gap();
                if (after < gapBefore - 1e-12) { improved = true; gapBefore = after; }
                else if (wasInA) groupA.Add(id); else groupA.Remove(id);
            }
            if (!improved) break;
        }
        return groupA.Contains;
    }

    /// <summary>
    /// Resolves the scripted search policy of the player seat. The headless player seat only ever issues development
    /// commands, so no search encounter can be reached without this option. Every combination is validated instead of
    /// silently ignored, because a silently empty search run would look exactly like "the event never fires".
    /// </summary>
    private static (string Policy, bool All, int[] Targets, int Limit, bool Accept, bool Suppress) ParseSearchPolicy(
        Dictionary<string, string> options)
    {
        string policy = options.GetValueOrDefault("search-policy", "none");
        if (policy is not ("none" or "targets")) throw new UsageException("Unknown --search-policy mode: " + policy);
        bool hasTargets = options.TryGetValue("search-targets", out string? targetText);
        if (policy == "none" && hasTargets) throw new UsageException("--search-targets requires --search-policy targets.");
        if (policy == "targets" && !hasTargets) throw new UsageException("--search-policy targets requires --search-targets.");
        bool all = false;
        int[] targets = [];
        if (hasTargets)
        {
            if (targetText == "all") all = true;
            else
            {
                var parsed = new List<int>();
                foreach (string part in targetText!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out int id))
                        throw new UsageException("Invalid place id in --search-targets: " + part);
                    parsed.Add(id);
                }
                if (parsed.Count == 0) throw new UsageException("--search-targets needs at least one place id.");
                targets = parsed.Distinct().ToArray();
            }
        }
        int limit = options.TryGetValue("search-limit", out var limitText) && int.TryParse(limitText, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedLimit)
            ? parsedLimit : options.ContainsKey("search-limit") ? throw new UsageException("Invalid search limit.") : 4;
        if (limit <= 0) throw new UsageException("Search limit must be positive.");
        string answer = options.GetValueOrDefault("search-answer", "decline");
        if (answer is not ("decline" or "accept")) throw new UsageException("Unknown --search-answer mode: " + answer);
        return (policy, all, targets, limit, answer == "accept", options.ContainsKey("suppress-search-choices"));
    }

    /// <summary>
    /// Picks the next real search order for a player force: an idle officer of the root corps plus a destination the
    /// force may actually search. Every pair goes through the same journey preview the command window uses, so a
    /// planned order is never rejected. Officers rank by total ability because each search event gates on one of the
    /// four abilities. Only the root corps qualifies: <c>CorpsControl.IsPlayerRoot</c> is what lets a search open an
    /// event at all, so a delegated corps would waste the order.
    /// </summary>
    private bool TryNextSearch(int forceId, bool all, int[] targets, int rotation, HashSet<int> used, out int actor, out int target)
    {
        actor = 0;
        target = 0;
        var world = _session!.Snapshot;
        if (world.Simulation.Boundary != SimulationBoundary.Stable) return false;
        var root = world.Corps.FirstOrDefault(c => c.OwnerId == forceId && c.IsRoot);
        if (root is null) return false;
        var legal = _session.GetSearchPlaces(forceId);
        int[] ordered = all ? legal.ToArray() : targets.Where(legal.Contains).ToArray();
        if (ordered.Length == 0) return false;
        var pool = world.Officers
            .Where(p => p.OwnerId == forceId && p.IsServing && !p.IsDormant && !p.Acted && !used.Contains(p.Id) &&
                p.SettlementId is int home && world.Settlements.Any(s => s.Id == home && s.CorpsId == root.Id))
            .OrderByDescending(p => p.BaseAbilities.War + p.BaseAbilities.Intelligence + p.BaseAbilities.Politics + p.BaseAbilities.Leadership)
            .ThenBy(p => p.Id).ToArray();
        if (pool.Length == 0) return false;
        if (pool.Length < 2) return false;
        // One officer always stays idle for the development order; a run that never develops fails its own check.
        pool = pool.Take(pool.Length - 1).ToArray();
        // A wide destination list would cost one preview per officer per place; scanning a bounded window that rotates
        // with the xun keeps the run affordable while still covering every place over time.
        int window = Math.Min(ordered.Length, 8);
        for (int offset = 0; offset < window; offset++)
        {
            int destination = ordered[(rotation + offset) % ordered.Length];
            foreach (var person in pool)
            {
                if (!_session.GetPersonnelJourney(forceId, person.Id, destination, PersonnelJourneyKind.Search, includeAdvice: false).Available) continue;
                actor = person.Id;
                target = destination;
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Answers one pending daily task. Encounters that require a choice object are answered through the same public
    /// prompt the client reads, so the recorded option list is the option list the player would have seen. The accept
    /// flag must agree with the chosen option or <c>PersonnelMissionRule.AcceptsResponse</c> rejects the command.
    /// </summary>
    private RespondDailyTaskCommand AnswerDailyTask(Guid commandId, int force, long sequence, PersistentTask task, bool accept,
        out SearchEncounterRecord? record)
    {
        record = null;
        int step = task.ResolutionStep;
        int place = task.Journey?.DestinationPlaceId ?? -1;
        switch (task.SearchEncounter)
        {
            case null:
                // Diplomacy and other non-search tasks keep the original verification policy: decline.
                return new RespondDailyTaskCommand(commandId, force, sequence, task.Id, step, false);
            case PersonSearchEncounter:
                record = new(0, force, task.OfficerId, place, nameof(PersonSearchEncounter), null, step,
                    accept ? "recruit" : "observe", ["recruit", "observe"]);
                return new RespondDailyTaskCommand(commandId, force, sequence, task.Id, step, accept);
            case CommunitySearchEncounter:
            {
                var prompt = _session!.GetCommunitySearchPrompt() ?? throw new VerificationException("Community search prompt is missing.");
                var options = prompt.Options;
                var chosen = accept ? options.FirstOrDefault(o => o.Choice is not (CommunitySearchChoice.Decline or CommunitySearchChoice.Execute))
                    : options.FirstOrDefault(o => o.Choice == CommunitySearchChoice.Decline);
                chosen ??= options[0];
                bool accepted = chosen.Choice is not (CommunitySearchChoice.Decline or CommunitySearchChoice.Execute);
                record = new(0, force, task.OfficerId, place, nameof(CommunitySearchEncounter), prompt.EventId, step,
                    chosen.Choice.ToString(), options.Select(o => o.Choice.ToString()).ToArray());
                return new RespondDailyTaskCommand(commandId, force, sequence, task.Id, step, accepted) { CommunitySearch = chosen.Choice };
            }
            case ConflictSearchEncounter:
            {
                var prompt = _session!.GetSearchConflictPrompt() ?? throw new VerificationException("Search conflict prompt is missing.");
                var options = prompt.Options;
                var chosen = accept ? options.FirstOrDefault(o => o.Choice is not (SearchConflictChoice.Decline or SearchConflictChoice.Execute))
                    : options.FirstOrDefault(o => o.Choice == SearchConflictChoice.Decline);
                chosen ??= options[0];
                bool accepted = chosen.Choice is not (SearchConflictChoice.Decline or SearchConflictChoice.Execute);
                record = new(0, force, task.OfficerId, place, nameof(ConflictSearchEncounter), prompt.EventId, step,
                    chosen.Choice.ToString(), options.Select(o => o.Choice.ToString()).ToArray());
                return new RespondDailyTaskCommand(commandId, force, sequence, task.Id, step, accepted) { SearchConflict = chosen.Choice };
            }
            case MerchantInvestmentEncounter:
            {
                var prompt = _session!.GetMerchantInvestmentPrompt() ?? throw new VerificationException("Merchant investment prompt is missing.");
                var choice = accept ? MerchantInvestmentChoice.Invest : MerchantInvestmentChoice.Decline;
                record = new(0, force, task.OfficerId, place, nameof(MerchantInvestmentEncounter), prompt.EventId, step,
                    choice.ToString(), Enum.GetNames<MerchantInvestmentChoice>());
                return new RespondDailyTaskCommand(commandId, force, sequence, task.Id, step, choice == MerchantInvestmentChoice.Invest)
                    { MerchantInvestment = new MerchantInvestmentResponse(choice, accept ? prompt.MinimumInvestment : 0) };
            }
            case ShanyangGongEncounter:
            {
                var prompt = _session!.GetShanyangGongPrompt() ?? throw new VerificationException("Shanyang Gong prompt is missing.");
                if (!prompt.ChoosingCountryTitle)
                {
                    record = new(0, force, task.OfficerId, place, nameof(ShanyangGongEncounter), "shanyang-gong", step,
                        accept ? "protect" : "depose", ["protect", "depose"]);
                    return new RespondDailyTaskCommand(commandId, force, sequence, task.Id, step, accept);
                }
                if (prompt.CountryTitleIds.IsEmpty) throw new VerificationException("Country title selection has no candidates.");
                int title = prompt.CountryTitleIds[0];
                record = new(0, force, task.OfficerId, place, nameof(ShanyangGongEncounter), "shanyang-gong", step,
                    "protect:" + title.ToString(CultureInfo.InvariantCulture),
                    prompt.CountryTitleIds.Select(id => id.ToString(CultureInfo.InvariantCulture)).ToArray());
                return new RespondDailyTaskCommand(commandId, force, sequence, task.Id, step, true) { CountryTitleId = title };
            }
            default:
            {
                string? eventId = task.SearchEncounter switch
                {
                    MysticBookOfferEncounter e => e.EventId,
                    MysticBookReturnEncounter e => e.EventId,
                    ScholarInsultEncounter e => e.EventId,
                    LongevityEncounter e => e.EventId,
                    TreasureMonumentEncounter e => e.EventId,
                    ScholarReturnEncounter e => e.EventId,
                    TigerSearchEncounter e => e.EventId,
                    BeastSearchEncounter e => e.EventId,
                    _ => null
                };
                record = new(0, force, task.OfficerId, place, task.SearchEncounter.GetType().Name, eventId, step,
                    accept ? "accept" : "decline", ["accept", "decline"]);
                return new RespondDailyTaskCommand(commandId, force, sequence, task.Id, step, accept);
            }
        }
    }

    private void RecordAiSplit(string mode, bool control, Func<int, bool> groupA)
    {
        _groupA = groupA;
        _report.AiSplit = mode;
        _report.AiControl = control;
        var world = _session!.Snapshot;
        _report.GroupAForceIds.AddRange(world.Forces.Where(f => !f.IsDormant && groupA(f.Id)).Select(f => f.Id).OrderBy(id => id));
        _report.EnhancedForceIds.AddRange(world.Simulation.Controls.Where(s => s.AiKind == AiKind.Enhanced).Select(s => s.ForceId).OrderBy(id => id));
        RefreshForceKinds();
    }

    /// <summary>
    /// Reads a --load file as a bare save envelope. The in-game save slot wraps the envelope as { header, save },
    /// while a headless checkpoint is already the envelope; both are accepted, and the slice is re-serialized from
    /// the parsed element so the original number text survives.
    /// </summary>
    private static ReadOnlyMemory<byte> LoadBytes(string path)
    {
        byte[] bytes;
        try { bytes = File.ReadAllBytes(Path.GetFullPath(path)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { throw new UsageException("Could not read --load file: " + path + " (" + error.Message + ")"); }
        using var document = JsonDocument.Parse(bytes);
        return document.RootElement.ValueKind == JsonValueKind.Object &&
            document.RootElement.TryGetProperty("save", out var save) && save.ValueKind == JsonValueKind.Object
            ? JsonSerializer.SerializeToUtf8Bytes(save)
            : bytes;
    }

    /// <summary>
    /// Applies the seat switches a loaded save cannot carry. A player seat has to be handed to the computer before
    /// an autonomous run can advance, and a candidate force is switched to another AI implementation. Both go
    /// through the public operations the game itself uses, so a verification run exercises the real transitions.
    /// </summary>
    private void ApplySeatOverrides(Dictionary<string, string> options)
    {
        if (options.TryGetValue("hand-over", out var handOver))
            foreach (string part in handOver.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out int forceId))
                    throw new UsageException("Invalid --hand-over force id: " + part);
                var result = _session!.HandOverForce(forceId);
                if (result.Disposition != SessionDisposition.Accepted)
                    throw new UsageException($"--hand-over {forceId} rejected: {result.Rejection}.");
            }
        if (options.TryGetValue("force-ai-kind", out var kinds))
            foreach (string part in kinds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string[] bits = part.Split(':');
                if (bits.Length != 2 ||
                    !int.TryParse(bits[0], NumberStyles.None, CultureInfo.InvariantCulture, out int forceId) ||
                    !Enum.TryParse(bits[1], ignoreCase: true, out AiKind kind))
                    throw new UsageException("Invalid --force-ai-kind entry (expected id:Original|Enhanced): " + part);
                var result = _session!.SetForceAiKind(forceId, kind);
                if (result.Disposition != SessionDisposition.Accepted)
                    throw new UsageException($"--force-ai-kind {part} rejected: {result.Rejection}.");
            }
    }

    private void RefreshForceKinds()
    {
        foreach (var seat in _session!.Snapshot.Simulation.Controls) _forceKinds[seat.ForceId] = (int)seat.AiKind;
    }

    private ForceOutcome Outcome(int forceId)
    {
        if (_outcomes.TryGetValue(forceId, out var outcome)) return outcome;
        return _outcomes[forceId] = new(forceId, _groupA(forceId) ? "A" : "B", _forceKinds.GetValueOrDefault(forceId, 0));
    }

    private void AggregateForceEvents(IEnumerable<DomainEvent> events, int? xun)
    {
        foreach (var entry in events)
        {
            if (entry is SettlementCapturedEvent captured)
            {
                if (captured.Source.ForceId is int winner) Outcome(winner).Captures++;
                if (captured.PreviousOwnerId is int loser) Outcome(loser).Losses++;
            }
            else if (entry is ForceEliminatedEvent eliminated && xun is int at)
                Outcome(eliminated.ForceId).EliminatedXun ??= at;
        }
    }

    /// <summary>Pure observation of the published snapshot; it never applies, requests or renumbers anything.</summary>
    private void SampleForces(int xun)
    {
        var world = _session!.Snapshot;
        foreach (var force in world.Forces)
        {
            if (force.IsDormant) continue;
            int cities = 0;
            long soldiers = 0;
            foreach (var place in world.Settlements)
            {
                if (place.OwnerId != force.Id || place.IsDormant || place.IsDestroyed) continue;
                if (place.Kind == SettlementKind.City) cities++;
                soldiers += place.Soldiers;
            }
            foreach (var unit in world.Units) if (unit.OwnerId == force.Id) soldiers += unit.Soldiers;
            int officers = 0;
            foreach (var person in world.Officers) if (person.OwnerId == force.Id) officers++;
            long money = 0, food = 0;
            foreach (var corps in world.Corps)
                if (corps.OwnerId == force.Id) { money += corps.Treasury.Money; food += corps.Treasury.Food; }
            Outcome(force.Id);
            _report.ForceSamples.Add(new(xun, force.Id, _groupA(force.Id) ? "A" : "B",
                _forceKinds.GetValueOrDefault(force.Id, 0), cities, soldiers, officers, money, food)
                { Trust = force.Trust, BaseTrust = force.BaseTrust });
        }
    }

    public static int Run(string[] args) => Run(args, Console.Out, Console.Error);

    public static int Run(string[] args, TextWriter output, TextWriter error) => new HeadlessHost(output, error).Execute(args);

    private int Execute(string[] args)
    {
        var timer = Stopwatch.StartNew();
        int exitCode = 0;
        try
        {
            var options = Parse(args);
            _report.Mode = args[0];
            if (_report.Mode == "verify")
            {
                string output = Path.GetFullPath(Required(options, "output"));
                _reportPath = Path.Combine(output, "report.json");
                Verify(options, output);
            }
            else
            {
                _reportPath = Path.GetFullPath(Required(options, "report"));
                Replay(options);
            }
            _report.Success = true;
        }
        catch (UsageException error) { exitCode = Fail(2, "usage", error); }
        catch (ContentException error) { exitCode = Fail(3, "content", error); }
        catch (SaveException error) { exitCode = Fail(4, "save-" + error.Failure, error); }
        catch (CommandLogException error) { exitCode = Fail(5, "replay", error, error.Line); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { exitCode = Fail(6, "io", error); }
        catch (VerificationException error) { exitCode = Fail(7, "verification", error); }
        catch (Exception error) { exitCode = Fail(8, "unexpected", error); }
        finally
        {
            if (_session is not null)
            {
                _report.ForceOutcomes.AddRange(_outcomes.Values.OrderBy(o => o.ForceId));
                _report.RulesVersionWarnings = _report.RulesVersionWarnings.Union(_session.RulesVersionWarnings).ToList();
                _report.Seed = _session.Snapshot.Simulation.InitialSeed;
                _report.Terminal = _session.GetTerminalResult();
                _report.Ending = _session.Ending;
                _report.CompletedXun = _started == default ? 0 : (_session.Snapshot.Clock.DayNumber - _started.DayNumber) / 10;
                _report.Coverage = new(_session.Snapshot.Forces.Count, _session.Snapshot.Settlements.Count,
                    _session.Snapshot.Officers.Count, _session.Snapshot.Units.Count, _session.Snapshot.Corps.Count,
                    _session.Snapshot.Treasures.Count, _session.Snapshot.Relations.Count);
            }
            _report.ElapsedMilliseconds = timer.ElapsedMilliseconds;
            foreach (var warning in _report.RulesVersionWarnings) _error.WriteLine(warning.Message);
            if (_reportPath is not null)
            {
                try { Write(_reportPath, CanonicalJson.Encode(_report)); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                { exitCode = Fail(6, "report-io", error); }
            }
            _output.WriteLine(CanonicalJson.Text(_report));
        }
        return exitCode;
    }

    private void SummarizeEvents(IEnumerable<DomainEvent> events)
    {
        foreach (var entry in events)
        {
            if (entry is BattleDamageEvent damage)
            {
                _report.BattleSoldierLoss += damage.SoldierLoss;
                _report.BattleDead += damage.Dead;
            }
            if (entry is UnitTerminatedEvent terminated) _report.UnrecoveredSoldiers += terminated.UnrecoveredSoldiers;
            string? lifecycle = entry switch
            {
                OfficerAppearedEvent => "officer-appeared",
                OfficerDiedEvent e => "officer-died-" + e.Cause.ToString().ToLowerInvariant(),
                OfficerInjuryRecoveredEvent => "injury-recovered",
                FreeOfficerMigratedEvent => "free-officer-migrated",
                OfficerAbilityGrownEvent => "ability-grown",
                TacticProficiencyGrownEvent => "proficiency-grown",
                TacticLearnedEvent => "tactic-learned",
                TacticStudyOfferedEvent => "study-offered",
                TacticStudyDecidedEvent => "study-decided",
                DuelStartedEvent => "duel-started",
                DuelStrikeEvent => "duel-strike",
                DuelCompletedEvent => "duel-completed",
                DuelSuccessionRequestedEvent => "duel-succession-requested",
                _ => null
            };
            if (lifecycle is not null)
                _report.LifecycleEvents[lifecycle] = _report.LifecycleEvents.GetValueOrDefault(lifecycle) + 1;
            string? diplomacyStrategy = entry switch
            {
                GiftResolvedEvent => "gift-resolved",
                PrisonerReturnResolvedEvent => "prisoner-return-resolved",
                CompensationQuotedEvent => "compensation-quoted",
                AttackRequestResolvedEvent => "attack-request-resolved",
                AttackRequestEstablishedEvent => "attack-request-established",
                AttackRequestEndedEvent => "attack-request-ended",
                SurrenderResolvedEvent => "surrender-resolved",
                ForceSurrenderedEvent => "force-surrendered",
                AllianceFormedEvent => "alliance-formed",
                AllianceEndedEvent => "alliance-ended",
                AllianceVictoryEvent => "alliance-victory",
                AllianceParticipationDecidedEvent => "alliance-participation",
                UnitStrategyResolvedEvent strategy => "unit-strategy-" + strategy.Strategy.ToString().ToLowerInvariant(),
                BurnResolvedEvent => "burn-resolved",
                AlienateResolvedEvent => "alienate-resolved",
                SeizeResolvedEvent => "seize-resolved",
                GossipResolvedEvent => "gossip-resolved",
                _ => null
            };
            if (diplomacyStrategy is not null)
                _report.DiplomacyStrategyEvents[diplomacyStrategy] = _report.DiplomacyStrategyEvents.GetValueOrDefault(diplomacyStrategy) + 1;
            if (entry is DevelopmentCompletedEvent developed)
            {
                _report.DevelopmentCommands++;
                string activity = developed.Command.Activity.ToString();
                _report.Activities[activity] = _report.Activities.GetValueOrDefault(activity) + 1;
            }
            if (entry is ResourceChangedEvent resource)
            {
                _report.ResourceShortfall += resource.Shortfall;
                _report.SaturationLoss += resource.SaturationLoss;
            }
            string? military = entry switch
            {
                UnitDeployedEvent => "unit-deployed",
                FacilityConstructionChangedEvent { Phase: "started" } => "construction-started",
                FacilityConstructionChangedEvent { Phase: "completed" } => "construction-completed",
                FacilityConstructionChangedEvent => "construction-changed",
                TacticActivatedEvent => "tactic-activated",
                DuelStartedEvent => "duel-started",
                DuelCompletedEvent => "duel-completed",
                DuelSuccessionRequestedEvent => "duel-succession-requested",
                UnitMovedEvent { Status: NavigationStatus.Unreachable } => "unit-blocked",
                UnitMovedEvent { Status: NavigationStatus.Planning } => "unit-planning",
                UnitMovedEvent { Status: NavigationStatus.Waiting } => "unit-waiting",
                UnitMovedEvent => "unit-moved",
                UnitOrderChangedEvent { Reason: "target-invalid" } => "unit-target-invalid",
                UnitOrderChangedEvent => "unit-order-changed",
                  UnitAbsorbedEvent => "unit-absorbed",
                  BattleDamageEvent => "battle-damage",
                  UnitTerminatedEvent => "unit-terminated",
                  SettlementCapturedEvent => "settlement-captured",
                  FacilityDestroyedEvent => "facility-destroyed",
                  ForceEliminatedEvent => "force-eliminated",
                _ => null
            };
            if (military is not null)
                _report.MilitaryEvents[military] = _report.MilitaryEvents.GetValueOrDefault(military) + 1;
            string? personnel = entry switch
            {
                TaskStartedEvent { Task.Journey: not null } => "journey-started",
                SearchResolvedEvent { DiscoveredOfficerId: not null } => "person-discovered",
                SearchResolvedEvent => "search-no-person",
                RecruitmentResolvedEvent { Success: true } => "recruitment-success",
                RecruitmentResolvedEvent => "recruitment-failure",
                OfficerMovedEvent => "officer-moved",
                AdviserAppointedEvent => "adviser-appointed",
                OfficerRewardedEvent => "officer-rewarded",
                OfficerExiledEvent => "officer-exiled",
                CorpsDissolvedEvent => "corps-dissolved",
                CorpsCreatedEvent => "corps-created",
                CorpsChangedEvent => "corps-changed",
                CorpsLeaderChangedEvent => "corps-leader-changed",
                CommanderChangedEvent => "commander-changed",
                PersonnelReturnedEvent => "personnel-returned",
                PersonnelTerritoryTransferredEvent => "personnel-territory-transferred",
                PrisonerReleasedEvent => "prisoner-released",
                OfficeAssignedEvent => "office-assigned",
                TreasureTransferredEvent { Reason: "grant" } => "treasure-granted",
                TreasureTransferredEvent { Reason: "confiscate" } => "treasure-confiscated",
                _ => null
            };
            string? searchResolution = entry switch
            {
                CommunitySearchResolvedEvent => "community",
                SearchConflictResolvedEvent => "conflict",
                MerchantInvestmentResolvedEvent => "merchant-investment",
                LongevityResolvedEvent => "longevity",
                TreasureMonumentResolvedEvent => "treasure-monument",
                ScholarReturnResolvedEvent => "scholar-return",
                ScholarInsultResolvedEvent => "scholar-insult",
                MysticBookOfferResolvedEvent => "mystic-book-offer",
                MysticBookReturnResolvedEvent => "mystic-book-return",
                TigerSearchResolvedEvent => "tiger",
                BeastSearchResolvedEvent => "beast",
                DivinerVisitResolvedEvent => "diviner-visit",
                PhysicianVisitResolvedEvent => "physician-visit",
                SageVisitResolvedEvent => "sage-visit",
                WomenVisitResolvedEvent => "women-visit",
                ImperialCeremonyResolvedEvent => "imperial-ceremony",
                SearchHealingResolvedEvent => "healing",
                ForceActivatedBySearchEvent => "force-activation",
                ShanyangGongEvent => "shanyang-gong",
                _ => null
            };
            if (searchResolution is not null)
                _report.SearchEventResolutions[searchResolution] = _report.SearchEventResolutions.GetValueOrDefault(searchResolution) + 1;
            if (personnel is null) continue;
            _report.PersonnelEvents[personnel] = _report.PersonnelEvents.GetValueOrDefault(personnel) + 1;
            _report.Goal = "G04";
            _report.Scope = "Personnel, corps governance and economic cycles; recorded event counts describe exercised paths, not every G04 acceptance case. No warfare or complete strategic AI.";
        }
        if (_report.MilitaryEvents.Count > 0)
        {
            _report.Goal = "G05";
            _report.Scope = "Military deployment, daily movement and transport/return through public commands; event counts describe exercised paths, not every G05 acceptance case. Combat and complete strategic AI remain pending.";
        }
        if (_report.MilitaryEvents.ContainsKey("battle-damage"))
        {
            _report.Goal = "G06";
            _report.Scope = "Ordinary battles, capture, force elimination and deterministic replay; event counts describe exercised paths. Advanced warfare and complete strategic AI remain pending.";
        }
        if (_report.MilitaryEvents.Keys.Any(key => key.StartsWith("construction-", StringComparison.Ordinal) || key == "tactic-activated"))
        {
            _report.Goal = "G07";
            _report.Scope = "Construction or tactics through public simulation and deterministic replay; event counts describe exercised paths, not complete G07 acceptance.";
        }
        if (_report.DiplomacyStrategyEvents.Count > 0)
        {
            _report.Goal = "G08";
            _report.Scope = "Diplomacy or strategies through public commands, explicit player decisions, save and replay; event counts describe exercised paths, not complete G08 acceptance or full strategic AI.";
        }
        if (_report.LifecycleEvents.Count > 0)
        {
            _report.Goal = "G09";
            _report.Scope = "Lifecycle and duel event counts describe exercised paths through public simulation, save and replay; they do not imply every lifecycle branch or full strategic AI was exercised.";
        }
    }

    private int Fail(int code, string category, Exception error, int? line = null)
    {
        _report.Success = false;
        _report.TerminationReason = "failure";
        _report.FirstFailure ??= new(category, error.Message + (error.InnerException is null ? "" : " " + error.InnerException.Message), line);
        return code;
    }

    private void Replay(Dictionary<string, string> options)
    {
        var definition = Content(options);
        var (splitMode, splitControl, groupA) = ParseAiSplit(options, definition);
        if ((options.ContainsKey("ai-split") || options.ContainsKey("ai-split-forces") || splitControl) &&
            (options.ContainsKey("load") || options.ContainsKey("restore")))
            throw new UsageException("--ai-split options cannot combine with --load or --restore: the seats already carry the AI kind.");
        string log = Path.GetFullPath(Required(options, "log"));
        _report.CommandLog = log;
        var header = CommandLogService.ReadHeader(log);
        try { header.OriginalAi.Validate(definition.Officers.Select(o => o.State.Id).Concat(header.Definitions.OfficerIds).ToHashSet(), definition.Military); }
        catch (InvalidDataException error) { throw new CommandLogException(1, "Invalid original AI policy.", error); }
        header.Definitions.Validate(definition);
        if ((!header.Definitions.OfficerIds.IsEmpty || !header.Definitions.Forces.IsEmpty) && !options.ContainsKey("load") && !options.ContainsKey("restore"))
            throw new UsageException("Command scripts with added definitions require a starting save via --restore or --load.");
        definition = definition with { OriginalAi = header.OriginalAi };
        _session = options.TryGetValue("load", out string? load) ? SaveService.Load(load, definition) :
            options.TryGetValue("restore", out string? restore) ? SaveService.Read(restore, definition) : GameSession.Start(definition, header.Seed, header.ComputerDamageBonusPercent, battleDeathsEnabled: header.BattleDeathsEnabled, playerForceController: header.PlayerForceController, settings: header.NewGame, playerForceIds: header.PlayerForceIds, aiKindSelector: KindSelector(groupA, splitControl));
        _session.ConfigureCompanion(header.Companion);
        RecordAiSplit(splitMode, splitControl, groupA);
        _started = _session.Snapshot.Clock;
        var result = CommandLogService.Replay(log, _session);
        _report.AcceptedOperations = result.Accepted;
        _report.AlreadyProcessedOperations = result.AlreadyProcessed;
        SummarizeEvents(result.Events);
        AggregateForceEvents(result.Events, null);
        _report.WaitCommands = result.Attempts.Count(a => a.Disposition == SessionDisposition.Accepted && a.Request?.Operation is CommandOperation { Command: WaitCommand });
        _report.EventLog = Path.ChangeExtension(_reportPath!, ".events.jsonl");
        _report.AttemptLog = Path.ChangeExtension(_reportPath!, ".attempts.jsonl");
        WriteLines(_report.EventLog, result.Events.Select(e => CanonicalJson.Text<DomainEvent>(e)));
        WriteLines(_report.AttemptLog, result.Attempts.Select(a => CanonicalJson.Text(a)));
        if (options.TryGetValue("save", out string? save)) SaveService.Write(save, _session);
        if (result.FirstFailure is not null)
            throw new CommandLogException(result.FirstFailure.Line, "Operation rejected: " + result.FirstFailure.Rejection);
        _report.TerminationReason = _session.Snapshot.Simulation.TerminalReason ?? "log-complete";
    }

    private void Verify(Dictionary<string, string> options, string output)
    {
        int xuns = options.TryGetValue("xuns", out var value) && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) ? parsed :
            options.ContainsKey("xuns") ? throw new UsageException("Invalid xun count.") : 36;
        if (xuns <= 0) throw new UsageException("Xun count must be positive.");
        ulong seed = options.TryGetValue("seed", out value) && ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out ulong parsedSeed) ? parsedSeed :
            options.ContainsKey("seed") ? throw new UsageException("Invalid seed.") : 190UL;
        if (options.TryGetValue("strategy", out var strategy) && strategy is not ("simple" or "autonomous")) throw new UsageException("Unknown strategy.");
        bool autonomous = strategy == "autonomous";
        _report.Policy = strategy ?? "scripted";
        int sampleEvery = options.TryGetValue("sample-every", out var interval) && int.TryParse(interval, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedInterval) ? parsedInterval :
            options.ContainsKey("sample-every") ? throw new UsageException("Invalid sample interval.") : 1;
        if (sampleEvery <= 0) throw new UsageException("Sample interval must be positive.");
        _report.SampleEvery = sampleEvery;
        var (searchPolicy, searchAll, searchTargets, searchLimit, searchAccept, suppressChoices) = ParseSearchPolicy(options);
        // Only a player seat can issue a search, and only a player seat reaches the search event gates at all.
        if (searchPolicy != "none" && autonomous)
            throw new UsageException("--search-policy needs a player seat: use --strategy simple, not autonomous.");
        _report.SearchPolicy = searchPolicy;
        _report.SearchAllTargets = searchAll;
        _report.SearchTargets.AddRange(searchTargets);
        _report.SearchLimit = searchLimit;
        _report.SearchAnswer = searchAccept ? "accept" : "decline";
        _report.SuppressSearchChoices = suppressChoices;
        // Companion settings are host configuration and never travel in a save, so every session this run rebuilds
        // from a save has to be reconfigured or the two sessions would diverge on the first search event.
        CompanionSettings? companion = suppressChoices ? new CompanionSettings { SuppressSearchChoiceEvents = true } : null;
        var definition = Content(options);
        var (splitMode, splitControl, groupA) = ParseAiSplit(options, definition);
        _session = GameSession.Start(definition, seed,
            playerForceController: autonomous ? ControllerKind.Automatic : ControllerKind.Player,
            aiKindSelector: KindSelector(groupA, splitControl), companionSettings: companion);
        RecordAiSplit(splitMode, splitControl, groupA);
        var commandHeader = CommandLogService.CreateHeader(_session);
        List<SessionRequest> requests = [];
        _started = _session.Snapshot.Clock;
        var restored = GameSession.Restore(definition, _session.Capture());
        if (companion is not null) restored.ConfigureCompanion(companion);
        Directory.CreateDirectory(output);
        File.Delete(Path.Combine(output, "divergence.json"));
        SaveService.Write(Path.Combine(output, "initial.save.json"), _session);
        List<DomainEvent> events = [];
        List<object> checkpoints = [];
        long xunTicks = 0, xunAllocation = 0;
        var workCosts = new Dictionary<(int Corps, string Work), OriginalAiWorkMeasurement>();
        int currentXun = 0;
        void Compare(SessionRequest request)
        {
            long tick = Stopwatch.GetTimestamp(), allocation = GC.GetAllocatedBytesForCurrentThread();
            var a = _session.Apply(request);
            xunTicks += Stopwatch.GetTimestamp() - tick;
            xunAllocation += GC.GetAllocatedBytesForCurrentThread() - allocation;
            foreach (var work in _session.LastOriginalAiWork)
            {
                var key = (work.CorpsId, work.Work.ToString());
                if (!workCosts.TryGetValue(key, out var cost))
                {
                    workCosts[key] = cost = new(work.CorpsId, key.Item2);
                    _report.OriginalAiWorkCosts.Add(cost);
                }
                long microseconds = work.ElapsedTimestampTicks * 1000000 / Stopwatch.Frequency;
                cost.Runs++;
                cost.Attempts += work.Attempts;
                cost.Submitted += work.Submitted;
                if (_session.Snapshot.Corps.FirstOrDefault(c => c.Id == work.CorpsId) is { OwnerId: int workOwner })
                {
                    var owner = Outcome(workOwner);
                    owner.WorkSubmissions += work.Submitted;
                    if (work.Work == OriginalAiWork.Attack) owner.AttackSubmissions += work.Submitted;
                }
                cost.TotalMicroseconds += microseconds;
                cost.MaximumMicroseconds = Math.Max(cost.MaximumMicroseconds, microseconds);
                cost.AllocatedBytes += work.AllocatedBytes;
                cost.PathQueries += work.PathQueries;
                cost.PathSearches += work.PathSearches;
                cost.PathExpanded += work.PathExpanded;
                cost.PathEndpointExpanded += work.PathEndpointExpanded;
            }
            var b = restored.Apply(request);
            var difference = SessionDiagnostics.Compare(_session, restored);
            var eventDifference = EventDiagnostics.Compare(a.Events, b.Events);
            if (a.Disposition != SessionDisposition.Accepted || b.Disposition != SessionDisposition.Accepted ||
                difference is not null || eventDifference is not null)
            {
                Write(Path.Combine(output, "divergence.json"), CanonicalJson.Encode(new
                    { request, continuous = a, restored = b }));
                throw new VerificationException($"Operation {request.Sequence}: continuous {a.Disposition}/{a.Rejection}, restored {b.Disposition}/{b.Rejection}; " +
                    $"state difference={difference}; event difference={eventDifference}.");
            }
            requests.Add(request);
            _report.AcceptedOperations++;
            SummarizeEvents(a.Events);
            AggregateForceEvents(a.Events, currentXun);
            if (request.Operation is CommandOperation { Command: WaitCommand }) _report.WaitCommands++;
            events.AddRange(a.Events);
        }
        void Checkpoint(string reason)
        {
            SaveService.Write(Path.Combine(output, "checkpoint.save.json"), restored);
            restored = SaveService.Read(Path.Combine(output, "checkpoint.save.json"), definition);
            if (companion is not null) restored.ConfigureCompanion(companion);
            RequireEqual(_session.Capture(), restored.Capture(), "Restored session differs from continuous session");
            if (restored.InitialEvents.Count != 0) throw new VerificationException("Restore repeated initial preparation.");
            _report.RestoreCount++;
            checkpoints.Add(new { reason, clock = restored.Snapshot.Clock, operationCount = restored.NextOperationSequence });
        }
        if (_session.View.PlayerForceId is not null)
            Compare(_session.Request(new ChronicleOperation($"Headless {_report.Policy} verification")));
        bool firstCommand = true;
        for (int xun = 0; xun < xuns && _session.Snapshot.Simulation.Boundary != SimulationBoundary.Terminal; xun++)
        {
            currentXun = xun;
            xunTicks = 0;
            xunAllocation = 0;
            foreach (var seat in _session.Snapshot.Simulation.Controls)
            {
                if (_session.Snapshot.Simulation.Boundary == SimulationBoundary.Terminal) break;
                if (seat.Kind == ControllerKind.Automatic)
                {
                    Compare(_session.Request(new EndControlOperation(), seat.ControllerId));
                    continue;
                }
                if (searchPolicy != "none")
                {
                    // Searches go first so the strongest idle officers reach the event gates; one officer is always
                    // left idle for the development order below. Each order is planned against the state left by the
                    // previous one, so a changed availability can never turn into a rejected command.
                    var used = new HashSet<int>();
                    for (int slot = 0; slot < searchLimit; slot++)
                    {
                        if (!TryNextSearch(seat.ForceId, searchAll, searchTargets, xun * searchLimit + slot, used, out int actor, out int target)) break;
                        used.Add(actor);
                        var carrier = _session.Request(new EndControlOperation(), seat.ControllerId);
                        Compare(carrier with { Operation = new CommandOperation(new SearchCommand(carrier.Id, seat.ForceId,
                            _session.Snapshot.Simulation.NextSequence, [actor], target)) });
                        _report.SearchCommands++;
                    }
                }
                var planned = _session.Request(new EndControlOperation(), seat.ControllerId);
                Compare(planned with { Operation = new CommandOperation(_session.ChooseDomesticCommand(seat, planned.Id, xun, !options.ContainsKey("strategy"))) });
                if (firstCommand) { Checkpoint("first-command"); firstCommand = false; }
                Compare(_session.Request(new EndControlOperation(), seat.ControllerId));
            }
            if (_session.Snapshot.Simulation.Boundary != SimulationBoundary.Terminal)
                Compare(_session.Request(new AdvanceOperation()));
            if (autonomous && _session.Snapshot.Simulation.Boundary == SimulationBoundary.AwaitingDecision)
                throw new VerificationException("Autonomous policy left an unanswered decision.");
            bool answeredDecision = false;
            while (_session.Snapshot.Simulation.Boundary == SimulationBoundary.AwaitingDecision)
            {
                answeredDecision = true;
                var state = _session.Snapshot.Simulation;
                // The response identity owns both the answering force and the controller that may answer, which also
                // covers a daily task whose corps is delegated to the computer.
                var pending = _session.GetPendingResponse() ?? throw new VerificationException("Awaiting decision without a response identity.");
                int force = pending.Owner.ForceId;
                var request = _session.Request(new EndControlOperation(), pending.Owner.ControllerId);
                GameCommand answer;
                if (_session.GetSnipingSuccessionPrompt() is { } sniping)
                    answer = new ChooseSnipingSuccessorCommand(request.Id, force, state.NextSequence, sniping.RulerId, sniping.CandidateIds[0]);
                else if (_session.GetDuelSuccessionPrompt() is { } duel)
                    answer = new ChooseDuelSuccessorCommand(request.Id, force, state.NextSequence, duel.RulerId, duel.CandidateIds[0]);
                else if (_session.GetTacticStudyPrompt() is { } study)
                    answer = new ChooseTacticStudentCommand(request.Id, force, state.NextSequence, study.CityId, study.CandidateIds[0]);
                else if (_session.GetCapturedRulerPrompt() is { } captive)
                    // This is the verification policy, not an implicit answer on behalf of a player.
                    answer = new ChooseCapturedRulerDispositionCommand(request.Id, force, state.NextSequence, captive.RulerId, CapturedRulerAction.Release);
                else if (_session.GetExecutionSuccessionPrompt() is { } succession)
                    answer = new ChooseExecutionSuccessorCommand(request.Id, force, state.NextSequence, succession.RulerId, succession.CandidateIds[0]);
                else if (state.PendingDailyTask is { } daily)
                {
                    var task = state.Tasks.Single(t => t.Id == daily.RemainingTaskIds[0]);
                    answer = AnswerDailyTask(request.Id, force, state.NextSequence, task, searchAccept, out var encounter);
                    if (encounter is not null) _report.SearchEncounters.Add(encounter with { Xun = currentXun });
                }
                else if (_session.GetEmperorTransferPrompt() is { } emperor)
                    answer = new RespondEmperorTransferCommand(request.Id, force, state.NextSequence,
                        emperor.EmperorId, emperor.CityId, EmperorTransferChoice.Support);
                else if (_session.GetCountryTitlePrompt() is { } title)
                    answer = new ChooseCountryTitleCommand(request.Id, force, state.NextSequence, title.CandidateIds[0]);
                else if (_session.GetOfficeRequestPrompt() is { } officeRequest)
                    answer = new RespondOfficeRequestCommand(request.Id, force, state.NextSequence, officeRequest.OfficerId, EventChoice.Accept);
                else if (_session.GetAllianceParticipationPrompt() is { } alliance)
                    answer = new AllianceParticipationCommand(request.Id, force, state.NextSequence, alliance.Proposal.TargetForceId, true);
                else throw new VerificationException("Unanswered decision kind: " + pending.Kind);
                Compare(request with { Operation = new CommandOperation(answer) });
            }
            if (answeredDecision) Checkpoint("after-player-decisions");
            RefreshForceKinds();
            if (xun % sampleEvery == 0) SampleForces(xun);
            _report.OriginalAiXuns.Add(new(_session.Snapshot.Clock, xunTicks * 1000000 / Stopwatch.Frequency, xunAllocation));
            if (xun % 5 == 0 || _session.Snapshot.Clock is { Month: 12, Day: 21 }) Checkpoint("stable-period");
            if (_session.View.Year != restored.View.Year || _session.View.Day != restored.View.Day ||
                !_session.Records.SequenceEqual(restored.Records) || !_session.Chronicle.SequenceEqual(restored.Chronicle))
                throw new VerificationException("Restored application query or records differ.");
        }
        foreach (var force in _session.Snapshot.Forces) if (!force.IsDormant) Outcome(force.Id);
        if (!autonomous && _report.DevelopmentCommands == 0) throw new VerificationException("Scenario executed no development commands.");
        RequireEqual(_session.Capture(), restored.Capture(), "Final sessions differ");
        SaveService.Write(Path.Combine(output, "continuous.save.json"), _session);
        SaveService.Write(Path.Combine(output, "restored.save.json"), restored);
        if (!File.ReadAllBytes(Path.Combine(output, "continuous.save.json")).SequenceEqual(File.ReadAllBytes(Path.Combine(output, "restored.save.json"))))
            throw new VerificationException("Canonical save files differ.");
        _report.CommandLog = Path.Combine(output, "commands.jsonl");
        CommandLogService.Write(_report.CommandLog, commandHeader, requests);
        _report.EventLog = Path.Combine(output, "events.jsonl");
        WriteLines(_report.EventLog, events.Select(e => CanonicalJson.Text<DomainEvent>(e)));
        Write(Path.Combine(output, "checkpoints.json"), CanonicalJson.Encode(checkpoints));
        var replayed = SaveService.Read(Path.Combine(output, "initial.save.json"), definition);
        if (companion is not null) replayed.ConfigureCompanion(companion);
        var replay = CommandLogService.Replay(_report.CommandLog, replayed);
        if (replay.FirstFailure is not null || EventDiagnostics.Compare(events, replay.Events) is not null)
            throw new VerificationException("Exported log replay differs.");
        RequireEqual(_session.Capture(), replayed.Capture(), "Exported log replay state differs");
        var duplicate = CommandLogService.Replay(_report.CommandLog, restored);
        // The expectation is the number of logged requests, not the absolute sequence: a run that started from a
        // save begins at a non-zero sequence, so the two only coincide for a from-scratch run.
        if (duplicate.FirstFailure is not null || duplicate.AlreadyProcessed != requests.Count || duplicate.Events.Length != 0)
            throw new VerificationException("Duplicate log prefix changed the session.");
        RequireEqual(_session.Capture(), restored.Capture(), "Duplicate log prefix changed state");
        _report.AlreadyProcessedOperations = duplicate.AlreadyProcessed;
        _report.TerminationReason = _session.Snapshot.Simulation.TerminalReason ?? "requested-xuns";
    }

    private static void RequireEqual(SessionSnapshot expected, SessionSnapshot actual, string message)
    {
        if (SessionDiagnostics.Compare(expected, actual) is { } difference)
            throw new VerificationException($"{message}: {difference.Path}, expected {difference.Expected}, actual {difference.Actual}.");
    }

    private static ScenarioInitialState Content(Dictionary<string, string> options)
    {
        try
        {
            var definition = options.ContainsKey("fixture") ? ScenarioFixture.Create() :
                options.TryGetValue("content-package", out var package) ? ScenarioContentFiles.LoadScenarioAsync(package).GetAwaiter().GetResult() :
                JsonSerializer.Deserialize<ScenarioInitialState>(File.ReadAllText(Required(options, "scenario"), Encoding.UTF8), ScenarioContentFiles.DataJsonOptions)
                    ?? throw new JsonException("Null scenario.");
            if (options.TryGetValue("player-force", out var force))
            {
                if (!int.TryParse(force, CultureInfo.InvariantCulture, out int id)) throw new ArgumentException("Invalid player force.");
                definition = definition with { PlayerForceId = id };
            }
            definition.Validate();
            return definition;
        }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidDataException)
        { throw new ContentException("Invalid scenario content.", error); }
    }

    private static Dictionary<string, string> Parse(string[] args)
    {
        if (args.Length == 0 || args[0] is not ("run" or "verify"))
            throw new UsageException("Use verify --fixture|--scenario PATH|--content-package DIR --output DIR [--xuns N] [--seed N] [--strategy simple|autonomous] [--ai-split none|odd-even|ids|all|balanced] [--ai-split-forces 1,2] [--ai-control] [--sample-every N], or run --fixture|--scenario PATH|--content-package DIR --log PATH --report PATH [--load PATH|--restore PATH] [--save PATH].");
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        string[] allowed = args[0] == "verify" ? ["fixture", "scenario", "content-package", "player-force", "output", "xuns", "seed", "strategy", "ai-split", "ai-split-forces", "ai-control", "sample-every", "search-policy", "search-targets", "search-limit", "search-answer", "suppress-search-choices", "load", "hand-over", "force-ai-kind", "companion-settings"] : ["fixture", "scenario", "content-package", "player-force", "log", "report", "load", "restore", "save", "ai-split", "ai-split-forces", "ai-control"];
        for (int i = 1; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal)) throw new UsageException("Expected named option.");
            string key = args[i][2..];
            if (!allowed.Contains(key) || values.ContainsKey(key)) throw new UsageException("Unknown or duplicate option: " + key);
            if (key is "fixture" or "ai-control" or "suppress-search-choices") values.Add(key, "true");
            else
            {
                if (++i >= args.Length || args[i].StartsWith("--", StringComparison.Ordinal)) throw new UsageException("Missing value: " + key);
                values.Add(key, args[i]);
            }
        }
        if (new[] { "fixture", "scenario", "content-package" }.Count(values.ContainsKey) != 1) throw new UsageException("Select exactly one scenario source.");
        if (values.ContainsKey("load") && values.ContainsKey("restore")) throw new UsageException("Select player load or exact restoration, not both.");
        ValidatePaths(args[0], values);
        return values;
    }

    private static void ValidatePaths(string mode, Dictionary<string, string> options)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var outputs = new Dictionary<string, string>(comparer);
        if (mode == "verify")
        {
            string directory = Path.GetFullPath(Required(options, "output"));
            foreach (string file in new[] { "report.json", "divergence.json", "initial.save.json", "checkpoint.save.json",
                "continuous.save.json", "restored.save.json", "commands.jsonl", "events.jsonl", "checkpoints.json" })
                outputs.Add(Path.Combine(directory, file), file);
        }
        else
        {
            string report = Path.GetFullPath(Required(options, "report"));
            outputs.Add(report, "report");
            if (!outputs.TryAdd(Path.ChangeExtension(report, ".events.jsonl"), "events") ||
                !outputs.TryAdd(Path.ChangeExtension(report, ".attempts.jsonl"), "attempts"))
                throw new UsageException("Report path conflicts with a diagnostic output.");
        }
        if (options.TryGetValue("save", out var save) && !outputs.TryAdd(Path.GetFullPath(save), "save"))
            throw new UsageException("Output paths must be distinct.");
        foreach (string key in new[] { "scenario", "log", "load", "restore" })
            if (options.TryGetValue(key, out var input) && outputs.TryGetValue(Path.GetFullPath(input), out var output) &&
                !(key is "load" or "restore" && output == "save"))
                throw new UsageException("Output would overwrite an input: " + key);
    }

    private static string Required(Dictionary<string, string> options, string key) => options.TryGetValue(key, out var value) ? value : throw new UsageException("Missing option: " + key);
    private static void WriteLines(string path, IEnumerable<string> lines)
    {
        string text = string.Join('\n', lines);
        Write(path, Encoding.UTF8.GetBytes(text.Length == 0 ? text : text + "\n"));
    }
    private static void Write(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllBytes(path, bytes);
    }
    private sealed class UsageException(string message) : Exception(message);
    private sealed class ContentException(string message, Exception inner) : Exception(message, inner);
    private sealed class VerificationException(string message) : Exception(message);
}
