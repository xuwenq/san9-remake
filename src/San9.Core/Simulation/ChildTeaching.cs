using System.Collections.Immutable;

namespace San9.Core.Simulation;

/// <summary>Projects fixed at the teaching xun, before the player selects one.</summary>
public sealed record ChildTeachingPrompt(int Step, ImmutableArray<int> Projects);
