namespace San9.Core.Domain;

/// <summary>Resolves one officer's effective personalization: manual overrides beat traits, traits beat global defaults.</summary>
public static class OfficerPersonalizationRules
{
    public static OfficerPersonalization Manual(CompanionSettings settings, int officerId) =>
        settings.OfficerPersonalities.TryGetValue(officerId, out var personalization)
            ? personalization : OfficerPersonalization.Default;

    public static IEnumerable<OfficerTraitDefinition> Traits(CompanionSettings settings, int officerId)
    {
        if (!settings.OfficerPersonalities.TryGetValue(officerId, out var personalization) ||
            personalization.TraitIds.IsDefaultOrEmpty) yield break;
        foreach (string id in personalization.TraitIds)
            if (settings.OfficerTraits.TryGetValue(id, out var trait)) yield return trait;
    }

    // Hot-path helpers avoid iterator allocation when rules are evaluated per tactic/growth event.
    private static bool HasTraits(CompanionSettings settings, int officerId, out OfficerPersonalization personalization) =>
        settings.OfficerPersonalities.TryGetValue(officerId, out personalization!) && !personalization.TraitIds.IsDefaultOrEmpty;

    public static bool HasFlag(CompanionSettings settings, int officerId, string flag)
    {
        if (settings.OfficerPersonalities.TryGetValue(officerId, out var manual) && ManualFlag(manual, flag)) return true;
        if (!HasTraits(settings, officerId, out var personalization)) return false;
        foreach (string id in personalization.TraitIds)
            if (settings.OfficerTraits.TryGetValue(id, out var trait) && trait.HasFlag(flag)) return true;
        return false;
    }

    public static bool AnyFlag(CompanionSettings settings, IEnumerable<int> officerIds, string flag)
    {
        foreach (int officerId in officerIds)
            if (HasFlag(settings, officerId, flag)) return true;
        return false;
    }

    private static bool ManualFlag(OfficerPersonalization manual, string flag) => flag switch
    {
        OfficerTraitFlags.Alienate => manual.Alienate,
        OfficerTraitFlags.Burn => manual.Burn,
        OfficerTraitFlags.Seize => manual.Seize,
        OfficerTraitFlags.Gossip => manual.Gossip,
        OfficerTraitFlags.FalseReport => manual.FalseReport,
        OfficerTraitFlags.Disorder => manual.Disorder,
        OfficerTraitFlags.Inspire => manual.Inspire,
        OfficerTraitFlags.Reinforce => manual.Reinforce,
        OfficerTraitFlags.PreventFalseReport => manual.PreventFalseReport,
        OfficerTraitFlags.PreventDisorder => manual.PreventDisorder,
        OfficerTraitFlags.AlwaysSeizeOpportunity => manual.AlwaysSeizeOpportunity,
        OfficerTraitFlags.NeverResisted => manual.NeverResisted,
        OfficerTraitFlags.AlwaysResist => manual.AlwaysResist,
        OfficerTraitFlags.AlwaysLink => manual.AlwaysLink,
        OfficerTraitFlags.ForceDouble => manual.ForceDouble,
        OfficerTraitFlags.BlockOpponentSpecial => manual.BlockOpponentSpecial,
        _ => false
    };

    /// <summary>Manual multiplier wins when set (≠1); otherwise the largest trait multiplier; otherwise 1.</summary>
    public static double PowerMultiplier(CompanionSettings settings, int officerId)
    {
        if (settings.OfficerPersonalities.TryGetValue(officerId, out var manual) && manual.PowerMultiplier != 1)
            return manual.PowerMultiplier;
        double result = 1;
        if (HasTraits(settings, officerId, out var personalization))
            foreach (string id in personalization.TraitIds)
                if (settings.OfficerTraits.TryGetValue(id, out var trait) && trait.PowerMultiplier > result)
                    result = trait.PowerMultiplier;
        return result;
    }

    /// <summary>Legacy manual boost-list entry wins when set; otherwise the largest trait growth multiplier; otherwise 1.</summary>
    public static int AbilityGrowthMultiplier(CompanionSettings settings, int officerId)
    {
        if (!settings.GrowthBoostOfficerIds.IsDefaultOrEmpty &&
            settings.GrowthBoostOfficerIds.IndexOf(officerId) >= 0 && settings.GrowthBoostMultiplier > 1)
            return settings.GrowthBoostMultiplier;
        int result = 1;
        if (HasTraits(settings, officerId, out var personalization))
            foreach (string id in personalization.TraitIds)
                if (settings.OfficerTraits.TryGetValue(id, out var trait) && trait.AbilityGrowthMultiplier > result)
                    result = trait.AbilityGrowthMultiplier;
        return result;
    }

    /// <summary>Manual per-officer cap wins when set; otherwise the largest trait cap; otherwise the global cap.</summary>
    public static int ProficiencyCap(CompanionSettings settings, int officerId, int category, int globalCap)
    {
        if (settings.TacticProficiencyCaps.TryGetValue(officerId, out var caps) &&
            category >= 0 && category < caps.Length && caps[category] > 0)
            return caps[category];
        int? traitCap = null;
        if (HasTraits(settings, officerId, out var personalization))
            foreach (string id in personalization.TraitIds)
                if (settings.OfficerTraits.TryGetValue(id, out var trait) &&
                    trait.ProficiencyCaps.TryGetValue(category, out int cap) && (traitCap is null || cap > traitCap))
                    traitCap = cap;
        return traitCap ?? globalCap;
    }

    /// <summary>Manual per-tactic interval override wins; otherwise the base interval plus trait deltas, clamped at zero.</summary>
    public static int TacticInterval(CompanionSettings settings, int officerId, int tacticId, int? category, int baseInterval)
    {
        if (settings.OfficerPersonalities.TryGetValue(officerId, out var manual) &&
            !manual.TacticIntervals.IsEmpty && manual.TacticIntervals.TryGetValue(tacticId, out int manualInterval))
            return manualInterval;
        int delta = 0;
        if (HasTraits(settings, officerId, out var personalization))
            foreach (string id in personalization.TraitIds)
            {
                if (!settings.OfficerTraits.TryGetValue(id, out var trait)) continue;
                if (trait.TacticIntervalDeltas.TryGetValue(tacticId, out int tacticDelta)) delta += tacticDelta;
                if (category is int value && trait.CategoryIntervalDeltas.TryGetValue(value, out int categoryDelta)) delta += categoryDelta;
            }
        return Math.Max(0, baseInterval + delta);
    }
}
