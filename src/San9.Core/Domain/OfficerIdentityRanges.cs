namespace San9.Core.Domain;

/// <summary>Allocation ranges for new identities. Legacy references keep their original ids.</summary>
public static class OfficerIdentityRanges
{
    public const int Authored = 1_000_000;
    public const int Trainee = 2_000_000;
    public const int Child = 3_000_000;
    public const int RangeSize = 1_000_000;

    public static bool Contains(int start, long id) => id >= start && id < start + RangeSize;

    public static int? Next(int start, long cursor, IEnumerable<int> reserved)
    {
        int end = start + RangeSize;
        // The previous shared counter may be outside this range. An exhausted new counter is exactly the end.
        int next = cursor >= start && cursor <= end ? (int)cursor : start;
        var occupied = reserved.Where(id => Contains(start, id)).ToHashSet();
        while (next < end && occupied.Contains(next)) next++;
        return next < end ? next : null;
    }
}
