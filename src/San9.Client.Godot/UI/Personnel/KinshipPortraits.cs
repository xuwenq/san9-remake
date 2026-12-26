using System.Collections.Immutable;
using San9.Core.Simulation;
using San9.Content.Scenarios;

namespace San9.Client.Godot;

/// <summary>
/// 虚拟子嗣正式头像池。12 个血统 ×8 格 = 892..987，通用 16 格 = 988..1003，
/// 婴儿 2 张 = 1004（男）/1005（女）。记录里保留 kinship/... 语义键，显示时解析成 portrait/{id}；
/// 同一 id 的 dialogue02 透明立绘走 narration-02-person-{id}，两套文件必须同时存在。
/// </summary>
public static class KinshipPortraits
{
    private const int GenericBase = 988;
    private const int BabyMale = 1004;
    private const int BabyFemale = 1005;
    /// <summary>子女头像编号段：血统池 892..987、通用 988..1003、婴儿 1004/1005。</summary>
    public const int FirstPortraitId = 892;
    public const int LastPortraitId = 1005;

    /// <summary>子女头像池（12 血统各 8 格、通用 16 格、婴儿 2 格），供头像编辑器「子女立绘」下拉区分。</summary>
    public static readonly ImmutableArray<(string Name, int First, int Last)> Pools =
    [
        ("曹操", 892, 899), ("刘备", 900, 907), ("孙坚", 908, 915), ("董卓", 916, 923),
        ("吕布", 924, 931), ("袁绍", 932, 939), ("公孙瓒", 940, 947), ("马腾", 948, 955),
        ("刘焉", 956, 963), ("张角", 964, 971), ("刘表", 972, 979), ("司马懿", 980, 987),
        ("通用", 988, 1003), ("婴儿", 1004, 1005)
    ];

    private static readonly ImmutableDictionary<int, int> FamilyBase = new Dictionary<int, int>
    {
        [326] = 892,  // 曹
        [621] = 900,  // 刘备
        [347] = 908,  // 孙权
        [481] = 916,  // 董卓
        [642] = 924,  // 吕布
        [16] = 932,   // 袁绍（袁术、袁遗共用）
        [171] = 940,  // 公孙瓒
        [504] = 948,  // 马腾/马超
        [601] = 956,  // 刘焉
        [385] = 964,  // 张角
        [622] = 972,  // 刘表
        [213] = 980   // 司马懿
    }.ToImmutableDictionary();

    /// <summary>把 <c>kinship/...</c> 语义键解析成纹理角色；已经是对白/卡片键时原样返回。</summary>
    public static string? Resolve(string? key)
    {
        if (key is null || key.Length == 0) return null;
        if (key.StartsWith("portrait/", StringComparison.Ordinal)) return key;

        string[] parts = key.Split('/');
        if (parts.Length == 3 && parts[0] == "kinship" && parts[1] == "baby")
            return parts[2] switch
            {
                "female" => $"portrait/{BabyFemale}",
                "male" => $"portrait/{BabyMale}",
                _ => null
            };
        if (parts.Length != 4 || parts[0] != "kinship") return null;

        if (parts[1] == "generic")
        {
            if (!int.TryParse(parts[2], out int genericCategory) || genericCategory is < 0 or > 3) return null;
            if (!int.TryParse(parts[3], out int image) || image is < 0 or > 3) return null;
            return $"portrait/{GenericBase + genericCategory * 4 + image}";
        }

        if (!int.TryParse(parts[1], out int familyKey) || familyKey <= 0)
            return null;
        if (!int.TryParse(parts[2], out int category) || category is < 0 or > 3) return null;
        if (!int.TryParse(parts[3], out int slot) || slot is < 0 or >= KinshipBirth.PortraitSlotsPerCategory) return null;
        if (FamilyBase.TryGetValue(familyKey, out int family))
        {
            if (slot < 2) return $"portrait/{family + category * 2 + slot}";
            // 第 9..16 个子女：血统池只有 8 张/族，slot 2/3 取血统池 892..987 的下一族（同类别同格位），不重复。
            int familyIndex = (family - FirstPortraitId) / 8;
            int other = FirstPortraitId + ((familyIndex + 1) % FamilyBase.Count) * 8;
            return $"portrait/{other + category * 2 + (slot - 2)}";
        }
        int generic = GenericBase + category * 4 + ((familyKey & 1) * 2 + slot) % 4;
        return $"portrait/{generic}";
    }

    internal static SessionDefinitions ForDisplay(SessionDefinitions definitions, IReadOnlySet<string> installedPortraits)
    {
        return definitions with
        {
            Officers = [.. definitions.Officers.Select(person =>
            {
                if (person.PortraitKey is not { } key) return person;
                string? asset = key.StartsWith("kinship/", StringComparison.Ordinal) ? Resolve(key) : key;
                return person with { PortraitKey = asset is not null && installedPortraits.Contains(asset) ? asset : null };
            })]
        };
    }

    public static int IdOf(string? key)
    {
        string? resolved = Resolve(key);
        if (resolved is null) return -1;
        int slash = resolved.LastIndexOf('/');
        return slash >= 0 && int.TryParse(resolved.AsSpan(slash + 1), out int id) && id >= 0 ? id : -1;
    }
}
