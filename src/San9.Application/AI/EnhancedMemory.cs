using System.Collections.Immutable;
using San9.Content.Scenarios;

namespace San9.Application.AI;

/// <summary>Per-corps memory used by the opt-in Enhanced stack. Missing fields in old saves mean "no memory".</summary>
public sealed record EnhancedAiCorpsMemory(
    int TargetSettlementId,
    int TargetForceId,
    int SinceDay,
    int UntilDay,
    OriginalAiMode Mode)
{
    public static readonly EnhancedAiCorpsMemory Empty = new(0, 0, 0, 0, OriginalAiMode.General);
}

/// <summary>Persisted faction blackboard: target values and neighbour threats, keyed by public ids.</summary>
public sealed record EnhancedAiMemory(
    ImmutableDictionary<int, EnhancedAiCorpsMemory> Corps,
    ImmutableDictionary<int, long> TargetValues,
    ImmutableDictionary<int, long> Threats,
    int UpdatedDay)
{
    public static readonly EnhancedAiMemory Empty = new(
        ImmutableDictionary<int, EnhancedAiCorpsMemory>.Empty,
        ImmutableDictionary<int, long>.Empty,
        ImmutableDictionary<int, long>.Empty,
        0);
}
