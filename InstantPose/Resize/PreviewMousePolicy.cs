using System;
using System.Numerics;

namespace InstantPose.Resize;

internal readonly record struct PreviewMouseTransform(ulong Generation, Vector2 Origin, Vector2 Size,
    Vector2 RenderSize, Vector2 ClientPerRender, bool Rotated = false)
{
    internal static bool IsFresh(ulong tick, ulong now, ulong maxAge) => tick <= now && now - tick <= maxAge;

    // Maps only what the companion reports it actually drew for this exact state, size and orientation.
    public static PreviewMouseTransform? Create(WrpState request, WrpStatus status, ScreenGeometry? geometry, ulong now)
    {
        if (geometry is not { } g || request.Size != 64 || status.Size != 64 || !IsFresh(status.Tick, now, 500) ||
            (request.Flags & WrpFlags.Preview) == 0 || (status.Flags & WrpFlags.PreviewDrawn) == 0 ||
            request.Sequence != status.Sequence ||
            ((request.Flags & WrpFlags.Rotated) != 0) != ((status.Flags & WrpFlags.PreviewRotated) != 0) ||
            status.Width != request.RenderWidth || status.Height != request.RenderHeight ||
            status.Width != g.RenderSize.Width || status.Height != g.RenderSize.Height ||
            g.ClientSize.Width <= 0 || g.ClientSize.Height <= 0 ||
            status.Width == 0 || status.Height == 0 || status.Width > short.MaxValue || status.Height > short.MaxValue)
            return null;
        var origin = new Vector2(status.PreviewX, status.PreviewY);
        var size = new Vector2(status.PreviewWidth, status.PreviewHeight);
        var render = new Vector2(status.Width, status.Height);
        if (!float.IsFinite(origin.X) || !float.IsFinite(origin.Y) || !float.IsFinite(size.X) || !float.IsFinite(size.Y) ||
            origin.X < 0 || origin.Y < 0 || size.X <= 0 || size.Y <= 0 ||
            origin.X + size.X > render.X + 1 || origin.Y + size.Y > render.Y + 1)
            return null;
        return new(status.Sequence, origin, size, render, g.ClientPerRender, (status.Flags & WrpFlags.PreviewRotated) != 0);
    }

    public bool Contains(Vector2 client)
    {
        var p = client / ClientPerRender - Origin;
        return p.X >= 0 && p.Y >= 0 && p.X < Size.X && p.Y < Size.Y;
    }

    public Vector2 Map(Vector2 client)
    {
        var uv = (client / ClientPerRender - Origin) / Size;
        if (Rotated) uv = new(uv.Y, 1 - uv.X);
        return Vector2.Clamp(uv * RenderSize, Vector2.Zero, RenderSize - Vector2.One);
    }
    public Vector2 MapDelta(Vector2 delta)
    {
        var uv = delta / ClientPerRender / Size;
        if (Rotated) uv = new(uv.Y, -uv.X);
        return uv * RenderSize;
    }
}

internal readonly record struct PreviewMouseResult(bool Override, Vector2 Position, Vector2 Delta,
    uint Held, uint Pressed, uint Released, uint Throttled, int Wheel);

// The rewritable fields of a native CursorInputData, as plain values.
internal readonly record struct CursorFields(int X, int Y, int DeltaX, int DeltaY,
    uint Held, uint Pressed, uint Released, uint Throttled, int Wheel);

// The UI hit-tests through UIInputData.UIFilteredCursorInputs: the cursor input the game has
// left for the UI after its own filtering. It gets the mapped cursor for the native handler's
// call, then each field returns to its raw value unless the game changed it (UI consumption
// zeroes fields, and the camera relies on that).
internal static class FilteredCursorRewrite
{
    // Position and delta from the policy (off-screen when it suppresses). Buttons only where both
    // the game's filter and the policy keep them; the wheel only if the game kept one.
    public static CursorFields Write(in CursorFields raw, PreviewMouseResult result) => new(
        (int)MathF.Round(result.Position.X), (int)MathF.Round(result.Position.Y),
        (int)MathF.Round(result.Delta.X), (int)MathF.Round(result.Delta.Y),
        raw.Held & result.Held, raw.Pressed & result.Pressed, raw.Released & result.Released,
        raw.Throttled & result.Throttled, raw.Wheel != 0 ? result.Wheel : 0);

    // Per field: changed by the game since written, keep the game's value; otherwise the raw value.
    public static CursorFields Restore(in CursorFields raw, in CursorFields written, in CursorFields after) => new(
        Keep(raw.X, written.X, after.X), Keep(raw.Y, written.Y, after.Y),
        Keep(raw.DeltaX, written.DeltaX, after.DeltaX), Keep(raw.DeltaY, written.DeltaY, after.DeltaY),
        Keep(raw.Held, written.Held, after.Held), Keep(raw.Pressed, written.Pressed, after.Pressed),
        Keep(raw.Released, written.Released, after.Released), Keep(raw.Throttled, written.Throttled, after.Throttled),
        Keep(raw.Wheel, written.Wheel, after.Wheel));

    private static T Keep<T>(T raw, T written, T after) where T : IEquatable<T> => after.Equals(written) ? raw : after;
}

// The native UI reads the cursor in two hooked functions every framework tick
// (AtkModule.HandleInput and AtkInputManager.HandleInput, which hit-tests). Both see the
// same raw input, so the policy advances once per tick and the second hook reuses the result.
internal sealed class PreviewMouseTickPolicy
{
    private readonly PreviewMousePolicy _policy = new();
    private PreviewMouseResult? _result;
    public bool HasForwardedButtons => _policy.HasForwardedButtons;

    public void NextTick() => _result = null;

    public PreviewMouseResult Update(PreviewMouseTransform? transform, Vector2 point, Vector2 delta,
        uint held, uint pressed, uint released, uint throttled, int wheel, bool captured)
        => _result ??= _policy.Update(transform, point, delta, held, pressed, released, throttled, wheel, captured);
}

// No native pointers or ImGui state here: ownership survives crossing bars or
// losing preview visibility, and buttons cannot begin a second drag mid-hold.
internal sealed class PreviewMousePolicy
{
    private PreviewMouseTransform? _previous;
    private uint _forwardedHeld, _blocked;
    private static readonly Vector2 Outside = new(short.MinValue, short.MinValue);
    public bool HasForwardedButtons => _forwardedHeld != 0;

    public PreviewMouseResult Update(PreviewMouseTransform? transform, Vector2 point, Vector2 delta,
        uint held, uint pressed, uint released, uint throttled, int wheel, bool captured)
    {
        bool changed = transform != _previous;
        _previous = transform;
        uint blockedRelease = _blocked & released;
        _blocked &= held;
        if (changed) _blocked |= held & ~pressed;
        uint ending = _forwardedHeld;
        bool outside = transform is { } t && !t.Contains(point);
        bool suppress = captured && transform.HasValue || _blocked != 0 ||
            outside && ending == 0 || changed && ending != 0;
        if (suppress)
        {
            _blocked |= held;
            _forwardedHeld = 0;
            return new(true, Outside, Vector2.Zero, 0, 0, ending, 0, 0);
        }
        if (transform is not { } mapping)
        {
            _forwardedHeld = 0;
            return new(blockedRelease != 0, point, delta, held, pressed, released & ~blockedRelease, throttled, wheel);
        }
        _forwardedHeld = held;
        // A held drag may cross a bar. Clamp both endpoints so its relative
        // movement stops at the same edge as its absolute hit-test position.
        return new(true, mapping.Map(point), changed ? Vector2.Zero : mapping.Map(point) - mapping.Map(point - delta),
            held, pressed, (released | (ending & ~held)) & ending, throttled, wheel);
    }
}
