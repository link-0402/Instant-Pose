namespace InstantPose.Graphics;

internal enum GameAoBindEvent
{
    None = 0,
    /// <summary>This bind's target is the game's AO texture: the game's SSAO draws or clears it now.</summary>
    Bound = 1,
    /// <summary>The first bind after it: the game's AO is in the texture and nothing has read it yet, so ours goes in now.</summary>
    Ready = 2,
    /// <summary>The first light bind came without the game's AO texture before it.</summary>
    Missing = 3,
}

/// <summary>
/// Pure per-frame matcher for the game's AO texture inside <c>OMSetRenderTargets</c>, from bind signatures only (vault note
/// "FFXIV Frame Render Order", measured in a housing room in and out of GPose and in an inn room): the G-Buffer is the first
/// bind with 4 or more views, RTV0 <c>B8G8R8A8_UNORM</c> and the full-size solid depth as DSV; the game's AO texture is the
/// first 1-view bind without a depth after it whose target is BGRA8 at half the G-Buffer's size
/// (<see cref="GameAoTexture.LooksLikeGameAo"/>), and comes before the first 2-view <c>[R11G11B10F, R11G11B10F]</c> bind
/// (light accumulation). With the game's SSAO off it is bound there too, to be cleared.
/// <para>
/// Ours has to go in right after it, not at the opaque composite: the point lights' draws in the light pass read the texture
/// too (measured 2026-12-24 in the inn room, where most of the AO comes from them).
/// </para>
/// </summary>
internal sealed class GameAoBindTracker
{
    public const uint FormatGBufferRt0 = 87; // DXGI_FORMAT_B8G8R8A8_UNORM
    public const uint FormatLightBuffer = 26; // DXGI_FORMAT_R11G11B10_FLOAT

    private uint gbufferW, gbufferH;

    public bool GBufferSeen { get; private set; }
    public bool GameAoSeen { get; private set; }

    /// <summary>Nothing more to look for this frame.</summary>
    public bool Finished { get; private set; }

    public void BeginFrame()
    {
        (gbufferW, gbufferH) = (0, 0);
        GBufferSeen = false;
        GameAoSeen = false;
        Finished = false;
    }

    /// <summary>Whether <see cref="OnBind"/> needs the formats and the size of a bind like this now.</summary>
    public bool NeedsFormats(uint numViews, nint dsvTex) =>
        !Finished && !GameAoSeen && (GBufferSeen ? numViews == 2 || (numViews == 1 && dsvTex == 0) : numViews >= 4);

    /// <param name="fmt0">RTV0's texture format, as <paramref name="w0"/>, <paramref name="h0"/> and <paramref name="fmt1"/> (RTV1's
    /// format, on 2-view binds) only read when <see cref="NeedsFormats"/>.</param>
    /// <param name="depthTex">The solid depth (the G-Buffer's DSV texture).</param>
    /// <param name="minW">The smallest width (and <paramref name="minH"/> height) a full-size target has.</param>
    public GameAoBindEvent OnBind(
        uint numViews, nint rtv0Tex, uint fmt0, uint w0, uint h0, uint fmt1, nint dsvTex, nint depthTex, uint minW, uint minH)
    {
        if (Finished || depthTex == 0)
            return GameAoBindEvent.None;
        if (GameAoSeen)
        {
            Finished = true;
            return GameAoBindEvent.Ready;
        }

        if (!GBufferSeen)
        {
            if (numViews >= 4 && fmt0 == FormatGBufferRt0 && dsvTex == depthTex && w0 >= minW && h0 >= minH)
            {
                GBufferSeen = true;
                (gbufferW, gbufferH) = (w0, h0);
            }
            return GameAoBindEvent.None;
        }

        if (numViews == 2 && fmt0 == FormatLightBuffer && fmt1 == FormatLightBuffer)
        {
            Finished = true;
            return GameAoBindEvent.Missing;
        }
        if (numViews == 1 && dsvTex == 0 && rtv0Tex != 0 &&
            GameAoTexture.LooksLikeGameAo(fmt0, D3D11Interop.D3D11BindRenderTarget, 1, w0, h0, gbufferW, gbufferH))
        {
            GameAoSeen = true;
            return GameAoBindEvent.Bound;
        }
        return GameAoBindEvent.None;
    }
}

/// <summary>
/// The game's AO texture T, read by the point lights' draws and by the opaque and hair composites: R is the AO, applied linearly; G and B
/// are unused; A must never be written (it darkens all light by about sqrt(1 - A)).
/// </summary>
internal static class GameAoTexture
{
    /// <summary>A 2D <c>B8G8R8A8</c> render target (UNORM or typeless; never sRGB, which would gamma the linear AO) without
    /// MSAA, within 2 texels of half the backbuffer size on each axis (1720x720 at 3440x1440).</summary>
    public static bool LooksLikeGameAo(uint format, uint bindFlags, uint samples, uint width, uint height, uint backbufferW, uint backbufferH) =>
        format is D3D11Interop.DxgiFormatB8G8R8A8Unorm or D3D11Interop.DxgiFormatB8G8R8A8Typeless &&
        (bindFlags & D3D11Interop.D3D11BindRenderTarget) != 0 && samples <= 1 &&
        backbufferW > 0 && backbufferH > 0 &&
        Math.Abs((long)width * 2 - backbufferW) <= 4 && Math.Abs((long)height * 2 - backbufferH) <= 4;

    /// <summary>The format of the RTV written into T: the texture's own, or UNORM for a typeless one (the AO is linear).</summary>
    public static uint RtvFormat(uint textureFormat) =>
        textureFormat == D3D11Interop.DxgiFormatB8G8R8A8Typeless ? D3D11Interop.DxgiFormatB8G8R8A8Unorm : textureFormat;

    /// <summary>
    /// ASSUMPTION, to check in game: the part of T the game's SSAO writes and its composite reads is the render sub-rect at
    /// half scale, from the top-left (measured viewports: 3437x1439 render -> 1718x719 in GPose, 2293x960 -> 1146x480 outside
    /// with DLSS 0.667, T 1720x720). Kept fractional, so a T texel's centre falls on the centre of its 2x2 render pixels.
    /// </summary>
    public static (float Width, float Height) ValidRect(uint renderW, uint renderH, uint textureW, uint textureH) =>
        (MathF.Min(renderW * 0.5f, textureW), MathF.Min(renderH * 0.5f, textureH));
}

internal enum GameAoCheck
{
    /// <summary>A texture not cached yet, the first or another one: cache it.</summary>
    Found = 1,
    /// <summary>The cached texture again.</summary>
    Validated = 2,
    /// <summary>A frame's lights without the game's AO texture before them: drop the cache.</summary>
    Mismatch = 3,
    /// <summary>The third mismatch in a row: mid-frame is off until <see cref="GameAoValidator.Reset"/>.</summary>
    Latched = 4,
}

/// <summary>
/// The mid-frame AO's decision on the game's AO texture, once a frame: at its bind, or at the first light when none was bound.
/// Found, validated, mismatch, or off after <see cref="LatchAfter"/> mismatches in a row. Pure: the host does the D3D11 side
/// (the reference and the RTV on <see cref="Texture"/>) from the result.
/// </summary>
internal sealed class GameAoValidator
{
    public const int LatchAfter = 3;

    /// <summary>The texture the host should hold (0 for none); identity only, no reference.</summary>
    public nint Texture { get; private set; }
    public int MismatchRun { get; private set; }
    public bool Latched { get; private set; }
    public long Validated { get; private set; }
    public long Mismatches { get; private set; }

    /// <param name="texture">This frame's game AO texture (0 when the lights came without one).</param>
    public GameAoCheck Check(nint texture)
    {
        if (Latched)
            return GameAoCheck.Latched;
        if (texture != 0)
        {
            MismatchRun = 0;
            if (texture != Texture)
            {
                Texture = texture;
                return GameAoCheck.Found;
            }
            Validated++;
            return GameAoCheck.Validated;
        }

        Mismatches++;
        MismatchRun++;
        Texture = 0;
        if (MismatchRun < LatchAfter)
            return GameAoCheck.Mismatch;
        Latched = true;
        return GameAoCheck.Latched;
    }

    /// <summary>The cached texture is gone (a resize, Disable, or its RTV couldn't be made): the next one is found anew.</summary>
    public void Forget() => Texture = 0;

    /// <summary>A new mode: counters from zero, no latch, nothing cached.</summary>
    public void Reset()
    {
        Texture = 0;
        MismatchRun = 0;
        Latched = false;
        Validated = 0;
        Mismatches = 0;
    }
}