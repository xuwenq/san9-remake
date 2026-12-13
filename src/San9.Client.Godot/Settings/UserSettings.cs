namespace San9.Client.Godot.Settings;

public enum MessageSpeed { Normal, Fast, Pause }
public enum ProgressReportMode { Detailed, Summary, Off }
public enum PlaybackSpeed { Normal = 1, Double = 2, Quadruple = 4 }
public enum MapDragButton { Middle, Left }
public enum DialogueStyle { Full, Bust }

/// <summary>Local presentation preferences, independent of the simulation and game saves.</summary>
public sealed record UserSettings(
    bool MusicEnabled,
    bool SoundEnabled,
    bool MoviesEnabled,
    MessageSpeed MessageSpeed,
    ProgressReportMode ProgressReport)
{
    public bool DuelScenesEnabled { get; init; } = true;
    public bool TacticScenesEnabled { get; init; } = true;
    public bool DiplomacyScenesEnabled { get; init; } = true;
    public bool FullscreenEnabled { get; init; }
    public bool MouseConfined { get; init; }
    public bool SuppressSearchChoiceEvents { get; init; } = true;
    public MapDragButton MapDrag { get; init; } = MapDragButton.Middle;
    public DialogueStyle DialogueStyle { get; init; } = DialogueStyle.Full;
    public PlaybackSpeed PlaybackSpeed { get; init; } = PlaybackSpeed.Normal;

    public static UserSettings Default { get; } = new(true, true, true,
        MessageSpeed.Normal, ProgressReportMode.Detailed);
}
