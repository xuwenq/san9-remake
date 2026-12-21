using System.Collections.Immutable;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI.Mushu;

/// <summary>
/// R1.14 全 AI 混战档的攻略倾向：先统一本州，再清掉已经踩进门槛的后方州，
/// 最后才向新的州开新战场。只使用公开的归属/地形，不读别家的任务和军令。
/// </summary>
internal sealed record OriginalAiStrategicTarget(int SettlementId, int OwnerId, int ProvinceId, bool Rear);

internal static class OriginalAiGrandStrategy
{
    /// <summary>
    /// 选一个“本家下一步最该打”的敌城。没有定义州数据时返回 null，调用方沿用 R1.12
    /// 的“最弱邻国”选择，保证旧剧本/旧存档仍能跑。
    /// </summary>
    internal static OriginalAiStrategicTarget? Choose(WorldSnapshot world, ForceState owner, OriginalAiGeography geography)
    {
        if (owner.IsDormant || owner.IsEliminated) return null;
        var cities = world.Settlements.Where(s => s.Kind == SettlementKind.City &&
            !s.IsDormant && !s.IsDestroyed).ToArray();
        if (cities.Length == 0) return null;
        var provinceOf = cities.ToDictionary(s => s.Id, s => geography.FindPlace(s.Id)?.ProvinceId);
        if (provinceOf.Values.All(p => p is null)) return null;

        var provinces = cities.Where(s => provinceOf[s.Id] is not null).GroupBy(s => provinceOf[s.Id]!.Value)
            .Select(g => new ProvinceFacts(
                g.Key, g.ToArray(),
                g.Count(s => s.OwnerId == owner.Id),
                g.Count(s => s.OwnerId is int id && id != owner.Id && OriginalAiStrategy.IsOpponent(world, owner.Id, id)),
                g.Where(s => s.OwnerId is int id && id != owner.Id && OriginalAiStrategy.IsOpponent(world, owner.Id, id))
                    .Sum(s => (long)s.Soldiers)))
            .ToArray();
        int? home = HomeProvince(world, owner, provinceOf);
        if (home is null) return null;

        var enemies = cities.Where(s => s.OwnerId is int id && id != owner.Id && OriginalAiStrategy.IsOpponent(world, owner.Id, id))
            .ToArray();
        if (enemies.Length == 0) return null;

        bool BordersOwn(SettlementState city) => geography.NeighborCities(city.Id)
            .Any(p => p.OwnerId == owner.Id);

        var border = enemies.Where(BordersOwn).ToArray();
        if (border.Length == 0) return null;
        var targets = border.Where(s => provinceOf[s.Id] is not null)
            .Select(s => (City: s, Province: provinces.Single(p => p.Id == provinceOf[s.Id]!.Value)))
            .ToArray();
        if (targets.Length == 0) return null;

        var homeFacts = provinces.FirstOrDefault(p => p.Id == home);
        var homeOpen = homeFacts is { EnemyCities: > 0 } && targets.Any(t => t.Province.Id == home);
        bool Pocket(SettlementState city)
        {
            var neighbours = geography.NeighborCities(city.Id).ToArray();
            return neighbours.Length > 0 && neighbours.All(p => p.OwnerId == owner.Id);
        }
        var pockets = targets.Where(t => Pocket(t.City)).ToArray();
        var rearCandidates = provinces.Where(p => p.Id != home && p.OwnCities > 0 && p.EnemyCities > 0 &&
            targets.Any(t => t.Province.Id == p.Id)).ToArray();
        var frontierCandidates = provinces.Where(p => p.Id != home && p.OwnCities == 0 && p.ProvinceCities > 0 &&
            targets.Any(t => t.Province.Id == p.Id)).ToArray();

        // 1) 统一本州：本州还有敌城时，先打本州，不因为旁边有个更弱的州就换方向。
        // 2) 统一后方：本州已经清空后，先收拾自己已经踩进去、但还没吃完的州。
        // 3) 向外攻略：只有以上都干净，才向一个全新的州开新战场。
        var province = homeOpen ? homeFacts : pockets.Length > 0
            ? pockets.OrderBy(t => t.City.Soldiers).ThenBy(t => t.City.Id).First().Province
            : rearCandidates.Length > 0
            ? rearCandidates.OrderByDescending(p => p.OwnShare).ThenByDescending(p => p.OwnCities)
                .ThenBy(p => p.EnemyCities).ThenBy(p => p.EnemyTroops).ThenBy(p => p.Id).First()
            : frontierCandidates.Length > 0
                ? frontierCandidates.OrderBy(p => p.EnemyCities).ThenBy(p => p.EnemyTroops)
                    .ThenBy(p => p.ProvinceCities).ThenBy(p => p.Id).First()
                : null;
        if (province is null) return null;

        var candidates = targets.Where(t => t.Province.Id == province.Id).ToArray();
        var target = candidates.OrderByDescending(t => TargetScore(world, owner, geography, t.City))
            .ThenBy(t => t.City.Soldiers).ThenBy(t => t.City.Id).First().City;
        bool rear = province.Id != home && province.OwnCities > 0;
        return new(target.Id, target.OwnerId!.Value, province.Id, rear);
    }

    private static int? HomeProvince(WorldSnapshot world, ForceState owner,
        IReadOnlyDictionary<int, int?> provinceOf)
    {
        var ruler = world.Officers.FirstOrDefault(o => o.Id == owner.LeaderId);
        if (ruler?.SettlementId is int city && provinceOf.GetValueOrDefault(city) is int home) return home;
        return provinceOf.Where(p => p.Value is not null && world.Settlements.Any(s => s.Id == p.Key &&
                s.OwnerId == owner.Id)).GroupBy(p => p.Value!.Value).OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key).Select(g => (int?)g.Key).FirstOrDefault();
    }

    private static long TargetScore(WorldSnapshot world, ForceState owner, OriginalAiGeography geography, SettlementState city)
    {
        var neighbours = geography.NeighborCities(city.Id).ToArray();
        int own = neighbours.Count(p => p.OwnerId == owner.Id);
        int hostile = neighbours.Count(p => p.OwnerId is int id && id != owner.Id &&
            OriginalAiStrategy.IsOpponent(world, owner.Id, id));
        long score = 1000L * Math.Min(3, own) - 700L * Math.Min(4, hostile);
        // 被自己地盘包住的敌城优先清掉；这是“统一后方”的直接收益，不是单纯挑软柿子。
        if (own == neighbours.Length && neighbours.Length > 0) score += 800;
        else if (hostile == 0) score += 300;
        if (own == 0) score -= 500;
        score -= Math.Min(400L, (long)city.Soldiers / 500);
        return score;
    }

    private sealed record ProvinceFacts(int Id, SettlementState[] Cities, int OwnCities, int EnemyCities, long EnemyTroops)
    {
        internal int ProvinceCities => Cities.Length;
        internal int OwnShare => ProvinceCities == 0 ? 0 : OwnCities * 1000 / ProvinceCities;
    }
}
