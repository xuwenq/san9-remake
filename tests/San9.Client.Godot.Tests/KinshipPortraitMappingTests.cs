namespace San9.Client.Godot.Tests;

/// <summary>正式 114 张虚拟子嗣头像的语义键必须全部落到 892..1005，不能撞车或落到旧占位。</summary>
public sealed class KinshipPortraitMappingTests
{
    private static readonly int[] FamilyKeys = [326, 621, 347, 481, 642, 16, 171, 504, 601, 385, 622, 213];

    [Fact]
    public void DeliveredKeysCoverEveryPortraitOnce()
    {
        var ids = new HashSet<int>();
        foreach (int family in FamilyKeys)
            for (int category = 0; category < 4; category++)
                for (int slot = 0; slot < 2; slot++)
                    Assert.True(ids.Add(KinshipPortraits.IdOf($"kinship/{family}/{category}/{slot}")));
        for (int category = 0; category < 4; category++)
            for (int image = 0; image < 4; image++)
                Assert.True(ids.Add(KinshipPortraits.IdOf($"kinship/generic/{category}/{image}")));
        Assert.True(ids.Add(KinshipPortraits.IdOf("kinship/baby/male")));
        Assert.True(ids.Add(KinshipPortraits.IdOf("kinship/baby/female")));

        Assert.Equal(114, ids.Count);
        Assert.All(ids, id => Assert.InRange(id, 892, 1005));
        Assert.Equal("portrait/1004", KinshipPortraits.Resolve("kinship/baby/male"));
        Assert.Equal("portrait/1005", KinshipPortraits.Resolve("kinship/baby/female"));
        Assert.Equal("portrait/988", KinshipPortraits.Resolve("kinship/generic/0/0"));
        Assert.Equal("portrait/1003", KinshipPortraits.Resolve("kinship/generic/3/3"));
    }

    [Fact]
    public void EditorKinshipPoolsCoverEveryChildPortraitAndDescribeEachPool()
    {
        var ids = new List<int>();
        foreach (var pool in KinshipPortraits.Pools)
            for (int id = pool.First; id <= pool.Last; id++) ids.Add(id);
        Assert.Equal(Enumerable.Range(892, 114), ids);
        Assert.Equal(KinshipPortraits.Pools.Length + 1, PortraitCategories.KinshipLabels.Length);
        Assert.Equal("全部子女", PortraitCategories.KinshipLabels[0]);
        Assert.Equal("子女·曹操", PortraitCategories.Describe(892));
        Assert.Equal("子女·司马懿", PortraitCategories.Describe(987));
        Assert.Equal("子女·通用", PortraitCategories.Describe(988));
        Assert.Equal("子女·婴儿", PortraitCategories.Describe(1004));
        Assert.True(PortraitCategories.MatchesKinship(1, 892));
        Assert.False(PortraitCategories.MatchesKinship(1, 900));
        Assert.True(PortraitCategories.MatchesKinship(13, 1003));
        Assert.False(PortraitCategories.MatchesKinship(13, 1004));
        Assert.True(PortraitCategories.MatchesKinship(14, 1004));
    }

    [Fact]
    public void ExtraSlotsStayInsideTheBloodlineAndGenericPools()
    {
        var bloodline = new HashSet<int>();
        for (int category = 0; category < 4; category++)
            for (int slot = 0; slot < 4; slot++)
                Assert.True(bloodline.Add(KinshipPortraits.IdOf($"kinship/326/{category}/{slot}")));
        Assert.Equal(16, bloodline.Count);
        Assert.All(bloodline, id => Assert.InRange(id, 892, 987));
        // 曹操第 9..16 格取下一族（刘备 900..907）同类别同格位；司马懿回绕到曹操 892..899。
        Assert.Equal(900, KinshipPortraits.IdOf("kinship/326/0/2"));
        Assert.Equal(907, KinshipPortraits.IdOf("kinship/326/3/3"));
        Assert.Equal(892, KinshipPortraits.IdOf("kinship/213/0/2"));
        Assert.Equal(899, KinshipPortraits.IdOf("kinship/213/3/3"));

        var generic = new HashSet<int>();
        for (int category = 0; category < 4; category++)
            for (int slot = 0; slot < 4; slot++)
                Assert.True(generic.Add(KinshipPortraits.IdOf($"kinship/999/{category}/{slot}")));
        Assert.Equal(16, generic.Count);
        Assert.All(generic, id => Assert.InRange(id, 988, 1003));
    }

    [Fact]
    public void MissingPersonalPortraitDoesNotPublishAnUnresolvableRole()
    {
        const string key = "portrait/user/741a61ea";
        var officer = San9.Content.Scenarios.OfficerDefaults.Create(1_000_000) with { PortraitKey = key };
        var definitions = new San9.Content.Scenarios.SessionDefinitions { Officers = [officer] };
        var missing = KinshipPortraits.ForDisplay(definitions, new HashSet<string>());
        Assert.Null(missing.Officers.Single().PortraitKey);
        Assert.Empty(missing.AddPortraits(new Dictionary<string, string>()));
        Assert.Equal(key, definitions.Officers.Single().PortraitKey);

        var installed = KinshipPortraits.ForDisplay(definitions, new HashSet<string> { key });
        Assert.Equal(key, installed.AddPortraits(new Dictionary<string, string>())["catalog-person-1000000"]);
    }

    [Fact]
    public void CustomBloodlinesUseTheSameSexAndCategoryOfTheGenericPool()
    {
        Assert.Equal("portrait/321", KinshipPortraits.Resolve("portrait/321"));
        for (int category = 0; category < 4; category++)
        {
            Assert.Equal(988 + 4 * category + 2, KinshipPortraits.IdOf($"kinship/999/{category}/0"));
            Assert.Equal(988 + 4 * category + 3, KinshipPortraits.IdOf($"kinship/999/{category}/1"));
        }
        Assert.Null(KinshipPortraits.Resolve("kinship/999/4/0"));
    }
}
