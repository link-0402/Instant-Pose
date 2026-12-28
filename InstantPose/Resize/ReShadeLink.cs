using System;
using System.Runtime.InteropServices;
using InstantPose.Game;

namespace InstantPose.Resize;

// ABI v1, shared with ReShadeAddon/src/link.hpp. Never marshal bools.
[StructLayout(LayoutKind.Sequential, Pack = 8, Size = 64)]
internal struct WrpState
{
    public uint Size, Flags;
    public ulong DepthResource;
    public uint DepthWidth, DepthHeight, SceneWidth, SceneHeight, RenderWidth, RenderHeight;
    public float VisibleX, VisibleY, VisibleWidth, VisibleHeight;
    public ulong Sequence;
}

[StructLayout(LayoutKind.Sequential, Pack = 8, Size = 64)]
internal struct WrpStatus
{
    public uint Size, Flags;
    public ulong Tick, Sequence;
    public uint Width, Height;
    public float PreviewX, PreviewY, PreviewWidth, PreviewHeight;
}

internal static class WrpFlags
{
    // WrpState.Flags
    public const uint Preview = 1, Rotated = 2, Depth = 4;
    // WrpStatus.Flags
    public const uint ShaderReady = 1, PreviewDrawn = 2, OverlayMouse = 4, DepthPinned = 8, DepthRescaled = 16,
        GenericDepthMissing = 32, PinUnsupported = 64, PreviewRotated = 128, OldShader = 256;
}

internal enum DepthMode { Off = 0, Solid = 1, WithHairStrands = 2 }

internal enum LinkState { NotFound, VersionMismatch, Connected }

// Calls the ReShade add-on's exports directly. The module is only looked up, never
// loaded: it exists only when ReShade has loaded it into the game.
internal sealed unsafe class ReShadeLink : IDisposable
{
    private const uint ApiVersion = 1;
    private const long RetryDelay = 5000;
    private const uint GetModuleHandleExFlagPin = 0x1;
    private readonly string _moduleName;
    private readonly Func<long> _clock;
    private long _lastAttempt;
    private bool _attempted;
    private delegate* unmanaged<WrpState*, void> _publish;
    private delegate* unmanaged<WrpStatus*, void> _getStatus;
    private StillExports? _stills;

    // Optional on ABI v1. A run retains these immutable pointers through its last
    // Present, even if the window sizer disconnects while that call is in flight.
    private sealed class StillExports(nint ready, nint begin, nint end) : IStillEffects
    {
        public bool Ready => ((delegate* unmanaged<uint>)ready)() != 0;
        public bool Begin(nint context, nint backbuffer, nint scene) =>
            ((delegate* unmanaged<nint, nint, nint, uint>)begin)(context, backbuffer, scene) != 0;
        public bool End() => ((delegate* unmanaged<uint>)end)() != 0;
    }

    public IStillEffects? StillEffects => _stills is { Ready: true } exports ? exports : null;

    public ReShadeLink(string moduleName = "InstantPoseReShade.addon64", Func<long>? clock = null)
    {
        _moduleName = moduleName;
        _clock = clock ?? (() => Environment.TickCount64);
    }

    public LinkState State { get; private set; } = LinkState.NotFound;
    public bool Connected => State == LinkState.Connected;
    public WrpStatus LastStatus { get; private set; }

    public void Update(in WrpState state)
    {
        if (!Connected) TryConnect();
        if (!Connected) return;
        var copy = state;
        _publish(&copy);
        WrpStatus status = default;
        _getStatus(&status);
        LastStatus = status;
    }

    private void TryConnect()
    {
        long now = _clock();
        if (_attempted && now - _lastAttempt < RetryDelay) return;
        _attempted = true;
        _lastAttempt = now;
        // Pinning keeps the exports valid even if ReShade unloads its add-ons first.
        if (!GetModuleHandleExW(GetModuleHandleExFlagPin, _moduleName, out var module) || module == 0)
        {
            State = LinkState.NotFound;
            return;
        }
        // A module without these exports is an older add-on.
        if (!NativeLibrary.TryGetExport(module, "WRP_ApiVersion", out var version) ||
            !NativeLibrary.TryGetExport(module, "WRP_Publish", out var publish) ||
            !NativeLibrary.TryGetExport(module, "WRP_GetStatus", out var getStatus) ||
            ((delegate* unmanaged<uint>)version)() != ApiVersion)
        {
            State = LinkState.VersionMismatch;
            return;
        }
        _publish = (delegate* unmanaged<WrpState*, void>)publish;
        _getStatus = (delegate* unmanaged<WrpStatus*, void>)getStatus;
        if (NativeLibrary.TryGetExport(module, "WRP_StillReady", out var ready) &&
            NativeLibrary.TryGetExport(module, "WRP_BeginStillFrame", out var begin) &&
            NativeLibrary.TryGetExport(module, "WRP_EndStillFrame", out var end))
            _stills = new StillExports(ready, begin, end);
        State = LinkState.Connected;
    }

    public void Dispose()
    {
        if (!Connected) return;
        // The add-on would also expire the last state within a second; this unpins at once.
        var empty = new WrpState { Size = 64 };
        _publish(&empty);
        _publish = null;
        _getStatus = null;
        _stills = null;
        State = LinkState.NotFound;
        LastStatus = default;
    }

    public static string Describe(LinkState state, WrpStatus status, DepthMode mode, bool depthFellBack)
    {
        if (state == LinkState.NotFound) return "ReShade add-on not loaded";
        if (state == LinkState.VersionMismatch) return "The ReShade add-on is from another Instant Pose version. Update it in the setup.";
        uint flags = status.Flags;
        string depth = mode == DepthMode.Off ? "Depth: Generic Depth decides."
            : (flags & WrpFlags.GenericDepthMissing) != 0 ? "Depth pin needs Generic Depth enabled."
            : (flags & WrpFlags.PinUnsupported) != 0 ? "Depth pin needs ReShade 6.8.0 or newer."
            : (flags & (WrpFlags.DepthPinned | WrpFlags.DepthRescaled)) == (WrpFlags.DepthPinned | WrpFlags.DepthRescaled)
                ? "Depth: pinned and rescaled."
            : (flags & WrpFlags.DepthPinned) != 0 ? "Depth: pinned."
            : "Depth: waiting for ReShade.";
        string text = "Add-on connected. " + depth;
        if (depthFellBack) text += " Using solid depth: hair-strand buffer not recognised.";
        if ((flags & WrpFlags.ShaderReady) == 0) text += " Preview shader not loaded.";
        if ((flags & WrpFlags.OldShader) != 0) text += " Remove the old WindowResize+ shader.";
        return text;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetModuleHandleExW(uint flags, string moduleName, out nint module);
}
