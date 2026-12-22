using System.Text.Json.Serialization;

namespace San9.Core.Simulation;

/// <summary>
/// One resolved special search event. Persisted so the event journal can report which officer already
/// performed a once-only site or last triggered a repeatable one, including across save/load.
/// </summary>
public sealed record SearchEventExecution(
    [property: JsonRequired] string EventId,
    [property: JsonRequired] string SiteKey,
    [property: JsonRequired] int ForceId,
    [property: JsonRequired] int OfficerId,
    [property: JsonRequired] int PlaceId,
    [property: JsonRequired] GameClock Clock,
    [property: JsonRequired] EventResult Result,
    [property: JsonRequired] int? LearnedTacticId)
{
    public static int Compare(SearchEventExecution left, SearchEventExecution right)
    {
        int order = left.Clock.DayNumber.CompareTo(right.Clock.DayNumber);
        if (order != 0) return order;
        order = string.CompareOrdinal(left.EventId, right.EventId);
        if (order != 0) return order;
        order = string.CompareOrdinal(left.SiteKey, right.SiteKey);
        if (order != 0) return order;
        order = left.ForceId.CompareTo(right.ForceId);
        if (order != 0) return order;
        order = left.OfficerId.CompareTo(right.OfficerId);
        if (order != 0) return order;
        order = left.PlaceId.CompareTo(right.PlaceId);
        if (order != 0) return order;
        order = left.Result.CompareTo(right.Result);
        return order != 0 ? order : Nullable.Compare(left.LearnedTacticId, right.LearnedTacticId);
    }

    public static IComparer<SearchEventExecution> Order { get; } = Comparer<SearchEventExecution>.Create(Compare);
}
