using System.Collections.Immutable;

namespace San9.Core.Domain;

/// <summary>Authored relationships, independent of affinity and live parent references.</summary>
public sealed record TacticLinkPair(int FirstId, int SecondId, int Bonus, bool SuppressesSiblingBonus)
{
    public void Validate()
    {
        if (FirstId < 0 || SecondId <= FirstId) throw new ArgumentException("Invalid tactic link pair identities.");
        ArgumentOutOfRangeException.ThrowIfNegative(Bonus);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(Bonus, 100);
    }
}

public sealed record TacticLinkRules(bool RelationshipsEnabled, int KinshipBonus, ImmutableArray<TacticLinkPair> Pairs)
{
    public static TacticLinkRules Empty { get; } = new(false, 0, []);

    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegative(KinshipBonus);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(KinshipBonus, 100);
        if (Pairs.IsDefault ||
            Pairs.Select(p => (p.FirstId, p.SecondId)).Distinct().Count() != Pairs.Length)
            throw new ArgumentException("Invalid tactic link relationships.");
        foreach (var pair in Pairs) pair.Validate();
    }

    public int Chance(OfficerState source, OfficerState partner, FormationTactics formation, bool historical = true) => Chance(source, partner, formation.LinkMultiplier, historical);

    public int Chance(OfficerState source, OfficerState partner, int multiplier, bool historical = true) =>
        RelationshipBonus(source, partner, historical) + partner.TacticLinkBonus + AffinityBase(source, partner) * multiplier / 2;

    // Cross-category primary selection uses relationship and affinity, without formation or responder-only link bonuses.
    public int ChainChance(OfficerState source, OfficerState candidate, bool historical = true) =>
        RelationshipBonus(source, candidate, historical) + AffinityBase(source, candidate);

    private int RelationshipBonus(OfficerState source, OfficerState partner, bool historical)
    {
        if (!RelationshipsEnabled || !historical) return 0;
        int first = Math.Min(source.Id, partner.Id), second = Math.Max(source.Id, partner.Id);
        var pair = Pairs.FirstOrDefault(p => p.FirstId == first && p.SecondId == second);
        // 具名关系（师徒 / 义兄弟 / 配偶）视同血缘，不因类型不同而有差别；历史配对的
        // SuppressesSiblingBonus 只抑制原有的同父兄弟加成，不影响这条。
        if (source.ParentId is int parent && parent == partner.ParentId && pair?.SuppressesSiblingBonus != true ||
            source.ParentId == partner.Id || partner.ParentId == source.Id ||
            OfficerRelations.HasRelation(source, partner)) return KinshipBonus;
        return pair?.Bonus ?? 0;
    }

    private static int AffinityBase(OfficerState source, OfficerState partner) =>
        25 + Math.Max(0, 5 * (5 - PersonnelRulebook.AffinityDistance(source, partner)));
}
