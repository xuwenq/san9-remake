using San9.Content.Text;
using San9.Core.Domain;

namespace San9.Application.Presentation;

/// <summary>Personnel selection pages project shared catalog facts over the draft's fixed candidate set.</summary>
public static class PersonnelCatalog
{
    private static CatalogColumn OfficerColumn(string field) => OfficerCatalog.CorePages.SelectMany(p => p.Columns).First(c => c.Id == field);
    private static CatalogColumn RegionColumn(string field) => AdministrativeCatalog.Pages(InformationCategory.Regions).SelectMany(p => p.Columns).First(c => c.Id == field);
    private static CatalogColumn Column(string field, TextCatalog texts, Func<string, CatalogColumn> catalogColumn) => field switch
    {
        "estimate" => new(field, CommandText.Resolve(texts, "label.arrival"), 3, CatalogAlignment.Right),
        "dispatched" => DispatchCounts.Column(texts),
        _ => catalogColumn(field)
    };
    private static IEnumerable<int> OrderedOfficers(PersonnelDraft draft, bool targets)
    {
        var people = draft.View.World.Officers.ToDictionary(p => p.Id);
        var officers = draft.View.Officers.ToDictionary(p => p.Id);
        var places = draft.View.World.Settlements.ToDictionary(p => p.Id);
        var offices = draft.View.Information.Offices.ToDictionary(o => o.Id);
        var ids = (targets ? draft.Targets : draft.Candidates).OrderBy(id => id);
        int LocationKind(int id) => people[id].SettlementId is int place && places.TryGetValue(place, out var settlement)
            ? settlement.Kind == SettlementKind.City ? 0 : 1 : 2;
        int OfficePriority(int id) => people[id].OfficeId is int office && offices.TryGetValue(office, out var definition) ? definition.GovernorPriority : 0;
        int AbilityTotal(int id)
        {
            var abilities = officers[id].Abilities;
            return abilities.Leadership + abilities.War + abilities.Intelligence + abilities.Politics;
        }
        if (targets) return ids.OrderByDescending(draft.TargetAdvicePriority).ThenBy(id => people[id].Status switch { OfficerStatus.Captive => 0, OfficerStatus.Free => 1, _ => 2 })
            .ThenBy(id => people[id].OwnerId is null ? -1 : people[id].Loyalty);
        return draft.Kind switch
        {
            "search" or "employ" => draft.OrderAdvisedOfficers(ids),
            "summon" => ids.OrderBy(id => officers[id].CorpsId ?? int.MaxValue).ThenBy(LocationKind)
                .ThenBy(id => people[id].SettlementId ?? int.MaxValue),
            "move" => ids.OrderBy(id => people[id].Status).ThenByDescending(OfficePriority).ThenByDescending(AbilityTotal),
            _ => ids.OrderByDescending(id => officers[id].Abilities.Politics)
        };
    }
    public static IReadOnlyList<CatalogPage> OfficerPages(PersonnelDraft draft, TextCatalog texts, bool targets = false)
    {
        string[] fields = targets ? ["status", "loyalty", "force", "location", "leadership", "war", "intelligence", "politics", "estimate"]
            : draft.Kind switch
            {
                "summon" => ["corps", "location", "status", "leadership", "war", "intelligence", "politics", "estimate"],
                "search" or "employ" => ["politics", "status", "leadership", "war", "intelligence", "learned", "estimate"],
                "move" => ["status", "office", "capacity", "leadership", "war", "intelligence", "politics", "learned"],
                _ => ["politics", "status", "leadership", "war", "intelligence", "learned"]
            };
        if (targets && draft.Kind == "employ") fields = [.. fields, "dispatched"];
        CatalogColumn[] prefix = targets && draft.Kind == "employ"
            ? [new("advice", CommandText.Resolve(texts, "label.advice"), 4, CatalogAlignment.Center), OfficerColumn("name")]
            : !targets && draft.Kind is "search" or "employ"
                ? [new("advice", CommandText.Resolve(texts, "label.advice"), 8, CatalogAlignment.Center), OfficerColumn("name")] : [OfficerColumn("name")];
        return [new(CommandText.Resolve(texts, "title." + draft.Kind), [.. prefix, .. fields.Select(f => Column(f, texts, OfficerColumn))]), .. OfficerCatalog.Pages(draft.View, texts)];
    }
    public static CatalogRow[] Officers(PersonnelDraft draft, TextCatalog texts, int page, bool targets = false)
    {
        var ids = OrderedOfficers(draft, targets);
        if (page > 0)
        {
            var rows = OfficerCatalog.Read(draft.View, texts, page - 1, null, null).Rows.ToDictionary(r => r.Key.Id);
            return ids.Select(id => new CatalogRow(id, rows[id].Cells.ToArray())).ToArray();
        }
        var columns = OfficerPages(draft, texts, targets)[0].Columns;
        var dispatched = targets && draft.Kind == "employ" ? DispatchCounts.ByTarget(draft.View, "personnel-recruit") : null;
        var fields = columns.Where(c => c.Id is not ("estimate" or "advice" or "dispatched")).ToDictionary(c => c.Id,
            c => OfficerCatalog.CorePages.Select((catalog, index) => (Page: index, Column: Array.FindIndex(catalog.Columns, field => field.Id == c.Id)))
                .First(location => location.Column >= 0));
        var facts = fields.Values.Select(location => location.Page).Distinct().ToDictionary(pageIndex => pageIndex,
            pageIndex => OfficerCatalog.Read(draft.View, texts, pageIndex, null, null).Rows.ToDictionary(r => r.Key.Id));
        CatalogCell Cell(int id, string field)
        {
            if (field == "dispatched") return dispatched!.GetValueOrDefault(id);
            if (field == "advice") return targets
                ? new(draft.TargetAdviceSymbol(id), draft.TargetAdvicePriority(id))
                : new(draft.AdviceSymbol(id), draft.AdvicePriority(id));
            if (field == "estimate")
            {
                int? days = targets ? draft.ArrivalDaysTo(id) : draft.ArrivalDays(id);
                return days is int value ? value : CatalogCell.Unavailable;
            }
            var location = fields[field];
            return facts[location.Page][id].Cells[location.Column];
        }
        return ids.Select(id => new CatalogRow(id, columns.Select(c => Cell(id,c.Id)).ToArray())).ToArray();
    }
    public static IReadOnlyList<CatalogPage> TargetPages(PersonnelDraft draft, TextCatalog texts)
    {
        bool search = draft.Kind == "search";
        string[] primary = search ? ["estimate", "province", "city", "force", "facility", "free", "dispatched"]
            : ["corps-name", "commander", "soldiers", "serving", "estimate"];
        string[] affiliation = search ? ["province", "city", "force", "corps-name", "commander", "serving", "captives", "free"]
            : ["city", "force", "corps-name", "commander", "serving", "captives", "free"];
        string[] strength = search ? ["soldiers", "wounded", "morale", "state", "facility", "durability", "max-durability", "recovery", "tactics", "trait"]
            : ["soldiers", "wounded", "morale", "state", "facility", "durability", "max-durability", "trait"];
        CatalogPage Page(string title, IEnumerable<string> fields, bool recommendations = false)
        {
            var name = new CatalogColumn("name",search ? CommandText.Resolve(texts, "label.region") : CommandText.Resolve(texts, "label.facility"),6,CatalogAlignment.Left);
            CatalogColumn[] prefix = recommendations
                ? [new("advice",CommandText.Resolve(texts,"label.advice"),4,CatalogAlignment.Center), name] : [name];
            return new(title,[.. prefix, .. fields.Select(f => Column(f, texts, RegionColumn))]);
        }
        return search ? [Page(CommandText.Resolve(texts, "title." + draft.Kind),primary,recommendations:true),Page(CommandText.Resolve(texts, "page.affiliation"),affiliation),Page(CommandText.Resolve(texts, "page.strength"),strength),Page(CommandText.Resolve(texts, "page.adjacent"),["frontline","adjacent"])]
            : [Page(CommandText.Resolve(texts, "title." + draft.Kind),primary),Page(CommandText.Resolve(texts, "page.affiliation"),affiliation),Page(CommandText.Resolve(texts, "page.strength"),strength)];
    }
    public static CatalogRow[] Targets(PersonnelDraft draft, TextCatalog texts, int page)
    {
        var catalog = new AdministrativeCatalog(draft.View,texts);
        var dispatched = page == 0 && draft.Kind == "search" ? DispatchCounts.ByTarget(draft.View, "personnel-search") : null;
        var columns = TargetPages(draft, texts)[page].Columns;
        CatalogCell Cell(int id, string field)
        {
            if (field == "name") return draft.PlaceName(texts,id);
            if (field == "dispatched") return dispatched!.GetValueOrDefault(id);
            if (field == "advice") return new(draft.TargetAdviceSymbol(id),draft.TargetAdvicePriority(id));
            if (field == "estimate") return draft.ArrivalDaysTo(id) is int days ? days : CatalogCell.Unavailable;
            var cell = catalog.Cell(InformationCategory.Regions,id,field);
            return field == "facility" && cell.IsUnavailable ? "" : cell;
        }
        IEnumerable<int> ids = draft.Kind == "search"
            ? draft.Targets.OrderByDescending(draft.TargetAdvicePriority).ThenBy(id => draft.DistanceDaysTo(id) ?? int.MaxValue).ThenBy(id => id)
            : draft.Targets.OrderBy(id => draft.View.Settlements.Single(s => s.Id == id).CorpsId ?? int.MaxValue)
                .ThenBy(id => draft.View.Settlements.Single(s => s.Id == id).Kind == SettlementKind.City ? 0 : 1).ThenBy(id => id);
        return ids.Select(id => new CatalogRow(id,columns.Select(c => Cell(id,c.Id)).ToArray())).ToArray();
    }
}
