using San9.Application.Presentation;

namespace San9.Client.Godot;

public partial class StrategyHud
{
    private SessionPresentationFlow _presentation = null!;
    private void BuildSessionPresentation()
    {
        _presentation = new()
        {
            Session = Session, Turn = Turn, Texts = Texts, Textures = Textures, Scope = _textures,
            Skin = Skin, CommandPresentation = CommandPresentation, ContentRoot = ContentRoot,
            OverlayHost = OverlayHost, Music = Music, SceneMedia = SceneMedia, ReadSettings = ReadSettings,
            FocusIncomingPlayer = FocusIncomingPlayer, PresentPersonnel = PresentPersonnel,
            CollectPersonnel = CollectPersonnel,
            IntroduceNewGame = IntroduceNewGame, ResumeStrategy = ResumeStrategy,
            StartNewGame = StartNewGame, LoadGame = () => SystemMenu.Open(Persistence.SaveLoadMode.Load),
            PresentMapRecord = PresentMapRecord, PresentMapSpeech = PresentMapSpeech,
            PresentExecutionMessages = _feedback.PresentExecutionMessages,
            FocusRecord = _feedback.FocusRecord,
            IsSpeechComplete = _feedback.IsComplete, DismissSpeech = _feedback.Dismiss
        };
        AddChild(_presentation);
    }

    private void CollectPersonnel()
    {
        if (GetNodeOrNull<TraineeHudEntry>("TraineeEntry") is { } trainee && trainee.IsProcessing())
            trainee.CollectPriorityReports();
        GetNodeOrNull<KinshipHudEntry>("KinshipEntry")?.CollectPriorityReports();
    }

    private bool CanPresentPersonnel => Session.CanEditWorld &&
        Turn.Screen is TurnScreen.Presenting or TurnScreen.Returning or TurnScreen.Strategy;

    private bool PresentPersonnel()
    {
        if (!CanPresentPersonnel) return false;
        var family = GetNodeOrNull<KinshipHudEntry>("KinshipEntry");
        // A ceremony may be changing into its naming or detail page with no modal for one frame.
        if (family?.OwnsPresentation == true) return true;
        if (GetNodeOrNull<TraineeHudEntry>("TraineeEntry") is { } trainee && trainee.IsProcessing() &&
            trainee.PresentPriority()) return true;
        return family?.PresentPriority() == true;
    }
}
