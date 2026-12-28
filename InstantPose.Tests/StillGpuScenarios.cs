using System.Runtime.InteropServices;
using InstantPose.Game;
using InstantPose.Graphics;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The high-quality still's frames added up on the WARP device (<see cref="StillAccumulator"/>): the same frame many times comes out as it went
/// in, for the game's channel orders; different frames average in linear light; the picture itself and the drawing state are left as they
/// were, with no reference kept; a wrong size and an empty pile are refused; and a whole capture gives the average.
/// </summary>
internal static unsafe class StillGpuScenarios
{
    private const int W = 61, H = 37;

    public static void Run()
    {
        Scenarios.Run(() => OnDevice(SameFrame));
        Scenarios.Run(() => OnDevice(LinearAverage));
        Scenarios.Run(() => OnDevice(LeavesNothing));
        Scenarios.Run(() => OnDevice(Refusals));
        Scenarios.Run(() => OnDevice(WholeCapture));
    }

    private static void OnDevice(Action<nint, nint> scenario)
    {
        var hr = D3D11Interop.D3D11CreateDevice(0, D3D11Interop.D3DDriverTypeWarp, 0, 0, null, 0, D3D11Interop.D3D11SdkVersion, out var device, out _, out var context);
        Assertions.Check(hr >= 0 && device != 0 && context != 0, $"still WARP device created (hr=0x{hr:X8})");
        if (hr < 0)
            return;
        try
        {
            scenario(device, context);
        }
        finally
        {
            D3D11Interop.SafeRelease(ref context);
            D3D11Interop.SafeRelease(ref device);
        }
    }

    private static nint Texture(nint device, byte[] pixels, uint format = D3D11Interop.DxgiFormatR8G8B8A8Unorm)
    {
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = W, Height = H, MipLevels = 1, ArraySize = 1, Format = format, SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1 },
            // As a swapchain's buffer: a target only, not readable by a shader.
            BindFlags = D3D11Interop.D3D11BindRenderTarget,
        };
        fixed (byte* data = pixels)
        {
            var init = new D3D11Interop.D3D11SubresourceData { SysMem = (nint)data, SysMemPitch = W * 4 };
            var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, &init, out var tex);
            return hr >= 0 ? tex : throw new InvalidOperationException($"CreateTexture2D failed: 0x{hr:X8}");
        }
    }

    private static byte[] Noise(int seed)
    {
        var pixels = new byte[W * H * 4];
        new Random(seed).NextBytes(pixels);
        return pixels;
    }

    private static byte[] Flat(byte r, byte g, byte b)
    {
        var pixels = new byte[W * H * 4];
        for (var i = 0; i < pixels.Length; i += 4)
            (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (r, g, b, 255);
        return pixels;
    }

    private static string? Add(this StillAccumulator pile, nint context, nint buffer, uint width, uint height)
    {
        var problem = pile.Stage(context, buffer, width, height, false, out _);
        if (problem == null)
            pile.AddStaged(context);
        return problem;
    }

    // Called by the link round trip, once its native DLL is loaded. Supply just the
    // effects event and its change of colour. Both GPU copies run in the real add-on code.
    public static void Companion(nint module, IStillEffects effects) => OnDevice((device, context) =>
    {
        var finish = (delegate* unmanaged<nint, void>)NativeLibrary.GetExport(module, "WRP_Test_FinishEffects");
        var buffer = Texture(device, Flat(255, 0, 0));
        var hud = Texture(device, Flat(255, 255, 255));
        var green = Texture(device, Flat(0, 255, 0));
        var blue = Texture(device, Flat(0, 0, 255));
        var capture = new StillCapture(d => new StillAccumulator(d));
        var plan = new StillPlan(1, 2, W, H, 1, false, 1, StillOptics.Shifts(2, 0, DofSettings.Default), effects);
        try
        {
            var shot = capture.Begin(plan);
            for (var i = 0; i < 4; i++)
            {
                shot.MarkApplied();
                capture.OnPicture(device, context, buffer);
                D3D11Interop.ContextCopyResource(context, buffer, hud);
                var presenting = capture.BeforePresent(context, buffer)!;
                if (i == 0)
                {
                    using var input = new StillAccumulator(device);
                    input.Add(context, buffer, W, H);
                    var clean = input.Read(context, out _)!.Rgba;
                    Assertions.Check(clean[0] == 65535 && clean[1] == 0 && clean[2] == 0, "Present add-ons see the red scene without the white HUD");
                }
                // Settling frames stay white. Only green and blue should be averaged.
                D3D11Interop.ContextCopyResource(context, buffer, i % 2 == 0 ? hud : i == 1 ? green : blue);
                finish(buffer);
                D3D11Interop.ContextCopyResource(context, buffer, hud);
                finish(hud); // another window on the presenting thread
                capture.AfterPresent(presenting, context, true);
                if (shot.Taken)
                    shot = capture.Next()!;
            }
            var half = Math.Pow(0.5, 1.0 / 2.2) * 65535;
            var pixels = capture.Picture!.Rgba;
            Assertions.Check(Enumerable.Range(0, W * H).All(i => pixels[i * 4] == 0 &&
                Math.Abs(pixels[i * 4 + 1] - half) < 40 && Math.Abs(pixels[i * 4 + 2] - half) < 40),
                "the full image averages both processed samples in linear light without the HUD, overlay or secondary window");

            var before = References(buffer);
            capture.Begin(plan).MarkApplied();
            capture.OnPicture(device, context, buffer);
            var cancelled = capture.BeforePresent(context, buffer)!;
            capture.End();
            finish(buffer);
            capture.AfterPresent(cancelled, context, true);
            Assertions.Check(References(buffer) == before && capture.Picture == null && !effects.End(), "cancel during Present releases the frame and leaves no result");
        }
        finally
        {
            capture.End();
            effects.End();
            D3D11Interop.SafeRelease(ref blue);
            D3D11Interop.SafeRelease(ref green);
            D3D11Interop.SafeRelease(ref hud);
            D3D11Interop.SafeRelease(ref buffer);
        }
    });

    private static void SameFrame(nint device, nint context)
    {
        foreach (var (format, red, name) in new[]
                 {
                     (D3D11Interop.DxgiFormatR8G8B8A8Unorm, 0, "RGBA"), (D3D11Interop.DxgiFormatR8G8B8A8UnormSrgb, 0, "RGBA sRGB"),
                     (D3D11Interop.DxgiFormatB8G8R8A8Unorm, 2, "BGRA"),
                 })
        {
            var pixels = Noise(7);
            var picture = Texture(device, pixels, format);
            using var pile = new StillAccumulator(device);
            for (var i = 0; i < 16; i++)
                if (pile.Add(context, picture, W, H) is { } why)
                    Assertions.Fail($"{name} frame {i}: {why}");
            var average = pile.Read(context, out var problem);
            Assertions.Check(problem == null && average is { Width: W, Height: H } && average.Rgba.Length == W * H * 4, $"{name}: the average has the picture's size");
            var worst = 0;
            for (var i = 0; i < W * H; i++)
                for (var channel = 0; channel < 3; channel++)
                    worst = Math.Max(worst, Math.Abs(average!.Rgba[i * 4 + channel] - pixels[i * 4 + (red == 0 ? channel : 2 - channel)] * 257));
            Assertions.Check(worst < 40, $"{name}: a still scene comes out as it went in (worst {worst} of 65535)");
            D3D11Interop.SafeRelease(ref picture);
        }
    }

    private static void LinearAverage(nint device, nint context)
    {
        var black = Texture(device, Flat(0, 0, 0));
        var white = Texture(device, Flat(255, 255, 0));
        using var pile = new StillAccumulator(device);
        for (var i = 0; i < 64; i++)
            pile.Add(context, i % 4 == 0 ? white : black, W, H);
        var average = pile.Read(context, out _)!;
        var expected = MathF.Pow(0.25f, 1 / 2.2f) * 65535;
        Assertions.Check(MathF.Abs(average.Rgba[0] - expected) < 40 && average.Rgba[2] == 0, $"a quarter of white averages in linear light ({average.Rgba[0]}, not the encoded quarter 16384)");
        var last = average.Rgba.Length - 4;
        Assertions.Check(average.Rgba[last] == average.Rgba[0] && average.Rgba[last + 1] == average.Rgba[1], "to the last pixel");
        D3D11Interop.SafeRelease(ref black);
        D3D11Interop.SafeRelease(ref white);
    }

    private static uint References(nint resource)
    {
        D3D11Interop.AddRef(resource);
        var copy = resource;
        return D3D11Interop.SafeRelease(ref copy);
    }

    private static void LeavesNothing(nint device, nint context)
    {
        var pixels = Noise(3);
        var picture = Texture(device, pixels);
        D3D11Interop.DeviceCreateRenderTargetView(device, picture, null, out var rtv);
        var viewport = new D3D11Interop.D3D11Viewport { TopLeftX = 3, Width = 20, Height = 10, MaxDepth = 1 };
        D3D11Interop.ContextOMSetRenderTargets(context, 1, &rtv, 0);
        D3D11Interop.ContextRSSetViewports(context, 1, &viewport);
        var before = References(picture);
        var deviceBefore = References(device);

        var pile = new StillAccumulator(device);
        // Bound as the target while it is taken, as in the game.
        pile.Add(context, picture, W, H);
        pile.Add(context, picture, W, H);
        var average = pile.Read(context, out _)!;
        nint bound = 0, depth = 0;
        D3D11Interop.ContextOMGetRenderTargets(context, 1, &bound, &depth);
        Assertions.Check(bound == rtv && depth == 0, "the target bound before is bound again");
        D3D11Interop.SafeRelease(ref bound);
        uint count = 1;
        D3D11Interop.D3D11Viewport after;
        D3D11Interop.ContextRSGetViewports(context, &count, &after);
        Assertions.Check(count == 1 && after is { TopLeftX: 3, Width: 20, Height: 10 }, "and the viewport");
        Assertions.Check(Math.Abs(average.Rgba[(20 * W + 40) * 4] - pixels[(20 * W + 40) * 4] * 257) < 40, "the game's viewport didn't clip the frames");

        pile.Dispose();
        pile.Dispose();
        Assertions.Check(References(picture) == before, "no reference to the picture is kept");
        Assertions.Check(References(device) == deviceBefore, "nor to the device");

        // The picture is only read.
        using var again = new StillAccumulator(device);
        again.Add(context, picture, W, H);
        var read = again.Read(context, out _)!;
        Assertions.Check(Enumerable.Range(0, W * H).All(i => Math.Abs(read.Rgba[i * 4] - pixels[i * 4] * 257) < 40), "the picture itself is unchanged");
        D3D11Interop.ContextOMSetRenderTargets(context, 0, null, 0);
        D3D11Interop.SafeRelease(ref rtv);
        D3D11Interop.SafeRelease(ref picture);
    }

    private static void Refusals(nint device, nint context)
    {
        var picture = Texture(device, Noise(1));
        using var pile = new StillAccumulator(device);
        Assertions.Check(pile.Read(context, out var problem) == null && problem != null, "an empty pile has no average");
        Assertions.Check(pile.Add(context, picture, W + 1, H) != null, "a picture of another size is refused");
        Assertions.Check(pile.Add(context, 0, W, H) != null, "so is none");
        Assertions.Check(pile.Add(context, picture, W, H) == null, "the right one isn't");
        var other = Texture(device, Noise(1), D3D11Interop.DxgiFormatB8G8R8A8Unorm);
        Assertions.Check(pile.Add(context, other, W, H) != null, "another format midway is refused");
        var hdr = Texture(device, Noise(2), D3D11Interop.DxgiFormatR10G10B10A2Unorm);
        Assertions.Check(pile.Stage(context, hdr, W, H, true, out var staged)?.Contains("SDR") == true && staged == 0,
            "a potential HDR output is refused before replacing the HUD");
        D3D11Interop.SafeRelease(ref hdr);
        D3D11Interop.SafeRelease(ref other);
        D3D11Interop.SafeRelease(ref picture);
    }

    private static void WholeCapture(nint device, nint context)
    {
        var frames = Enumerable.Range(0, 16).Select(i => Texture(device, Flat((byte)(i * 17), 100, 0))).ToArray();
        var capture = new StillCapture(made => new StillAccumulator(made));
        var shot = capture.Begin(new StillPlan(1, 2, W, H, 1, false, 1, StillOptics.Shifts(16, 0, DofSettings.Default)));
        for (var i = 0; i < 16; i++)
        {
            shot.MarkApplied();
            // The frame on its way shows the shift before.
            capture.OnPicture(device, context, frames[Math.Max(0, i - 1)]);
            capture.OnPicture(device, context, frames[i]);
            shot = capture.Next()!;
        }
        var expected = Math.Pow(Enumerable.Range(0, 16).Average(i => Math.Pow(i * 17 / 255.0, 2.2)), 1 / 2.2) * 65535;
        Assertions.Check(capture.Problem == null && capture.Picture is { } done && Math.Abs(done.Rgba[0] - expected) < 60 && Math.Abs(done.Rgba[1] - 100 * 257) < 40,
            $"16 settled frames average ({capture.Picture?.Rgba[0]} against {expected:F0}): {capture.Problem}");
        capture.End();
        Assertions.Check(capture.Picture == null && capture.Shot == null, "ending forgets the picture");
        for (var i = 0; i < frames.Length; i++)
            D3D11Interop.SafeRelease(ref frames[i]);
    }
}
