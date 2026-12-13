using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal sealed partial class OriginalAiPersonnel
{
    private ImmutableArray<OfficeAssignment> CampaignOffices(OfficerState[] people, List<OfficeDefinition> offices, bool enhancedTalent)
    {
        if (people.Length == 0 || offices.Count == 0) return [];
        var held = Own.Select(p => p.OfficeId).OfType<int>().ToHashSet();
        var definitions = content.Information.Offices.ToDictionary(o => o.Id);
        var salaries = definitions.ToDictionary(pair => pair.Key, pair => pair.Value.Salary);
        var accounts = World.Settlements.Where(s => !s.IsDestroyed && s.OwnerId == Owner)
            .ToDictionary(s => s.Id, s => s.CorpsId ?? Corps.Id);
        // The ruler appoints officers, but each officer's own corps pays the salary.
        int periods = OriginalAiProjection.SalaryPeriods(World.Clock);
        var budget = World.Corps.Where(c => c.OwnerId == Owner).ToDictionary(c => c.Id,
            c => (long)c.Treasury.Money - OriginalAiProjection.SalaryDemand(World, c, salaries) - 1000);
        int Account(OfficerState person) => accounts.GetValueOrDefault(person.SettlementId!.Value, Corps.Id);
        long Increase(OfficerState person, OfficeDefinition office) =>
            ((long)office.Salary - (person.OfficeId is int previous ? salaries[previous] : 1)) * periods;
        var remaining = people.ToList();
        var assignments = ImmutableArray.CreateBuilder<OfficeAssignment>();
        uint ordinary = CommanderCapacity.Read(false, null, null);
        foreach (var office in offices.OrderByDescending(o => o.CommandCapacity)
            .ThenByDescending(o => o.GovernorPriority).ThenBy(o => o.Id))
        {
            // Fill vacancies and promote only. A released lower office can be reused in this batch.
            if (held.Contains(office.Id)) continue;
            bool command = office.CommandCapacity > ordinary;
            bool Eligible(OfficerState p)
            {
                var ability = Ability(p);
                if (!command) return p.OfficeId is null && Math.Max(ability.Politics, ability.Intelligence) >= 70;
                return ability.Leadership >= 60 &&
                    (p.OfficeId is not int old || definitions[old].CommandCapacity < office.CommandCapacity);
            }
            long Merit(OfficerState p)
            {
                var ability = Ability(p);
                long merit = command ? ability.Leadership : (long)ability.Politics + ability.Intelligence;
                // Reward a close contender when the post also helps retain a vulnerable specialist.
                if (!enhancedTalent || p.Loyalty >= 100 || Maximum(ability) < 80) return merit;
                int previousPay = p.OfficeId is int old ? salaries[old] : 0;
                if (office.Salary / 2 <= previousPay / 2) return merit;
                return merit + Math.Min(4, (100 - p.Loyalty) / 5) + (ServiceYears(p) == 1 ? 3 : 0);
            }
            var candidate = remaining.Where(p => Eligible(p) && Increase(p, office) <= budget[Account(p)])
                .OrderByDescending(Merit)
                .ThenByDescending(p => command ? Ability(p).War : Ability(p).Intelligence)
                .ThenBy(p => p.Id).FirstOrDefault();
            if (candidate is null) continue;
            budget[Account(candidate)] -= Increase(candidate, office);
            if (candidate.OfficeId is int previous) held.Remove(previous);
            remaining.Remove(candidate);
            assignments.Add(new(candidate.Id, office.Id));
        }
        return assignments.ToImmutable();
    }
}
