using System.Numerics;
using InstantPose.Game;
using InstantPose.Graphics;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// Real D3D11 WARP GPU verification of "Contact shadows &amp; rim" inside <see cref="PostFxPipeline"/>: the rim pass's
/// normals and Fresnel rim (<see cref="DepthLightingPass"/>), and the visibility-bitmask AO (<see cref="AmbientOcclusionPass"/>)
/// on a 90 degree crease, flat and tilted walls, thin and thick occluders, sky, hair, DLSS sub-rects, the G-Buffer composite,
/// the debug-view bypass and the temporal history.
/// </summary>
internal static unsafe class DepthLightingGpuScenarios
{
    public static void Run()
    {
        Scenarios.Run(VerifyRimNormalsAndRimOnlyWarp);
        Scenarios.Run(VerifyAoCreaseWallSkyFadeAndDlssWarp);
        Scenarios.Run(VerifyAoThicknessWarp);
        Scenarios.Run(VerifyAoGBufferCompositeWarp);
        Scenarios.Run(VerifyAoRunsUnderShaderLightsWarp);
        Scenarios.Run(VerifyAoDebugBypassAndTemporalWarp);
        Scenarios.Run(VerifyGBufferHairNormalAndDlssRimBilateralWarp);
    }

    static void VerifyRimNormalsAndRimOnlyWarp()
    {
        var hr = D3D11Interop.D3D11CreateDevice(
            0, D3D11Interop.D3DDriverTypeWarp, 0, 0, null, 0, D3D11Interop.D3D11SdkVersion,
            out var device, out _, out var context);
        Assertions.Check(hr >= 0 && device != 0 && context != 0, $"DepthLighting WARP device created (hr=0x{hr:X8})");
        if (hr < 0 || device == 0 || context == 0)
            return;

        using var pipeline = new PostFxPipeline(device);
        pipeline.Register(new DepthLightingPass());
        try
        {
            const int W = 160;
            const int H = 128;
            var whiteBg = MakeSolidColor(W, H, 220, 220, 220);
            // Left half: wall + floor corner meeting at H/2; Right half: curved vertical cylinder for RimOnly
            var depth = MakeCornerAndCylinderDepth(W, H, 1f, 1f);

            var colorTex = CreateColorTexture(device, W, H, whiteBg);
            var depthTex = CreateDepthTexture(device, W, H, depth);
            var staging = CreateStagingTexture(device, W, H);
            try
            {
                var proj = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3f, (float)W / H, 0.1f, 1000f);
                var view = Matrix4x4.Identity;

                // 1. NormalsOnly: flat top wall normal (+Z -> G~128) vs tilted bottom floor normal (+Y -> G>170), clean across edge
                var normParams = DepthLightingMath.Build(
                    DepthLightingSettings.Default with { Enabled = true, DebugView = DepthLightDebugView.NormalsOnly },
                    W, H, 0.1f, 1000f, Vector2.One, true, true, false, (view, proj));
                var baseFrame = new PostFxFrameData
                {
                    Width = W, Height = H, NearPlane = 0.1f, FarPlane = 1000f,
                    DepthScale = Vector2.One, HasDepth = true, ReversedZ = true,
                    DepthLightingActive = true, DepthLighting = normParams,
                };
                Assertions.Check(pipeline.Render(context, colorTex, depthTex, baseFrame) && pipeline.Problem == null,
                    "DepthLighting WARP NormalsOnly renders");
                var outNorm = ReadBack(context, colorTex, staging, W, H);
                var wallN = Pixel(outNorm, W, W / 4, 24);
                var floorN = Pixel(outNorm, W, W / 4, H - 20);
                // 0.5 linear normal component encodes to ~186 in sRGB (0.5^(1/2.2) * 255)
                Assertions.Check(Math.Abs(wallN.G - 186) <= 8 && floorN.G > wallN.G + 35,
                    $"DepthLighting WARP separates wall normal (G={wallN.G}) from floor normal (G={floorN.G})");

                // 2. RimOnly on right-side cylinder silhouette edge (> center)
                D3D11Interop.SafeRelease(ref colorTex);
                colorTex = CreateColorTexture(device, W, H, whiteBg);
                var rimParams = DepthLightingMath.Build(
                    DepthLightingSettings.Default with
                    {
                        Enabled = true, RimEnabled = true, RimIntensity = 2.5f, RimPower = 2.2f,
                        RimAngleDegrees = 90f, RimColor = new Vector3(1f, 1f, 1f), DebugView = DepthLightDebugView.RimOnly,
                    },
                    W, H, 0.1f, 1000f, Vector2.One, true, true, false, (view, proj));
                Assertions.Check(pipeline.Render(context, colorTex, depthTex, baseFrame with { DepthLighting = rimParams }),
                    "DepthLighting WARP RimOnly renders");
                var outRim = ReadBack(context, colorTex, staging, W, H);
                var cylCenterX = W * 3 / 4;
                var cylCenter = Pixel(outRim, W, cylCenterX, H / 2);
                var cylEdge = Pixel(outRim, W, cylCenterX + 18, H / 2);
                Assertions.Check(cylEdge.B > cylCenter.B + 40,
                    $"DepthLighting WARP RimOnly highlights silhouette edge ({cylEdge.B}) vs facing center ({cylCenter.B})");
            }
            finally
            {
                D3D11Interop.SafeRelease(ref staging);
                D3D11Interop.SafeRelease(ref depthTex);
                D3D11Interop.SafeRelease(ref colorTex);
            }
        }
        finally
        {
            pipeline.Dispose();
            D3D11Interop.SafeRelease(ref context);
            D3D11Interop.SafeRelease(ref device);
        }
    }

    static void VerifyAoCreaseWallSkyFadeAndDlssWarp()
    {
        using var rig = AoRig.Create("crease");
        if (rig == null)
            return;
        var s = DepthLightingSettings.Default with { DebugView = DepthLightDebugView.AOOnly };

        // 1. A 90 degree inside corner at default settings: ideal cosine-weighted visibility at the crease is 0.5.
        var corner = rig.Render(rig.VCorner(1f), s);
        var creaseLine = rig.Mean(corner, 79, 81, 40, 88);
        var crease = rig.Mean(corner, 77, 83, 50, 78);
        var open = rig.Mean(corner, 3, 9, 50, 78);
        var openR = rig.Mean(corner, rig.W - 9, rig.W - 3, 50, 78);
        Assertions.Check(creaseLine < 0.60f && crease < 0.68f && open > 0.97f && openR > 0.97f,
            $"AO darkens a 90 degree crease at default settings (crease line {creaseLine:F3} < 0.60, 3 px either side {crease:F3}) and leaves walls far from it open (L {open:F3}, R {openR:F3} > 0.97)");
        var g = rig.Mean(corner, 77, 83, 50, 78, 1);
        var b = rig.Mean(corner, 77, 83, 50, 78, 2);
        Assertions.Check(MathF.Abs(g - crease) < 0.01f && MathF.Abs(b - crease) < 0.01f, "AO visibility view is grey");

        // 2. A flat wall facing the camera doesn't occlude itself; the sky beside it is left alone.
        var wall = rig.FlatWallWithSky(2f, skyFromX: 120);
        var wallAo = rig.Render(wall, s);
        var wallMin = rig.Min(wallAo, 4, 112, 4, rig.H - 4);
        var skyAo = rig.Mean(wallAo, 124, rig.W - 2, 4, rig.H - 4);
        Assertions.Check(wallMin > 0.97f && skyAo > 0.99f,
            $"A flat wall has no self-occlusion (min {wallMin:F3} > 0.97) and the sky reads as open ({skyAo:F3})");
        var color = MakeSolidColor(rig.W, rig.H, 90, 160, 210);
        var wallFinal = rig.Render(wall, DepthLightingSettings.Default, color: color);
        var skyPx = Pixel(wallFinal, rig.W, 140, 60);
        Assertions.Check(skyPx == (90, 160, 210), $"Final leaves sky pixels exactly as they were ({skyPx})");
        var masks = rig.Render(wall, s with { DebugView = DepthLightDebugView.AoMasks });
        var maskSky = Pixel(masks, rig.W, 140, 60);
        var maskWall = Pixel(masks, rig.W, 40, 60);
        Assertions.Check(maskSky == (255, 255, 255) && maskWall.G == 0 && maskWall.B == 0,
            $"AO masks show the sky white (all masked) only where depth is 0 ({maskSky}), the near wall neither hair nor faded ({maskWall})");

        // 3. Distance fade: with the fade over by 1.0 m, the crease (1.2 to 2 m away) gets no AO.
        var faded = rig.Render(rig.VCorner(1f), s with { DebugView = DepthLightDebugView.AoApplied, AoFadeStartMeters = 0.5f, AoFadeEndMeters = 1.0f });
        var fadedCrease = rig.Mean(faded, 77, 83, 50, 78);
        Assertions.Check(fadedCrease > 0.99f, $"Distance fade removes AO past its end ({fadedCrease:F3})");

        // 4. DLSS: the scene in the top-left 0.67 of the depth texture gives about the same AO.
        var dlss = rig.Render(rig.VCorner(0.67f), s, new Vector2(0.67f, 0.67f));
        var dlssCrease = rig.Mean(dlss, 77, 83, 50, 78);
        var dlssOpen = rig.Mean(dlss, 3, 9, 50, 78);
        Assertions.Check(MathF.Abs(dlssCrease - crease) < 0.08f && dlssOpen > 0.95f,
            $"A DLSS 0.67 sub-rect matches full resolution (crease {dlssCrease:F3} vs {crease:F3}, open {dlssOpen:F3})");

        // 5. Performance (half resolution) still finds the crease.
        var perf = rig.Render(rig.VCorner(1f), s with { AoQuality = AoQuality.Performance });
        var perfCrease = rig.Mean(perf, 79, 81, 40, 88);
        var perfOpen = rig.Mean(perf, 3, 9, 50, 78);
        Assertions.Check(perfCrease < 0.66f && perfOpen > 0.95f,
            $"Performance quality keeps the crease ({perfCrease:F3}) and the open wall ({perfOpen:F3})");
    }

    static void VerifyAoThicknessWarp()
    {
        using var rig = AoRig.Create("thickness");
        if (rig == null)
            return;
        var s = DepthLightingSettings.Default with { DebugView = DepthLightDebugView.AOOnly };

        // A bar 0.5 m in front of a wall 3 m away, inside the 0.6 m radius. Depth alone can't tell a thin pillar from a block
        // reaching back to the wall: the thickness decides. At the default 0.25 m light passes behind the bar; at 1 m (the
        // solid-occluder assumption of horizon-only AO such as MXAO) the bar darkens a halo on the wall around it.
        var bar = rig.WallWithBar(3f, 0.5f);
        var pillar = rig.Render(bar, s);
        var block = rig.Render(bar, s with { AoThicknessMeters = 1.0f });
        var pillarHalo = rig.Mean(pillar, 90, 95, 30, 98);
        var blockShadow = rig.Mean(block, 90, 95, 30, 98);
        var farWall = rig.Mean(pillar, 140, 150, 30, 98);
        Assertions.Check(pillarHalo > 0.85f && blockShadow < pillarHalo - 0.05f && farWall > 0.97f,
            $"A thin pillar casts no dark halo on the wall behind it ({pillarHalo:F3}) where a solid block would ({blockShadow:F3}); far wall {farWall:F3}");
    }

    static void VerifyAoGBufferCompositeWarp()
    {
        using var rig = AoRig.Create("gbuffer");
        if (rig == null)
            return;
        var s = DepthLightingSettings.Default with { DebugView = DepthLightDebugView.AOOnly };

        // 1. A tilted plane with matching G-Buffer normals, and with normals tilted 35 degrees off it (a strong normal map).
        var n = Vector3.Normalize(new Vector3(0.6f, 0.3f, 0.75f));
        var plane = rig.TiltedPlane(n, 2f);
        using (var gb = rig.GBuffer(_ => n, _ => 200))
        {
            var tilted = rig.Render(plane, s, captures: gb.Captures);
            var tMean = rig.Mean(tilted, 8, rig.W - 8, 8, rig.H - 8);
            var tMin = rig.Min(tilted, 8, rig.W - 8, 8, rig.H - 8);
            Assertions.Check(tMean > 0.97f && tMin > 0.93f,
                $"A tilted plane with G-Buffer normals has no self-occlusion (mean {tMean:F3}, min {tMin:F3})");
        }
        var bent = Vector3.Normalize(Vector3.Transform(n, Quaternion.CreateFromAxisAngle(Vector3.UnitY, -35f * MathF.PI / 180f)));
        using (var gb = rig.GBuffer(_ => bent, _ => 200))
        {
            var bentAo = rig.Render(plane, s, captures: gb.Captures);
            var bMean = rig.Mean(bentAo, 8, rig.W - 8, 8, rig.H - 8);
            Assertions.Check(bMean > 0.93f, $"Normal-mapped G-Buffer normals 35 degrees off the surface don't shadow it (mean {bMean:F3})");
        }

        // 2. Coloured multi-bounce: a white crease is lighter than a dark one.
        var corner = rig.VCorner(1f);
        Vector3 CornerNormal(int x) => x < rig.W / 2 ? Vector3.Normalize(new Vector3(1f, 0f, 1f)) : Vector3.Normalize(new Vector3(-1f, 0f, 1f));
        var applied = s with { DebugView = DepthLightDebugView.AoApplied, AoProtectHighlights = 0f };
        float white, dark;
        using (var gb = rig.GBuffer(CornerNormal, _ => 255))
            white = rig.Mean(rig.Render(corner, applied, captures: gb.Captures), 77, 83, 50, 78);
        using (var gb = rig.GBuffer(CornerNormal, _ => 60))
            dark = rig.Mean(rig.Render(corner, applied, captures: gb.Captures), 77, 83, 50, 78);
        Assertions.Check(white > dark + 0.08f, $"Multi-bounce lifts a white crease ({white:F3}) above a dark one ({dark:F3})");

        // 3. Highlight protection: a pixel far brighter than its albedo keeps its light.
        var bright = MakeSolidColor(rig.W, rig.H, 255, 255, 255);
        using (var gb = rig.GBuffer(CornerNormal, _ => 128))
        {
            var kept = rig.Mean(rig.Render(corner, DepthLightingSettings.Default with { AoProtectHighlights = 1f }, captures: gb.Captures, color: bright), 77, 83, 50, 78);
            var unprotected = rig.Mean(rig.Render(corner, DepthLightingSettings.Default with { AoProtectHighlights = 0f }, captures: gb.Captures, color: bright), 77, 83, 50, 78);
            Assertions.Check(kept > 0.95f && unprotected < 0.8f,
                $"Highlight protection keeps a brightly lit crease ({kept:F3}) that AO would otherwise darken ({unprotected:F3})");
        }

        // 3b. The frame is SDR here, so light albedos can't read far above themselves: lit-ness is also read as how far the
        // colour has gone from the albedo towards white. Output values are linear, all below 1.
        var protectView = applied with { AoProtectHighlights = 1f, AoColoredBounce = false };
        float Factor(byte albedo, float outputLinear, float protect = 1f)
        {
            var b = (byte)Math.Round(255f * MathF.Pow(outputLinear, 1f / 2.2f));
            using var gb = rig.GBuffer(CornerNormal, _ => albedo);
            return rig.Mean(rig.Render(corner, protectView with { AoProtectHighlights = protect }, captures: gb.Captures,
                color: MakeSolidColor(rig.W, rig.H, b, b, b)), 77, 83, 50, 78);
        }
        var bare = Factor(230, 0.9f, protect: 0f);
        var sunWhite = Factor(230, 0.9f);   // white cloth, albedo 0.81, in sun
        var shadeWhite = Factor(230, 0.78f); // the same cloth in ambient light, below its albedo
        var sunPale = Factor(179, 0.8f);    // pale skin-like albedo 0.49
        var sunGrey = Factor(128, 0.6f);    // mid grey, albedo 0.25
        var dimGrey = Factor(128, 0.2f);
        Assertions.Check(sunWhite > 0.95f && sunPale > 0.95f && sunGrey > 0.95f && bare < 0.8f,
            $"Protection reaches sunlit light materials in SDR (white 0.9: {sunWhite:F3}, pale 0.8: {sunPale:F3}, grey 0.6: {sunGrey:F3}; unprotected {bare:F3})");
        Assertions.Check(shadeWhite < bare + 0.03f && dimGrey < bare + 0.03f,
            $"Protection leaves ambient-lit pixels to the AO (white cloth at 0.78: {shadeWhite:F3}, dim grey at 0.2: {dimGrey:F3}; unprotected {bare:F3})");

        // 4. Hair: where hair depth is in front of the solid depth, Hair amount scales the AO; the masks show it in green.
        var hairDepth = rig.VCorner(1f, hairStrip: (70, 90));
        var hair0 = rig.Mean(rig.Render(hairDepth, applied with { AoHairAmount = 0f }, solidDepth: corner), 77, 83, 50, 78);
        var hair1 = rig.Mean(rig.Render(hairDepth, applied with { AoHairAmount = 1f }, solidDepth: corner), 77, 83, 50, 78);
        var masks = rig.Render(hairDepth, s with { DebugView = DepthLightDebugView.AoMasks }, solidDepth: corner);
        Assertions.Check(hair0 > 0.97f && hair1 < 0.75f, $"Hair amount 0 leaves hair without AO ({hair0:F3}); 1 gives it the full crease ({hair1:F3})");
        Assertions.Check(Pixel(masks, rig.W, 80, 60).G > 200 && Pixel(masks, rig.W, 40, 60).G < 10,
            $"AO masks mark hair in green ({Pixel(masks, rig.W, 80, 60).G} in the strip, {Pixel(masks, rig.W, 40, 60).G} beside it)");

        // 4b. Hair bounces its own albedo (the hair capture's RT2 where it covers), not the body's behind it.
        var hairBounce = applied with { AoHairAmount = 1f };
        float darkHair, whiteHair, noHairCapture;
        using (var gb = rig.GBuffer(CornerNormal, _ => 255, hairNormalAtColumn: CornerNormal, hairAlbedoAtColumn: _ => 40))
            darkHair = rig.Mean(rig.Render(hairDepth, hairBounce, captures: gb.Captures, solidDepth: corner), 77, 83, 50, 78);
        using (var gb = rig.GBuffer(CornerNormal, _ => 255, hairNormalAtColumn: CornerNormal))
            whiteHair = rig.Mean(rig.Render(hairDepth, hairBounce, captures: gb.Captures, solidDepth: corner), 77, 83, 50, 78);
        using (var gb = rig.GBuffer(CornerNormal, _ => 255))
            noHairCapture = rig.Mean(rig.Render(hairDepth, hairBounce, captures: gb.Captures, solidDepth: corner), 77, 83, 50, 78);
        Assertions.Check(darkHair < whiteHair - 0.08f && MathF.Abs(noHairCapture - whiteHair) < 0.03f,
            $"Dark hair over a white body keeps its crease ({darkHair:F3} vs white hair {whiteHair:F3}); without a hair capture the body's albedo is used ({noHairCapture:F3})");

        // 5. DLSS 0.67 with a G-Buffer and a hair G-Buffer: normals, albedo and hair all read through the sub-rect.
        var sub = new Vector2(0.67f, 0.67f);
        var subSplit = rig.W * 0.67f * 0.5f;
        Vector3 SubNormal(int x) => x < subSplit ? Vector3.Normalize(new Vector3(1f, 0f, 1f)) : Vector3.Normalize(new Vector3(-1f, 0f, 1f));
        var subCorner = rig.VCorner(0.67f);
        var subHair = rig.VCorner(0.67f, hairStrip: (47, 60));
        using (var gb = rig.GBuffer(SubNormal, _ => 200, sub, SubNormal))
        {
            var subCrease = rig.Mean(rig.Render(subCorner, s, sub, captures: gb.Captures), 79, 81, 40, 88);
            // Coloured bounce off: the light albedo here would lift the crease and hide what the hair amount does.
            var hairView = applied with { AoColoredBounce = false };
            var subHair1 = rig.Mean(rig.Render(subHair, hairView with { AoHairAmount = 1f }, sub, captures: gb.Captures, solidDepth: subCorner), 77, 83, 40, 88);
            var subHair0 = rig.Mean(rig.Render(subHair, hairView with { AoHairAmount = 0f }, sub, captures: gb.Captures, solidDepth: subCorner), 77, 83, 40, 88);
            Assertions.Check(subCrease < 0.62f && subHair1 < 0.75f && subHair0 > 0.97f,
                $"Under DLSS 0.67 the G-Buffer and hair G-Buffer paths keep the crease ({subCrease:F3}) and the hair amount (1: {subHair1:F3}, 0: {subHair0:F3})");
        }
    }

    static void VerifyAoRunsUnderShaderLightsWarp()
    {
        using var rig = AoRig.Create("shader lights", withLights: true);
        if (rig == null)
            return;

        // AO runs before shader lights (Order 110 vs 120): it darkens the scene's own light at the crease and leaves the
        // light a shader light adds untouched.
        var corner = rig.VCorner(1f);
        Vector3 CornerNormal(int x) => x < rig.W / 2 ? Vector3.Normalize(new Vector3(1f, 0f, 1f)) : Vector3.Normalize(new Vector3(-1f, 0f, 1f));
        var light = rig.Lights(new ShaderLightItem
        {
            Id = "k", Name = "Key", Type = ShaderLightType.Point, Position = new Vector3(0f, 0f, -1.0f),
            Color = Vector3.One, Intensity = 2f, Range = 4f, CastShadows = false,
        });
        var color = MakeSolidColor(rig.W, rig.H, 150, 150, 150);
        var aoOn = DepthLightingSettings.Default with { AoProtectHighlights = 0f };
        var aoOff = aoOn with { AoEnabled = false };
        using var gb = rig.GBuffer(CornerNormal, _ => 200);
        float At(byte[] px) => rig.Mean(px, 78, 82, 40, 88);
        var onLit = At(rig.Render(corner, aoOn, color: color, captures: gb.Captures, lights: light));
        var onDark = At(rig.Render(corner, aoOn, color: color, captures: gb.Captures));
        var offLit = At(rig.Render(corner, aoOff, color: color, captures: gb.Captures, lights: light));
        var offDark = At(rig.Render(corner, aoOff, color: color, captures: gb.Captures));
        var addOn = onLit - onDark;
        var addOff = offLit - offDark;
        Assertions.Check(onDark < offDark - 0.03f && onLit < offLit - 0.03f && addOff > 0.03f && MathF.Abs(addOn - addOff) < 0.01f,
            $"AO under a shader light: the crease stays darker ({onLit:F3} vs {offLit:F3}) and the light adds the same with AO on and off ({addOn:F3} vs {addOff:F3})");
    }

    static void VerifyAoDebugBypassAndTemporalWarp()
    {
        using var rig = AoRig.Create("temporal", withFog: true);
        if (rig == null)
            return;
        var s = DepthLightingSettings.Default with { DebugView = DepthLightDebugView.AOOnly };
        var corner = rig.VCorner(1f);
        var color = MakeSolidColor(rig.W, rig.H, 200, 200, 200);

        // 1. Height fog after AO: the AO view stays grey (no fog over it), the final image gets the fog's tint.
        var dbg = rig.Render(corner, s, color: color, fog: true);
        var grey = true;
        foreach (var (x, y) in new[] { (10, 20), (80, 64), (150, 100) })
        {
            var p = Pixel(dbg, rig.W, x, y);
            grey &= Math.Abs(p.R - p.G) <= 1 && Math.Abs(p.R - p.B) <= 1;
        }
        var fogged = Pixel(rig.Render(corner, DepthLightingSettings.Default, color: color, fog: true), rig.W, 10, 20);
        Assertions.Check(grey && rig.Pipeline.LastActivePassCount == 2 && fogged.B > fogged.R + 4,
            $"An AO debug view isn't fogged by a later pass (grey={grey}), while Final is ({fogged})");

        // 2. Still camera: frames accumulate and settle; moving the camera starts over.
        var depthTex = CreateDepthTexture(rig.Device, rig.W, rig.H, corner);
        var wallTex = CreateDepthTexture(rig.Device, rig.W, rig.H, rig.FlatWallWithSky(1.5f, skyFromX: rig.W));
        try
        {
            // Performance (fewest taps) at double strength, so the per-frame noise shows through 8-bit output. The noise
            // pattern turns every frame: without accumulation each frame would differ from the last as much as the second
            // does from the first.
            var noisy = s with { AoQuality = AoQuality.Performance, AoStrength = 2f };
            rig.Ao.ResetHistory();
            var frames = new List<byte[]>();
            for (var f = 0; f < 8; f++)
                frames.Add(rig.Render(depthTex, noisy, keepHistory: true));
            float FrameChange(byte[] a, byte[] b)
            {
                var sum = 0;
                for (var y = 16; y < 112; y++)
                    for (var x = 60; x < 100; x++)
                        sum += Math.Abs(a[(y * rig.W + x) * 4] - b[(y * rig.W + x) * 4]);
                return sum / (96f * 40f);
            }
            var early = FrameChange(frames[0], frames[1]);
            var late = FrameChange(frames[6], frames[7]);
            Assertions.Check(rig.Ao.AccumulatedFrames == 8 && early > 0.05f && late < early * 0.4f,
                $"A still camera accumulates AO ({rig.Ao.AccumulatedFrames} frames; mean change per pixel {early:F2} levels from frame 1 to 2, {late:F2} from 7 to 8)");
            rig.Ao.ResetHistory();
            for (var f = 0; f < 8; f++)
                rig.Render(depthTex, s, keepHistory: true);

            // The scene changes under a still camera (same texture, as in game): changed pixels start over at once.
            D3D11Interop.ContextCopyResource(rig.Context, depthTex, wallTex);
            var changed = rig.Render(depthTex, s, keepHistory: true);
            var nowOpen = rig.Mean(changed, 76, 84, 40, 88);
            Assertions.Check(rig.Ao.AccumulatedFrames == 9 && nowOpen > 0.97f,
                $"Pixels whose depth changed drop their history ({rig.Ao.AccumulatedFrames} frames kept, the old crease now reads {nowOpen:F3})");

            // DLSS/TAA jitter lives in M31/M32 of the projection: it changes every frame without resetting the history.
            rig.Ao.ResetHistory();
            for (var f = 0; f < 6; f++)
            {
                var jittered = rig.Projection;
                jittered.M31 = (f % 2 == 0 ? 0.5f : -0.5f) / rig.W;
                jittered.M32 = (f % 3 - 1) * 0.5f / rig.H;
                rig.Render(depthTex, s, keepHistory: true, projection: jittered);
            }
            Assertions.Check(rig.Ao.AccumulatedFrames == 6 && !rig.Ao.LastHistoryReset,
                $"Projection jitter (M31/M32) keeps the AO history ({rig.Ao.AccumulatedFrames} frames)");

            // A frame drawn without AO (here bypassed) leaves the history behind the scene: the next frame starts over.
            rig.Render(depthTex, s, keepHistory: true, bypass: true);
            rig.Render(depthTex, s, keepHistory: true);
            Assertions.Check(rig.Ao.AccumulatedFrames == 1 && rig.Ao.LastHistoryReset,
                $"A frame without AO resets its history ({rig.Ao.AccumulatedFrames})");

            rig.Render(depthTex, s, keepHistory: true, view: Matrix4x4.CreateTranslation(0.05f, 0f, 0f));
            Assertions.Check(rig.Ao.AccumulatedFrames == 1, $"Moving the camera resets the AO history ({rig.Ao.AccumulatedFrames})");
            rig.Render(depthTex, s with { AoRadiusMeters = 0.9f }, keepHistory: true, view: Matrix4x4.CreateTranslation(0.05f, 0f, 0f));
            Assertions.Check(rig.Ao.AccumulatedFrames == 1, $"Changing the radius resets the AO history ({rig.Ao.AccumulatedFrames})");
        }
        finally
        {
            D3D11Interop.SafeRelease(ref wallTex);
            D3D11Interop.SafeRelease(ref depthTex);
        }
    }

    static void VerifyGBufferHairNormalAndDlssRimBilateralWarp()
    {
        var hr = D3D11Interop.D3D11CreateDevice(
            0, D3D11Interop.D3DDriverTypeWarp, 0, 0, null, 0, D3D11Interop.D3D11SdkVersion,
            out var device, out _, out var context);
        Assertions.Check(hr >= 0 && device != 0 && context != 0, $"DepthLighting GBuffer WARP device created (hr=0x{hr:X8})");
        if (hr < 0 || device == 0 || context == 0)
            return;

        using var pipeline = new PostFxPipeline(device);
        pipeline.Register(new DepthLightingPass());
        using var solidGbuf = new GBufferCaptureResources(device);
        using var hairGbuf = new GBufferCaptureResources(device);

        const int W = 96;
        const int H = 96;
        var view = Matrix4x4.Identity;
        var proj = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3f, (float)W / H, 0.1f, 1000f);

        // Solid background plane at 4.0 m; hair strip on right side (x in [52..72]) at 2.0 m
        var solidDepth = new float[W * H];
        var hairDepth = new float[W * H];
        var solidNorm = new byte[W * H * 4];
        var hairNorm = new byte[W * H * 4];
        var dummy = new byte[W * H * 4];

        for (var y = 0; y < H; y++)
        {
            for (var x = 0; x < W; x++)
            {
                var idx = y * W + x;
                var active = x < (int)(W * 0.67f) && y < (int)(H * 0.67f);
                var sx = active ? (float)x / (W * 0.67f) : 0f;
                solidDepth[idx] = 0.1f / 4.0f;
                var inHair = active && sx > 0.55f && sx < 0.78f;
                hairDepth[idx] = inHair ? (0.1f / 2.0f) : (0.1f / 4.0f);

                // Solid normal varies smoothly horizontally across left half (for DLSS bilinear smoothness), facing +Z on right
                var nx = Math.Clamp((sx - 0.25f) * 1.4f, -0.8f, 0.8f);
                var nz = MathF.Sqrt(MathF.Max(0.05f, 1f - nx * nx));
                var bEnc = (byte)Math.Clamp((nz * 0.5f + 0.5f) * 255f, 0, 255);
                var rEnc = (byte)Math.Clamp((nx * 0.5f + 0.5f) * 255f, 0, 255);
                solidNorm[idx * 4 + 0] = bEnc;
                solidNorm[idx * 4 + 1] = 128;
                solidNorm[idx * 4 + 2] = rEnc;
                solidNorm[idx * 4 + 3] = 255;

                // Hair normal faces +Y/+X (grazing view -> bright rim) with coverage 0.90 where hair sits
                hairNorm[idx * 4 + 0] = 128;
                hairNorm[idx * 4 + 1] = inHair ? (byte)245 : (byte)128;
                hairNorm[idx * 4 + 2] = inHair ? (byte)220 : (byte)128;
                hairNorm[idx * 4 + 3] = inHair ? (byte)230 : (byte)0;

                dummy[idx * 4 + 0] = 128;
                dummy[idx * 4 + 1] = 128;
                dummy[idx * 4 + 2] = 128;
                dummy[idx * 4 + 3] = 255;
            }
        }

        var solidRt0 = CreateBgra8Texture(device, W, H, solidNorm);
        var hairRt0 = CreateBgra8Texture(device, W, H, hairNorm);
        var dummyRt = CreateBgra8Texture(device, W, H, dummy);
        var colorTex = CreateColorTexture(device, W, H, MakeSolidColor(W, H, 180, 180, 180));
        var hairDepthTex = CreateDepthTexture(device, W, H, hairDepth);
        var solidDepthTex = CreateDepthTexture(device, W, H, solidDepth);
        var staging = CreateStagingTexture(device, W, H);

        try
        {
            Assertions.Check(solidGbuf.CopyFrom(context, solidRt0, dummyRt, dummyRt), "Solid GBuffer copied");
            Assertions.Check(hairGbuf.CopyFrom(context, hairRt0, dummyRt, dummyRt), "Hair GBuffer copied");

            var dlScale = new Vector2(0.67f, 0.67f);
            var captures = new PostFxCaptureInputs
            {
                GBufferNormalSrv = solidGbuf.NormalSrv,
                GBufferMaterialSrv = solidGbuf.MaterialSrv,
                GBufferAlbedoSrv = solidGbuf.AlbedoSrv,
                GBufferWidth = solidGbuf.Width,
                GBufferHeight = solidGbuf.Height,
                GBufferScale = dlScale,
                HairGBufferNormalSrv = hairGbuf.NormalSrv,
                HairGBufferMaterialSrv = hairGbuf.MaterialSrv,
                HairGBufferAlbedoSrv = hairGbuf.AlbedoSrv,
                HairGBufferWidth = hairGbuf.Width,
                HairGBufferHeight = hairGbuf.Height,
                HairGBufferScale = dlScale,
            };

            var rimSettings = DepthLightingSettings.Default with
            {
                Enabled = true, AoEnabled = false, RimEnabled = true, RimIntensity = 2.0f,
                RimPower = 2.5f, RimAngleDegrees = 90f, RimColor = Vector3.One,
                DebugView = DepthLightDebugView.RimOnly,
            };
            var built = DepthLightingMath.Build(rimSettings, W, H, 0.1f, 1000f, dlScale, true, true, false, (view, proj));
            var frame = new PostFxFrameData
            {
                Width = W, Height = H, NearPlane = 0.1f, FarPlane = 1000f, DepthScale = dlScale,
                HasDepth = true, ReversedZ = true, CaptureGBuffer = true,
                DepthLightingActive = true, DepthLighting = built,
            };

            Assertions.Check(pipeline.Render(context, colorTex, hairDepthTex, frame, captures, solidDepthTex) && pipeline.Problem == null,
                "DepthLighting DLSS + Hair GBuffer RimOnly renders cleanly");
            var px = ReadBack(context, colorTex, staging, W, H);
            var solidFace = Pixel(px, W, (int)(W * 0.25f), H / 2);
            var hairStrand = Pixel(px, W, (int)(W * 0.66f), H / 2);
            Assertions.Check(hairStrand.R > solidFace.R + 40,
                $"DepthLighting RimOnly picks up grazing hair GBuffer normal ({hairStrand.R}) over solid center ({solidFace.R})");
        }
        finally
        {
            D3D11Interop.SafeRelease(ref staging);
            D3D11Interop.SafeRelease(ref solidDepthTex);
            D3D11Interop.SafeRelease(ref hairDepthTex);
            D3D11Interop.SafeRelease(ref colorTex);
            D3D11Interop.SafeRelease(ref dummyRt);
            D3D11Interop.SafeRelease(ref hairRt0);
            D3D11Interop.SafeRelease(ref solidRt0);
            hairGbuf.Dispose();
            solidGbuf.Dispose();
            pipeline.Dispose();
            D3D11Interop.SafeRelease(ref context);
            D3D11Interop.SafeRelease(ref device);
        }
    }

    /// <summary>A WARP device with the AO pass (and optionally height fog after it), its scenes and its readbacks.</summary>
    private sealed class AoRig : IDisposable
    {
        public readonly int W = 160;
        public readonly int H = 128;
        public nint Device;
        public nint Context;
        public readonly PostFxPipeline Pipeline;
        public readonly AmbientOcclusionPass Ao = new();
        private readonly Matrix4x4 proj;
        private nint staging;

        private AoRig(nint device, nint context, bool withFog, bool withLights)
        {
            Device = device;
            Context = context;
            Pipeline = new PostFxPipeline(device);
            Pipeline.Register(Ao);
            if (withLights)
                Pipeline.Register(new ShaderLightsPass());
            if (withFog)
                Pipeline.Register(new HeightFogPass());
            proj = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3f, (float)W / H, 0.1f, 1000f);
            staging = CreateStagingTexture(device, W, H);
        }

        public static AoRig? Create(string what, bool withFog = false, bool withLights = false)
        {
            var hr = D3D11Interop.D3D11CreateDevice(
                0, D3D11Interop.D3DDriverTypeWarp, 0, 0, null, 0, D3D11Interop.D3D11SdkVersion,
                out var device, out _, out var context);
            Assertions.Check(hr >= 0 && device != 0 && context != 0, $"AO WARP device created for {what} (hr=0x{hr:X8})");
            return hr >= 0 && device != 0 && context != 0 ? new AoRig(device, context, withFog, withLights) : null;
        }

        public Matrix4x4 Projection => proj;

        public ShaderLightsFrameParams Lights(params ShaderLightItem[] lights) => ShaderLightsMath.Build(
            ShaderLightsSettings.Default with { Enabled = true, Lights = [.. lights] },
            (uint)W, (uint)H, 0.1f, 1000f, Vector2.One, Vector2.One, true, true, true, false, (Matrix4x4.Identity, proj));

        public void Dispose()
        {
            Pipeline.Dispose();
            D3D11Interop.SafeRelease(ref staging);
            D3D11Interop.SafeRelease(ref Context);
            D3D11Interop.SafeRelease(ref Device);
        }

        public byte[] Render(float[] depth, DepthLightingSettings s, Vector2? scale = null, byte[]? color = null,
            PostFxCaptureInputs captures = default, float[]? solidDepth = null, bool fog = false, ShaderLightsFrameParams? lights = null)
        {
            var depthTex = CreateDepthTexture(Device, W, H, depth);
            var solidTex = solidDepth != null ? CreateDepthTexture(Device, W, H, solidDepth) : 0;
            try
            {
                return Render(depthTex, s, scale, color, captures, solidTex, fog, lights: lights);
            }
            finally
            {
                D3D11Interop.SafeRelease(ref solidTex);
                D3D11Interop.SafeRelease(ref depthTex);
            }
        }

        public byte[] Render(nint depthTex, DepthLightingSettings s, Vector2? scale = null, byte[]? color = null,
            PostFxCaptureInputs captures = default, nint solidTex = 0, bool fog = false, bool keepHistory = false,
            Matrix4x4? view = null, ShaderLightsFrameParams? lights = null, Matrix4x4? projection = null, bool bypass = false)
        {
            if (!keepHistory)
                Ao.ResetHistory();
            var sc = scale ?? Vector2.One;
            var v = view ?? Matrix4x4.Identity;
            var pr = projection ?? proj;
            var frame = new PostFxFrameData
            {
                Width = (uint)W, Height = (uint)H, NearPlane = 0.1f, FarPlane = 1000f, DepthScale = sc,
                HasDepth = true, ReversedZ = true, View = v, Projection = pr, Bypass = bypass,
                CaptureGBuffer = captures.GBufferNormalSrv != 0,
                AmbientOcclusionActive = true,
                AmbientOcclusion = DepthLightingMath.BuildAo(s with { Enabled = true }, (uint)W, (uint)H, 0.1f, 1000f, sc, true, true, false, (v, pr)),
                HeightFogActive = fog,
                HeightFog = HeightFogMath.Build(HeightFogSettings.Default with { Enabled = true, Density = 0.5f, StartDistance = 0f, NoiseAmount = 0f },
                    0.1f, 1000f, sc, true, true, false, (v, proj), 0f),
                ShaderLightsActive = lights != null,
                ShaderLights = lights ?? default,
            };
            var colorTex = CreateColorTexture(Device, W, H, color ?? MakeSolidColor(W, H, 220, 220, 220));
            try
            {
                var ok = Pipeline.Render(Context, colorTex, depthTex, frame, captures, solidTex != 0 ? solidTex : depthTex);
                Assertions.Check(ok && Pipeline.Problem == null, $"AO WARP renders ({Pipeline.Problem ?? Ao.Problem})");
                return ReadBack(Context, colorTex, staging, W, H);
            }
            finally
            {
                D3D11Interop.SafeRelease(ref colorTex);
            }
        }

        /// <summary>Linear mean of a channel over [x0, x1) x [y0, y1).</summary>
        public float Mean(byte[] rgba, int x0, int x1, int y0, int y1, int ch = 0)
        {
            var sum = 0f;
            var n = 0;
            for (var y = y0; y < y1; y++)
            {
                for (var x = x0; x < x1; x++)
                {
                    sum += MathF.Pow(rgba[(y * W + x) * 4 + ch] / 255f, 2.2f);
                    n++;
                }
            }
            return n > 0 ? sum / n : 0f;
        }

        public float Min(byte[] rgba, int x0, int x1, int y0, int y1)
        {
            var min = 255;
            for (var y = y0; y < y1; y++)
                for (var x = x0; x < x1; x++)
                    min = Math.Min(min, (int)rgba[(y * W + x) * 4]);
            return MathF.Pow(min / 255f, 2.2f);
        }

        private float RayX(float u) => (u * 2f - 1f) / proj.M11;
        private float RayY(float v) => (1f - v * 2f) / proj.M22;

        /// <summary>Two vertical walls meeting in a 90 degree inside corner 2 m away down the screen's centre column, each at
        /// 45 degrees to the view. In the top-left <paramref name="scale"/> of the texture (DLSS); hairStrip puts the
        /// columns in it 3 cm nearer, as hair in front of the corner.</summary>
        public float[] VCorner(float scale, (int From, int To)? hairStrip = null)
        {
            var d = new float[W * H];
            var aw = W * scale;
            var ah = H * scale;
            for (var y = 0; y < H; y++)
            {
                for (var x = 0; x < W; x++)
                {
                    if (x >= MathF.Ceiling(aw) || y >= MathF.Ceiling(ah))
                    {
                        d[y * W + x] = 0.1f / 20f;
                        continue;
                    }
                    var z = 2f / (1f + MathF.Abs(RayX((x + 0.5f) / aw)));
                    if (hairStrip is { } hs && x >= hs.From && x < hs.To)
                        z -= 0.03f;
                    d[y * W + x] = 0.1f / z;
                }
            }
            return d;
        }

        public float[] FlatWallWithSky(float z, int skyFromX)
        {
            var d = new float[W * H];
            for (var y = 0; y < H; y++)
                for (var x = 0; x < W; x++)
                    d[y * W + x] = x >= skyFromX ? 0f : 0.1f / z;
            return d;
        }

        /// <summary>A wall facing the camera with a full-height bar over columns 72 to 87, <paramref name="gap"/> in front of it.</summary>
        public float[] WallWithBar(float z, float gap)
        {
            var d = new float[W * H];
            for (var y = 0; y < H; y++)
                for (var x = 0; x < W; x++)
                    d[y * W + x] = 0.1f / (x >= 72 && x < 88 ? z - gap : z);
            return d;
        }

        /// <summary>The plane through (0, 0, -<paramref name="z"/>) with view-space normal <paramref name="n"/>.</summary>
        public float[] TiltedPlane(Vector3 n, float z)
        {
            var d = new float[W * H];
            for (var y = 0; y < H; y++)
            {
                for (var x = 0; x < W; x++)
                {
                    var rx = RayX((x + 0.5f) / W);
                    var ry = RayY((y + 0.5f) / H);
                    var depth = z * n.Z / (n.Z - n.X * rx - n.Y * ry);
                    d[y * W + x] = 0.1f / depth;
                }
            }
            return d;
        }

        public GBufferSet GBuffer(Func<int, Vector3> normalAtColumn, Func<int, byte> albedoAtColumn, Vector2? scale = null,
            Func<int, Vector3>? hairNormalAtColumn = null, Func<int, byte>? hairAlbedoAtColumn = null) =>
            new(this, normalAtColumn, albedoAtColumn, scale ?? Vector2.One, hairNormalAtColumn, hairAlbedoAtColumn);
    }

    /// <summary>RT0 normals and RT2 albedo per texel column (view = world here), copied into a G-Buffer capture; optionally a
    /// hair G-Buffer with its own normals.</summary>
    private sealed class GBufferSet : IDisposable
    {
        private readonly GBufferCaptureResources gbuf;
        private readonly GBufferCaptureResources? hairGbuf;
        private nint rt0, rt1, rt2, hairRt0, hairRt2;
        public PostFxCaptureInputs Captures { get; }

        public GBufferSet(AoRig rig, Func<int, Vector3> normalAtColumn, Func<int, byte> albedoAtColumn, Vector2 scale,
            Func<int, Vector3>? hairNormalAtColumn, Func<int, byte>? hairAlbedoAtColumn)
        {
            var w = rig.W;
            var h = rig.H;
            var mat = new byte[w * h * 4];
            var alb = new byte[w * h * 4];
            for (var y = 0; y < h; y++)
            {
                for (var x = 0; x < w; x++)
                {
                    var i = (y * w + x) * 4;
                    mat[i + 0] = mat[i + 1] = mat[i + 2] = 128;
                    mat[i + 3] = 255;
                    alb[i + 0] = alb[i + 1] = alb[i + 2] = albedoAtColumn(x);
                    alb[i + 3] = 255;
                }
            }
            rt0 = CreateBgra8Texture(rig.Device, w, h, Normals(w, h, normalAtColumn));
            rt1 = CreateBgra8Texture(rig.Device, w, h, mat);
            rt2 = CreateBgra8Texture(rig.Device, w, h, alb);
            gbuf = new GBufferCaptureResources(rig.Device);
            Assertions.Check(gbuf.CopyFrom(rig.Context, rt0, rt1, rt2), "AO test G-Buffer copied");
            if (hairNormalAtColumn != null)
            {
                hairRt0 = CreateBgra8Texture(rig.Device, w, h, Normals(w, h, hairNormalAtColumn));
                if (hairAlbedoAtColumn != null)
                {
                    var hairAlb = new byte[w * h * 4];
                    for (var y = 0; y < h; y++)
                    {
                        for (var x = 0; x < w; x++)
                        {
                            var i = (y * w + x) * 4;
                            hairAlb[i + 0] = hairAlb[i + 1] = hairAlb[i + 2] = hairAlbedoAtColumn(x);
                            hairAlb[i + 3] = 255;
                        }
                    }
                    hairRt2 = CreateBgra8Texture(rig.Device, w, h, hairAlb);
                }
                hairGbuf = new GBufferCaptureResources(rig.Device);
                Assertions.Check(hairGbuf.CopyFrom(rig.Context, hairRt0, rt1, hairRt2 != 0 ? hairRt2 : rt2), "AO test hair G-Buffer copied");
            }
            Captures = new PostFxCaptureInputs
            {
                GBufferNormalSrv = gbuf.NormalSrv,
                GBufferMaterialSrv = gbuf.MaterialSrv,
                GBufferAlbedoSrv = gbuf.AlbedoSrv,
                GBufferWidth = gbuf.Width,
                GBufferHeight = gbuf.Height,
                GBufferScale = scale,
                HairGBufferNormalSrv = hairGbuf?.NormalSrv ?? 0,
                HairGBufferMaterialSrv = hairGbuf?.MaterialSrv ?? 0,
                HairGBufferAlbedoSrv = hairGbuf?.AlbedoSrv ?? 0,
                HairGBufferWidth = hairGbuf?.Width ?? 0,
                HairGBufferHeight = hairGbuf?.Height ?? 0,
                HairGBufferScale = scale,
            };
        }

        private static byte[] Normals(int w, int h, Func<int, Vector3> normalAtColumn)
        {
            var nrm = new byte[w * h * 4];
            for (var y = 0; y < h; y++)
            {
                for (var x = 0; x < w; x++)
                {
                    var i = (y * w + x) * 4;
                    var n = normalAtColumn(x);
                    nrm[i + 0] = (byte)Math.Clamp(MathF.Round((n.Z * 0.5f + 0.5f) * 255f), 0, 255);
                    nrm[i + 1] = (byte)Math.Clamp(MathF.Round((n.Y * 0.5f + 0.5f) * 255f), 0, 255);
                    nrm[i + 2] = (byte)Math.Clamp(MathF.Round((n.X * 0.5f + 0.5f) * 255f), 0, 255);
                    nrm[i + 3] = 128;
                }
            }
            return nrm;
        }

        public void Dispose()
        {
            hairGbuf?.Dispose();
            gbuf.Dispose();
            D3D11Interop.SafeRelease(ref hairRt2);
            D3D11Interop.SafeRelease(ref hairRt0);
            D3D11Interop.SafeRelease(ref rt2);
            D3D11Interop.SafeRelease(ref rt1);
            D3D11Interop.SafeRelease(ref rt0);
        }
    }

    private static nint CreateBgra8Texture(nint device, int width, int height, byte[] bgra)
    {
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1,
            Format = D3D11Interop.DxgiFormatB8G8R8A8Unorm,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindShaderResource,
        };
        fixed (byte* pData = bgra)
        {
            var init = new D3D11Interop.D3D11SubresourceData { SysMem = (nint)pData, SysMemPitch = (uint)(width * 4) };
            var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, &init, out var tex);
            if (hr < 0) throw new InvalidOperationException($"CreateBgra8Texture failed: 0x{hr:X8}");
            return tex;
        }
    }

    private static (byte R, byte G, byte B) Pixel(byte[] rgba, int w, int x, int y)
    {
        var i = (y * w + x) * 4;
        return (rgba[i], rgba[i + 1], rgba[i + 2]);
    }

    private static byte[] MakeSolidColor(int w, int h, byte r, byte g, byte b)
    {
        var data = new byte[w * h * 4];
        for (var i = 0; i < data.Length; i += 4)
        {
            data[i + 0] = r;
            data[i + 1] = g;
            data[i + 2] = b;
            data[i + 3] = 255;
        }
        return data;
    }

    private static float[] MakeCornerAndCylinderDepth(int w, int h, float scaleX, float scaleY)
    {
        var d = new float[w * h];
        var halfX = w * scaleX * 0.5f;
        var halfY = h * scaleY * 0.5f;
        var maxY = h * scaleY;
        var cylCenterX = w * scaleX * 0.75f;
        var cylR = w * scaleX * 0.16f;

        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                float zMeters = 20.0f;
                if (x <= w * scaleX && y <= maxY)
                {
                    if (x < halfX)
                    {
                        // Flat vertical wall on top, shallow floor meeting at halfY
                        if (y <= halfY)
                            zMeters = 2.0f;
                        else
                        {
                            var t = (y - halfY) / MathF.Max(1f, maxY - halfY);
                            zMeters = MathF.Max(0.8f, 2.0f - t * 0.9f);
                        }
                    }
                    else
                    {
                        // Vertical cylinder for rim normal curvature
                        var dx = (x - cylCenterX) / MathF.Max(1f, cylR);
                        if (MathF.Abs(dx) < 0.96f)
                            zMeters = 2.5f - 0.6f * MathF.Sqrt(MathF.Max(0f, 1f - dx * dx));
                        else
                            zMeters = 20.0f;
                    }
                }
                d[y * w + x] = 0.1f / zMeters;
            }
        }
        return d;
    }

    private static nint CreateColorTexture(nint device, int width, int height, byte[] rgba)
    {
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1,
            Format = D3D11Interop.DxgiFormatR8G8B8A8Unorm,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindRenderTarget | D3D11Interop.D3D11BindShaderResource,
        };
        fixed (byte* pData = rgba)
        {
            var init = new D3D11Interop.D3D11SubresourceData { SysMem = (nint)pData, SysMemPitch = (uint)(width * 4) };
            var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, &init, out var tex);
            if (hr < 0) throw new InvalidOperationException($"CreateColorTexture failed: 0x{hr:X8}");
            return tex;
        }
    }

    private static nint CreateDepthTexture(nint device, int width, int height, float[] rawDepth)
    {
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1,
            Format = D3D11Interop.DxgiFormatR32Typeless,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindShaderResource,
        };
        fixed (float* pData = rawDepth)
        {
            var init = new D3D11Interop.D3D11SubresourceData { SysMem = (nint)pData, SysMemPitch = (uint)(width * 4) };
            var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, &init, out var tex);
            if (hr < 0) throw new InvalidOperationException($"CreateDepthTexture failed: 0x{hr:X8}");
            return tex;
        }
    }

    private static nint CreateStagingTexture(nint device, int width, int height)
    {
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1,
            Format = D3D11Interop.DxgiFormatR8G8B8A8Unorm,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = D3D11Interop.D3D11UsageStaging, CpuAccessFlags = D3D11Interop.D3D11CpuAccessRead,
        };
        var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, null, out var tex);
        if (hr < 0) throw new InvalidOperationException($"CreateStagingTexture failed: 0x{hr:X8}");
        return tex;
    }

    private static byte[] ReadBack(nint context, nint colorTex, nint stagingTex, int width, int height)
    {
        D3D11Interop.ContextCopyResource(context, stagingTex, colorTex);
        var hr = D3D11Interop.ContextMap(context, stagingTex, 0, D3D11Interop.D3D11MapRead, 0, out var mapped);
        if (hr < 0) throw new InvalidOperationException($"Map failed: 0x{hr:X8}");
        try
        {
            var output = new byte[width * height * 4];
            var srcBase = (byte*)mapped.Data;
            for (var y = 0; y < height; y++)
                System.Runtime.InteropServices.Marshal.Copy((nint)(srcBase + y * mapped.RowPitch), output, y * width * 4, width * 4);
            return output;
        }
        finally
        {
            D3D11Interop.ContextUnmap(context, stagingTex, 0);
        }
    }
}
