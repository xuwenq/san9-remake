using System.Collections.Immutable;

namespace San9.Core.Domain;

/// <summary>
/// 武将之间的具名关系。<b>类型只用于前端显示</b>：规则层一律按血缘处理，不因类型不同而有差别。
/// 每种关系在双方身上各存一条互指记录，所以查询只看自己身上即可。
/// </summary>
public enum OfficerRelationKind
{
    /// <summary>师徒。出师时由培养系统写入，指向最终指导武将。</summary>
    Mentor = 0,
    /// <summary>义兄弟。</summary>
    SwornBrother = 1,
    /// <summary>配偶。</summary>
    Spouse = 2,
    /// <summary>母亲与已入仕的子女。</summary>
    MaternalKin = 3
}

/// <summary>一条指向对方的具名关系。<paramref name="OtherId"/> 是对方武将 id。</summary>
public readonly record struct OfficerRelation(OfficerRelationKind Kind, int OtherId)
{
    public bool IsValid(int selfId) => Enum.IsDefined(Kind) && OtherId >= 0 && OtherId != selfId;
}

/// <summary>
/// 具名关系的写入与查询。规则层不读 <see cref="OfficerRelation.Kind"/>，只用 <see cref="HasRelation"/>
/// 把新关系并入原有的血缘判断；类型只由前端读出显示。双方各存一条互指记录，所以两边都能查到同一条关系。
/// </summary>
public static class OfficerRelations
{
    /// <summary>在两名武将身上互写一条关系。重复写入是幂等的。</summary>
    public static (OfficerState First, OfficerState Second) LinkBoth(
        OfficerState first, OfficerRelationKind kind, OfficerState second)
    {
        if (first.Id == second.Id) throw new ArgumentException("A relation needs two different officers.");
        return (With(first, kind, second.Id), With(second, kind, first.Id));
    }

    /// <summary>任一方持有指向对方的具名关系即为真。双向查询使任何一侧漏写都不会漏判。</summary>
    public static bool HasRelation(OfficerState first, OfficerState second) =>
        Contains(first, second.Id) || Contains(second, first.Id);

    /// <summary>供结局快照等只有关系列表、没有完整 <see cref="OfficerState"/> 的场景查询。</summary>
    public static bool HasRelation(ImmutableArray<OfficerRelation>? relations, int otherId) =>
        relations is { } list && !list.IsDefault && list.Any(r => r.OtherId == otherId);

    private static bool Contains(OfficerState officer, int otherId) => HasRelation(officer.Relations, otherId);

    /// <summary>Removes every named relation the officer holds and every relation pointing at them.</summary>
    public static OfficerState UnlinkAll(OfficerState officer) =>
        officer.Relations is { IsDefault: false } ? officer with { Relations = [] } : officer;

    public static OfficerState Unlink(OfficerState officer, int otherId) =>
        officer.Relations is { IsDefault: false } list
            ? officer with { Relations = list.Where(r => r.OtherId != otherId).ToImmutableArray() }
            : officer;

    private static OfficerState With(OfficerState officer, OfficerRelationKind kind, int otherId)
    {
        var relation = new OfficerRelation(kind, otherId);
        var current = officer.Relations is { } list && !list.IsDefault ? list : [];
        if (current.Contains(relation)) return officer;
        return officer with { Relations = current.Add(relation) };
    }
}
