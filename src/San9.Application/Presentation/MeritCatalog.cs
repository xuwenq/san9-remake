using System.Globalization;
using San9.Content.Text;

namespace San9.Application.Presentation;

/// <summary>
/// The player's merit board. Rows are folded from the merit facts already stored in the journal, so the columns are
/// only views over booked points and never recompute attribution.
/// </summary>
public static class MeritCatalog
{
    private static CatalogColumn C(string id, string title, int width) => new(id, title, width, CatalogAlignment.Right);
    public static CatalogPage Page { get; } = new("功勋榜",
    [
        new("name", "人物", 8, CatalogAlignment.Left),
        C("enemy", "灭敌", 5), C("siege", "攻坚", 5), C("capture", "夺城", 4),
        C("domestic", "内政", 4), C("talent", "人才", 4), C("strategy", "计策", 4), C("total", "总功勋", 6)
    ]);
    public static IReadOnlyList<CatalogPage> Pages { get; } = [Page];

    public static InformationTable Read(GameSession session, TextCatalog texts)
    {
        var view = session.View;
        var totals = new Dictionary<int, long[]>();
        if (view.PlayerForceId is int force)
            foreach (var merit in session.Ledger.ForForce(force))
            {
                long[] cells = totals.TryGetValue(merit.OfficerId, out var existing) ? existing
                    : totals[merit.OfficerId] = new long[Enum.GetValues<MeritDimension>().Length];
                cells[(int)merit.Dimension] = merit.Points;
            }
        var names = view.Officers.ToDictionary(o => o.Id, o => o.NameKey);
        var rows = totals.Select(entry =>
        {
            long total = entry.Value.Sum();
            // A credited officer can die and disappear from the current officer browser.
            if (!names.TryGetValue(entry.Key, out var nameKey) && view.World.Officers.Any(o => o.Id == entry.Key))
                nameKey = view.MessageSpeaker(entry.Key).NameKey;
            string name = nameKey is not null && (texts.Entries.ContainsKey(nameKey) || texts.Messages.ContainsKey(nameKey))
                ? texts.Resolve(nameKey) : $"武将 #{entry.Key}";
            var cells = new CatalogCell[] { name }
                .Concat(entry.Value.Select(value => (CatalogCell)value)).Append(total).ToArray();
            return new InformationRow(new(InformationCategory.Merit, entry.Key), cells);
        })
        .OrderByDescending(row => row.Cells[^1].Number)
        .ThenBy(row => row.Cells[0].Text, StringComparer.Create(CultureInfo.GetCultureInfo("zh-CN"), false))
        .ToArray();
        return new("功勋榜", ["功勋榜"], Page.Columns.Select(column => column.Title).ToArray(), rows);
    }
}
