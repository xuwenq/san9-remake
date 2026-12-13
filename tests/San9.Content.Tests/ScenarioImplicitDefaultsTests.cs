using System.Collections.Immutable;
using San9.Content.Packages;
using San9.Content.Scenarios;
using San9.Content.Text;
using San9.Core.Domain;

namespace San9.Content.Tests;

/// <summary>
/// Importers publish a compiled state directly instead of rebuilding it through
/// <see cref="ScenarioDocument.Compile"/>, so their output never carries the opening oath that the compile
/// step injects. Such a package must still describe, while a genuine authoring change keeps failing with the
/// field that moved.
/// </summary>
public sealed class ScenarioImplicitDefaultsTests
{
    // Content name keys of Liu Bei, Guan Yu and Zhang Fei: the built-in Peach Garden oath.
    private static readonly string[] PeachGarden = ["officer.621", "officer.95", "officer.416"];

    private static OfficerInitialState Person(int id, string nameKey) =>
        new(nameKey, new(id, null, null, new(80, 45, 50, 70), false)
        {
            Status = OfficerStatus.Dead, BirthYear = 150, AppearanceYear = 164, Surname = "姓"
        });

    /// <summary>The importer's product: a compiled state with no relation links yet.</summary>
    private static ScenarioInitialState Imported() => new(ScenarioInitialState.CurrentSchemaVersion, "custom", 190, 1, 1,
        null, [], [], [], [])
    {
        Officers = [.. PeachGarden.Select((key, index) => Person(95 + index, key))]
    };

    private static TextCatalog Texts(ScenarioInitialState scenario) => new(TextCatalog.CurrentSchemaVersion,
        scenario.Officers.SelectMany(p => new[] { p.NameKey, p.CourtesyNameKey, p.BiographyKey }.OfType<string>())
            .Distinct().ToDictionary(k => k, k => k));

    private static SharedScenarioData Shared(ScenarioInitialState scenario) => SharedScenarioData.From(scenario,
        "shared/definitions.json", "shared/officer-defaults.json", "shared/geography.json", Texts(scenario));

    private static OfficerInitialState Oath(OfficerInitialState person, int peer) => person with
    {
        State = person.State with
        {
            Relations = [new OfficerRelation(OfficerRelationKind.SwornBrother, peer)]
        }
    };

    [Fact]
    public void AnImportedStateWithoutOathsStillDescribes()
    {
        var scenario = Imported();
        Assert.All(scenario.Officers, person => Assert.Null(person.State.Relations));

        var document = Shared(scenario).Describe(scenario, Texts(scenario));

        Assert.Equal(PeachGarden.Length, document.Officers.Length);
    }

    [Fact]
    public void AuthoredOathsSurviveTheProjection()
    {
        var scenario = Imported();
        var withOath = scenario with
        {
            Officers =
            [
                Oath(scenario.Officers[0], 96),
                Oath(scenario.Officers[1], 95),
                scenario.Officers[2]
            ]
        };

        var document = Shared(withOath).Describe(withOath, Texts(withOath));

        Assert.Equal(PeachGarden.Length, document.Officers.Length);
    }

    // The comparison normalizes only what Compile injects. Anything the projection cannot reproduce — here a
    // starting loyalty that the scenario document does not carry — must still fail, and must name the field.
    [Fact]
    public void LostAuthoredDataIsStillRejectedWithItsPath()
    {
        var scenario = Imported();
        var shared = Shared(scenario);
        var edited = scenario with
        {
            Officers =
            [
                scenario.Officers[0] with
                {
                    State = scenario.Officers[0].State with
                    {
                        ForceLoyalties = ImmutableDictionary<int, int>.Empty.Add(1, 50)
                    }
                },
                .. scenario.Officers[1..]
            ]
        };

        var error = Assert.Throws<InvalidDataException>(() => shared.Describe(edited, Texts(edited)));

        Assert.Contains("First difference $.officers[0].state.forceLoyalties.1", error.Message);
    }

    [Fact]
    public void FirstDifferenceNamesTheChangedField()
    {
        Assert.Null(ContentComparison.FirstDifference(
            new Dictionary<string, int[]> { ["a"] = [1, 2] }, new Dictionary<string, int[]> { ["a"] = [1, 2] }));
        Assert.Equal("$.a[1]: 2 vs 3", ContentComparison.FirstDifference(
            new Dictionary<string, int[]> { ["a"] = [1, 2] }, new Dictionary<string, int[]> { ["a"] = [1, 3] }));
        Assert.Equal("$.a.Length: 1 vs 2", ContentComparison.FirstDifference(
            new Dictionary<string, int[]> { ["a"] = [1] }, new Dictionary<string, int[]> { ["a"] = [1, 2] }));
        Assert.Equal("$.a: (absent) vs 1", ContentComparison.FirstDifference(
            new Dictionary<string, int>(), new Dictionary<string, int> { ["a"] = 1 }));
    }
}
