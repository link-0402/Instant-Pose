using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using FFXIVClientStructs.FFXIV.Client.System.Input;

namespace InstantPose.Resize;

// The native UI reads the cursor in AtkModule.HandleInput, which (live) calls
// AtkInputManager.HandleInput nested for the hit-test. The UI hit-tests through
// UIFilteredCursorInputs, so the outermost call rewrites both CursorInputs and the filtered
// copy for the native handler, then restores them: CursorInputs to the raw values, the filtered
// copy field by field unless the game consumed (changed) a field.
internal unsafe sealed class PreviewMouseCoordinator : IDisposable
{
    private readonly object _gate;
    private readonly IGameInteropProvider _interop;
    private readonly Action<string> _reportError;
    private readonly Action<string> _log;
    private readonly PreviewMouseTickPolicy _policy = new();
    // A byte preserves the native bool ABI without marshaling a four-byte BOOL.
    private delegate byte HandleInputDelegate(AtkModule* module, UIInputData* input, byte padMouse);
    private delegate void InputManagerHandleInputDelegate(AtkInputManager* manager, AtkUnitManager* units,
        AtkCollisionManager* collision);
    private Hook<HandleInputDelegate>? _hook;
    private Hook<InputManagerHandleInputDelegate>? _inputManagerHook;
    private WrpState _request;
    private WrpStatus _status;
    private ScreenGeometry? _geometry;
    private bool _capture, _failed;
    // The input currently holding a rewrite, so a nested call on the same object passes
    // through while one on a different object still gets the mapped cursor.
    private UIInputData* _rewritten;
    private ulong _captureTime;
    // Opt-in "[PreviewMouse]" log: at most every 250 ms while a preview is requested, one line per hook call.
    private bool _logTick;
    private long _lastLog;
    public bool DebugLog { get; set; }
    public bool CanDispose => !_policy.HasForwardedButtons;
    public void Suspend() => _request = default;

    // What one rewrite replaced, for its restore and the debug log.
    private struct Saved
    {
        public CursorInputData Raw;
        public bool PositionsChanged;
        public CursorFields FilteredRaw, FilteredWritten, FilteredAfter, FilteredRestored;
        public string Outcome;
    }

    public PreviewMouseCoordinator(object gate, IGameInteropProvider interop, Action<string> reportError, Action<string> log)
    {
        _gate = gate;
        _interop = interop;
        _reportError = reportError;
        _log = log;
    }

    // Called only inside Dalamud's Draw callback; never access its ImGui context
    // from the game's input thread or write its mouse position.
    public void ObserveImGui()
    {
        if (ImGui.GetCurrentContext().IsNull) return;
        _capture = ImGui.GetIO().WantCaptureMouse;
        _captureTime = (ulong)Environment.TickCount64;
    }

    // Called once per framework tick, before the game's own tick runs its input handlers.
    public void Update(WrpState request, WrpStatus status, ScreenGeometry? geometry, bool hookWanted)
    {
        _request = request; _status = status; _geometry = geometry;
        _policy.NextTick();
        long now = Environment.TickCount64;
        _logTick = DebugLog && (request.Flags & WrpFlags.Preview) != 0 && now - _lastLog >= 250;
        if (_logTick) _lastLog = now;
        if (!hookWanted || _hook != null || _failed) return;
        try
        {
            _hook = _interop.HookFromAddress<HandleInputDelegate>(AtkModule.Addresses.HandleInput.Value, HandleInput);
            _inputManagerHook = _interop.HookFromAddress<InputManagerHandleInputDelegate>(
                AtkInputManager.Addresses.HandleInput.Value, HandleInputManager);
            _hook.Enable();
            _inputManagerHook.Enable();
        }
        catch (Exception ex)
        {
            // Mapping only one of the two readers would desynchronise hover and clicks.
            _failed = true;
            _hook?.Dispose(); _hook = null;
            _inputManagerHook?.Dispose(); _inputManagerHook = null;
            _reportError($"Preview mouse mapping unavailable: {ex.Message}");
        }
    }

    private byte HandleInput(AtkModule* module, UIInputData* input, byte padMouse)
    {
        lock (_gate)
        {
            if (input == null) return _hook!.Original(module, input, padMouse);
            var collision = StageCollision();
            if (input == _rewritten)
            {
                byte nested = _hook!.Original(module, input, padMouse);
                if (_logTick) LogNested("AtkModule.HandleInput", input, collision);
                return nested;
            }
            if (!Rewrite(input, out var saved))
            {
                byte passed = _hook!.Original(module, input, padMouse);
                if (_logTick) LogHook("AtkModule.HandleInput", input, collision, saved);
                return passed;
            }
            var outer = _rewritten;
            _rewritten = input;
            byte result;
            try { result = _hook!.Original(module, input, padMouse); }
            finally { Restore(input, ref saved); _rewritten = outer; }
            if (_logTick) LogHook("AtkModule.HandleInput", input, collision, saved);
            return result;
        }
    }

    private void HandleInputManager(AtkInputManager* manager, AtkUnitManager* units, AtkCollisionManager* collision)
    {
        lock (_gate)
        {
            var input = collision != null && collision->UIInputData != null ? collision->UIInputData : UIInputData.Instance();
            if (input == null)
            {
                _inputManagerHook!.Original(manager, units, collision);
                return;
            }
            if (input == _rewritten)
            {
                // The usual case: nested in AtkModule.HandleInput, which already rewrote this input.
                _inputManagerHook!.Original(manager, units, collision);
                if (_logTick) LogNested("AtkInputManager.HandleInput", input, collision);
                return;
            }
            if (!Rewrite(input, out var saved))
            {
                _inputManagerHook!.Original(manager, units, collision);
                if (_logTick) LogHook("AtkInputManager.HandleInput", input, collision, saved);
                return;
            }
            var outer = _rewritten;
            _rewritten = input;
            try { _inputManagerHook!.Original(manager, units, collision); }
            finally { Restore(input, ref saved); _rewritten = outer; }
            if (_logTick) LogHook("AtkInputManager.HandleInput", input, collision, saved);
        }
    }

    private static AtkCollisionManager* StageCollision()
    {
        var stage = AtkStage.Instance();
        return stage != null ? stage->AtkCollisionManager : null;
    }

    private static CursorFields Fields(in CursorInputData c) => new(c.PositionX, c.PositionY, c.DeltaX, c.DeltaY,
        (uint)c.MouseButtonHeldFlags, (uint)c.MouseButtonPressedFlags, (uint)c.MouseButtonReleasedFlags,
        (uint)c.MouseButtonHeldThrottledFlags, c.MouseWheel);

    private static void Write(ref CursorInputData c, in CursorFields f)
    {
        c.PositionX = f.X; c.PositionY = f.Y;
        c.DeltaX = f.DeltaX; c.DeltaY = f.DeltaY;
        c.MouseButtonHeldFlags = (MouseButtonFlags)f.Held;
        c.MouseButtonPressedFlags = (MouseButtonFlags)f.Pressed;
        c.MouseButtonReleasedFlags = (MouseButtonFlags)f.Released;
        c.MouseButtonHeldThrottledFlags = (MouseButtonFlags)f.Throttled;
        c.MouseWheel = f.Wheel;
    }

    private static string Show(in CursorFields f) => $"({f.X},{f.Y}) held={f.Held} pressed={f.Pressed} released={f.Released}";

    private void LogNested(string hook, UIInputData* input, AtkCollisionManager* collision)
    {
        var current = input->CursorInputs;
        var filtered = Fields(input->UIFilteredCursorInputs);
        _log($"[PreviewMouse] {hook}: nested on the rewritten input cursor=({current.PositionX},{current.PositionY}) " +
            $"filtered={Show(filtered)} {Pointers(input, collision)}");
    }

    // After Original: what was written, the filtered copy before, written, as the game left it and
    // as restored, the UIInputData candidates, and what the hit-test found.
    private void LogHook(string hook, UIInputData* input, AtkCollisionManager* collision, in Saved saved)
    {
        string filtered = saved.Outcome.EndsWith("pass-through", StringComparison.Ordinal)
            ? $"filtered={Show(Fields(input->UIFilteredCursorInputs))}"
            : $"filteredBefore={Show(saved.FilteredRaw)} filteredWritten={Show(saved.FilteredWritten)} " +
              $"filteredAfter={Show(saved.FilteredAfter)} filteredRestored={Show(saved.FilteredRestored)}";
        _log($"[PreviewMouse] {hook}: raw=({saved.Raw.PositionX},{saved.Raw.PositionY}) {saved.Outcome} {filtered} " +
            Pointers(input, collision));
    }

    private static string Pointers(UIInputData* input, AtkCollisionManager* collision)
    {
        var instance = UIInputData.Instance();
        var collisionInput = collision != null ? collision->UIInputData : null;
        var hit = collision != null ? collision->IntersectingAddon : null;
        return $"input=0x{(nint)input:X} collision.UIInputData=0x{(nint)collisionInput:X} " +
            $"UIInputData.Instance=0x{(nint)instance:X} same={collisionInput == instance} " +
            $"hit={(hit != null ? hit->NameString : "none")}";
    }

    // Writes this tick's mapped cursor into input, CursorInputs and the filtered copy.
    // False when the raw input passes through.
    private bool Rewrite(UIInputData* input, out Saved saved)
    {
        saved = default;
        saved.Raw = input->CursorInputs;
        saved.PositionsChanged = input->CursorPositionsChanged;
        saved.FilteredRaw = Fields(input->UIFilteredCursorInputs);
        ref readonly var raw = ref saved.Raw;
        var now = (ulong)Environment.TickCount64;
        var mapping = PreviewMouseTransform.Create(_request, _status, _geometry, now);
        bool unfocused = !raw.IsGameWindowFocused, overlay = (_status.Flags & WrpFlags.OverlayMouse) != 0,
            imgui = _capture && PreviewMouseTransform.IsFresh(_captureTime, now, 2000);
        var result = _policy.Update(mapping, new(raw.PositionX, raw.PositionY), new(raw.DeltaX, raw.DeltaY),
            (uint)raw.MouseButtonHeldFlags, (uint)raw.MouseButtonPressedFlags,
            (uint)raw.MouseButtonReleasedFlags, (uint)raw.MouseButtonHeldThrottledFlags, raw.MouseWheel,
            unfocused || overlay || imgui);
        saved.Outcome = !_logTick ? "" :
            $"mapping={(mapping.HasValue ? "yes" : "no")} captured(unfocused={unfocused},overlay={overlay},imgui={imgui}) " +
            (result.Override
                ? $"written=({MathF.Round(result.Position.X)},{MathF.Round(result.Position.Y)}) held={result.Held} pressed={result.Pressed} released={result.Released}"
                : "pass-through");
        if (!result.Override) return false;

        ref var cursor = ref input->CursorInputs;
        cursor.PositionX = (int)MathF.Round(result.Position.X);
        cursor.PositionY = (int)MathF.Round(result.Position.Y);
        cursor.DeltaX = (int)MathF.Round(result.Delta.X);
        cursor.DeltaY = (int)MathF.Round(result.Delta.Y);
        cursor.MouseButtonHeldFlags = (MouseButtonFlags)result.Held;
        cursor.MouseButtonPressedFlags = (MouseButtonFlags)result.Pressed;
        cursor.MouseButtonReleasedFlags = (MouseButtonFlags)result.Released;
        cursor.MouseButtonHeldThrottledFlags = (MouseButtonFlags)result.Throttled;
        cursor.MouseWheel = result.Wheel;
        saved.FilteredWritten = FilteredCursorRewrite.Write(saved.FilteredRaw, result);
        Write(ref input->UIFilteredCursorInputs, saved.FilteredWritten);
        input->CursorPositionsChanged = true;
        return true;
    }

    // CursorInputs returns to the raw values. The filtered copy keeps whatever the native
    // handler changed (consumption the camera relies on); other fields return to raw.
    private static void Restore(UIInputData* input, ref Saved saved)
    {
        ref var cursor = ref input->CursorInputs;
        var raw = saved.Raw;
        cursor.PositionX = raw.PositionX; cursor.PositionY = raw.PositionY;
        cursor.DeltaX = raw.DeltaX; cursor.DeltaY = raw.DeltaY;
        cursor.MouseWheel = raw.MouseWheel;
        cursor.MouseButtonHeldFlags = raw.MouseButtonHeldFlags;
        cursor.MouseButtonPressedFlags = raw.MouseButtonPressedFlags;
        cursor.MouseButtonReleasedFlags = raw.MouseButtonReleasedFlags;
        cursor.MouseButtonHeldThrottledFlags = raw.MouseButtonHeldThrottledFlags;
        input->CursorPositionsChanged = saved.PositionsChanged;
        saved.FilteredAfter = Fields(input->UIFilteredCursorInputs);
        saved.FilteredRestored = FilteredCursorRewrite.Restore(saved.FilteredRaw, saved.FilteredWritten, saved.FilteredAfter);
        Write(ref input->UIFilteredCursorInputs, saved.FilteredRestored);
    }

    public void Dispose()
    {
        _hook?.Dispose(); _hook = null;
        _inputManagerHook?.Dispose(); _inputManagerHook = null;
    }
}
