using San9.Application;
using San9.Application.Presentation;
using San9.Client.Godot.Settings;
using San9.Core.Simulation;

namespace San9.Client.Godot;

public enum TurnScreen { Initializing, Strategy, Confirmation, Entering, Preparing, Playing, Returning, AwaitingDecision, Presenting, Terminal, Failed }

public sealed record TurnFeedback(StrategySnapshot Before, StrategySnapshot After, IReadOnlyList<DomainEvent> Events,
    int StartIndex, int EndIndex);

/// <summary>The owner thread presents one committed step; isolated workers calculate the next.</summary>
public sealed class TurnPresentation(GameSession session, bool enterStrategy = false)
{
    public const double TransitionDuration = 1.375;
    public int TitleFrame => Math.Clamp((int)((TransitionDuration - _remaining) / 0.125), 0, 3);
    public TurnScreen Screen { get; private set; } = enterStrategy ? TurnScreen.Initializing : TurnScreen.Strategy;
    public string? Error { get; private set; }
    public StrategySnapshot? Display { get; private set; }
    public TurnDayPresentation? Day { get; private set; }
    public Func<StrategySnapshot, StrategySnapshot, IReadOnlyList<DomainEvent>, TurnDayPresentation> CreateDay { get; init; } =
        (before, after, events) => new(before, after, events);
    public Func<bool>? CanPlayDay { get; set; }
    public Func<bool>? CanPresentClosing { get; set; }
    public Action<TurnDayPresentation>? PresentDay { get; set; }
    public Action<TurnDayPresentation>? PrepareDay { get; set; }
    public Action? RetryPresentation { get; init; }
    public IReadOnlySet<string> LastPresentedFeedback { get; private set; } = new HashSet<string>();
    /// <summary>The host must consume this publication and finish its result UI before continuing.</summary>
    public Func<long, bool>? CanContinue { get; set; }
    public Func<int, bool>? PresentSeasonChange { get; init; }
    public GameClock? SeasonChangeOrigin { get; private set; }
    public GameClock CalendarDate { get; private set; } = session.Snapshot.Clock;

    /// <summary>诊断截图直接推进会话时，把顶栏日历对齐到当前快照。</summary>
    public void SyncCalendar(GameClock clock) => CalendarDate = clock;
    public ResolutionPhase Phase { get; private set; } = ResolutionPhase.Daily;
    public TurnFeedback? Feedback { get; private set; }
    public SessionResult? LastResult { get; private set; }
    public long Publication { get; private set; }
    public long CommittedPublication { get; private set; }
    public long StrategyEntrance { get; private set; } = 1;
    public Action? StrategyTitleStarted { get; init; }
    public Action? StrategyReady { get; init; }
    public Action? ExecutionTitleStarted { get; init; }
    public bool Paused { get; private set; }
    private PlaybackSpeed _playbackSpeed = PlaybackSpeed.Normal;
    public PlaybackSpeed PlaybackSpeed
    {
        get => _playbackSpeed;
        set
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            _playbackSpeed = value;
        }
    }
    public bool IsComputing => _pending is { IsCompleted: false };
    public double Progress { get; private set; }
    public bool IsStrategy => Screen is TurnScreen.Strategy or TurnScreen.Confirmation;
    public int? CommandMarkForceId => IsStrategy ? session.View.PlayerForceId : null;
    public bool UsesExecutionMusic => _executionStarted && Screen is not (TurnScreen.Initializing or TurnScreen.Strategy or TurnScreen.Confirmation or TurnScreen.Returning or TurnScreen.Terminal);
    public bool IsExecutionPresentation => _executionStarted && Phase == ResolutionPhase.Daily && Screen is (TurnScreen.Playing or TurnScreen.Presenting);
    public bool CanAdvance => Screen == TurnScreen.Strategy && session.Snapshot.Simulation.Boundary == SimulationBoundary.Stable;
    public bool CanBrowseMap => Screen is TurnScreen.Strategy or TurnScreen.Playing;
    public bool CanCancelFailure => !_presentationFailed && session.Snapshot.Simulation.CanPersist && session.Snapshot.Clock.DayNumber == _startedDay;
    private GameSession.PendingSessionOperation? _pending;
    private SessionRequest? _request;
    private TurnScreen _retryScreen;
    private double _remaining;
    private long _startedDay;
    private bool _advancing;
    private bool _executionStarted;
    private bool _presentationFailed;
    private bool _stopAtBoundary;
    public bool StopAtBoundaryRequested => _stopAtBoundary;
    public bool CanStopAtStrategyBoundary => _advancing &&
        Screen is not (TurnScreen.Strategy or TurnScreen.Returning or TurnScreen.Terminal);
    private sealed record FeedbackFrame(ResolutionPhase Phase, StrategySnapshot Before, StrategySnapshot After, int Start, int End);
    private readonly Queue<FeedbackFrame> _frames = new();
    private StrategySnapshot _operationBefore = session.View;
    private IReadOnlyList<DomainEvent> _operationEvents = [];
    private bool _frameEmitted;
    public void StopAtStrategyBoundary()
    {
        if (CanStopAtStrategyBoundary)
        {
            _stopAtBoundary = true;
            // 玩家在全托管时按过「静止」也会在这里恢复推进，先走完本旬到稳定边界再停。
            Paused = false;
        }
    }

    public bool Request(bool requireConfirmation = true)
    {
        if (!CanAdvance) return false;
        Error = null;
        if (requireConfirmation) Screen = TurnScreen.Confirmation;
        else BeginAdvance();
        return true;
    }

    public void Cancel()
    {
        if (Screen == TurnScreen.Confirmation || Screen == TurnScreen.Failed && CanCancelFailure)
        { Screen = TurnScreen.Strategy; Display = null; }
    }

    public void Confirm()
    {
        if (Screen == TurnScreen.Failed && _presentationFailed)
        {
            RetryPresentation?.Invoke();
            Error = null; _presentationFailed = false; Screen = TurnScreen.Playing;
            return;
        }
        if (Screen == TurnScreen.Failed && _request is not null)
        {
            Error = null;
            Screen = _retryScreen;
            _pending = session.StartOperation(_request);
            return;
        }
        if (Screen != TurnScreen.Confirmation) return;
        BeginAdvance();
    }

    public bool ContinueAutomaticControls()
    {
        if (!CanAdvance || session.View.PlayerForceId is not null) return false;
        Error = null;
        BeginAdvance();
        return true;
    }

    private void BeginAdvance()
    {
        Screen = TurnScreen.Preparing;
        _advancing = true;
        _executionStarted = false;
        Display = session.View;
        _startedDay = session.Snapshot.Clock.DayNumber;
        Progress = 0;
        Phase = ResolutionPhase.Daily;
        Paused = false;
        var state = session.Snapshot.Simulation;
        if (!state.Controls.Skip(state.ActiveControl + 1).Any(c => c.Kind == ControllerKind.Player))
            EnterExecution();
        Start(new PrepareAdvanceOperation());
    }

    private void EnterExecution()
    {
        _executionStarted = true;
        Screen = TurnScreen.Entering;
        _remaining = TransitionDuration;
        ExecutionTitleStarted?.Invoke();
    }

    public void TogglePause()
    {
        if (Screen != TurnScreen.Playing) return;
        Day?.EndSceneFastForward();
        Paused = !Paused;
    }

    /// <summary>Decision UI submits on the same background path; repeated clicks cannot enqueue another answer.</summary>
    public bool Respond(GameCommand command, string controllerId = "player")
    {
        if (Screen != TurnScreen.AwaitingDecision || _pending is not null) return false;
        _request = session.Request(new CommandOperation(command), controllerId, command.CommandId);
        _operationBefore = session.View;
        _pending = session.StartOperation(_request);
        return true;
    }

    public bool SelectEnding(EndingOperation operation)
    {
        if (Screen!=TurnScreen.Terminal || _pending is not null || session.Ending is not null) return false;
        Start(operation); return true;
    }

    public void Update(double seconds)
    {
        _frameEmitted = false;
        if (Screen == TurnScreen.Initializing) { ReturnToStrategy(); return; }
        // Scale presentation only. Background operations and reading timers use their own clocks.
        double readingSeconds = seconds;
        seconds *= (int)PlaybackSpeed;
        if (Screen==TurnScreen.Terminal && _pending is not null) { Publish(); return; }
        if (Screen == TurnScreen.Presenting)
        {
            Continue();
            return;
        }
        if (Screen == TurnScreen.Strategy)
        {
            if (session.Snapshot.Simulation.Boundary == SimulationBoundary.Terminal) Screen = TurnScreen.Terminal;
            else if (session.Snapshot.Simulation.Boundary == SimulationBoundary.AwaitingDecision)
            { _advancing = false; _startedDay = session.Snapshot.Clock.DayNumber; Screen = TurnScreen.AwaitingDecision; }
            return;
        }
        if (Screen == TurnScreen.Returning)
        {
            _remaining -= seconds;
            if (_remaining <= 0)
            {
                CompleteStrategyEntrance();
            }
            return;
        }
        if (Screen == TurnScreen.Entering)
        {
            _remaining -= seconds;
            if (_remaining > 0) return;
            Screen = TurnScreen.Preparing;
        }
        if (Screen == TurnScreen.Preparing)
        {
            if (_pending is null || Publish()) Continue();
            return;
        }
        if (Screen == TurnScreen.AwaitingDecision)
        {
            if (_pending is not null)
            {
                if (Publish()) Continue();
            }
            else if (session.Snapshot.Simulation.Boundary != SimulationBoundary.AwaitingDecision)
            {
                Display = session.View;
                Continue();
            }
            return;
        }
        if (Screen != TurnScreen.Playing) return;
        if (Paused)
        {
            try
            {
                if (Day is not null)
                {
                    PrepareDay?.Invoke(Day);
                    if (CanPlayDay?.Invoke() != false) Day.Advance(seconds, paused: true);
                }
            }
            catch (Exception error) { FailPresentation(error); }
            return;
        }
        if (_pending is not { IsCompleted: true }) return;
        // The visual day progresses independently of date advancement and event responses.
        // Publication is delayed until its presentation time; pause never launches another day.
        StrategySnapshot prepared;
        IReadOnlyList<DomainEvent> events;
        try { prepared = _pending.PreparedView; events = _pending.PreparedEvents; }
        catch { Publish(); return; }
        try
        {
            // The map day ends before xun closing; later phases have their own snapshots and feedback.
            var closing = _pending.PreparedTransitions.FirstOrDefault(t => t.Phase == ResolutionPhase.XunClosing);
            Day ??= CreateDay(Display!, closing?.View ?? prepared,
                closing is null ? events : events.Take(closing.EventIndex).ToArray());
            PrepareDay?.Invoke(Day);
            if (CanPlayDay?.Invoke() == false) { Day.EndSceneFastForward(); return; }
            Day.Advance(seconds, readingSeconds: readingSeconds);
            PresentDay?.Invoke(Day);
            double completed = Day.Before.World.Clock.DayNumber - _startedDay;
            int step = Math.Clamp((int)Math.Floor(Day.Progress * 10), 0, 10);
            Progress = Math.Clamp((completed + step / 10.0) / 10, 0, 1);
        }
        catch (Exception error)
        {
            // Retain the prepared operation: a presentation error cannot publish an unseen day.
            FailPresentation(error);
            return;
        }
        if (Day?.IsComplete == true && Publish()) Continue();
    }

    private void Start(SessionOperation operation)
    {
        _operationBefore = session.View;
        _request = session.Request(operation);
        _pending = session.StartOperation(_request);
    }

    private void FailPresentation(Exception error)
    {
        Day?.EndSceneFastForward();
        SessionLog.Current?.Write($"presentation failed screen={Screen} {error}");
        Error = error.Message; _presentationFailed = true; Screen = TurnScreen.Failed;
    }

    private bool Publish()
    {
        if (_pending is not { IsCompleted: true }) return false;
        try
        {
            // Complete releases the session even when the worker faulted. Reading PreparedTransitions first can throw before that cleanup.
            var result = _pending.Complete();
            var transitions = _pending.PreparedTransitions;
            if (result.Disposition == SessionDisposition.AlreadyProcessed)
            {
                // G13：序号落后说明上一轮其实已经提交成功，只是提交后步骤出错才进了 Failed。状态已经推进，
                // 再报「推进失败：None」只会让玩家永远卡在这一步。当成幂等重放，用当前视图继续。
                LastResult = result;
                CommittedPublication++;
                _operationEvents = [];
                _frames.Enqueue(new(Phase, _operationBefore, session.View, 0, 0));
                EmitFrame(_frames.Dequeue());
                return true;
            }
            if (result.Disposition != SessionDisposition.Accepted)
                throw new InvalidOperationException(result.Rejection.ToString());
            LastPresentedFeedback = Day?.Battle?.PresentedFeedback ?? new HashSet<string>();
            LastResult = result;
            CommittedPublication++;
            _operationEvents = result.Events;
            var before = _operationBefore;
            var phase = Phase;
            int start = 0;
            foreach (var transition in transitions)
            {
                _frames.Enqueue(new(phase, before, transition.View, start, transition.EventIndex));
                phase = transition.Phase; before = transition.View; start = transition.EventIndex;
            }
            _frames.Enqueue(new(phase, before, session.View, start, result.Events.Count));
            EmitFrame(_frames.Dequeue());
            return true;
        }
        catch (Exception error)
        {
            // G13：首次异常必须留下完整堆栈，否则玩家只能反馈「推进失败：None」这种无法定位的信息。
            SessionLog.Current?.Write($"publish failed screen={Screen} {SessionLog.Describe(session.Snapshot.Simulation)} {error}");
            global::Godot.GD.PrintErr($"[San9] TurnPresentation.Publish failed: {error}");
            Error = error.Message;
            _retryScreen = Screen;
            Screen = TurnScreen.Failed;
            return false;
        }
        finally { _pending = null; Day = null; }
    }

    private void Continue()
    {
        if (CanContinue?.Invoke(Publication) == false) { Screen = TurnScreen.Presenting; return; }
        if (_frames.TryPeek(out var frame))
        {
            Screen = TurnScreen.Presenting;
            if (_frameEmitted) return;
            if (frame.Phase == ResolutionPhase.XunClosing)
            {
                Phase = frame.Phase; Progress = 0; Display = frame.Before;
                if (CanPresentClosing?.Invoke() == false) return;
            }
            if (frame.Phase == ResolutionPhase.XunOpening && CalendarDate != frame.Before.World.Clock)
            {
                Phase = frame.Phase; Progress = 0; Display = frame.Before;
                var clock = frame.Before.World.Clock;
                if (clock.Boundary.Quarter && clock.DayNumber - frame.Before.World.Simulation.Started.DayNumber >= 10)
                {
                    SeasonChangeOrigin ??= CalendarDate;
                    if (PresentSeasonChange?.Invoke(clock.Month) == false) return;
                    SeasonChangeOrigin = null;
                }
                CalendarDate = clock;
            }
            LastPresentedFeedback = new HashSet<string>();
            EmitFrame(_frames.Dequeue());
            return;
        }
        var state = session.Snapshot.Simulation;
        if (state.Boundary == SimulationBoundary.Terminal) { Screen = TurnScreen.Terminal; return; }
        if (state.Boundary == SimulationBoundary.AwaitingDecision) { Screen = TurnScreen.AwaitingDecision; return; }
        if (!_advancing)
        {
            Screen = TurnScreen.Strategy; Display = null;
            StrategyReady?.Invoke();
            return;
        }
        bool playerTurn = state.ActiveControl < state.Controls.Length && state.Controls[state.ActiveControl].Kind == ControllerKind.Player;
        if (session.Snapshot.Clock.DayNumber == _startedDay && playerTurn)
        {
            _advancing = false;
            _stopAtBoundary = false;
            CompleteStrategyEntrance();
            return;
        }
        if (session.Snapshot.Clock.DayNumber >= _startedDay + 10)
        {
            if (!state.Controls.Any(c => c.Kind == ControllerKind.Player) && !_stopAtBoundary)
            { _startedDay = session.Snapshot.Clock.DayNumber; Progress = 0; Phase = ResolutionPhase.Daily; Screen = TurnScreen.Preparing; Start(new PrepareAdvanceOperation()); return; }
            ReturnToStrategy(); return;
        }
        if (state.ActiveControl < state.Controls.Length)
        {
            Screen = TurnScreen.Preparing;
            Start(new PrepareAdvanceOperation());
            return;
        }
        if (!_executionStarted) { EnterExecution(); return; }
        Screen = TurnScreen.Playing;
        Start(new AdvanceDayOperation());
    }

    private void EmitFrame(FeedbackFrame frame)
    {
        Phase = frame.Phase;
        Display = frame.After;
        Feedback = new(_operationBefore, frame.After, _operationEvents, frame.Start, frame.End);
        Publication++; _frameEmitted = true;
        if (Phase == ResolutionPhase.Daily)
        {
            // Publishing results or answering another event does not replay the visual day.
            if (!frame.After.World.Clock.IsXunBoundary || frame.After.World.Clock == CalendarDate)
                CalendarDate = frame.After.World.Clock;
        }
        else Progress = 0;
    }

    private void CompleteStrategyEntrance()
    {
        Screen = TurnScreen.Strategy;
        Display = null;
        StrategyEntrance++;
        StrategyReady?.Invoke();
    }

    private void ReturnToStrategy()
    {
        _advancing = false;
        _stopAtBoundary = false;
        Screen = TurnScreen.Returning;
        _remaining = TransitionDuration;
        StrategyTitleStarted?.Invoke();
    }
}
