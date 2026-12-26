using San9.Core.Domain;

namespace San9.Application.Presentation;

public sealed record CommandSpeaker(string Name, string? ForceName);
public sealed record CommandMessage(ProducedMessage Message, int? SpeakerId, string? SoundRole)
{
    public CommandSpeaker? Speaker { get; init; }
    /// <summary>Optional diplomatic encounter dialogue, from arrival through meeting conclusion; excludes command acknowledgements, local advice and result summaries.</summary>
    public bool DiplomacyDialogue { get; init; }
    /// <summary>A staged meeting speech, with actor gesture and meeting dialogue placement; local advice remains ordinary dialogue.</summary>
    public DiplomacyMeeting? Diplomacy { get; init; }
    public bool DiplomacyFarewell { get; init; }
    /// <summary>属于俘虏交还任务的使节对话；开启「简化俘虏交还对话」时可跳过。</summary>
    public bool PrisonerReturnDialogue { get; init; }
    public MapSpeechMessage? MapSpeech { get; init; }
    public string? IllustrationRole { get; init; }
    public int? IllustrationPersonId { get; init; }
    public bool IllustrationDeceased { get; init; }
    public string? BackgroundMusicRole { get; init; }
    public bool BackgroundMusicLoop { get; init; }
    public MapCell? FocusLocation { get; init; }
    public bool WaitForMapSpeech { get; init; }
    public string? MovieRole { get; init; }
}
