using San9.Application;
using San9.Application.Presentation;
using San9.Content.Scenarios;
using San9.Content.Text;
using San9.Core.Domain;

namespace San9.Application.Tests;

public sealed class InformationBrowserTests
{
    [Theory]
    [InlineData(false, true, false, 84, "**", null)]
    [InlineData(false, false, false, 84, "**", null)]
    [InlineData(false, false, true, 0, "**", null)]
    [InlineData(true, true, false, 84, "107", 107L)]
    [InlineData(true, false, false, 84, "107", 107L)]
    [InlineData(true, true, true, 84, "107", 107L)]
    [InlineData(true, true, false, 0, "—", null)]
    public void AgeVisibilityIsSharedByCatalogAndDetailAndIndependentOfMortality(
        bool showAges, bool naturalDeaths, bool infiniteLifespan, int birthYear, string expected, long? number)
    {
        var definition = G01ScenarioTests.Fixture();
        definition = definition with { NaturalDeathsEnabled = naturalDeaths,
            Information = definition.Information with { ShowOfficerAges = showAges } };
        var session = GameSession.Start(definition, 1,
            companionSettings: CompanionSettings.Default with { InfiniteLifespan = infiniteLifespan });
        var world = session.Snapshot with { Officers = session.Snapshot.Officers
            .Select(o => o.Id == 1 ? o with { BirthYear = birthYear } : o).ToArray() };
        var view = new StrategySnapshot(definition, world);
        var texts = new TextCatalog(TextCatalog.CurrentSchemaVersion, definition.Officers.Select(o => o.NameKey)
            .Concat(definition.Settlements.Select(s => s.NameKey)).ToDictionary(key => key, key => key));
        var table = OfficerCatalog.Read(view, texts, 3, null, null, 1);
        var age = Assert.Single(table.Rows).Cells[Array.IndexOf(table.Columns, "年龄")];
        Assert.Equal(new CatalogCell(expected, number, number is null), age);
        Assert.Equal(expected, OfficerDetails.Read(view, texts, 1).Fields.SelectMany(c => c)
            .Single(f => f.Label == "年龄").Value);
        Assert.Equal(birthYear, world.Officers.Single(o => o.Id == 1).BirthYear);
    }

    [Theory]
    [InlineData(OfficerStatus.Ruler, false)]
    [InlineData(OfficerStatus.Governor, true)]
    [InlineData(OfficerStatus.Strategist, true)]
    [InlineData(OfficerStatus.Serving, true)]
    public void LoyaltyApplicabilityFollowsCurrentStatusInCatalogAndDetail(OfficerStatus status, bool applicable)
    {
        var definition = G01ScenarioTests.Fixture();
        var original = GameSession.Start(definition, 1).Snapshot;
        var world = original with { Officers = original.Officers.Select(o => o.Id == 1 ? o with { Status = status } : o).ToArray() };
        var view = new StrategySnapshot(definition, world);
        var texts = new TextCatalog(San9.Content.Text.TextCatalog.CurrentSchemaVersion, definition.Officers.Select(o => o.NameKey).Concat(definition.Settlements.Select(s => s.NameKey))
            .ToDictionary(key => key, key => key));
        var table = OfficerCatalog.Read(view, texts, 1, null, null, 1);
        var cell = Assert.Single(table.Rows).Cells[Array.IndexOf(table.Columns, "忠诚")];
        CatalogCell expected = applicable ? world.Officers.Single(o => o.Id == 1).Loyalty : new CatalogCell("—", long.MaxValue);
        Assert.Equal(expected, cell);
        Assert.Equal(expected.Text, OfficerDetails.Read(view, texts, 1).Fields.SelectMany(f => f).Single(f => f.Label == "忠诚").Value);
        Assert.Equal(original.Officers.Single(o => o.Id == 1).Loyalty, world.Officers.Single(o => o.Id == 1).Loyalty);
    }

    [Fact]
    public void RulerLoyaltyDashSortsAboveNumericLoyaltyAndReversesWithDirection()
    {
        var (_, query) = Fixture();
        var table = query.Read(InformationCategory.Officers, 1);
        var ruler = table.Rows.Single(r => r.Key.Id == 1).Cells[Array.IndexOf(table.Columns, "忠诚")];
        var state = new CatalogTableState();
        state.SetRows([new(2, [100]), new(3, [0]), new(1, [ruler]), new(4, [CatalogCell.Unavailable])]);
        state.Sort(0);
        Assert.Equal(new[] { 1, 2, 3, 4 }, state.Rows.Select(r => r.Id));
        state.Sort(0);
        Assert.Equal(new[] { 3, 2, 1, 4 }, state.Rows.Select(r => r.Id));
        Assert.Equal("—", ruler.Text);
    }

    private static (GameSession Session, InformationQuery Query) Fixture(bool adjusted = false)
    {
        var scenario = new ScenarioInitialState(ScenarioInitialState.CurrentSchemaVersion, "information", 190, 1, 1, 5,
            [new(5, "force", 5, 100) { LeaderId = 1, RankId = 0, ProvidedTactics = [1] }],
            [new(15, "city", 5, 80, 60, 1000, 500, 1000, 50, []) { CorpsId = 5, Commerce = 100, MaxCommerce = 1000, Cultivation = 100, MaxCultivation = 1000, Population = 50000 }],
            new() { [15] = "city", [50] = "region" }, new() { [15] = 15, [50] = 15 })
        {
            UnbuiltPlaces = [new(50, San9.Core.Domain.MapCoordinates.Center(new(85, 60)))],
            Officers = [new("ruler", new(1, 5, 15, new(90, 60, 80, 90), false) { Status = OfficerStatus.Ruler, BirthYear = 150, LearnedTactics = [0], TacticProficiencies = [200, 0, 0, 0, 0, 0, 0, 0, 0] }),
                new("free", new(2, null, null, new(20, 60, 40, 50), false) { Status = OfficerStatus.Free, RegionId = 50 })],
            Information = new([new(0, "rank", 60000, 1000, 5, 0)], [], [new(0, "treasure", 1, 10, 2) { Description = "第一行\n第二行", AbilityBonuses = new(5, 0, 0, 0) }],
                [new(5, 5, 1, new(100, 200)) { IsRoot = true }], [new(0, new OfficerTreasurePlacement(1))])
        };
        scenario = PresentationTacticFixture.WithInfantry(scenario);
        if (adjusted)
        {
            var officer = scenario.Officers[0];
            scenario = scenario with { Officers = [officer with { State = officer.State with
                { Injury = 2, OfficeId = 900 } }, scenario.Officers[1]],
                Information = scenario.Information with { Offices = [new(900, "office", 10000, 0) { AbilityBonuses = new(3, 0, 0, 0) }] } };
        }
        var text = new TextCatalog(San9.Content.Text.TextCatalog.CurrentSchemaVersion, new[] { "force", "city", "region", "ruler", "free", "rank", "treasure", "office" }.ToDictionary(s => s, s => s));

        var session = GameSession.Start(scenario, 1);
        return (session, new(session, ChronicleTestContent.AddTo(text), ChronicleTestContent.Definition()));
    }

    [Fact]
    public void TreasureDetailProjectsCurrentHolderAndMultilineDescriptionWithoutMutatingWorld()
    {
        var (session, _) = Fixture();
        var texts = new TextCatalog(San9.Content.Text.TextCatalog.CurrentSchemaVersion, new()
        {
            ["treasure"] = "测试宝物", ["ruler"] = "持有人", ["tactic.2"] = "奋迅",
        });
        long revision = session.Snapshot.Revision;
        var detail = TreasureDetails.Read(session.View, texts, 0);
        Assert.Equal("持有人", detail.Holder);
        Assert.Equal("第一行\n第二行", detail.Description);
        Assert.Equal("武力+5", detail.Ability);
        Assert.Equal("", detail.Effect);
        Assert.Equal(0, detail.TacticGroup);
        Assert.Equal("奋迅", detail.Tactic);
        Assert.Equal(revision, session.Snapshot.Revision);
        texts.Entries.Remove("treasure");
        Assert.Equal("第一行\n第二行", TreasureDetails.Read(session.View, texts, 0).Description);
    }

    [Fact]
    public void TreasureDetailReturnPreservesFilteredCatalogAndThenOriginalOfficer()
    {
        var browser = new InformationBrowser();
        browser.Open(InformationCategory.Officers); browser.ShowDetail(1);
        browser.Navigate(new("宝物", InformationCategory.Treasures, HolderId: 1));
        browser.Sort(3, 7); browser.Scroll(5, 40); browser.Select(7);
        browser.ShowDetail(7); browser.Select(9); browser.Back();
        Assert.False(browser.IsDetail);
        Assert.Equal(InformationCategory.Treasures, browser.Category);
        Assert.Equal(1, browser.HolderFilter);
        Assert.Equal(9, browser.SelectedId);
        Assert.Equal(5, browser.Offset);
        Assert.Equal(3, browser.SortColumn);
        Assert.True(browser.Descending);
        browser.Back();
        Assert.True(browser.IsDetail);
        Assert.Equal(InformationCategory.Officers, browser.Category);
        Assert.Equal(1, browser.SelectedId);
        Assert.Null(browser.HolderFilter);
    }

    [Fact]
    public void TreasureCatalogFiltersHolderAndReturnsToOriginalOfficerDetail()
    {
        var (session, query) = Fixture();
        long revision = session.Snapshot.Revision;
        var browser = new InformationBrowser();
        browser.Open(InformationCategory.Officers);
        browser.SelectPage(5, 13);
        browser.Sort(2, 4);
        browser.Scroll(7, 40);
        browser.ShowDetail(1);
        var detail = new OfficerDetailState();
        detail.Open([1, 2], 1);
        detail.SelectPage(OfficerDetailPage.Tactics);
        detail.PointAt(2);
        browser.Navigate(new("宝物", InformationCategory.Treasures, HolderId: 1));
        var table = query.Read(browser);
        Assert.Equal(["宝物", "种类", "能力", "上升", "兵法", "效果", "所有"], table.Columns);
        Assert.Equal("武力", Assert.Single(table.Rows).Cells[2].Text);
        Assert.Equal("奋迅", table.Rows[0].Cells[4].Text);
        browser.Back();
        Assert.Equal(InformationCategory.Officers, browser.Category);
        Assert.True(browser.IsDetail);
        Assert.Equal(1, browser.SelectedId);
        Assert.Equal(5, browser.Page);
        Assert.Equal(7, browser.Offset);
        Assert.Equal(2, browser.SortColumn);
        Assert.Equal(OfficerDetailPage.Tactics, detail.Page);
        Assert.Equal(2, detail.FocusedId);
        browser.Navigate(new("宝物", InformationCategory.Treasures, HolderId: 2));
        Assert.Empty(query.Read(browser).Rows);
        Assert.Equal(revision, session.Snapshot.Revision);
    }

    [Fact]
    public void OfficerPagesShareCandidatesAndKeepThreeDistinctTacticSources()
    {
        var (session, query) = Fixture();
        long before = session.Snapshot.Revision;
        var ability = query.Read(InformationCategory.Officers);
        Assert.Equal(13, ability.Pages.Length);
        Assert.Equal(3, ability.Rows.Single(r => r.Key.Id == 1).Cells[5].Number);
        Assert.Equal("良", ability.Rows.Single(r => r.Key.Id == 1).Cells[6].Text);
        var infantry = query.Read(InformationCategory.Officers, 4);
        var cells = infantry.Rows.Single(r => r.Key.Id == 1).Cells;
        Assert.Equal(200, cells[2].Number);
        Assert.Equal(["○", "△", "△"], cells.Skip(3).Select(c => c.Text));
        Assert.All(infantry.Rows.Single(r => r.Key.Id == 2).Cells.Skip(3), c => Assert.Equal("", c.Text));
        for (int page = 0; page < 13; page++)
            Assert.Equal(ability.Rows.Select(r => r.Key), query.Read(InformationCategory.Officers, page).Rows.Select(r => r.Key));
        Assert.Equal(before, session.Snapshot.Revision);
    }

    [Fact]
    public void TacticPagesExposeMasteryIndependentlyOfProficiencyAndPreserveDetailTactics()
    {
        var definition = G01ScenarioTests.Fixture();
        var session = GameSession.Start(definition, 1);
        var texts = new TextCatalog(TextCatalog.CurrentSchemaVersion,
            definition.Officers.Select(o => o.NameKey).Concat(definition.Settlements.Select(s => s.NameKey))
                .ToDictionary(key => key, key => key));
        var original = session.Snapshot;
        var world = original with { Officers = original.Officers.Select(o => o.Id == 1
            ? o with { MasteredCategories = [0, 2, 4, 6, 8], TacticProficiencies = [0, 600, 0, 600, 0, 600, 0, 600, 0] }
            : o with { MasteredCategories = [] }).ToArray() };
        var view = new StrategySnapshot(definition, world);
        var detail = OfficerDetails.Read(view, texts, 1);
        var previousDetail = OfficerDetails.Read(session.View, texts, 1);
        for (int category = 0; category < 9; category++)
        {
            var table = OfficerCatalog.Read(view, texts, category + 4, null, null);
            int mastery = Array.IndexOf(table.Columns, "精通");
            var mastered = table.Rows.Single(r => r.Key.Id == 1).Cells[mastery];
            Assert.Equal(category % 2 == 0 ? new CatalogCell("1000", 1000) : new CatalogCell(""), mastered);
            Assert.Equal(new CatalogCell(""), table.Rows.Single(r => r.Key.Id == 2).Cells[mastery]);
            Assert.Equal(world.Officers.Single(o => o.Id == 1).TacticProficiencies[category], detail.Tactics[category].Proficiency);
            Assert.Equal(previousDetail.Tactics[category].Tactics, detail.Tactics[category].Tactics);
            var state = new CatalogTableState();
            state.SetRows(table.Rows.Select(r => new CatalogRow(r.Key.Id, r.Cells)).ToArray());
            state.Sort(mastery);
            Assert.Equal(category % 2 == 0 ? (long?)1000 : null, state.Rows[0].Cells[mastery].Number);
        }
    }

    [Fact]
    public void OfficerDetailProjectsCurrentAbilitiesFieldsAndOwnedItemsWithoutMutatingWorld()
    {
        var (session, _) = Fixture(adjusted: true);
        var texts = new TextCatalog(San9.Content.Text.TextCatalog.CurrentSchemaVersion, new Dictionary<string, string>());
        // The fixture names are their own display strings.
        foreach (string key in session.View.Officers.Select(o => o.NameKey).Concat(session.View.RegionNameKeys.Values)
            .Concat(session.View.Information.Offices.Select(o => o.Name))) texts.Entries[key] = key;

        long before = session.Snapshot.Revision;
        var detail = OfficerDetails.Read(session.View, texts, 1);
        Assert.Equal(new[] { 6, 4, 5, 6 }, detail.Fields.Select(c => c.Length));
        Assert.Equal(new[] { "性别", "性格", "相性", "年龄", "健康" }, detail.Fields[2].Select(f => f.Label));
        Assert.Equal(session.View.World.Officers.Single(o => o.Id == 1).Affinity.ToString(), detail.Fields[2][2].Value);
        Assert.Equal(session.View.Officers.Single(o => o.Id == 1).Abilities, detail.RadarAbilities);
        Assert.Equal(89, detail.RadarAbilities.War); // Injury 2 recovers to 1 at the opening xun.
        Assert.Equal("90-1", detail.AbilityValues[1]);
        Assert.Equal(9, detail.Tactics.Length);
        Assert.All(detail.Tactics[0].Tactics, t => Assert.True(t.Available));
        Assert.Equal(session.View.World.Treasures.Where(t => t.HolderId == 1).Select(t => t.Id), detail.Treasures);
        Assert.Equal(before, session.Snapshot.Revision);
    }
    [Fact]
    public void CatalogsReadRealStateAndUnoccupiedRegionIsNotACity()
    {
        var (session, query) = Fixture();
        long before = session.Snapshot.Revision;
        foreach (var category in InformationQuery.MenuCategories.Where(c => c is not (InformationCategory.Records or InformationCategory.Chronicle)))
        {
            var table = query.Read(category);
            for (int page = 0; page < table.Pages.Length; page++)
            {
                var pageTable = page == 0 ? table : query.Read(category, page);
                Assert.All(pageTable.Rows, row => Assert.Equal(pageTable.Columns.Length, row.Cells.Length));
            }
        }
        Assert.Single(query.Read(InformationCategory.Cities).Rows);
        Assert.Equal(2, query.Read(InformationCategory.Regions).Rows.Length);
        Assert.Equal(2, query.Read(InformationCategory.Officers).Rows.Length);
        Assert.Single(query.Read(InformationCategory.Officers, force: 5).Rows);
        Assert.Equal("region", query.Read(InformationCategory.Officers, 1).Rows.Single(r => r.Key.Id == 2).Cells[4].Text);
        Assert.False(query.Available(InformationCategory.Units));
        Assert.Equal(before, session.Snapshot.Revision);
    }

    [Fact]
    public void SuccessfulCommandRefreshesResourcesAndPreservesInitialChronicle()
    {
        var (session, query) = Fixture();
        string initial = query.ReadChronicle().Lines[0].BbCode;
        Assert.True(session.Develop(new(5, 15, [1], DomesticActivity.Commerce)).Accepted);
        Assert.Equal(50, query.Read(InformationCategory.Forces, 2).Rows[0].Cells[1].Number);
        Assert.Equal(50, query.Read(InformationCategory.Corps, 2).Rows[0].Cells[1].Number);
        Assert.False(session.Develop(new(5, 15, [1], DomesticActivity.Commerce)).Accepted);
        Assert.Single(session.Records);
        Assert.False(session.Develop(new(5, 15, [2], DomesticActivity.Commerce)).Accepted);
        session.AddChronicleNote("[preset=blue-outline]literal[/preset]");
        Assert.Equal(initial, query.ReadChronicle().Lines[0].BbCode);
        Assert.Equal(MessageMarkup.Escape("[preset=blue-outline]literal[/preset]"), query.ReadChronicle().Lines[^1].BbCode);
        Assert.Throws<ArgumentException>(() => session.AddChronicleNote(" "));
    }

    [Fact]
    public void ChronicleSuppressesRepeatedDatePartsAcrossDaysWithinEachXun()
    {
        var chronicle = new ChroniclePresentation("ruler", [
            new(new(190, 1, 1), "first", null), new(new(190, 1, 2), "same xun", null),
            new(new(190, 1, 11), "next xun", null), new(new(190, 2, 1), "next month", null),
            new(new(191, 1, 1), "next year", null)]);
        Assert.Equal(new ChronicleDate("190年", "1月", "上旬"), chronicle.DateAt(0));
        Assert.Equal(new ChronicleDate("", "", ""), chronicle.DateAt(1));
        Assert.Equal(new ChronicleDate("", "", "中旬"), chronicle.DateAt(2));
        Assert.Equal(new ChronicleDate("", "2月", "上旬"), chronicle.DateAt(3));
        Assert.Equal(new ChronicleDate("191年", "1月", "上旬"), chronicle.DateAt(4));
    }

    [Fact]
    public void PageChangesAndRelatedNavigationKeepTheLastSortedListOrder()
    {
        var browser = new InformationBrowser();
        browser.Open(InformationCategory.Forces);
        InformationTable Table(bool secondPage) => new("forces", ["first", "second"], ["value"],
            Enumerable.Range(0, 20).Select(id => new InformationRow(new(InformationCategory.Forces, id),
                [secondPage ? 1 : id])).ToArray());
        browser.Sort(0, 1);
        int[] expected = Enumerable.Range(0, 20).Reverse().ToArray();
        Assert.Equal(expected, browser.Order(Table(false)).Select(row => row.Key.Id));
        browser.Scroll(4, 20);
        browser.Select(11);
        browser.SelectPage(1, 2);
        Assert.Equal(expected, browser.Order(Table(true)).Select(row => row.Key.Id));
        Assert.Equal(4, browser.Offset);
        Assert.Equal(11, browser.SelectedId);
        Assert.Equal(-1, browser.SortColumn);
        browser.Sort(0, 1);
        Assert.Equal(expected, browser.Order(Table(true)).Select(row => row.Key.Id));
        browser.SelectPage(0, 2);
        Assert.Equal(expected, browser.Order(Table(false)).Select(row => row.Key.Id));
        browser.ShowDetail(11);
        browser.Navigate(new("related", InformationCategory.Cities));
        browser.Order(new("cities", ["page"], ["value"], [new(new(InformationCategory.Cities, 99), [0])]));
        browser.Back();
        browser.Back();
        Assert.Equal(expected, browser.Order(Table(false)).Select(row => row.Key.Id));
        browser.Open(InformationCategory.Forces);
        Assert.Equal(Enumerable.Range(0, 20), browser.Order(Table(false)).Select(row => row.Key.Id));
    }

    [Fact]
    public void NumericSortAndRelatedDetailReturnPreserveIndependentListState()
    {
        var browser = new InformationBrowser(); browser.Open(InformationCategory.Officers);
        InformationRow Row(int id, int value) => new(new(InformationCategory.Officers, id), [value]);
        var table = new InformationTable("test", ["page"], ["number"], [Row(0, 100), Row(1, 9), Row(2, 20)]);
        browser.Sort(0, 1);
        Assert.Equal([0, 2, 1], browser.Order(table).Select(r => r.Key.Id));
        browser.Sort(0, 1);
        Assert.Equal([1, 2, 0], browser.Order(table).Select(r => r.Key.Id));
        browser.Scroll(10, 50); browser.ShowDetail(2);
        browser.Navigate(new("force", InformationCategory.Forces, 5));
        browser.Back();
        Assert.True(browser.IsDetail); Assert.Equal(2, browser.SelectedId); Assert.Equal(10, browser.Offset); Assert.False(browser.Descending);
        browser.Back(); Assert.False(browser.IsDetail); Assert.True(browser.IsOpen);
        browser.Back(); Assert.False(browser.IsOpen);
    }

    [Fact]
    public void NestedSameCategoryRoutesRestoreTheirOwnCatalogAndOfficerDetail()
    {
        var browser = new InformationBrowser();
        browser.Open(InformationCategory.Officers, force: 1);
        var outer = browser.Current;
        browser.Catalog.SetRows(Enumerable.Range(0, 30).Select(id => new CatalogRow(id, [id])).ToArray());
        browser.Catalog.Sort(0); browser.Catalog.Scroll(10);
        browser.OfficerDetail.Open(browser.Catalog.Rows.Select(row => row.Id), 12);
        browser.OfficerDetail.SelectPage(OfficerDetailPage.Tactics);
        browser.ShowDetail(12);
        browser.Navigate(new("related officers", InformationCategory.Officers, ForceId: 2));
        browser.Catalog.SetRows([new(50, [1])]); browser.ShowDetail(50);
        browser.Back(); browser.Back();
        Assert.Same(outer, browser.Current);
        Assert.Equal(1, browser.ForceFilter);
        Assert.Equal(12, browser.SelectedId);
        Assert.Equal(10, browser.Offset);
        Assert.Equal(OfficerDetailPage.Tactics, browser.OfficerDetail.Page);
        Assert.Equal(Enumerable.Range(0, 30).Reverse(), browser.Catalog.Rows.Select(row => row.Id));
    }
}
