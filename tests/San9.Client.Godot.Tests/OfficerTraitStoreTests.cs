using System.Collections.Immutable;
using San9.Client.Godot.Settings;
using San9.Core.Domain;

namespace San9.Client.Godot.Tests;

public sealed class OfficerTraitStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "san9-trait-tests", Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(_directory, "officer-traits.json");

    [Fact]
    public void MissingFileCreatesSampleWithQijiangAndFeijiang()
    {
        var store = new OfficerTraitStore(FilePath);
        var traits = store.Load();
        Assert.Equal(["feijiang", "qijiang"], traits.Keys.Order().ToArray());
        Assert.Equal(1200, traits["qijiang"].ProficiencyCaps[1]);
        Assert.Equal(1600, traits["feijiang"].ProficiencyCaps[1]);
        Assert.Equal(1600, traits["feijiang"].ProficiencyCaps[2]);
        Assert.Equal(-1, traits["feijiang"].CategoryIntervalDeltas[1]);
        Assert.True(File.Exists(FilePath));
        Assert.Equal(traits.Count, new OfficerTraitStore(FilePath).Load().Count);
    }

    [Fact]
    public void UnknownFlagInFileIsRejected()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(FilePath, """
            {"version":1,"traits":[{"id":"bad","name":"坏","flags":["not-a-flag"]}]}
            """);
        Assert.Throws<ArgumentException>(() => new OfficerTraitStore(FilePath).Load());
    }

    [Fact]
    public void PersonalizationRoundTripsAndTraitDefinitionsAreNotWritten()
    {
        var path = Path.Combine(_directory, "companion-settings.json");
        var store = new CompanionSettingsStore(path);
        var settings = CompanionSettings.Default with
        {
            OfficerPersonalities = ImmutableDictionary<int, OfficerPersonalization>.Empty.Add(7,
                OfficerPersonalization.Default with
                {
                    TraitIds = ["feijiang"],
                    AlwaysLink = true,
                    PowerMultiplier = 1.5,
                    TacticIntervals = ImmutableDictionary<int, int>.Empty.Add(9000, 0)
                }),
            OfficerTraits = ImmutableDictionary<string, OfficerTraitDefinition>.Empty.Add("feijiang",
                new OfficerTraitDefinition("feijiang", "飞将")
                {
                    ProficiencyCaps = ImmutableDictionary<int, int>.Empty.Add(1, 1600)
                })
        };
        store.Save(new(settings, false));
        var loaded = store.Load().Rules;
        var personalization = loaded.OfficerPersonalities[7];
        Assert.Equal(["feijiang"], personalization.TraitIds.ToArray());
        Assert.True(personalization.AlwaysLink);
        Assert.Equal(1.5, personalization.PowerMultiplier);
        Assert.Equal(0, personalization.TacticIntervals[9000]);
        Assert.Empty(loaded.OfficerTraits);
        Assert.DoesNotContain("officerTraits", File.ReadAllText(path));
    }

    [Fact]
    public void SaveRoundTripsTraitDefinitions()
    {
        var store = new OfficerTraitStore(FilePath);
        var traits = ImmutableDictionary<string, OfficerTraitDefinition>.Empty.Add("x", new OfficerTraitDefinition("x", "测试")
        {
            Description = "desc",
            ProficiencyCaps = ImmutableDictionary<int, int>.Empty.Add(1, 1500),
            CategoryIntervalDeltas = ImmutableDictionary<int, int>.Empty.Add(2, -1),
            TacticIntervalDeltas = ImmutableDictionary<int, int>.Empty.Add(3, 2),
            Flags = [OfficerTraitFlags.AlwaysLink, OfficerTraitFlags.ForceDouble],
            PowerMultiplier = 1.5,
            AbilityGrowthMultiplier = 4
        });
        store.Save(traits);
        var loaded = new OfficerTraitStore(FilePath).Load()["x"];
        Assert.Equal("测试", loaded.Name);
        Assert.Equal("desc", loaded.Description);
        Assert.Equal(1500, loaded.ProficiencyCaps[1]);
        Assert.Equal(-1, loaded.CategoryIntervalDeltas[2]);
        Assert.Equal(2, loaded.TacticIntervalDeltas[3]);
        Assert.Equal(new[] { OfficerTraitFlags.AlwaysLink, OfficerTraitFlags.ForceDouble }, loaded.Flags.ToArray());
        Assert.Equal(1.5, loaded.PowerMultiplier);
        Assert.Equal(4, loaded.AbilityGrowthMultiplier);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); } catch { }
    }
}
