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
        Scenarios.Run(VerifyAoConvexSurfacesWarp);
        Scenarios.Run(VerifyAoMovingCreaseWarp);
        Scenarios.Run(VerifyAoDitheredHairWarp);
        Scenarios.Run(VerifyAoAtGameScaleWarp);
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
                    new EffectView(W, H, 0.1f, 1000f, Vector2.One, true, true, false, (view, proj)));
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
                    new EffectView(W, H, 0.1f, 1000f, Vector2.One, true, true, false, (view, proj)));
                Assertions.Check(pipeline.Render(context, colorTex, depthTex, baseFrame with { DepthLighting = rimParams }),
                    "DepthLighting WARP RimOnly renders");
                var outRim = ReadBack(context, colorTex, staging, W, H);
                var cylCenterX = W * 3 / 4;
                var cylCenter = Pixel(outRim, W, cylCenterX, H / 2);
                var cylSide = Pixel(outRim, W, cylCenterX + 18, H / 2);
                var cylEdge = Pixel(outRim, W, cylCenterX + 23, H / 2);
                Assertions.Check(cylSide.B <= 2,
                    $"DepthLighting WARP leaves the curved cylinder dark away from its outline ({cylSide.B})");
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

    /// <summary>Convex surfaces never occlude themselves: a ball on a floor, smooth, drawn as a mesh with smooth normals, and
    /// with normal-mapped normals, keeps its open side white at the defaults and at Contact; the floor at the contact darkens.</summary>
    static void VerifyAoConvexSurfacesWarp()
    {
        using var rig = AoRig.Create("convex");
        if (rig == null)
            return;
        var studio = DepthLightingSettings.Default with { DebugView = DepthLightDebugView.AOOnly };
        var contact = DepthLightingPresets.Apply(DepthLightingSettings.Default, "Contact")! with { DebugView = DepthLightDebugView.AOOnly };
        foreach (var (name, facets, bump) in new[] { ("smooth", 0, 0f), ("mesh", 9, 0f), ("normal-mapped", 0, 25f) })
        {
            var (depth, normal, onBall) = rig.BallOnFloor(2f, 0.5f, facets, bump);
            using var gb = rig.GBufferPx((x, y) => normal[y * rig.W + x], 200);
            bool Open(int x, int y) => onBall[y * rig.W + x] && normal[y * rig.W + x] is { Z: > 0.4f, Y: > 0.15f };
            // The floor just in front of where the ball rests: the lowest ball texels of the centre columns, 1 to 3 below.
            bool Contact(int x, int y)
            {
                if (onBall[y * rig.W + x] || Math.Abs(x - rig.W / 2) > 6)
                    return false;
                for (var k = 1; k <= 3; k++)
                    if (y - k >= 0 && onBall[(y - k) * rig.W + x])
                        return true;
                return false;
            }
            foreach (var (label, s) in new[] { ("default", studio), ("Contact", contact) })
            {
                var px = rig.Render(depth, s, captures: gb.Captures);
                var open = rig.Stats(px, Open);
                var floor = rig.Stats(px, Contact);
                Assertions.Check(open.Mean >= 0.97f && open.P5 >= 0.93f && floor.Mean < 0.85f,
                    $"A {name} ball at {label} doesn't shadow itself (open side mean {open.Mean:F3}, p5 {open.P5:F3}, {open.Count} px) and darkens the floor it rests on ({floor.Mean:F3})");
            }
        }
    }

    /// <summary>A crease moving across the screen with the camera still (an animated actor): the AO at the crease changes
    /// little from frame to frame and leaves no dark trail behind it.</summary>
    static void VerifyAoMovingCreaseWarp()
    {
        using var rig = AoRig.Create("moving crease");
        if (rig == null)
            return;
        var s = DepthLightingSettings.Default with { DebugView = DepthLightDebugView.AOOnly };
        var depthTex = CreateDepthTexture(rig.Device, rig.W, rig.H, rig.VCorner(1f));
        try
        {
            foreach (var speed in new[] { 0f, 1f, 3f })
            {
                rig.Ao.ResetHistory();
                var frames = new List<byte[]>();
                var shifts = new List<int>();
                const int count = 16;
                for (var f = 0; f < count; f++)
                {
                    var shift = (int)(-12f + speed * f);
                    var frameTex = CreateDepthTexture(rig.Device, rig.W, rig.H, rig.VCorner(1f, shiftPx: shift));
                    D3D11Interop.ContextCopyResource(rig.Context, depthTex, frameTex);
                    D3D11Interop.SafeRelease(ref frameTex);
                    frames.Add(rig.Render(depthTex, s, keepHistory: true));
                    shifts.Add(shift);
                }
                var kept = rig.Ao.AccumulatedFrames;
                static float Lin(byte b) => MathF.Pow(b / 255f, 2.2f);

                // Per pixel, at the same place on the moving crease (its line and 2 px either side), frame to frame.
                var change = 0f;
                var n = 0;
                for (var f = 8; f < count; f++)
                {
                    for (var k = -2; k <= 2; k++)
                    {
                        var x1 = 80 + shifts[f] + k;
                        var x0 = 80 + shifts[f - 1] + k;
                        for (var y = 40; y < 88; y++)
                        {
                            change += MathF.Abs(Lin(frames[f][(y * rig.W + x1) * 4]) - Lin(frames[f - 1][(y * rig.W + x0) * 4]));
                            n++;
                        }
                    }
                }
                change /= n;

                // Against a fresh frame of the last position: the crease reads about the same (no lag), and behind it (where
                // it came from, past 3 px) the wall is no darker (no trail).
                var last = frames[^1];
                var fresh = rig.Render(depthTex, s);
                var c = 80 + shifts[^1];
                var crease = rig.Mean(last, c - 1, c + 1, 40, 88);
                var freshCrease = rig.Mean(fresh, c - 1, c + 1, 40, 88);
                var ghost = 0f;
                for (var x = c - 16; x <= c - 4; x++)
                    ghost = MathF.Max(ghost, rig.Mean(fresh, x, x + 1, 40, 88) - rig.Mean(last, x, x + 1, 40, 88));
                // Reported, not held to 3 px: without motion vectors the whole AO falloff around the crease lags by a
                // frame or two, so the field reads up to a few hundredths dark far behind the line itself.
                var trail = Enumerable.Range(1, 16).Where(k => rig.Mean(fresh, c - k, c - k + 1, 40, 88) - rig.Mean(last, c - k, c - k + 1, 40, 88) > 0.02f).DefaultIfEmpty(0).Max();
                Assertions.Check(change < (speed == 0f ? 0.01f : 0.03f) && ghost < 0.045f && Math.Abs(crease - freshCrease) < 0.06f && kept == count,
                    $"A crease moving {speed} px a frame keeps its AO steady (mean per-pixel change {change:F4} a frame; crease {crease:F3}, fresh frame {freshCrease:F3}) with no trail behind it (largest darkening past 3 px {ghost:F3}, over 0.02 to {trail} px); history kept {kept} frames");
            }
        }
        finally
        {
            D3D11Interop.SafeRelease(ref depthTex);
        }
    }

    /// <summary>Hair drawn as a dither pattern of strands over a flat wall gets no speckle from the holes between them.</summary>
    static void VerifyAoDitheredHairWarp()
    {
        using var rig = AoRig.Create("dithered hair");
        if (rig == null)
            return;
        var s = DepthLightingSettings.Default with { DebugView = DepthLightDebugView.AOOnly };
        bool Patch(int x, int y) => x >= 48 && x < 112 && y >= 32 && y < 96;
        foreach (var threshold in new[] { 8, 12, 4 })
        {
            var (hairDepth, solid) = rig.DitheredHairOnWall(2f, threshold);
            bool Strand(int x, int y) => Patch(x, y) && hairDepth[y * rig.W + x] != solid[y * rig.W + x];
            bool Hole(int x, int y) => Patch(x, y) && hairDepth[y * rig.W + x] == solid[y * rig.W + x];
            void Check(string how, byte[] px)
            {
                var strands = rig.Stats(px, Strand);
                var holes = rig.Stats(px, Hole);
                var all = rig.Stats(px, Patch);
                // Sparse hair (a quarter of the texels) leaves holes with fewer than three hair sides: they stay the wall
                // behind, shadowed by the strands, so only the strands are held to it there.
                var holesOk = threshold < 8 || (all.Std < 0.06f && holes.Mean >= 0.85f);
                Assertions.Check(strands.Mean >= 0.9f && strands.P5 >= 0.8f && holesOk,
                    $"Dithered hair ({threshold}/16 coverage) over a wall has no AO speckle {how} (strands mean {strands.Mean:F3}, p5 {strands.P5:F3}; holes mean {holes.Mean:F3}; whole patch std {all.Std:F3})");
            }
            using (var gb = rig.GBufferPx((_, _) => Vector3.UnitZ, 200, (_, _) => Vector3.UnitZ))
                Check("with a hair G-Buffer", rig.Render(hairDepth, s, captures: gb.Captures, solidDepth: solid));
            Check("from depth alone", rig.Render(hairDepth, s, solidDepth: solid));
        }
    }

    /// <summary>At a game-like pixel scale (960x768, so the radius spans hundreds of pixels): a torso with a normal-mapped
    /// G-Buffer doesn't shadow itself; a groove and an armpit moving under a still camera hold steady and stay near what a
    /// still, accumulated frame gives, and an arm sweeping over the torso leaves no trail; a wall base has no blotches that change from frame to frame. WARP's single frames
    /// are far less noisy than the game's, so the flicker numbers here are a floor, not the game's figures.</summary>
    static void VerifyAoAtGameScaleWarp()
    {
        using var rig = AoRig.Create("game scale", w: 960, h: 768);
        if (rig == null)
            return;
        var studio = DepthLightingSettings.Default with { DebugView = DepthLightDebugView.AOOnly };
        var contact = DepthLightingPresets.Apply(DepthLightingSettings.Default, "Contact")! with { DebugView = DepthLightDebugView.AOOnly };
        (float, float, float, float) torso = (0f, -1.2f, 0.14f, 0.4f);

        // 1. A torso (r 14 cm, 1.2 m away) whose G-Buffer normals a normal map tilts by up to 25 degrees in patches.
        foreach (var tilt in new[] { 0f, 25f })
        {
            var (depth, normal, id) = rig.Cylinders(-0.9f, 3f, tilt, 0f, 0f, torso);
            using var gb = rig.GBufferPx((x, y) => normal[y * rig.W + x], 200);
            bool Front(int x, int y) => id[y * rig.W + x] == 3 && Math.Abs(x - rig.W / 2) < 40 && Math.Abs(y - rig.H / 2) < 150;
            foreach (var (label, s) in new[] { ("default", studio), ("Contact", contact) })
            {
                var open = rig.Stats(rig.Render(depth, s, captures: gb.Captures), Front);
                Assertions.Check(open.Mean >= 0.99f && open.P5 >= 0.97f,
                    $"A torso with {tilt} degree normal-map tilt at {label} doesn't shadow itself (front mean {open.Mean:F3}, p5 {open.P5:F3})");
            }
        }

        // 1b. At 12 cm a depth texel spans 0.18 mm at the front. Check out to the curved sides, where
        // a fixed cutoff on the depth normal's length used to put a dark band across the open surface.
        var (closeDepth, closeNormals, _) = rig.Cylinders(-0.9f, 3f, 0f, 0f, 0f, (0f, -0.26f, 0.14f, 0.4f));
        using (var gb = rig.GBufferPx((x, y) => closeNormals[y * rig.W + x], 200))
        {
            var close = rig.Render(closeDepth, studio, captures: gb.Captures);
            var openMin = rig.Min(close, 80, rig.W - 80, 240, rig.H - 240);
            Assertions.Check(openMin > 0.97f, $"A close-up torso has no self-shadow band (minimum visibility {openMin:F3})");
        }
        var touching = rig.Cylinders(-0.9f, 3f, 0f, 0f, 0f, (-0.075f, -0.195f, 0.075f, 0.2f), (0.075f, -0.195f, 0.075f, 0.2f));
        var closeGroove = rig.Mean(rig.Render(touching.Depth, studio), rig.W / 2 - 3, rig.W / 2 + 3, 240, rig.H - 240);
        Assertions.Check(closeGroove < 0.45f, $"Touching surfaces still cast a close-up contact shadow (visibility {closeGroove:F3})");

        var tex = CreateDepthTexture(rig.Device, rig.W, rig.H, new float[rig.W * rig.H]);
        try
        {
            void Show(float[] d)
            {
                var t = CreateDepthTexture(rig.Device, rig.W, rig.H, d);
                D3D11Interop.ContextCopyResource(rig.Context, tex, t);
                D3D11Interop.SafeRelease(ref t);
            }
            static float Lin(byte b) => MathF.Pow(b / 255f, 2.2f);

            // 2. Two thighs touching, moving 3 px a frame sideways: per pixel at the same place on the groove.
            var pxWorld = 2f * 1.2f / (rig.Projection.M11 * rig.W);
            rig.Ao.ResetHistory();
            var frames = new List<byte[]>();
            var shifts = new List<int>();
            for (var f = 0; f < 12; f++)
            {
                var sh = 3 * f - 15;
                var dx = sh * pxWorld;
                Show(rig.Cylinders(-0.9f, 3f, 0f, 0f, 0f, (-0.075f + dx, -1.2f, 0.075f, 0.2f), (0.075f + dx, -1.2f, 0.075f, 0.2f)).Depth);
                frames.Add(rig.Render(tex, studio, keepHistory: true));
                shifts.Add(sh);
            }
            var change = 0f;
            var n = 0;
            for (var f = 4; f < frames.Count; f++)
            {
                for (var k = -3; k <= 3; k++)
                {
                    for (var y = rig.H / 2 - 100; y < rig.H / 2 + 100; y++)
                    {
                        change += MathF.Abs(Lin(frames[f][(y * rig.W + rig.W / 2 + shifts[f] + k) * 4]) - Lin(frames[f - 1][(y * rig.W + rig.W / 2 + shifts[f - 1] + k) * 4]));
                        n++;
                    }
                }
            }
            var groove = rig.Mean(frames[^1], rig.W / 2 + shifts[^1] - 3, rig.W / 2 + shifts[^1] + 4, rig.H / 2 - 100, rig.H / 2 + 100);
            Assertions.Check(change / n < 0.01f && groove < 0.45f,
                $"A groove moving 3 px a frame holds steady (mean per-pixel change {change / n:F4} a frame) and dark ({groove:F3})");

            // 3. An armpit (an arm 1 cm from the torso, the skin normal-mapped with patches and grain): the skin sliding
            // under the pixels 2 px a frame, then the arm swinging in 1.5 mm a frame. Torso and arm pixels near the gap
            // that show the same object in both frames, 2 px from any edge.
            var x0 = rig.W / 2 + (int)(0.12f / 1.2f * rig.Projection.M11 * rig.W / 2);
            var x1 = rig.W / 2 + (int)(0.17f / 1.2f * rig.Projection.M11 * rig.W / 2);
            (float Mean, float P95) Change(byte[] a, byte[] b, int[] idA, int[] idB)
            {
                var d = new List<float>();
                for (var y = rig.H / 2 - 100; y < rig.H / 2 + 100; y += 2)
                {
                    for (var x = x0; x < x1; x++)
                    {
                        var same = true;
                        for (var k = -2; k <= 2; k++)
                            same &= idA[y * rig.W + x + k] == idB[y * rig.W + x] && idB[y * rig.W + x + k] == idB[y * rig.W + x];
                        if (same)
                            d.Add(MathF.Abs(Lin(a[(y * rig.W + x) * 4]) - Lin(b[(y * rig.W + x) * 4])));
                    }
                }
                d.Sort();
                return (d.Average(), d[(int)(d.Count * 0.95f)]);
            }
            var (still, stillN, _) = rig.Cylinders(-0.9f, 3f, 25f, 0f, 15f, torso, (0.195f, -1.2f, 0.045f, 0.35f));
            rig.Ao.ResetHistory();
            Show(still);
            byte[] reference = [];
            using (var gbStill = rig.GBufferPx((x, y) => stillN[y * rig.W + x], 200))
                for (var f = 0; f < 16; f++)
                    reference = rig.Render(tex, studio, captures: gbStill.Captures, keepHistory: true);
            var armpitStill = rig.Mean(reference, x0, x1, rig.H / 2 - 100, rig.H / 2 + 100);
            foreach (var what in new[] { "the skin sliding", "the arm moving" })
            {
                rig.Ao.ResetHistory();
                frames.Clear();
                var ids = new List<int[]>();
                for (var f = 0; f < 12; f++)
                {
                    var slide = what == "the skin sliding" ? 2f * f : 0f;
                    var armX = what == "the arm moving" ? 0.195f + 0.0015f * (f - 11) : 0.195f;
                    var (d, nrm, id) = rig.Cylinders(-0.9f, 3f, 25f, slide, 15f, torso, (armX, -1.2f, 0.045f, 0.35f));
                    ids.Add(id);
                    Show(d);
                    using var gb = rig.GBufferPx((x, y) => nrm[y * rig.W + x], 200);
                    frames.Add(rig.Render(tex, studio, captures: gb.Captures, keepHistory: true));
                }
                var sum = 0f;
                var p95 = 0f;
                for (var f = 6; f < 12; f++)
                {
                    var c = Change(frames[f], frames[f - 1], ids[f], ids[f - 1]);
                    sum += c.Mean;
                    p95 = MathF.Max(p95, c.P95);
                }
                var armpit = rig.Mean(frames[^1], x0, x1, rig.H / 2 - 100, rig.H / 2 + 100);
                Assertions.Check(sum / 6f < 0.02f && p95 < 0.05f && Math.Abs(armpit - armpitStill) < 0.05f,
                    $"An armpit with {what} holds steady (mean per-pixel change {sum / 6f:F3} a frame, worst p95 {p95:F3}) near the still result ({armpit:F3} vs {armpitStill:F3})");
            }

            // 4. An arm hanging 2 mm in front of the torso (its silhouette a 4% depth step over the torso) sweeping across it
            // 3 px a frame. Against a fresh frame of where it ends, per column: how far behind its trailing edge (torso it
            // uncovered) and inside its leading edge (arm over torso it covered) the result still differs by over 0.02.
            // Behind it the arm's broad contact shadow on the still torso lags by a frame or so (no motion vectors), so
            // that side is held to its size (main's temporal: 0.045 at most past 3 px, 0.016 inside), not to 3 px.
            var pxArm = 2f * 1.02f / (rig.Projection.M11 * rig.W);
            rig.Ao.ResetHistory();
            byte[] swept = [];
            int[] sweptId = [];
            for (var f = 0; f < 16; f++)
            {
                var (d, _, id) = rig.Cylinders(-0.9f, 3f, 0f, 0f, 0f, torso, (-0.06f + 3 * f * pxArm, -1.018f, 0.04f, 0.3f));
                Show(d);
                swept = rig.Render(tex, studio, keepHistory: true);
                sweptId = id;
            }
            var freshSwept = rig.Render(tex, studio);
            var row = (rig.H / 2) * rig.W;
            var left = Enumerable.Range(0, rig.W).First(x => sweptId[row + x] == 4);
            var right = Enumerable.Range(0, rig.W).Last(x => sweptId[row + x] == 4);
            float ColumnDiff(int x) => MathF.Abs(rig.Mean(swept, x, x + 1, rig.H / 2 - 80, rig.H / 2 + 80) - rig.Mean(freshSwept, x, x + 1, rig.H / 2 - 80, rig.H / 2 + 80));
            var behind = Enumerable.Range(1, 12).Where(k => ColumnDiff(left - k) > 0.02f).DefaultIfEmpty(0).Max();
            var inside = Enumerable.Range(0, 12).Where(k => ColumnDiff(right - k) > 0.02f).DefaultIfEmpty(-1).Max() + 1;
            var worstBehind = Enumerable.Range(4, 9).Max(k => ColumnDiff(left - k));
            var worstInside = Enumerable.Range(3, 9).Max(k => ColumnDiff(right - k));
            Assertions.Check(inside <= 3 && worstBehind < 0.04f && worstInside < 0.012f,
                $"An arm sweeping over the torso leaves no trail beyond a frame of lag (over 0.02 off a fresh frame for {behind} px behind it and {inside} px inside its leading edge; past 3 px at most {worstBehind:F3} behind, {worstInside:F3} inside)");

            // 5. The wall base (the floor meets the wall 3 m away) left of the torso, Balanced: the spread of 16 px block
            // means along it is the geometry's (the same on every frame and after accumulating), not noise blotches.
            Show(rig.Cylinders(-0.9f, 3f, 0f, 0f, 0f, torso).Depth);
            var baseRow = (int)((1f + 0.9f / 3f * rig.Projection.M22) / 2f * rig.H);
            float BlockSpread(byte[] px)
            {
                var means = new List<float>();
                for (var bx = 16; bx + 16 <= rig.W / 2 - 120; bx += 16)
                    means.Add(rig.Mean(px, bx, bx + 16, baseRow - 8, baseRow));
                var m = means.Average();
                return MathF.Sqrt(means.Select(v => (v - m) * (v - m)).Average());
            }
            rig.Ao.ResetHistory();
            var spreads = new List<float>();
            for (var f = 0; f < 8; f++)
                spreads.Add(BlockSpread(rig.Render(tex, studio, keepHistory: true)));
            Assertions.Check(spreads.Max() - spreads.Min() < 0.003f,
                $"A wall base has no blotches that change from frame to frame (block spread {spreads.Min():F4} to {spreads.Max():F4} over 8 frames)");
        }
        finally
        {
            D3D11Interop.SafeRelease(ref tex);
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

        // In the 64x64 active depth rectangle, a face at 1 m and a hair strip at 2 m sit in front of a 4 m wall.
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
                // A 2 cm eye socket. Above it, a steep continuous plane (linear in reciprocal depth).
                var faceZ = x is >= 17 and <= 22 ? 1.02f : 1f;
                solidDepth[idx] = x > 28 ? 0.1f / 4f
                    : y < 16 ? 0.1f * (1f - 0.06f * (x - 16)) : 0.1f / faceZ;
                var inHair = active && sx > 0.55f && sx < 0.78f && (y < 40 || (x + y) % 2 == 0);
                hairDepth[idx] = inHair ? 0.1f / 2f : solidDepth[idx];

                // The same grazing normal on the eye, outline and just behind it. The wall under the hair faces the camera.
                solidNorm[idx * 4 + 0] = x < 32 ? (byte)128 : (byte)255;
                solidNorm[idx * 4 + 1] = 128;
                solidNorm[idx * 4 + 2] = x < 32 ? (byte)255 : (byte)128;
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
            var built = DepthLightingMath.Build(rimSettings, new EffectView(W, H, 0.1f, 1000f, dlScale, true, true, false, (view, proj)));
            var frame = new PostFxFrameData
            {
                Width = W, Height = H, NearPlane = 0.1f, FarPlane = 1000f, DepthScale = dlScale,
                HasDepth = true, ReversedZ = true, CaptureGBuffer = true,
                DepthLightingActive = true, DepthLighting = built,
            };

            Assertions.Check(pipeline.Render(context, colorTex, hairDepthTex, frame, captures, solidDepthTex) && pipeline.Problem == null,
                "DepthLighting DLSS + Hair GBuffer RimOnly renders cleanly");
            var px = ReadBack(context, colorTex, staging, W, H);
            var eyelid = Pixel(px, W, 24, 48).R;
            var slope = Pixel(px, W, 24, 12).R;
            var outline = Pixel(px, W, 42, 48).R;
            var behind = Pixel(px, W, 44, 48).R;
            Assertions.Check(eyelid <= 2 && slope <= 2 && behind <= 2 && outline > 100,
                $"DepthLighting lights only the near outline ({outline}), leaving eyelid ({eyelid}), slope ({slope}) and wall ({behind}) dark");
            var hairEdge = Pixel(px, W, 74, 48).R;
            var hairMiddle = Pixel(px, W, 63, 48).R;
            var dither = Pixel(px, W, 63, 72).R;
            Assertions.Check(hairEdge > 40 && hairMiddle <= 2 && dither <= 2,
                $"DepthLighting picks up the hair GBuffer at the silhouette ({hairEdge}), leaving solid ({hairMiddle}) and dithered ({dither}) interiors dark");

            D3D11Interop.SafeRelease(ref colorTex);
            colorTex = CreateColorTexture(device, W, H, MakeSolidColor(W, H, 80, 80, 80));
            built.DebugView = (uint)DepthLightDebugView.Final;
            Assertions.Check(pipeline.Render(context, colorTex, hairDepthTex, frame with { DepthLighting = built }, captures, solidDepthTex),
                "DepthLighting DLSS rim composite renders");
            var final = ReadBack(context, colorTex, staging, W, H);
            Assertions.Check(Math.Abs(Pixel(final, W, 24, 48).R - 80) <= 1 && Pixel(final, W, 42, 48).R > 120,
                "DepthLighting final image preserves the eyelid colour while brightening the outline");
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
        public readonly int W;
        public readonly int H;
        public nint Device;
        public nint Context;
        public readonly PostFxPipeline Pipeline;
        public readonly AmbientOcclusionPass Ao = new();
        private readonly Matrix4x4 proj;
        private nint staging;

        private AoRig(nint device, nint context, bool withFog, bool withLights, int w, int h)
        {
            W = w;
            H = h;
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

        public static AoRig? Create(string what, bool withFog = false, bool withLights = false, int w = 160, int h = 128)
        {
            var hr = D3D11Interop.D3D11CreateDevice(
                0, D3D11Interop.D3DDriverTypeWarp, 0, 0, null, 0, D3D11Interop.D3D11SdkVersion,
                out var device, out _, out var context);
            Assertions.Check(hr >= 0 && device != 0 && context != 0, $"AO WARP device created for {what} (hr=0x{hr:X8})");
            return hr >= 0 && device != 0 && context != 0 ? new AoRig(device, context, withFog, withLights, w, h) : null;
        }

        public Matrix4x4 Projection => proj;

        public ShaderLightsFrameParams Lights(params ShaderLightItem[] lights) => ShaderLightsMath.Build(
            ShaderLightsSettings.Default with { Enabled = true, Lights = [.. lights] },
            new EffectView((uint)W, (uint)H, 0.1f, 1000f, Vector2.One, true, true, false, (Matrix4x4.Identity, proj)), Vector2.One, true);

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
                AmbientOcclusion = DepthLightingMath.BuildAo(s with { Enabled = true }, new EffectView((uint)W, (uint)H, 0.1f, 1000f, sc, true, true, false, (v, pr))),
                HeightFogActive = fog,
                HeightFog = HeightFogMath.Build(HeightFogSettings.Default with { Enabled = true, Density = 0.5f, StartDistance = 0f, NoiseAmount = 0f },
                    new EffectView((uint)W, (uint)H, 0.1f, 1000f, sc, true, true, false, (v, proj)), 0f),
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
        public float[] VCorner(float scale, (int From, int To)? hairStrip = null, float shiftPx = 0f)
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
                    var z = 2f / (1f + MathF.Abs(RayX((x + 0.5f - shiftPx) / aw)));
                    if (hairStrip is { } hs && x >= hs.From && x < hs.To)
                        z -= 0.03f;
                    d[y * W + x] = 0.1f / z;
                }
            }
            return d;
        }

        /// <summary>A ball resting on a floor, the camera level with it: centre (0, -0.15, -<paramref name="dist"/>), radius
        /// <paramref name="r"/>, floor at its bottom. <paramref name="facets"/> above 0 draws the ball as a mesh (the
        /// circumscribed polyhedron of that many latitude bands) while the normals stay smooth, as a G-Buffer's do; the
        /// normals are bent by up to <paramref name="bumpDeg"/> degrees of a normal map.</summary>
        public (float[] Depth, Vector3[] Normal, bool[] OnBall) BallOnFloor(float dist, float r, int facets, float bumpDeg)
        {
            var c = new Vector3(0f, -0.15f, -dist);
            var floorY = c.Y - r;
            var planes = new List<Vector3>();
            for (var i = 0; i < facets; i++)
            {
                var lat = MathF.PI * ((i + 0.5f) / facets - 0.5f);
                var bands = 2 * facets;
                for (var j = 0; j < bands; j++)
                {
                    var lon = 2f * MathF.PI * (j + 0.5f * (i % 2)) / bands;
                    planes.Add(new Vector3(MathF.Cos(lat) * MathF.Cos(lon), MathF.Sin(lat), MathF.Cos(lat) * MathF.Sin(lon)));
                }
            }
            if (facets > 0)
            {
                planes.Add(Vector3.UnitY);
                planes.Add(-Vector3.UnitY);
            }
            var depth = new float[W * H];
            var normal = new Vector3[W * H];
            var onBall = new bool[W * H];
            var bumpScale = MathF.Tan(bumpDeg * MathF.PI / 180f);
            for (var y = 0; y < H; y++)
            {
                for (var x = 0; x < W; x++)
                {
                    var d = new Vector3(RayX((x + 0.5f) / W), RayY((y + 0.5f) / H), -1f);
                    var t = float.MaxValue;
                    if (facets <= 0)
                    {
                        var a = d.LengthSquared();
                        var b = Vector3.Dot(d, c);
                        var disc = b * b - a * (c.LengthSquared() - r * r);
                        if (disc >= 0f)
                            t = (b - MathF.Sqrt(disc)) / a;
                    }
                    else
                    {
                        float enter = 0f, exit = float.MaxValue;
                        foreach (var u in planes)
                        {
                            var du = Vector3.Dot(d, u);
                            var lim = (r + Vector3.Dot(c, u)) / du;
                            if (du < 0f) enter = MathF.Max(enter, lim);
                            else if (du > 0f) exit = MathF.Min(exit, lim);
                        }
                        if (enter > 0f && enter <= exit)
                            t = enter;
                    }
                    var ball = t < float.MaxValue && t * d.Y >= floorY;
                    var i = y * W + x;
                    if (ball)
                    {
                        var n = Vector3.Normalize(t * d - c);
                        if (bumpScale > 0f)
                        {
                            // Coherent patches, as a normal map's muscle and fold detail.
                            var u = (x + 0.5f) / W;
                            var v = (y + 0.5f) / H;
                            var bump = new Vector3(MathF.Sin(MathF.Tau * (12f * u + 5f * v)), MathF.Sin(MathF.Tau * (9f * v - 4f * u) + 1f), 0f);
                            n = Vector3.Normalize(n + bumpScale * bump);
                        }
                        depth[i] = 0.1f / t;
                        normal[i] = n;
                        onBall[i] = true;
                    }
                    else if (d.Y < 0f)
                    {
                        depth[i] = 0.1f / (floorY / d.Y);
                        normal[i] = Vector3.UnitY;
                    }
                    else
                    {
                        depth[i] = 0f;
                        normal[i] = Vector3.Zero;
                    }
                }
            }
            return (depth, normal, onBall);
        }

        /// <summary>Upright cylinders (x, z of the axis, radius, top y) standing on a floor at <paramref name="floorY"/> in
        /// front of a wall at z = -<paramref name="wallDist"/>, the camera at the origin looking down -z. Normals are smooth;
        /// <paramref name="tiltDeg"/> bends the cylinders' by a normal map of coherent patches (about 12 across the screen),
        /// moved <paramref name="patternShiftPx"/> to the right (skin sliding under a still pixel); <paramref name="grainDeg"/> adds
        /// per-texel grain of up to that many degrees.
        /// Object ids: 0 sky, 1 floor, 2 wall, 3 + i cylinder i.</summary>
        public (float[] Depth, Vector3[] Normal, int[] Id) Cylinders(float floorY, float wallDist, float tiltDeg, float patternShiftPx, float grainDeg,
            params (float X, float Z, float R, float Top)[] cyl)
        {
            var depth = new float[W * H];
            var normal = new Vector3[W * H];
            var id = new int[W * H];
            var tilt = MathF.Tan(tiltDeg * MathF.PI / 180f);
            for (var y = 0; y < H; y++)
            {
                for (var x = 0; x < W; x++)
                {
                    var u = (x + 0.5f) / W;
                    var v = (y + 0.5f) / H;
                    var d = new Vector3(RayX(u), RayY(v), -1f);
                    var best = wallDist;
                    var n = Vector3.UnitZ;
                    var hit = 2;
                    if (d.Y < 0f && floorY / d.Y < best)
                    {
                        best = floorY / d.Y;
                        n = Vector3.UnitY;
                        hit = 1;
                    }
                    for (var i = 0; i < cyl.Length; i++)
                    {
                        var (cx, cz, r, top) = cyl[i];
                        var a = d.X * d.X + d.Z * d.Z;
                        var b = d.X * cx + d.Z * cz;
                        var disc = b * b - a * (cx * cx + cz * cz - r * r);
                        if (disc < 0f)
                            continue;
                        var t = (b - MathF.Sqrt(disc)) / a;
                        var py = t * d.Y;
                        if (t <= 0f || t >= best || py < floorY || py > top)
                            continue;
                        best = t;
                        n = Vector3.Normalize(new Vector3(t * d.X - cx, 0f, t * d.Z - cz));
                        if (tilt > 0f)
                        {
                            var pu = u - patternShiftPx / W;
                            var ta = MathF.Sin(MathF.Tau * (12f * pu + 5f * v));
                            var tb = MathF.Sin(MathF.Tau * (9f * v - 4f * pu) + 1f);
                            n = Vector3.Normalize(n + tilt * (ta * Vector3.Normalize(new Vector3(-n.Z, 0f, n.X)) + tb * Vector3.UnitY));
                        }
                        if (grainDeg > 0f)
                        {
                            // Per-texel grain (pores), moving with the pattern.
                            var gx = x - (int)patternShiftPx;
                            var ha = MathF.Sin(gx * 12.9898f + y * 78.233f) * 43758.5453f;
                            var hb = MathF.Sin(gx * 39.3468f + y * 11.135f) * 24634.6345f;
                            var g = MathF.Tan(grainDeg * MathF.PI / 180f) * 2f;
                            n = Vector3.Normalize(n + g * ((ha - MathF.Floor(ha) - 0.5f) * Vector3.Normalize(new Vector3(-n.Z, 0f, n.X)) + (hb - MathF.Floor(hb) - 0.5f) * Vector3.UnitY));
                        }
                        hit = 3 + i;
                    }
                    var k = y * W + x;
                    depth[k] = 0.1f / best;
                    normal[k] = n;
                    id[k] = hit;
                }
            }
            return (depth, normal, id);
        }

        /// <summary>A wall facing the camera at <paramref name="z"/> with a patch of dithered hair 3 cm in front of it over
        /// columns 40 to 119 and rows 24 to 103: hair-inclusive depth is the hair layer on a 4x4 ordered-dither pattern
        /// (<paramref name="threshold"/> of 16 texels; 8 is a checkerboard) and the wall in the holes, as the game draws
        /// hair strands.</summary>
        public (float[] HairDepth, float[] SolidDepth) DitheredHairOnWall(float z, int threshold = 8)
        {
            int[] bayer = [0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5];
            var hairDepth = new float[W * H];
            var solid = new float[W * H];
            for (var y = 0; y < H; y++)
            {
                for (var x = 0; x < W; x++)
                {
                    var i = y * W + x;
                    solid[i] = 0.1f / z;
                    var inPatch = x >= 40 && x < 120 && y >= 24 && y < 104;
                    hairDepth[i] = inPatch && bayer[(y % 4) * 4 + x % 4] < threshold ? 0.1f / (z - 0.03f) : solid[i];
                }
            }
            return (hairDepth, solid);
        }

        /// <summary>Linear mean and standard deviation of the red channel over the pixels <paramref name="pick"/> accepts.</summary>
        public (float Mean, float Std, float P5, int Count) Stats(byte[] rgba, Func<int, int, bool> pick)
        {
            var values = new List<float>();
            for (var y = 0; y < H; y++)
                for (var x = 0; x < W; x++)
                    if (pick(x, y))
                        values.Add(MathF.Pow(rgba[(y * W + x) * 4] / 255f, 2.2f));
            if (values.Count == 0)
                return (0f, 0f, 0f, 0);
            var mean = values.Average();
            var std = MathF.Sqrt(values.Select(v => (v - mean) * (v - mean)).Average());
            values.Sort();
            return (mean, std, values[(int)(values.Count * 0.05f)], values.Count);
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
            new(this, (x, _) => normalAtColumn(x), albedoAtColumn, scale ?? Vector2.One,
                hairNormalAtColumn != null ? (x, _) => hairNormalAtColumn(x) : null, hairAlbedoAtColumn);

        /// <summary>A G-Buffer with a normal per pixel (and per pixel for the hair capture too).</summary>
        public GBufferSet GBufferPx(Func<int, int, Vector3> normalAt, byte albedo, Func<int, int, Vector3>? hairNormalAt = null) =>
            new(this, normalAt, _ => albedo, Vector2.One, hairNormalAt, null);
    }

    /// <summary>RT0 normals and RT2 albedo per texel column (view = world here), copied into a G-Buffer capture; optionally a
    /// hair G-Buffer with its own normals.</summary>
    private sealed class GBufferSet : IDisposable
    {
        private readonly GBufferCaptureResources gbuf;
        private readonly GBufferCaptureResources? hairGbuf;
        private nint rt0, rt1, rt2, hairRt0, hairRt2;
        public PostFxCaptureInputs Captures { get; }

        public GBufferSet(AoRig rig, Func<int, int, Vector3> normalAt, Func<int, byte> albedoAtColumn, Vector2 scale,
            Func<int, int, Vector3>? hairNormalAt, Func<int, byte>? hairAlbedoAtColumn)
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
            rt0 = CreateBgra8Texture(rig.Device, w, h, Normals(w, h, normalAt));
            rt1 = CreateBgra8Texture(rig.Device, w, h, mat);
            rt2 = CreateBgra8Texture(rig.Device, w, h, alb);
            gbuf = new GBufferCaptureResources(rig.Device);
            Assertions.Check(gbuf.CopyFrom(rig.Context, rt0, rt1, rt2), "AO test G-Buffer copied");
            if (hairNormalAt != null)
            {
                hairRt0 = CreateBgra8Texture(rig.Device, w, h, Normals(w, h, hairNormalAt));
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

        private static byte[] Normals(int w, int h, Func<int, int, Vector3> normalAt)
        {
            var nrm = new byte[w * h * 4];
            for (var y = 0; y < h; y++)
            {
                for (var x = 0; x < w; x++)
                {
                    var i = (y * w + x) * 4;
                    var n = normalAt(x, y);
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
