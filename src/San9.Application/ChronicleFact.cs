using System.Collections.Immutable;
using System.Text.Json.Serialization;
using San9.Application.Presentation;
using San9.Core.Simulation;

namespace San9.Application;

/// <summary>Accrual dimensions of the merit board. The order is the sort order of the board's columns.</summary>
public enum MeritDimension { EnemyDefeated = 0, Siege = 1, CityCapture = 2, Domestic = 3, Talent = 4, Strategy = 5 }

/// <summary>A booked award or its accumulated balance. Points are already converted.</summary>
public sealed record MeritEntry(int OfficerId, MeritDimension Dimension, long Points);

/// <summary>Persistent semantic history. Message selection belongs to authored presentation content.</summary>
public sealed record ChronicleFact(GameClock Clock, int ForceId, string Role, int? ForceColorCode,
    ImmutableDictionary<string, MessageBinding> Values, ImmutableDictionary<string, string> TextKeys)
{
    /// <summary>Participating commanders as person references. Rendered as a joined unit-name list so a fact never
    /// depends on a field unit that no longer exists in the current world. Null means the fact was written before
    /// participants existed, which reads the same as an empty list and keeps older saves loadable.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<int>? Participants { get; init; }

    /// <summary>Every officer riding with the unit, in id order. Rendered as a plain name list ("张三、李四"), because
    /// a unit of five officers is one unit, not five. Null on facts written before crews were recorded.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<int>? Crew { get; init; }

    /// <summary>Booked merit, accumulated per force, officer and dimension. Merit facts carry no journal line and are filtered from the chronicle view.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MeritEntry? Merit { get; init; }
}
