namespace San9.Core.Simulation;

/// <summary>
/// Bounded draws on top of the project's stable RNG. One instance owns one named stream; its state is written back
/// to <see cref="SimulationState.RandomStreams"/> after use, so a trainee never consumes the global stream.
/// </summary>
public sealed class TraineeRandom
{
    private readonly StableRandom _random;

    public TraineeRandom(ulong seed) => _random = new(seed);

    /// <summary>State to persist after the last draw, so a resumed save continues the same sequence.</summary>
    public ulong State => _random.State;

    /// <summary>Uniform integer in [0, bound). Rejection sampling avoids the low-bit bias of a plain modulo.</summary>
    public int R(int bound)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bound);
        ulong span = (ulong)bound;
        ulong limit = ulong.MaxValue - (ulong.MaxValue % span);
        ulong value;
        do { value = _random.NextUInt64(); } while (value >= limit);
        return (int)(value % span);
    }

    /// <summary>Percent roll, true when the draw is below <paramref name="percent"/>.</summary>
    public bool P(int percent)
    {
        if (percent is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(percent));
        return R(100) < percent;
    }
}
