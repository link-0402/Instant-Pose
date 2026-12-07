using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

namespace InstantPose.Resize;

internal unsafe sealed class ImGuiWindowConstraintCoordinator : IUiPreservationParticipant, IDisposable
{
    private readonly object _gate;
    private readonly Action<string> _reportError;
    private readonly ImGuiContextHookCallback _newFrameCallback;
    private readonly ImGuiContextHookCallback _endFrameCallback;
    private readonly ImGuiContextHookCallback _shutdownCallback;
    private readonly Dictionary<uint, ImGuiPlacementPolicy> _windows = new();
    private ImGuiContextPtr _context;
    private uint _newFrameHook;
    private uint _endFrameHook;
    private uint _shutdownHook;
    private GCHandle _selfRoot;
    private ScreenGeometry? _capture;
    private ScreenGeometry? _geometry;
    private ScreenGeometry? _restore;
    private ScreenGeometry? _lastAppliedGeometry;
    private Vector2 _lastViewportOrigin;
    private int _restoreFrames;
    private bool _disposed;
    private bool _disposeRequested;
    private readonly TaskCompletionSource _disposal = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ImGuiWindowConstraintCoordinator(object gate, Action<string> reportError)
    {
        _gate = gate;
        _reportError = reportError;
        _newFrameCallback = OnNewFrame;
        _endFrameCallback = OnEndFrame;
        _shutdownCallback = OnShutdown;
    }

    public bool CaptureComplete { get; private set; }
    public bool RestoreComplete { get; private set; }
    public bool OwnsPlacement => CaptureComplete || _capture.HasValue;
    public Task Disposal => _disposal.Task;

    // Draw only installs callbacks. Other plugins' windows are handled at frame
    // boundaries, independent of their registration order in UiBuilder.Draw.
    public void Draw()
    {
        lock (_gate)
        {
            if (_disposed || !_context.IsNull) return;
            try
            {
                _context = ImGui.GetCurrentContext();
                if (_context.IsNull) return;
                _selfRoot = GCHandle.Alloc(this);
                var start = new ImGuiContextHook
                {
                    Type = ImGuiContextHookType.NewFramePost,
                    Callback = (void*)Marshal.GetFunctionPointerForDelegate(_newFrameCallback),
                };
                _newFrameHook = ImGuiP.AddContextHook(_context, ref start);
                var end = new ImGuiContextHook
                {
                    Type = ImGuiContextHookType.EndFramePost,
                    Callback = (void*)Marshal.GetFunctionPointerForDelegate(_endFrameCallback),
                };
                _endFrameHook = ImGuiP.AddContextHook(_context, ref end);
                var shutdown = new ImGuiContextHook
                {
                    Type = ImGuiContextHookType.Shutdown,
                    Callback = (void*)Marshal.GetFunctionPointerForDelegate(_shutdownCallback),
                };
                _shutdownHook = ImGuiP.AddContextHook(_context, ref shutdown);
            }
            catch (Exception ex)
            {
                RemoveHooks();
                _reportError($"Unable to install ImGui frame callbacks: {ex.Message}");
            }
        }
    }

    public void BeginCapture(ScreenGeometry geometry)
    {
        _windows.Clear();
        _capture = geometry;
        _geometry = _restore = _lastAppliedGeometry = null;
        CaptureComplete = RestoreComplete = false;
    }

    public void SetGeometry(ScreenGeometry geometry) => _geometry = geometry;
    public void Suspend() => _geometry = null;
    public void BeginRestore(ScreenGeometry geometry)
    {
        _geometry = null;
        _capture = null;
        _restore = geometry;
        _restoreFrames = 0;
        RestoreComplete = false;
    }

    public void FinishSession()
    {
        _capture = _geometry = _restore = _lastAppliedGeometry = null;
        _windows.Clear();
        CaptureComplete = false;
    }

    private void OnNewFrame(ImGuiContext* context, ImGuiContextHook* hook)
    {
        lock (_gate)
        {
            if (_disposed) return;
            if (_disposeRequested)
            {
                RemoveHooks();
                return;
            }
            try
            {
                var viewport = ImGui.GetMainViewport();
                if (viewport.Size.X <= 0 || viewport.Size.Y <= 0) return;
                if (_capture is { } capture)
                {
                    VisitWindows(window => Track(window, capture, viewport, true));
                    _capture = null;
                    CaptureComplete = true;
                }

                if (_restore is { } restore)
                {
                    RestoreWindows(restore, viewport);
                    return;
                }
                if (_geometry is not { } geometry) return;
                bool sameCoordinates = _lastAppliedGeometry == geometry && _lastViewportOrigin == viewport.Pos;
                VisitWindows(window =>
                {
                    var state = Track(window, geometry, viewport, false);
                    if (state.OwnerForcesPosition) return;
                    var placement = state.Placement;
                    if (!sameCoordinates && (window.Flags & ImGuiWindowFlags.AlwaysAutoResize) == 0)
                        ImGuiP.SetWindowSize(window, placement.Size / PixelsPerImGui(geometry, viewport), ImGuiCond.Always);
                    var desktopPosition = state.BeforeDraw(geometry,
                        geometry.ImGuiToDesktop(window.Pos, viewport.Pos, viewport.Size),
                        window.SizeFull * PixelsPerImGui(geometry, viewport), sameCoordinates,
                        _context.MovingWindow.Handle == window.Handle, (window.Flags & ImGuiWindowFlags.NoMove) != 0,
                        ImGuiHelpers.GlobalScale);
                    var position = geometry.DesktopToImGui(desktopPosition, viewport.Pos, viewport.Size);
                    ImGuiP.SetWindowPos(window, position, ImGuiCond.Always);
                });
                _lastAppliedGeometry = geometry;
                _lastViewportOrigin = viewport.Pos;
            }
            catch (Exception ex) { _reportError($"ImGui window preservation failed: {ex.Message}"); }
        }
    }

    private void OnEndFrame(ImGuiContext* context, ImGuiContextHook* hook)
    {
        lock (_gate)
        {
            if (_disposed) return;
            try
            {
                if (_restore.HasValue)
                {
                    // Owners have drawn on the restored canvas before acknowledgment.
                    RestoreComplete = ++_restoreFrames >= 2;
                    return;
                }
                if (_geometry is not { } geometry) return;
                var viewport = ImGui.GetMainViewport();
                VisitWindows(window =>
                {
                    // Include windows first created by any plugin during this Draw,
                    // even if Restore was requested later in the very same frame.
                    var state = Track(window, geometry, viewport, false);
                    state.Placement.Size = window.SizeFull * PixelsPerImGui(geometry, viewport);
                    state.AfterDraw(geometry.ImGuiToDesktop(window.Pos, viewport.Pos, viewport.Size),
                        _context.MovingWindow.Handle == window.Handle);
                });
            }
            catch (Exception ex) { _reportError($"ImGui window tracking failed: {ex.Message}"); }
        }
    }

    private ImGuiPlacementPolicy Track(ImGuiWindowPtr window, ScreenGeometry geometry, ImGuiViewportPtr viewport, bool original)
    {
        if (_windows.TryGetValue(window.ID, out var state)) return state;
        var position = geometry.ImGuiToDesktop(window.Pos, viewport.Pos, viewport.Size);
        var size = window.SizeFull * PixelsPerImGui(geometry, viewport);
        state = new ImGuiPlacementPolicy(new TemporaryWindowPlacement(position, size, original));
        _windows.Add(window.ID, state);
        return state;
    }

    private void RestoreWindows(ScreenGeometry geometry, ImGuiViewportPtr viewport)
    {
        // Windows first created during the asynchronous resize have no baseline.
        // Register them now so that even an immediate target->original toggle
        // leaves their current position within reach on the restored canvas.
        VisitWindows(window => Track(window, geometry, viewport, false));
        foreach (var (id, state) in _windows)
        {
            if (state.OwnerForcesPosition) continue;
            var window = ImGuiP.FindWindowByID(id);
            // Include inactive windows, but never pull in a secondary viewport.
            if (!window.IsNull && !IsCandidate(window)) continue;
            var position = geometry.DesktopToImGui(state.Placement.RestorePosition(geometry, ImGuiHelpers.GlobalScale), viewport.Pos, viewport.Size);
            var size = state.Placement.RestoreSize / PixelsPerImGui(geometry, viewport);
            if (!window.IsNull)
            {
                ImGuiP.SetWindowPos(window, position, ImGuiCond.Always);
                if ((window.Flags & ImGuiWindowFlags.AlwaysAutoResize) == 0)
                    ImGuiP.SetWindowSize(window, size, ImGuiCond.Always);
            }
            // Restore only this window's saved geometry, never the shared ini.
            var settings = ImGuiP.FindWindowSettings(id);
            if (!settings.IsNull)
            {
                settings.Pos = ToShort(position - viewport.Pos);
                settings.Size = ToShort(size);
                settings.ViewportPos = ToShort(viewport.Pos);
                settings.ViewportId = viewport.ID;
            }
        }
        ImGuiP.MarkIniSettingsDirty();
    }

    private static ImVec2Ih ToShort(Vector2 value) => new()
    {
        X = (short)Math.Clamp(MathF.Round(value.X), short.MinValue, short.MaxValue),
        Y = (short)Math.Clamp(MathF.Round(value.Y), short.MinValue, short.MaxValue),
    };

    private static Vector2 PixelsPerImGui(ScreenGeometry geometry, ImGuiViewportPtr viewport)
        => new Vector2(geometry.ClientSize.Width, geometry.ClientSize.Height) / viewport.Size;

    private void VisitWindows(Action<ImGuiWindowPtr> visitor)
    {
        var windows = _context.Windows;
        for (int i = 0; i < windows.Size; i++)
            if (IsCandidate(windows[i])) visitor(windows[i]);
    }

    private static bool IsCandidate(ImGuiWindowPtr window)
    {
        if (window.IsNull || window.IsFallbackWindow || !window.ParentWindow.IsNull ||
            window.DockIsActive || window.ViewportOwned || window.ViewportId != ImGui.GetMainViewport().ID)
            return false;
        const ImGuiWindowFlags excluded = ImGuiWindowFlags.ChildWindow | ImGuiWindowFlags.Tooltip |
            ImGuiWindowFlags.Popup | ImGuiWindowFlags.Modal | ImGuiWindowFlags.ChildMenu;
        if ((window.Flags & excluded) != 0) return false;
        if ((window.Flags & ImGuiWindowFlags.NoInputs) == ImGuiWindowFlags.NoInputs &&
            (window.Flags & ImGuiWindowFlags.NoDecoration) == ImGuiWindowFlags.NoDecoration) return false;
        var viewport = ImGui.GetMainViewport();
        if ((window.Flags & ImGuiWindowFlags.NoDecoration) == ImGuiWindowFlags.NoDecoration &&
            window.Size.X >= viewport.Size.X && window.Size.Y >= viewport.Size.Y) return false;
        return window.Size.X > 0 && window.Size.Y > 0;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            // Removal must also happen on the ImGui thread. The GC handle roots
            // delegates until that frame (or context shutdown), even on unload.
            _disposeRequested = true;
            if (_context.IsNull) RemoveHooks();
        }
    }

    private void OnShutdown(ImGuiContext* context, ImGuiContextHook* hook)
    {
        lock (_gate)
        {
            // The context owns the hook list and is about to free it.
            _context = default;
            RemoveHooks();
        }
    }

    private void RemoveHooks()
    {
        _disposed = true;
        if (!_context.IsNull)
        {
            if (_newFrameHook != 0) ImGuiP.RemoveContextHook(_context, _newFrameHook);
            if (_endFrameHook != 0) ImGuiP.RemoveContextHook(_context, _endFrameHook);
            if (_shutdownHook != 0) ImGuiP.RemoveContextHook(_context, _shutdownHook);
        }
        _context = default;
        FinishSession();
        if (_selfRoot.IsAllocated) _selfRoot.Free();
        _disposal.TrySetResult();
    }

}
