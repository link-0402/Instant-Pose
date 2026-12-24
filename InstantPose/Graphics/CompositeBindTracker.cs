namespace InstantPose.Graphics;

internal enum CompositeBindEvent
{
    None = 0,
    /// <summary>This bind's target is the game's AO texture: the game's SSAO draws or clears it now.</summary>
    GameAo = 1,
    /// <summary>This bind is the game's opaque composite: write the game's AO texture before it goes through.</summary>
    Composite = 2,
}

/// <summary>
/// Pure per-frame matcher for FFXIV's opaque composite inside <c>OMSetRenderTargets</c>, from bind signatures only (vault
/// note "FFXIV Frame Render Order", measured 2026-12-19 in and out of GPose): the G-Buffer is the first bind with 4 or more
/// views, RTV0 <c>B8G8R8A8_UNORM</c> and the full-size solid depth D as DSV; the scene colour S is RTV0 of the last 1-view
/// full-size <c>RGBA16F</c> bind with D before it; any 2-view <c>[R11G11B10F, R11G11B10F]</c> bind (light accumulation)
/// after the G-Buffer arms; the first 1-view bind of S with D while armed is the composite.
/// <para>
/// The game's AO texture is the first 1-view bind without a depth between the G-Buffer and the light binds whose target is
/// BGRA8 at half the G-Buffer's size (<see cref="GameAoTexture.LooksLikeGameAo"/>); with the game's SSAO off it is bound there
/// too, to be cleared. What the composite reads isn't asked: its PS slot 1 is that texture only for its first draws (measured
/// 2026-12-24, an inn room: another texture there by the end of the pass).
/// </para>
/// <para>
/// It arms at the first light bind after the G-Buffer, not the last: in both traces the main light passes (on D) come before
/// the hair ones (on the hair depth), and no 1-view S + D bind falls between them. An outdoor and a water round still have to
/// confirm that; a bind like that there would be taken for the composite, too early.
/// </para>
/// </summary>
internal sealed class CompositeBindTracker
{
    public const uint FormatGBufferRt0 = 87; // DXGI_FORMAT_B8G8R8A8_UNORM
    public const uint FormatSceneColor = 10; // DXGI_FORMAT_R16G16B16A16_FLOAT
    public const uint FormatLightBuffer = 26; // DXGI_FORMAT_R11G11B10_FLOAT

    private nint sceneCandidate;
    private bool armed;
    private uint gbufferW, gbufferH;

    public bool GBufferSeen { get; private set; }
    public nint SceneColorTex { get; private set; }
    public bool GameAoSeen { get; private set; }

    /// <summary>The composite was reported: nothing more to look for this frame.</summary>
    public bool CompositeFound { get; private set; }

    /// <summary>Whether a 1-view bind without a depth may be the game's AO texture now, so its format and size are needed.</summary>
    public bool WantsGameAo => GBufferSeen && !armed && !GameAoSeen;

    public void BeginFrame()
    {
        sceneCandidate = 0;
        armed = false;
        (gbufferW, gbufferH) = (0, 0);
        GBufferSeen = false;
        SceneColorTex = 0;
        GameAoSeen = false;
        CompositeFound = false;
    }

    /// <param name="fmt0">RTV0's texture format; with <paramref name="w0"/> and <paramref name="h0"/> it is only read before the
    /// G-Buffer is seen, on 1-view binds without a depth while <see cref="WantsGameAo"/>, and on 2-view binds after it
    /// (<paramref name="fmt1"/>, RTV1's format, only there).</param>
    /// <param name="depthTex">The solid depth D (the G-Buffer's DSV texture).</param>
    /// <param name="minW">The smallest width (and <paramref name="minH"/> height) a full-size target has.</param>
    public CompositeBindEvent OnBind(
        uint numViews, nint rtv0Tex, uint fmt0, uint w0, uint h0, uint fmt1, nint dsvTex, nint depthTex, uint minW, uint minH)
    {
        if (CompositeFound || depthTex == 0)
            return CompositeBindEvent.None;

        if (!GBufferSeen)
        {
            var fullSize = w0 >= minW && h0 >= minH;
            if (numViews >= 4 && fmt0 == FormatGBufferRt0 && dsvTex == depthTex && fullSize)
            {
                GBufferSeen = true;
                SceneColorTex = sceneCandidate;
                (gbufferW, gbufferH) = (w0, h0);
            }
            else if (numViews == 1 && fmt0 == FormatSceneColor && dsvTex == depthTex && fullSize && rtv0Tex != 0)
            {
                sceneCandidate = rtv0Tex;
            }
            return CompositeBindEvent.None;
        }

        if (numViews == 2 && fmt0 == FormatLightBuffer && fmt1 == FormatLightBuffer)
        {
            armed = true;
            return CompositeBindEvent.None;
        }
        if (WantsGameAo && numViews == 1 && dsvTex == 0 && rtv0Tex != 0 &&
            GameAoTexture.LooksLikeGameAo(fmt0, D3D11Interop.D3D11BindRenderTarget, 1, w0, h0, gbufferW, gbufferH))
        {
            GameAoSeen = true;
            return CompositeBindEvent.GameAo;
        }
        if (armed && numViews == 1 && SceneColorTex != 0 && rtv0Tex == SceneColorTex && dsvTex == depthTex)
        {
            CompositeFound = true;
            return CompositeBindEvent.Composite;
        }
        return CompositeBindEvent.None;
    }
}

/// <summary>
/// The game's AO texture T (PS SRV slot 1 of the composite's first draws): R is the AO, applied to ambient light only and linearly; G and B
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
    /// <summary>A composite without the game's AO texture before it: drop the cache.</summary>
    Mismatch = 3,
    /// <summary>The third mismatch in a row: mid-frame is off until <see cref="GameAoValidator.Reset"/>.</summary>
    Latched = 4,
}

/// <summary>
/// The mid-frame AO's decision on the game's AO texture, once a frame: at its bind, or at the composite when none was bound.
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

    /// <param name="texture">This frame's game AO texture (0 when the composite came without one).</param>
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