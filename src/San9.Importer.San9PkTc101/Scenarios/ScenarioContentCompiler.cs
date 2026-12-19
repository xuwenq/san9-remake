using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Content.Text;
using San9.Core.Domain;
using San9.Importer.San9PkTc101.Text;

namespace San9.Importer.San9PkTc101.Scenarios;

public static class ScenarioContentCompiler
{
    public static ImmutableArray<FormationGrant> FormationGrants(int? countryTitleId) => countryTitleId is >= 4 and <= 8
        ? [new(countryTitleId.Value + 11, FormationGrantCondition.Barbarian), new(26, FormationGrantCondition.Barbarian)] : [];

    public static (ScenarioInitialState Scenario, TextCatalog Text) Compile(byte[] exe, ScenarioSource scenario, byte[] messages, byte[] biographies, CancellationToken token = default, bool originalTextEdits = true)
    {
        T Read<T>(Func<Stream, T> parser) where T : notnull { token.ThrowIfCancellationRequested(); return scenario.Read(parser); }
        var header = Read(San9ScenarioArchive.ReadHeader);
        var cities = Read(San9ScenarioCityArchive.ReadKnownRecords);
        var zones = Read(San9ScenarioZoneArchive.ReadKnownRecords);
        var personPlaces = cities.Select((c, id) => new { Id = id, X = c.X, Y = c.Y })
            .Concat(zones.Select(z => new { Id = 50 + z.Id, X = z.X, Y = z.Y }))
            .Where(p => p.X != ushort.MaxValue || p.Y != ushort.MaxValue).ToArray();
        if (personPlaces.Any(p => p.X >= 200 || p.Y >= 200))
            throw new InvalidDataException("Invalid configured region coordinates.");
        var configuredRegionIds = personPlaces.Select(p => p.Id).ToHashSet();
        var forces = Read(San9ScenarioForceArchive.ReadKnownRecords);
        var persons = Read(San9ScenarioPersonArchive.ReadKnownRecords);
        var sourceUnits = Read(San9ScenarioUnitArchive.ReadKnownRecords);
        var items = Read(San9ScenarioItemArchive.ReadKnownRecords);
        var countryTitles = Read(San9ScenarioCountryTitleArchive.ReadKnownRecords);
        var ranks = Read(San9ScenarioRankArchive.ReadKnownRecords);
        var offices = Read(San9ScenarioOfficeArchive.ReadKnownRecords);
        var fixedBuildings = Read(San9ScenarioFixedBuildingArchive.ReadKnownRecords);
        var formations = Read(San9ScenarioFormationArchive.ReadKnownRecords);
        var facilityRules = ConstructionContentCompiler.Facilities(fixedBuildings, formations);
        using var text = new ScenarioTextReader(messages, exe, originalTextEdits);
        text.ReadScenarioTitle(header.ScenarioId, header.ScenarioModeCode);
        text.ReadStrategyHints();
        text.ReadTerrainNames();
        int? Root(int? id)
        {
            if (id is null) return null;
            HashSet<int> visited = [];
            int current = id.Value;
            while (true)
            {
                if (current < 0 || current >= forces.Count || !visited.Add(current)) throw new InvalidDataException("Invalid force ownership chain.");
                int next = forces[current].RuntimeOwningForceId;
                if (next == current) return current;
                current = next;
            }
        }
        int Morale(int? owner, uint soldiers) => owner is int f && soldiers > 0 ? Math.Clamp((int)Math.Sqrt(forces[f].Trust) + 40, 0, 100) : 0;
        var trainingCities = TacticStudyContentCompiler.Compile(configuredRegionIds).Select(c => c.CityId).ToHashSet();
        List<SettlementInitialState> settlements = [];
        Dictionary<int, string> regions = [];
        Dictionary<int, int> regionCities = [];
        for (int i = 0; i < cities.Count; i++)
        {
            if (!configuredRegionIds.Contains(i)) continue;
            var c = cities[i]; string key = text.City($"region.{i}", c.AuxiliaryId1); regions.Add(i, key); regionCities.Add(i, i);
            if (c.Durability == ushort.MaxValue || c.MaxDurability == ushort.MaxValue) continue;
            settlements.Add(new(i, key, Root(c.ForceId), c.X, c.Y, c.Soldiers, c.Durability, c.MaxDurability,
                Morale(Root(c.ForceId), c.Soldiers),
                trainingCities.Contains(i) ? ["training"] : [])
            { MerchantPresenceChance = c.HasTrader ? 100 : 20, SoldierCapacity = San9ScenarioZoneArchive.CitySoldierCapacity, Population = c.Population, DraftPopulation = c.DraftPopulation, CorpsId = c.ForceId, IsFacilityListEntry = true, Appearance = c.TerrainCode, PublicOrder = c.PublicOrder, Commerce = c.Income, MaxCommerce = c.MaxIncome, Cultivation = c.Harvest, MaxCultivation = c.MaxHarvest });
        }
        foreach (var z in zones)
        {
            int id = 50 + z.Id;
            if (!configuredRegionIds.Contains(id)) continue;
            if (z.CityId is int city) regionCities.Add(id, city); regions.Add(id, text.Region($"region.{id}", z.NameResourceCode));
            if (z.FixedBuildingId is not int type || z.Durability == ushort.MaxValue) continue;
            // 模组可能按改版 exe 的设施上限写入耐久，超出本版设施上限时钳制到上限（游戏行为等价）。
            ushort durability = Math.Min(z.Durability, fixedBuildings[type].MaxDurability);
            settlements.Add(new(id, regions[id], Root(z.ForceId), z.X, z.Y, z.Soldiers, durability, fixedBuildings[type].MaxDurability, Morale(Root(z.ForceId), z.Soldiers), [])
            { UseRegionalFacilityName = true, SoldierCapacity = facilityRules[type].SoldierCapacity, ConsumesFood = facilityRules[type].ConsumesFood, Kind = San9.Core.Domain.SettlementKind.Facility, CanHostPersons = facilityRules[type].CanHostPersons, CorpsId = z.ForceId, IsFacilityListEntry = fixedBuildings[type].IsFacilityListEntry });
        }
        var summaries = settlements.Where(s => s.OwnerId is not null).Select(s => s.OwnerId!.Value).Distinct().Order().Select(id =>
        {
            var f = forces[id];
            if (f.LeaderId is not int leader || leader >= persons.Count) throw new InvalidDataException("Missing force leader.");
            var p = persons[leader];
            bool barbarian = f.IsBarbarian || f.CountryTitleId is >= 4 and <= 8;
            string name = barbarian ? text.Person($"force.{id}", p.FamilyNameResourceCode, p.GivenNameResourceCode) : $"officer.{leader}";
            return new ForceInitialState(id, name, f.ColorCode, f.Trust) { FormationGrants = FormationGrants(f.CountryTitleId), EventHistory = EventContentCompiler.ForceEventHistory(f), HasDeposedEmperor = f.HasEventHistoryMarker(0), BaseTrust = f.BaseTrust, ProvidedTactics = Enumerable.Range(0, San9ScenarioForceArchive.TacticCount).Where(f.HasTactic).ToImmutableArray(), RankId = f.RankGroupId, CountryTitleId = f.CountryTitleId, IsBarbarian = barbarian, LeaderId = leader, FlagGlyph = p.FlagCode < 186 ? p.FlagCode : -1 };
        }).ToArray();
        var officers = OfficerContentCompiler.Compile(persons, settlements, summaries, text, new San9MessageTable(biographies));
        summaries = summaries.Select(f => f with { AutomaticSchedulingKey = f.Id, AdviserId = officers.Where(o => o.State.OwnerId == f.Id && o.State.Status == San9.Core.Domain.OfficerStatus.Strategist)
            .Select(o => (int?)o.State.Id).SingleOrDefault() }).ToArray();
        var treasureStates = TreasureContentCompiler.InitialStates(items, officers.Where(o => o.State.Status != San9.Core.Domain.OfficerStatus.Dead).Select(o => o.State.Id).ToHashSet());
        var builtInItems = items.Where(item => item.IsBuiltIn).ToArray();
        var treasureDiplomacy = TreasureContentCompiler.DiplomacyPreferences(exe, persons, officers.Select(o => o.State.Id),
            builtInItems.Select(i => i.Id));
        var information = new InformationDefinitions(
            RankContentCompiler.Compile(ranks, text.RankName, text.RankDescription),
            offices.Where(o => o.IsAssignable).Select(o => new OfficeDefinition(o.Id, text.Office(o.Id), o.CommandCapacity, o.Salary)
                { Description = text.OfficeDescription(o.Id), GovernorPriority = San9ScenarioOfficeArchive.RecordCount - o.Id,
                  AbilityBonuses = OfficerContentCompiler.OfficeBonuses(o),
                  AppointmentGroup = o.CommandCapacity >= 15000 ? OfficeAppointmentGroup.Military : OfficeAppointmentGroup.Civil,
                  FillBeforeOrdinaryOffices = o.Id < 4,
                  RequiredRankId = o.RankGroupId }).ToArray(),
            builtInItems.Select(i =>
            {
                return new TreasureDefinition(i.Id, text.Treasure(i.ResourceId1), i.CategoryId, i.LoyaltyChange, i.TacticId)
                { Description = text.TreasureDescription(i.ResourceId2), ImageKey = TreasureContentCompiler.ImageKey(i),
                  AbilityBonuses = TreasureContentCompiler.AbilityBonuses(i), EscapeMount = i.CategoryId == 0,
                  RetentionGroup = TreasureContentCompiler.RetentionGroup(i),
                  AutomaticDiplomacyOfferAllowed = treasureDiplomacy[i.Id].AutomaticOfferAllowed,
                  FavoredOwnerIds = treasureDiplomacy[i.Id].FavoredOwnerIds };
            }).ToArray(),
            settlements.Where(s => s.CorpsId is not null).Select(s => s.CorpsId!.Value).Distinct().Order().Select(id =>
                new San9.Core.Domain.CorpsState(id, Root(id)!.Value, forces[id].LeaderId ?? throw new InvalidDataException("Missing corps leader."),
                    new San9.Core.Domain.CorpsTreasury(forces[id].Money, forces[id].Food))
                { IsRoot = id == Root(id), Delegation = new San9.Core.Domain.GeneralDelegation() }).ToArray(),
            treasureStates)
        {
            ShowOfficerAges = !header.IgnoresPersonAge,
            MapContextExcludedFacilityIds = ConstructionContentCompiler.MapContextExcludedFacilityIds,
            Tactics = Read(San9ScenarioTacticArchive.ReadKnownRecords)
                .Select(t => new TacticCatalogDefinition(t.Id, text.Tactic(t.Id)) { Description = text.TacticDescription(t.Id),
                    BattleAppearanceId = t.Id is <= 11 or 23 or >= 25 and <= 38 ? t.Id : null }).ToArray(),
            Formations = formations
                .Select(f => new FormationCatalogDefinition(f.Id, text.Formation(f.Id)) { Description = text.FormationDescription(f.Id),
                    Presentation = new(3, 3, Enumerable.Range(0, f.DeploymentSlotCodes.Count).Select(f.GetDeploymentSlotPosition)
                        .Where(p => p is not null).Select(p => new FormationSlot(p!.Value.Column, p.Value.Row)).ToImmutableArray(),
                        f.VisionRadius, f.VisionAngleDegrees, $"formation-diagram-{f.Id}", $"formation-available-{f.Id}") }).ToArray(),
            CountryTitles = PoliticalContentCompiler.Titles(countryTitles, persons, officers.Select(o => o.State.Id),
                id => text.CountryTitle($"country-title.{id}", id),
                id => System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(exe.AsSpan(0x253bb0 + id * 4, 4)))
                .Select(title => title with { Description = text.CountryTitleDescription(title.Id) }).ToArray(),
            Relations = summaries.SelectMany(a => summaries.Where(b => b.Id > a.Id).Select(b =>
            {
                // 原版与模组用超过 100 的字节标记敌视/仇敌（如 128、255），重制版关系值域为 0..100，
                // 敌对标记折合为 0（敌视）。
                int relation = forces[a.Id].DiplomaticRelations[b.Id];
                return new San9.Core.Domain.ForceRelation(a.Id, b.Id, relation > 100 ? 0 : relation);
            })).ToArray()
        };
        var suffixKeys = fixedBuildings.Select(f => (f.Id, Key: text.FacilitySuffix($"facility-suffix.{f.Id}", f.Id)))
                .Where(p => p.Key is not null).ToDictionary(p => p.Id, p => p.Key!);
        var provinceNames = settlements.Where(s => s.Kind == San9.Core.Domain.SettlementKind.City).Select(s => (int)cities[s.Id].AreaCode).Distinct().ToDictionary(id => id, text.Province);
        foreach (var officer in officers)
        {
            var person = persons[officer.State.Id];
            text.MessagePerson(officer.State.Id, person.FamilyNameResourceCode, person.GivenNameResourceCode, person.PortraitResourceCode);
        }
        var catalog = text.Catalog;
        var units = UnitContentCompiler.Compile(sourceUnits, Root);
        var penglai = EventContentCompiler.Penglai(header.ScenarioModeCode, persons, officers.Select(o => o.State.Id), summaries);
        token.ThrowIfCancellationRequested();
        var snapshot = new ScenarioInitialState(ScenarioInitialState.CurrentSchemaVersion, header.ScenarioId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            header.StartDate.Year, header.StartDate.Month, header.StartDate.Day, null, summaries, settlements.OrderBy(s => s.Id).ToArray(), regions, regionCities)
        { UnbuiltPlaces = personPlaces.Where(p => settlements.All(s => s.Id != p.Id)).Select(p => new San9.Core.Domain.PersonPlace(p.Id, San9.Core.Domain.MapCoordinates.Center(new(p.X, p.Y)))).ToImmutableArray(),
            FacilityNameSuffixKeys = suffixKeys,
            OriginalAi = OriginalAiContentCompiler.Compile(persons, officers.Select(o => o.State.Id)),
            PoliticalEvents = PoliticalContentCompiler.Events(header.ScenarioModeCode),
            SunMarriage = EventContentCompiler.SunMarriage(header.ScenarioModeCode, persons, officers.Select(o => o.State.Id)),
            HanzhongKing = EventContentCompiler.HanzhongKing(header.ScenarioModeCode, persons, officers.Select(o => o.State.Id)),
            FiveTigers = EventContentCompiler.FiveTigers(header.ScenarioModeCode, persons, officers.Select(o => o.State.Id)),
            ExpeditionMemorial = EventContentCompiler.ExpeditionMemorial(header.ScenarioModeCode, persons, officers.Select(o => o.State.Id)),
            ShanyangGong = EventContentCompiler.ShanyangGong(header.ScenarioModeCode, persons, officers.Select(o => o.State.Id)),
            RedCliffs = EventContentCompiler.RedCliffs(header.ScenarioModeCode, persons, officers.Select(o => o.State.Id)),
            Guandu = EventContentCompiler.Guandu(header.ScenarioModeCode, persons, officers.Select(o => o.State.Id)),
            ChainedPlot = EventContentCompiler.ChainedPlot(header.ScenarioModeCode, persons, officers.Select(o => o.State.Id)),
            ThreeVisits = EventContentCompiler.ThreeVisits(header.ScenarioModeCode, persons, officers.Select(o => o.State.Id)),
            QiaoMarriage = EventContentCompiler.QiaoMarriage(header.ScenarioModeCode, persons, officers.Select(o => o.State.Id)),
            ProvinceCountryTitleIds = PoliticalContentCompiler.ProvinceTitles(countryTitles,
                settlements.Where(s => s.Kind == San9.Core.Domain.SettlementKind.City)
                    .Select(s => (int)cities[s.Id].AreaCode).ToHashSet()),
            Terminal = EndingContentCompiler.Terminal(),
            Ending = EndingContentCompiler.Ending(information.Treasures),
            AnnualAppearancesEnabled = header.ScenarioModeCode is not (2 or 9),
            OfficeRequestsEnabled = header.ScenarioModeCode is not (2 or 9),
            CityIndependenceEnabled = header.ScenarioModeCode is not (2 or 9),
            UnitDefectionsEnabled = header.ScenarioModeCode is not (2 or 9),
            SettlementDefectionsEnabled = header.ScenarioModeCode is not (2 or 9),
            ForceEmergenceEnabled = header.ScenarioModeCode is not (2 or 9),
            ForceConsolidationEnabled = header.ScenarioModeCode is not (2 or 9),
            FreeOfficerMigrationEnabled = header.ScenarioModeCode is not (2 or 9),
            TacticCourses = header.ScenarioModeCode is 2 or 9 ? [] : TacticStudyContentCompiler.Compile(settlements.Select(s => s.Id).ToHashSet()),
            FoodExchangeRate = 1, // Reset value; initial xun preparation draws the current monthly rate.
            FoodMarket = EventContentCompiler.FoodMarket(),
            NaturalDeathsEnabled = header.ScenarioModeCode is not (1 or 2 or 9),
            ProvinceNameKeys = provinceNames,
            CityProvinceIds = settlements.Where(s => s.Kind == San9.Core.Domain.SettlementKind.City)
                .ToDictionary(s => s.Id, s => (int)cities[s.Id].AreaCode),
            AttackRequests = [], // TC101 scenarios contain no active request tuples; original saves are not imported.
            ConsumedEventKeys = EventContentCompiler.ConsumedKeys(header.ScenarioWorldFlagWords, header.StartDate),
            SearchEvents = EventContentCompiler.SearchEvents(header.ScenarioModeCode, persons, officers.Select(o => o.State.Id), configuredRegionIds)
                .AddRange(EventContentCompiler.WomenVisits(header.ScenarioModeCode, persons, officers.Select(o => o.State.Id), configuredRegionIds))
                .AddRange(EventContentCompiler.SageVisits(header.ScenarioModeCode, persons, officers.Select(o => o.State.Id), configuredRegionIds))
                .AddRange(EventContentCompiler.PhysicianVisits(header.ScenarioModeCode, persons, officers.Select(o => o.State.Id), configuredRegionIds))
                .AddRange(EventContentCompiler.MerchantInvestments(header.ScenarioModeCode, configuredRegionIds))
                .AddRange(EventContentCompiler.Conflicts(header.ScenarioModeCode, persons, officers.Select(o => o.State.Id), configuredRegionIds))
                .AddRange(EventContentCompiler.CommunitySearches(header.ScenarioModeCode, configuredRegionIds))
                .AddRange(EventContentCompiler.Tigers(header.ScenarioModeCode,
                    settlements.Where(s => s.Kind == San9.Core.Domain.SettlementKind.City)
                        .Select(s => (int)cities[s.Id].AreaCode).ToHashSet()))
                .AddRange(EventContentCompiler.MysticBooks(header.ScenarioModeCode, persons, officers.Select(o => o.State.Id), configuredRegionIds))
                .AddRange(EventContentCompiler.ScholarInsults(header.ScenarioModeCode, persons, officers.Select(o => o.State.Id)))
                .AddRange(EventContentCompiler.Longevity(header.ScenarioModeCode, persons, officers.Select(o => o.State.Id), configuredRegionIds))
                .AddRange(EventContentCompiler.DivinerVisits(header.ScenarioModeCode, persons, officers.Select(o => o.State.Id), configuredRegionIds))
                .AddRange(penglai is null ? [] : new San9.Core.Domain.SearchEventDefinition[] { penglai }),
            Alliance = DiplomacyContentCompiler.Alliance(header.AllianceDurationTurns, forces,
                summaries.Where(f => !f.IsBarbarian).Select(f => f.Id).ToHashSet()),
            CityConnections = PersonnelGeographyCompiler.CityConnections(Read(San9ScenarioSquareArchive.ReadKnownRecords),
                San9ScenarioSquareArchive.MapWidth, San9ScenarioSquareArchive.MapHeight, regionCities,
                zones.Where(z => z.FixedBuildingId == 1).Select(z => 50 + z.Id).ToHashSet()),
            Military = MilitaryContentCompiler.Compile(Read(San9ScenarioSquareArchive.ReadKnownRecords), Read(San9ScenarioTerrainArchive.ReadKnownRecords),
                formations, settlements, zones, fixedBuildings, Read(San9ScenarioTacticArchive.ReadKnownRecords),
                settlements.ToDictionary(s => s.Id, s => s.Kind == San9.Core.Domain.SettlementKind.City
                    ? CityTacticContentCompiler.Compile(s.Id, Enumerable.Range(0, San9ScenarioTacticArchive.RecordCount).Where(cities[s.Id].HasTactic))
                    : Enumerable.Range(0, San9ScenarioTacticArchive.RecordCount).Where(zones[s.Id - 50].HasTactic).ToImmutableArray())) with
                { LinkRules = TacticLinkContentCompiler.Compile(exe, persons, officers.Select(o => o.State.Id), relationshipsEnabled: true),
                    BattleDeathsAllowed = header.ScenarioModeCode is not (2 or 9), DuelCapturesAllowed = header.ScenarioModeCode != 9 },
            Officers = officers, Units = units, Information = information, DomesticPairs = DomesticContentCompiler.Compile(persons),
            ImperialSealId = 79, ImperialCourt = ImperialCourtContentCompiler.Compile(header.ScenarioModeCode, persons, officers.Select(o => o.State.Id)),
            ImperialCourtEnded = ImperialCourtContentCompiler.IsInitiallyEnded(header.ScenarioWorldFlagWords, header.StartDate) };
        snapshot = snapshot with { MilitaryCityConnections = San9.Core.Domain.MilitaryCityNetwork.Generate(
            new(snapshot.Military!), settlements.Where(s => s.Kind == San9.Core.Domain.SettlementKind.City).Select(s => s.Id), token: token).Connections };
        snapshot = EventContentCompiler.InitializePenglai(snapshot);
        snapshot = InitialLeadershipCompiler.Compile(snapshot);
        snapshot.Validate(); catalog.Validate(); return (snapshot, catalog);
    }
}
