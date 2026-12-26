using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

public sealed record SwornBrotherhoodFormedEvent(GameClock Clock, int ForceId, int RulerId, int TargetId) : DomainEvent;

public sealed record BrotherhoodBrokenEvent(GameClock Clock, int ForceId, int RulerId, int TargetId, int BanUntilYear) : DomainEvent;

public sealed record MarriageFormedEvent(GameClock Clock, int ForceId, int RulerId, int SpouseId, int Cost) : DomainEvent;

public sealed record PregnancyStartedEvent(GameClock Clock, int ForceId, int FatherId, int MotherId, int PregnancyId) : DomainEvent;

public sealed record PrenatalCareChosenEvent(GameClock Clock, int ForceId, int PregnancyId, bool Rest) : DomainEvent;

public sealed record ChildBornEvent(GameClock Clock, int ForceId, int ChildId, int FatherId, int MotherId,
    bool IsFemale, KinshipTalentType Talent, bool IsWeak, bool Named, string Surname) : DomainEvent;

public sealed record ChildNamedEvent(GameClock Clock, int ForceId, int ChildId, string Surname, string GivenName,
    KinshipTalentType Talent, bool IsFemale, string PortraitKey) : DomainEvent;

public sealed record ChildPortraitChangedEvent(GameClock Clock, int ForceId, int ChildId, string PortraitKey) : DomainEvent;

public sealed record ChildRevealedEvent(GameClock Clock, int ForceId, int ChildId, KinshipTalentType Talent, int RevealerId) : DomainEvent;

public sealed record ChildGrewEvent(GameClock Clock, int ForceId, int ChildId, int Step, OfficerAbilities Abilities) : DomainEvent;

public sealed record ChildTrainingEvent(GameClock Clock, int ForceId, int ChildId, int EventId,
    int? PreviousMentorId, int? MentorId) : DomainEvent;

public sealed record ChildTeachingRequestedEvent(GameClock Clock, int ForceId, int ChildId, int Step) : DomainEvent;

public sealed record ChildTeachingChosenEvent(GameClock Clock, int ForceId, int ChildId, int Step,
    int Project, OfficerAbilities Abilities) : DomainEvent
{
    public ImmutableArray<TraineeTacticLearnedEvent> Learned { get; init; } = [];
}

public sealed record ChildMidtermEvent(GameClock Clock, int ForceId, int ChildId) : DomainEvent;

public sealed record ChildTacticLearnedEvent(GameClock Clock, int ForceId, int ChildId, int TacticId) : DomainEvent;

public sealed record ChildAdultEvent(GameClock Clock, int ForceId, int ChildId, int OfficerId, int Loyalty) : DomainEvent;

public sealed record KinshipSettingsChangedEvent(GameClock Clock, bool Trainee, bool Sworn, bool Marriage,
    bool Children, KinshipAdultPreset Preset) : DomainEvent;
