using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.System.Input;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace InstantPose.Resize;

internal unsafe sealed class HudPreservationCoordinator : IUiPreservationParticipant, IDisposable
{
    private readonly object _gate;
    private readonly IAddonLifecycle _lifecycle;
    private readonly IGameInteropProvider _interop;
    private readonly Action<string> _reportError;
    private readonly Action<string> _warn;
    private readonly Action _requestRestore;
    private readonly Dictionary<ushort, AddonState> _instances = new();
    private readonly Dictionary<ushort, int> _generations = new();
    private readonly Dictionary<string, List<Baseline>> _baselines = new(StringComparer.Ordinal);
    // Elements whose computed scale was unsafe this session (reported once each).
    private readonly HashSet<string> _scaleReported = new(StringComparer.Ordinal);
    // Last PreDraw seen per addon id, for the debug dump only.
    private readonly Dictionary<ushort, long> _preDrawSeen = new();
    private Hook<MoveDeltaDelegate>? _moveHook;
    private Hook<ShowHudLayoutDelegate>? _showHook;
    private ScreenGeometry _baselineGeometry;
    // The window geometry from the session, and, while the companion preview shows, the
    // fitted preview's geometry. Elements are placed through the preview but newly seen ones
    // are measured through the window, so their physical size is the usual one.
    private ScreenGeometry? _geometry;
    private ScreenGeometry? _preview;
    private ScreenGeometry? _restore;
    private int _restoreFrames;
    private bool _session;
    private bool _reopenHudEditor;
    private bool _disposed;

    private delegate byte MoveDeltaDelegate(AtkUnitBase* addon, short* dx, short* dy);
    private delegate void ShowHudLayoutDelegate(AgentHUDLayout* agent);

    public HudPreservationCoordinator(object gate, IAddonLifecycle lifecycle, IGameInteropProvider interop,
        Action requestRestore, Action<string> reportError, Action<string> warn)
    {
        _gate = gate;
        _lifecycle = lifecycle;
        _interop = interop;
        _requestRestore = requestRestore;
        _reportError = reportError;
        _warn = warn;
        _lifecycle.RegisterListener(AddonEvent.PreDraw, OnAddonEvent);
        _lifecycle.RegisterListener(AddonEvent.PostSetup, OnAddonEvent);
        _lifecycle.RegisterListener(AddonEvent.PreFinalize, OnAddonEvent);
    }

    public bool CaptureComplete { get; private set; }
    public bool RestoreComplete { get; private set; }
    public bool HudLayoutRequested => _reopenHudEditor;
    public bool IsEditingHudLayout => RaptureAtkUnitManager.Instance() != null &&
        RaptureAtkUnitManager.Instance()->IsEditingHudLayout;

    public void BeginCapture(ScreenGeometry geometry)
    {
        FinishSession();
        _baselineGeometry = geometry;
        EnsureHooks();
        _session = true;
        VisitAddons(addon =>
        {
            var state = Track(addon, geometry, true);
            if (!_baselines.TryGetValue(state.Identity.Name, out var list))
                _baselines[state.Identity.Name] = list = new List<Baseline>();
            list.Add(new Baseline(state.Placement.OriginalPosition, state.ScaleInDesktopPixels, state.OriginalRawScale,
                state.MeasuredClientPerRender));
        });
        CaptureComplete = true;
        RestoreComplete = false;
    }

    private void EnsureHooks()
    {
        _moveHook ??= _interop.HookFromAddress<MoveDeltaDelegate>(AtkUnitBase.Addresses.MoveDelta.Value, OnMoveDelta);
        var agent = AgentHUDLayout.Instance();
        if (agent == null) throw new InvalidOperationException("HUD Layout agent is unavailable");
        _showHook ??= _interop.HookFromAddress<ShowHudLayoutDelegate>((nint)agent->VirtualTable->Show, OnShowHudLayout);
        _moveHook.Enable();
        _showHook.Enable();
    }

    public void SetGeometry(ScreenGeometry geometry) => _geometry = geometry;
    // Null returns to the window geometry. Only used while the session supplies a window geometry.
    public void SetPreviewGeometry(ScreenGeometry? preview) => _preview = preview;
    public void Suspend()
    {
        _geometry = _preview = null;
        // A drag observed before a resize must not adopt the game's automatic
        // placement after the new render geometry becomes active.
        foreach (var state in _instances.Values) state.DragPending = false;
    }
    public void BeginRestore(ScreenGeometry geometry)
    {
        _geometry = _preview = null;
        _restore = geometry;
        _restoreFrames = 0;
        RestoreComplete = false;
    }

    // Called on the framework thread only for restoration, not per-frame locking.
    public void Update()
    {
        lock (_gate)
        {
            if (_restore is not { } geometry) return;
            try
            {
                VisitAddons(addon =>
                {
                    var state = Track(addon, geometry, false);
                    RestoreAddon(addon, state, geometry);
                });
                RestoreComplete = ++_restoreFrames >= 2;
            }
            catch (Exception ex) { _reportError($"Native UI restoration failed: {ex.Message}"); }
        }
    }

    private void OnAddonEvent(AddonEvent type, AddonArgs args)
    {
        lock (_gate)
        {
            if (_disposed || !_session) return;
            try
            {
                var addon = (AtkUnitBase*)args.Addon.Address;
                if (addon == null) return;
                if (type == AddonEvent.PreFinalize)
                {
                    if (_instances.TryGetValue(addon->Id, out var state) && Matches(state, addon))
                    {
                        // Restore (scale included) before the object can save config or be recycled.
                        RestoreAddon(addon, state, _baselineGeometry);
                        addon->DisableAddonConfig = state.DisableAddonConfig;
                        _instances.Remove(addon->Id);
                    }
                    _generations[addon->Id] = _generations.GetValueOrDefault(addon->Id) + 1;
                    return;
                }
                if (type == AddonEvent.PostSetup)
                {
                    if (_instances.TryGetValue(addon->Id, out var previous) && Matches(previous, addon))
                    {
                        // Set up again without finalizing: hand the new lifetime the original scale,
                        // so it is never measured from (and compounded on) a scale this session wrote.
                        RestoreScale(addon, previous);
                        addon->DisableAddonConfig = previous.DisableAddonConfig;
                    }
                    _instances.Remove(addon->Id);
                    _generations[addon->Id] = _generations.GetValueOrDefault(addon->Id) + 1;
                    return;
                }
                _preDrawSeen[addon->Id] = Environment.TickCount64;
                if (!IsCandidate(addon)) return;
                if (_restore is { } restore)
                    RestoreAddon(addon, Track(addon, restore, false), restore);
                else if (_geometry is { } window && !IsEditingHudLayout)
                {
                    var geometry = _preview ?? window;
                    ApplyAddon(addon, Track(addon, geometry, false, window), geometry, _preview.HasValue);
                }
            }
            catch (Exception ex) { _reportError($"Native UI preservation failed: {ex.Message}"); }
        }
    }

    // measure: the geometry whose scale defines a newly seen element's physical size (the
    // window's while the preview geometry places elements); defaults to geometry. The raw
    // scale and that geometry's ClientPerRender are recorded here once; every later scale is
    // computed from them in closed form.
    private AddonState Track(AtkUnitBase* addon, ScreenGeometry geometry, bool original, ScreenGeometry? measure = null)
    {
        if (_instances.TryGetValue(addon->Id, out var state) && Matches(state, addon)) return state;
        string name = addon->NameString;
        var position = geometry.RenderToDesktop(new Vector2(addon->X, addon->Y));
        float measuredClientPerRender = (measure ?? geometry).ClientPerRender.X;
        float scale = addon->GetScale() * measuredClientPerRender;
        float rawScale = addon->Scale;
        bool hasBaseline = original;
        // A recreated logical addon may use a different ID/address. Only reuse an
        // unambiguous name baseline; duplicate names get independent new lifetimes.
        if (!original && _baselines.TryGetValue(name, out var baselines) && baselines.Count == 1)
        {
            position = baselines[0].Position;
            scale = baselines[0].Scale;
            rawScale = baselines[0].RawScale;
            measuredClientPerRender = baselines[0].ClientPerRender;
            hasBaseline = true;
        }
        var renderSize = new Vector2(addon->GetScaledWidth(true), addon->GetScaledHeight(true));
        var size = renderSize * geometry.ClientPerRender;
        state = new AddonState(
            new NativeAddonIdentity(addon->Id, (nint)addon, name, _generations.GetValueOrDefault(addon->Id)),
            new TemporaryWindowPlacement(position, size, hasBaseline), scale, rawScale, measuredClientPerRender,
            addon->DisableAddonConfig)
        {
            CoversRender = HudElementRules.CoversRender(renderSize.X, renderSize.Y, geometry.RenderSize),
        };
        _instances[addon->Id] = state;
        addon->DisableAddonConfig = true;
        return state;
    }

    private bool Matches(AddonState state, AtkUnitBase* addon)
        => state.Identity.Matches(addon->Id, (nint)addon, addon->NameString, _generations.GetValueOrDefault(addon->Id));

    private bool IsCandidate(AtkUnitBase* addon) => RejectReason(addon) == null;

    // Why an addon is not preserved, or null if it is a candidate. Constant strings, so the
    // per-draw check never allocates; the debug dump prints the values alongside.
    private string? RejectReason(AtkUnitBase* addon)
    {
        if (addon == null) return "null";
        if (!addon->IsReady) return "not ready";
        if (addon->RootNode == null) return "no root node";
        if (addon->Id == 0) return "id 0";
        if (addon->ParentId != 0) return "has ParentId";
        if (addon->HostId != 0) return "has HostId";
        if (addon->WindowCollisionNode == null && _baselineGeometry.RenderSize.Width > 0 &&
            addon->GetScaledWidth(true) >= _baselineGeometry.RenderSize.Width &&
            addon->GetScaledHeight(true) >= _baselineGeometry.RenderSize.Height) return "full-screen overlay";
        string name = addon->NameString;
        return name is "NamePlate" or "_NamePlate" or "FlyText" or "ScreenFade" or "_ScreenFade" ||
            name.StartsWith("_Fade", StringComparison.Ordinal) ||
            name.StartsWith("HudLayout", StringComparison.Ordinal) ||
            name.StartsWith("_HudLayout", StringComparison.Ordinal) ? "name filter" : null;
    }

    // One line per loaded addon: whether it is preserved, the rejecting condition otherwise,
    // and the values that condition reads. Read-only; for the Dalamud log on request.
    public List<string> DebugDump()
    {
        lock (_gate)
        {
            var lines = new List<string>
            {
                $"session={_session} baselineRender={_baselineGeometry.RenderSize.Width}x{_baselineGeometry.RenderSize.Height} " +
                $"window={(_geometry.HasValue ? "set" : "none")} preview={(_preview.HasValue ? "set" : "none")} " +
                $"restore={(_restore.HasValue ? "set" : "none")} tracked={_instances.Count}",
            };
            var manager = RaptureAtkUnitManager.Instance();
            if (manager == null) { lines.Add("RaptureAtkUnitManager unavailable"); return lines; }
            var entries = manager->AllLoadedUnitsList.Entries;
            int count = Math.Min(manager->AllLoadedUnitsList.Count, entries.Length);
            long now = Environment.TickCount64;
            for (int i = 0; i < count; i++)
            {
                var addon = entries[i].Value;
                if (addon == null) continue;
                string reason = RejectReason(addon) ?? "candidate";
                bool tracked = _instances.TryGetValue(addon->Id, out var state) && Matches(state, addon);
                string drawn = _preDrawSeen.TryGetValue(addon->Id, out long seen) ? $"{now - seen}ms ago" : "never";
                lines.Add($"{addon->NameString} id={addon->Id} {reason} tracked={tracked} visible={addon->IsVisible} " +
                    $"ready={addon->IsReady} parent={addon->ParentId} host={addon->HostId} " +
                    $"hudAnchor={addon->HudAnchoringInfoIndex} hudScaleTable={addon->HUDScaleTableIndex} " +
                    $"window={(addon->WindowCollisionNode != null ? "yes" : "no")} " +
                    $"size={addon->GetScaledWidth(true)}x{addon->GetScaledHeight(true)} pos={addon->X},{addon->Y} " +
                    $"raw={addon->Scale:0.###} getScale={addon->GetScale():0.###} disableConfig={addon->DisableAddonConfig} " +
                    $"preDraw={drawn}" +
                    (tracked ? $" recordedRaw={state!.OriginalRawScale:0.###} measuredCpr={state.MeasuredClientPerRender:0.###} " +
                        $"scaleChanged={state.ScaleChanged} coversRender={state.CoversRender} " +
                        $"originalDisableConfig={state.DisableAddonConfig}" : ""));
            }
            return lines;
        }
    }

    // Sets the closed-form scale for geometry. An unsafe target is never written.
    private void ApplyScale(AtkUnitBase* addon, AddonState state, ScreenGeometry geometry)
    {
        if (UiScaleMapping.RawScaleForGeometry(state.OriginalRawScale, state.MeasuredClientPerRender,
                geometry.ClientPerRender.X) is not { } scale)
        {
            if (_scaleReported.Add(state.Identity.Name))
                _warn($"Native UI preservation skipped an unsafe scale for {state.Identity.Name} " +
                    $"(recorded {state.OriginalRawScale}, measured at {state.MeasuredClientPerRender}, now {geometry.ClientPerRender.X}).");
            return;
        }
        if (Math.Abs(addon->Scale - scale) <= 0.001f) return;
        addon->SetScale(scale, false);
        state.ScaleChanged = true;
    }

    // Returns a scale this session changed to the recorded original: the game's own value from
    // before the element was touched (the closed form at its measuring geometry), so no
    // changed scale is left for AddonConfig to save.
    private static void RestoreScale(AtkUnitBase* addon, AddonState state)
    {
        if (!state.ScaleChanged) return;
        float original = state.OriginalRawScale;
        if (float.IsFinite(original) && original > 0 && Math.Abs(addon->Scale - original) > 0.001f)
            addon->SetScale(original, false);
        state.ScaleChanged = false;
    }

    // temporary: the geometry is the preview's. Elements are kept wholly inside the fitted
    // rectangle (outside it nothing is drawn), and that move is not kept, so the usual
    // position returns when the preview ends. A completed drag is kept either way.
    private void ApplyAddon(AtkUnitBase* addon, AddonState state, ScreenGeometry geometry, bool temporary = false)
    {
        // Full-screen overlays and elements with broken scaling are never scaled or moved; a scale
        // an earlier apply wrote (BossModReborn's overlay, live) goes back to the recorded one.
        bool usable = HudElementRules.ScaleUsable(addon->GetScale());
        if (state.CoversRender || !usable)
        {
            if (!usable && _scaleReported.Add(state.Identity.Name + "#getscale"))
                _warn($"Native UI preservation left {state.Identity.Name} alone: its effective scale is not finite.");
            RestoreScale(addon, state);
            return;
        }
        if (state.DragPending)
        {
            // MoveDelta can return constrained deltas which its caller applies
            // afterward. Read the completed position here, not inside that call.
            state.Placement.Position = geometry.RenderToDesktop(new Vector2(addon->X, addon->Y));
            state.DragPending = false;
        }
        ApplyScale(addon, state, geometry);
        // Dimensions are local, not stale screen-space bounds after a SetPosition.
        state.Placement.Size = new Vector2(addon->GetScaledWidth(true), addon->GetScaledHeight(true)) * geometry.ClientPerRender;
        var position = temporary
            ? WindowReachability.Contain(state.Placement.Position, state.Placement.Size, geometry.VisibleDesktop)
            : WindowReachability.Clamp(state.Placement.Position, state.Placement.Size,
                geometry.VisibleDesktop, Math.Max(1f, state.ScaleInDesktopPixels));
        if (!temporary) state.Placement.Position = position;
        SetPosition(addon, geometry.DesktopToRender(position));
    }

    private static void RestoreAddon(AtkUnitBase* addon, AddonState state, ScreenGeometry geometry)
    {
        RestoreScale(addon, state);
        // A full-screen overlay was never moved; the reachability clamp would shift it.
        if (state.CoversRender) return;
        SetPosition(addon, geometry.DesktopToRender(state.Placement.RestorePosition(geometry)));
    }

    private byte OnMoveDelta(AtkUnitBase* addon, short* dx, short* dy)
    {
        // Always call the game, even if our tracking fails. Do not classify the
        // game's automatic anchoring/SetPosition calls as user movement.
        byte result = _moveHook!.Original(addon, dx, dy);
        lock (_gate)
        {
            try
            {
                if (!_geometry.HasValue || addon == null || !_session) return result;
                var stage = AtkStage.Instance();
                var manager = RaptureAtkUnitManager.Instance();
                if (stage == null || stage->AtkCollisionManager == null || manager == null) return result;
                var collision = stage->AtkCollisionManager;
                var input = collision->UIInputData;
                if (input == null || (input->CursorInputs.MouseButtonHeldFlags & MouseButtonFlags.LBUTTON) == 0 ||
                    (manager->FocusedAddon != addon && collision->IntersectingAddon != addon)) return result;
                if (_instances.TryGetValue(addon->Id, out var state) && Matches(state, addon))
                    state.DragPending = true;
            }
            catch (Exception ex) { _reportError($"Unable to track native window drag: {ex.Message}"); }
        }
        return result;
    }

    private void OnShowHudLayout(AgentHUDLayout* agent)
    {
        lock (_gate)
        {
            if (_session && agent == AgentHUDLayout.Instance())
            {
                // Defer the editor's actual Show until both renderers have restored.
                _reopenHudEditor = true;
                _requestRestore();
                return;
            }
        }
        _showHook!.Original(agent);
    }

    public void FinishSession()
    {
        var manager = RaptureAtkUnitManager.Instance();
        if (manager != null)
            foreach (var state in _instances.Values)
            {
                var addon = manager->GetAddonById(state.Identity.Id);
                if (addon == null || !Matches(state, addon)) continue;
                // Config saving comes back only once no scale this session wrote remains, even
                // on paths that end the session without a completed restore (unload, failure).
                RestoreScale(addon, state);
                addon->DisableAddonConfig = state.DisableAddonConfig;
            }
        _session = false;
        _geometry = _preview = _restore = null;
        _scaleReported.Clear();
        _preDrawSeen.Clear();
        CaptureComplete = false;
        _instances.Clear();
        _baselines.Clear();
        _generations.Clear();
        _moveHook?.Disable();
        _showHook?.Disable();
        if (_reopenHudEditor && !_disposed)
        {
            _reopenHudEditor = false;
            var agent = AgentHUDLayout.Instance();
            if (agent != null) agent->Show();
        }
    }

    private static void SetPosition(AtkUnitBase* addon, Vector2 position)
    {
        short x = (short)Math.Clamp(MathF.Round(position.X), short.MinValue, short.MaxValue);
        short y = (short)Math.Clamp(MathF.Round(position.Y), short.MinValue, short.MaxValue);
        if (addon->X != x || addon->Y != y) addon->SetPosition(x, y);
    }

    private delegate void AddonVisitor(AtkUnitBase* addon);
    private void VisitAddons(AddonVisitor visitor)
    {
        var manager = RaptureAtkUnitManager.Instance();
        if (manager == null) return;
        var entries = manager->AllLoadedUnitsList.Entries;
        int count = Math.Min(manager->AllLoadedUnitsList.Count, entries.Length);
        var visited = new HashSet<ushort>();
        for (int i = 0; i < count; i++)
        {
            var addon = entries[i].Value;
            if (IsCandidate(addon) && visited.Add(addon->Id)) visitor(addon);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            FinishSession();
            _lifecycle.UnregisterListener(OnAddonEvent);
            _moveHook?.Dispose();
            _showHook?.Dispose();
        }
    }

    private readonly record struct Baseline(Vector2 Position, float Scale, float RawScale, float ClientPerRender);
    // OriginalRawScale and MeasuredClientPerRender are recorded once, when the element is first
    // measured; ScaleChanged says this lifetime holds a scale the session wrote.
    private sealed record AddonState(NativeAddonIdentity Identity, TemporaryWindowPlacement Placement,
        float ScaleInDesktopPixels, float OriginalRawScale, float MeasuredClientPerRender, bool DisableAddonConfig)
    {
        public bool DragPending { get; set; }
        public bool ScaleChanged { get; set; }
        // The recorded size reached the render size: a full-screen overlay, never scaled or moved.
        public bool CoversRender { get; init; }
    }
}
