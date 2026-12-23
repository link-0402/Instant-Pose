using System;
using System.Drawing;

namespace InstantPose.Resize;

internal interface IResizeSurface
{
    bool TryGetGeometry(out ScreenGeometry geometry);
    bool IsResizePending { get; }
    void SetWindowSize(int width, int height);
}

internal interface IUiPreservationParticipant
{
    bool CaptureComplete { get; }
    bool RestoreComplete { get; }
    void BeginCapture(ScreenGeometry geometry);
    void SetGeometry(ScreenGeometry geometry);
    void Suspend();
    void BeginRestore(ScreenGeometry geometry);
    void FinishSession();
}

internal enum ResizeSessionState { Idle, Capturing, ResizePending, Active, RestorePending, Failed }

// Requests originate in both Draw and Framework.Update. The plugin serializes
// these operations with its shared gate; participants use that same gate.
internal sealed class ResizeSessionCoordinator
{
    private readonly IResizeSurface _surface;
    private readonly IUiPreservationParticipant[] _participants;
    private readonly Action<string> _report;
    private readonly Func<long> _clock;
    private Size _desired;
    // The size last set on the window; the original while it has none of ours.
    private Size _requested;
    private bool _preserve;
    private bool _captured;
    private ScreenGeometry? _lastGeometry;
    private int _stableFrames;
    private long _started;
    private bool _reported;
    private bool _hasRequest;
    private bool _unloading;

    public ResizeSessionCoordinator(IResizeSurface surface, Size original, Action<string> report,
        params IUiPreservationParticipant[] participants)
        : this(surface, original, report, () => Environment.TickCount64, participants) { }

    internal ResizeSessionCoordinator(IResizeSurface surface, Size original, Action<string> report,
        Func<long> clock, params IUiPreservationParticipant[] participants)
    {
        _surface = surface;
        OriginalSize = _desired = _requested = original;
        _participants = participants;
        _report = report;
        _clock = clock;
    }

    public Size OriginalSize { get; private set; }
    public ResizeSessionState State { get; private set; }
    public bool HasBaseline => _captured;
    public bool IsBusy => State is not ResizeSessionState.Idle and not ResizeSessionState.Active and not ResizeSessionState.Failed;
    public Size DesiredSize => _desired;
    public bool HasPendingRequest => _hasRequest;
    // Nothing of ours is on the window, nor asked for.
    public bool AtOriginal => !_captured && !_hasRequest && !IsBusy && _desired == OriginalSize;

    // The size to go back to, read again while nothing of ours is on the window: the user
    // may have resized the game since. Update never follows an outside change by itself.
    public void TakeOriginal()
    {
        if (AtOriginal && !_surface.IsResizePending && _surface.TryGetGeometry(out var geometry) && geometry.Matches(geometry.RenderSize))
            OriginalSize = _desired = _requested = geometry.RenderSize;
    }

    public void Request(Size target, bool preserve)
    {
        if (target.Width <= 0 || target.Height <= 0)
            throw new ArgumentOutOfRangeException(nameof(target));
        _desired = target;
        _preserve = preserve;
        _hasRequest = true;
        if (State == ResizeSessionState.Failed)
        {
            // Retry with the retained baseline; never recapture damaged placement.
            State = _captured ? ResizeSessionState.Active : ResizeSessionState.Idle;
            _reported = false;
        }
    }

    public void Restore() => Request(OriginalSize, false);

    // For unloading: a window nothing of ours is on stays as the user has it.
    public void RestoreOurs()
    {
        _unloading = true;
        if (!AtOriginal) Restore();
    }

    public void Update()
    {
        if (State == ResizeSessionState.Failed)
            return;
        try
        {
            if (IsBusy && _clock() - _started > 10000)
                throw new TimeoutException("The size change didn't finish. Press the size button in the Window size window, and again if the game ends up larger, to go back to the original size.");
            if (!_surface.TryGetGeometry(out var geometry))
            {
                if (_unloading) RestoreUnseen();
                return;
            }

            if (State == ResizeSessionState.Capturing)
            {
                if (!All(p => p.CaptureComplete)) return;
                if (_desired == OriginalSize)
                    StartRestore(geometry);
                else
                    StartResize(_desired);
                return;
            }

            if (State == ResizeSessionState.ResizePending)
            {
                if (_surface.IsResizePending || !geometry.Matches(_requested))
                {
                    _stableFrames = 0;
                    _lastGeometry = null;
                    return;
                }
                _stableFrames = _lastGeometry == geometry ? _stableFrames + 1 : 1;
                _lastGeometry = geometry;
                if (_stableFrames < 2) return;

                if (_captured && _requested == OriginalSize)
                    StartRestore(geometry);
                else
                {
                    State = _captured ? ResizeSessionState.Active : ResizeSessionState.Idle;
                    if (_captured)
                        foreach (var participant in _participants) participant.SetGeometry(geometry);
                }
                return;
            }

            if (State == ResizeSessionState.RestorePending)
            {
                if (!All(p => p.RestoreComplete)) return;
                foreach (var participant in _participants) participant.FinishSession();
                _captured = false;
                State = ResizeSessionState.Idle;
                return;
            }

            if (_hasRequest && (_surface.IsResizePending || _desired != geometry.RenderSize || (_preserve && !_captured && _desired != OriginalSize)))
            {
                if (_preserve && !_captured && _desired != OriginalSize)
                {
                    // Enabling at an already enlarged resolution must first return
                    // to the baseline canvas; there is no honest original snapshot yet.
                    if (geometry.RenderSize != OriginalSize || _surface.IsResizePending)
                        StartResize(OriginalSize);
                    else
                    {
                        _captured = true;
                        State = ResizeSessionState.Capturing;
                        _started = _clock();
                        foreach (var participant in _participants) participant.BeginCapture(geometry);
                    }
                }
                else StartResize(_desired);
                return;
            }

            if (_hasRequest && _captured && _desired == OriginalSize)
            {
                StartRestore(geometry);
                return;
            }
            if (_captured)
                foreach (var participant in _participants) participant.SetGeometry(geometry);
            _hasRequest = false;
        }
        catch (Exception ex) { Fail(ex.Message); }
    }

    // Unloading with the window minimised, so without a geometry to settle by: the original size
    // is set all the same, and the game taking it is enough. A captured UI can only go back with
    // the window shown again, which the timeout waits for.
    private void RestoreUnseen()
    {
        if (State is ResizeSessionState.Capturing or ResizeSessionState.RestorePending)
            return;
        if (_requested != OriginalSize)
        {
            StartResize(OriginalSize);
            return;
        }
        if (_captured || (State == ResizeSessionState.ResizePending && _surface.IsResizePending))
            return;
        State = ResizeSessionState.Idle;
        _hasRequest = false;
    }

    public void Fail(string message)
    {
        State = ResizeSessionState.Failed;
        foreach (var participant in _participants) participant.Suspend();
        if (_reported) return;
        _reported = true;
        _report($"Screen-area preservation: {message}");
    }

    private void StartResize(Size target)
    {
        foreach (var participant in _participants) participant.Suspend();
        _requested = target;
        _stableFrames = 0;
        _lastGeometry = null;
        _started = _clock();
        State = ResizeSessionState.ResizePending;
        _surface.SetWindowSize(target.Width, target.Height);
    }

    private void StartRestore(ScreenGeometry geometry)
    {
        State = ResizeSessionState.RestorePending;
        _started = _clock();
        foreach (var participant in _participants) participant.BeginRestore(geometry);
    }

    private bool All(Func<IUiPreservationParticipant, bool> predicate)
    {
        foreach (var participant in _participants) if (!predicate(participant)) return false;
        return true;
    }
}
