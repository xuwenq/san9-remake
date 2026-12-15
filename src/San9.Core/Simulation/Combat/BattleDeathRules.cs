using San9.Core.Domain;

namespace San9.Core.Simulation;

internal static class BattleDeathRules
{
    internal static bool Enabled(WorldMutation world, MilitaryRulebook rules) =>
        world.Simulation.BattleDeathsEnabled && rules.BattleDeathsAllowed;

    // Gradient melee death chance (0..lowRate). Returns -1 when the gradient is disabled.
    internal static int DeathChance(WorldMutation world, OfficerState person)
    {
        var companion = world.Companion;
        if (!companion.DeathGradientEnabled) return -1;
        var a = person.BaseAbilities;
        int max = Math.Max(Math.Max(a.War, a.Intelligence), Math.Max(a.Politics, a.Leadership));
        // The single "battle death protection threshold" doubles as the gradient's immunity line.
        return Math.Max(0, Math.Min(companion.DeathGradientLowRate, companion.BattleDeathProtectionThreshold - max));
    }

    // Evaluate against the combat context; sniping retains this result before carrier losses.
    internal static bool IsProtected(WorldMutation world, OfficerState person, bool isCommander,
        OfficerDeathCause cause)
    {
        if (person.OwnerId is not int owner || world.Forces[owner].IsBarbarian ||
            isCommander && !world.Companion.AllowCommanderBattleDeaths) return true;
        // Optional female immunity applies to every battle death cause (melee, duel, sniping).
        if (world.Companion.DisableFemaleBattleDeaths && person.IsFemale) return true;
        // Melee gradient: immune once the chance reaches 0 (MAX ability >= threshold); ruler/leader immunity still applies.
        if (world.Companion.DeathGradientEnabled && cause == OfficerDeathCause.Melee)
        {
            if (DeathChance(world, person) == 0) return true;
            return person.Status == OfficerStatus.Ruler || world.Forces[owner].LeaderId == person.Id;
        }
        var abilities = person.BaseAbilities;
        if (Math.Max(Math.Max(abilities.War, abilities.Intelligence), Math.Max(abilities.Politics, abilities.Leadership)) >=
            world.Companion.BattleDeathProtectionThreshold)
            return true;
        // Ruler immunity belongs to melee deaths, not to duel or sniping deaths.
        return cause == OfficerDeathCause.Melee &&
            (person.Status == OfficerStatus.Ruler || world.Forces[owner].LeaderId == person.Id);
    }
}
