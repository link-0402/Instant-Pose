using System.Numerics;
using InstantPose.Game;
using InstantPose.Graphics;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// Real D3D11 WARP GPU verification of <see cref="DropShadowPass"/> inside <see cref="PostFxPipeline"/>: a near subject block inside one box
/// in front of a far wall casts an offset shadow onto the wall only; the floor cut, an object outside every box, an object nearer than the
/// subject, the Matte view, zero boxes, DLSS 0.67x sub-rect depth and a chain with the Depth Backdrop.
/// </summary>
internal static unsafe class DropShadowGpuScenarios
{
    const int W = 128;
    const int H = 96;
    const float Near = 0.1f;
    const float Far = 1000f;
    const float WallDepth = 10f;
    const float SubjectDepth = 4f;
    const float NearDepth = 2f;

    // Screen-uv rectangles (x0, y0, x1, y1) of the synthetic scene.
    static readonly Vector4 Subject = new(0.35f, 0.25f, 0.50f, 0.65f);
    static readonly Vector4 Other = new(0.08f, 0.25f, 0.20f, 0.65f);
    static readonly Vector4 Nearer = new(0.53f, 0.25f, 0.66f, 0.36f);
    const float FloorV = 0.55f;

    static readonly Vector2 SubjectPx = new(0.42f, 0.40f);
    static readonly Vector2 SubjectBelowFloorPx = new(0.42f, 0.62f);
    static readonly Vector2 ShadowWallPx = new(0.57f, 0.46f);
    static readonly Vector2 BelowFloorShadowPx = new(0.57f, 0.60f);
    static readonly Vector2 OtherShadowPx = new(0.28f, 0.45f);
    static readonly Vector2 OtherPx = new(0.14f, 0.45f);
    static readonly Vector2 NearerPx = new(0.60f, 0.30f);
    static readonly Vector2 FarWallPx = new(0.85f, 0.80f);

    public static void Run()
    {
        Scenarios.Run(VerifyDropShadowKeyOffsetGatesMatteAndDlssWarp);
        Scenarios.Run(VerifyOutlineCrispSoftAndDlssWarp);
    }

    // The outline scene: one block 2 m away (output px x 51..76, y 34..61) in front of a wall at 10 m, nothing else.
    static readonly Vector4 Block = new(0.40f, 0.35f, 0.60f, 0.65f);
    const int BlockLeft = 51, BlockRight = 76, BlockTop = 34, BlockBottom = 61, MidX = 63, MidY = 47;
    const float BlockDepth = 2f;
    const float OutlinePx = 12f;

    static void VerifyOutlineCrispSoftAndDlssWarp()
    {
        var hr = D3D11Interop.D3D11CreateDevice(
            0, D3D11Interop.D3DDriverTypeWarp, 0, 0, null, 0, D3D11Interop.D3D11SdkVersion,
            out var device, out _, out var context);
        Assertions.Check(hr >= 0 && device != 0 && context != 0, $"DropShadow outline WARP device created (hr=0x{hr:X8})");
        if (hr < 0 || device == 0 || context == 0)
            return;

        var pipeline = new PostFxPipeline(device);
        pipeline.Register(new DropShadowPass());
        var depthTex = CreateDepthTexture(device, W, H, MakeBlockDepth(1f));
        var dlssDepthTex = CreateDepthTexture(device, W, H, MakeBlockDepth(0.67f));
        var staging = CreateStagingTexture(device, W, H);
        nint colorTex = 0;
        try
        {
            var proj = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3f, (float)W / H, Near, Far);
            var view = Matrix4x4.CreateLookAt(Vector3.Zero, -Vector3.UnitZ, Vector3.UnitY);
            var camera = (view, proj);
            var basis = HeightFogMath.Build(HeightFogSettings.Default with { Enabled = true }, new EffectView(W, H, Near, Far, Vector2.One,
                hasDepth: true, reversedZ: true, isOrtho: false, camera: camera), timeSeconds: 0f);
            var a = HeightFogMath.ReconstructWorldPos(new Vector2(Block.X, Block.Y), BlockDepth, basis);
            var b = HeightFogMath.ReconstructWorldPos(new Vector2(Block.Z, Block.W), BlockDepth, basis);
            var grow = new Vector3(0.05f, 0.05f, 0.3f);
            var subjects = default(DropShadowSubjects);
            subjects.Add(Vector3.Min(a, b) - grow, Vector3.Max(a, b) + grow, -100f);

            // 12 output px at the block's depth; black, opaque, no offset, no softness: a sticker outline.
            var outlineMeters = OutlinePx / (proj.M22 * H / (2f * BlockDepth));
            var sticker = DropShadowSettings.Default with
            {
                Enabled = true, Opacity = 1f, DistanceMeters = 0f, SoftnessMeters = 0f, OutlineMeters = outlineMeters, FloorOffsetMeters = 0f,
            };
            PostFxFrameData Frame(DropShadowSettings s, float scale) => new()
            {
                Width = W, Height = H, NearPlane = Near, FarPlane = Far,
                DepthScale = new Vector2(scale), HasDepth = true, ReversedZ = true,
                View = view, Projection = proj,
                DropShadowActive = true,
                DropShadow = DropShadowMath.Build(s, subjects, W, H, Near, Far, new Vector2(scale), hasDepth: true, reversedZ: true, isOrtho: false, camera: camera),
            };
            var input = MakeSolidColor(W, H, 200, 200, 200);
            byte[] RenderWith(in PostFxFrameData frame, nint depth, out bool ok)
            {
                D3D11Interop.SafeRelease(ref colorTex);
                colorTex = CreateColorTexture(device, W, H, input);
                ok = pipeline.Render(context, colorTex, depth, frame) && pipeline.Problem == null;
                return ReadBack(context, colorTex, staging, W, H);
            }
            static bool Black((byte R, byte G, byte B) c) => c.R <= 3 && c.G <= 3 && c.B <= 3;
            var grey = ((byte)200, (byte)200, (byte)200);
            // Pixels d px outside the block on each side, through its middle.
            static (int X, int Y)[] Ring(int d) => [(BlockLeft - d, MidY), (BlockRight + d, MidY), (MidX, BlockTop - d), (MidX, BlockBottom + d)];

            var built = Frame(sticker, 1f).DropShadow;
            Assertions.Check(MathF.Abs(built.DilateSigmaPx - OutlinePx / 4f) < 0.01f && (built.Flags & (uint)DropShadowFlags.OutlineRemapComposite) != 0,
                $"DropShadow outline WARP builds a crisp {OutlinePx} px outline (sigma {built.DilateSigmaPx} half-res px)");

            // 1. Crisp: fully coloured 4 px out on all four sides, untouched at W + 6, the subject untouched, and a hard edge between W - 3 and W + 3.
            var crisp = RenderWith(Frame(sticker, 1f), depthTex, out var ok);
            Assertions.Check(ok, $"DropShadow outline WARP renders cleanly ({pipeline.Problem})");
            foreach (var (x, y) in Ring(4))
                Assertions.Check(Black(PxAt(crisp, x, y)), $"DropShadow outline WARP: 4 px out at ({x}, {y}) is fully the shadow colour ({PxAt(crisp, x, y)})");
            foreach (var (x, y) in Ring((int)OutlinePx + 6))
                Assertions.Check(Same(PxAt(crisp, x, y), grey), $"DropShadow outline WARP: W + 6 px out at ({x}, {y}) is unchanged ({PxAt(crisp, x, y)})");
            Assertions.Check(Same(PxAt(crisp, MidX, MidY), grey) && Same(PxAt(crisp, BlockLeft, MidY), grey) && Same(PxAt(crisp, BlockRight, MidY), grey),
                $"DropShadow outline WARP leaves the subject unchanged up to its edge ({PxAt(crisp, MidX, MidY)}, {PxAt(crisp, BlockLeft, MidY)}, {PxAt(crisp, BlockRight, MidY)})");
            foreach (var (x, y) in Ring((int)OutlinePx - 3))
                Assertions.Check(Black(PxAt(crisp, x, y)), $"DropShadow outline WARP: W - 3 px out at ({x}, {y}) is fully coloured ({PxAt(crisp, x, y)})");
            foreach (var (x, y) in Ring((int)OutlinePx + 3))
                Assertions.Check(Same(PxAt(crisp, x, y), grey), $"DropShadow outline WARP: W + 3 px out at ({x}, {y}) is unchanged ({PxAt(crisp, x, y)})");

            // 2. Soft: the outline under a soft blur falls off monotonically past W, dark near the block and gone well past W.
            var soft = RenderWith(Frame(sticker with { SoftnessMeters = 0.1f }, 1f), depthTex, out ok);
            var ramp = Enumerable.Range(4, 21).Select(d => (int)PxAt(soft, BlockRight + d, MidY).R).ToArray();
            var monotonic = ramp.Zip(ramp.Skip(1)).All(pair => pair.Second >= pair.First - 1);
            Assertions.Check(ok && monotonic && ramp[0] < 60 && ramp[^1] > 190,
                $"DropShadow outline WARP soft: coverage falls off monotonically past W ({string.Join(",", ramp)})");

            // 3. DLSS 0.67x sub-rect depth: the crisp outline still rings the block on all four sides.
            var dlss = RenderWith(Frame(sticker, 0.67f), dlssDepthTex, out ok);
            Assertions.Check(ok && Same(PxAt(dlss, MidX, MidY), grey), $"DropShadow outline WARP DLSS 0.67x renders, the subject unchanged ({PxAt(dlss, MidX, MidY)})");
            foreach (var (x, y) in Ring(4))
                Assertions.Check(Black(PxAt(dlss, x, y)), $"DropShadow outline WARP DLSS 0.67x: 4 px out at ({x}, {y}) is fully coloured ({PxAt(dlss, x, y)})");
            foreach (var (x, y) in Ring((int)OutlinePx + 6))
                Assertions.Check(Same(PxAt(dlss, x, y), grey), $"DropShadow outline WARP DLSS 0.67x: W + 6 px out at ({x}, {y}) is unchanged ({PxAt(dlss, x, y)})");
        }
        finally
        {
            D3D11Interop.SafeRelease(ref colorTex);
            D3D11Interop.SafeRelease(ref staging);
            D3D11Interop.SafeRelease(ref dlssDepthTex);
            D3D11Interop.SafeRelease(ref depthTex);
            pipeline.Dispose();
            D3D11Interop.SafeRelease(ref context);
            D3D11Interop.SafeRelease(ref device);
        }
    }

    static (byte R, byte G, byte B) PxAt(byte[] rgba, int x, int y)
    {
        var i = (Math.Clamp(y, 0, H - 1) * W + Math.Clamp(x, 0, W - 1)) * 4;
        return (rgba[i], rgba[i + 1], rgba[i + 2]);
    }

    // The outline scene's reversed-Z depth: the block at 2 m, the wall at 10 m; at a DLSS scale in the top-left sub-rect, sky outside it.
    static float[] MakeBlockDepth(float scale)
    {
        var d = new float[W * H];
        for (var y = 0; y < H; y++)
        {
            for (var x = 0; x < W; x++)
            {
                var u = (x + 0.5f) / (W * scale);
                var v = (y + 0.5f) / (H * scale);
                d[y * W + x] = u > 1f || v > 1f ? 0f : Near / (Inside(Block, u, v) ? BlockDepth : WallDepth);
            }
        }
        return d;
    }

    static void VerifyDropShadowKeyOffsetGatesMatteAndDlssWarp()
    {
        var hr = D3D11Interop.D3D11CreateDevice(
            0, D3D11Interop.D3DDriverTypeWarp, 0, 0, null, 0, D3D11Interop.D3D11SdkVersion,
            out var device, out _, out var context);
        Assertions.Check(hr >= 0 && device != 0 && context != 0, $"DropShadow WARP device created (hr=0x{hr:X8})");
        if (hr < 0 || device == 0 || context == 0)
            return;

        var pipeline = new PostFxPipeline(device);
        pipeline.Register(new DropShadowPass());
        var chained = new PostFxPipeline(device);
        chained.Register(new DepthBackdropPass());
        chained.Register(new DropShadowPass());
        var depthTex = CreateDepthTexture(device, W, H, MakeDepth(1f));
        var dlssDepthTex = CreateDepthTexture(device, W, H, MakeDepth(0.67f));
        var staging = CreateStagingTexture(device, W, H);
        nint colorTex = 0;
        try
        {
            var proj = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3f, (float)W / H, Near, Far);
            var view = Matrix4x4.CreateLookAt(Vector3.Zero, -Vector3.UnitZ, Vector3.UnitY);
            var camera = (view, proj);

            // The subject's box from Height Fog's own reconstruction of the block's corners, so a failure points at the shader.
            var basis = HeightFogMath.Build(HeightFogSettings.Default with { Enabled = true }, new EffectView(W, H, Near, Far, Vector2.One,
                hasDepth: true, reversedZ: true, isOrtho: false, camera: camera), timeSeconds: 0f);
            var a = HeightFogMath.ReconstructWorldPos(new Vector2(Subject.X, Subject.Y), SubjectDepth, basis);
            var b = HeightFogMath.ReconstructWorldPos(new Vector2(Subject.Z, Subject.W), SubjectDepth, basis);
            var floorY = HeightFogMath.ReconstructWorldPos(new Vector2(0.42f, FloorV), SubjectDepth, basis).Y;
            var grow = new Vector3(0.05f, 0.05f, 0.3f);
            var subjects = default(DropShadowSubjects);
            subjects.Add(Vector3.Min(a, b) - grow, Vector3.Max(a, b) + grow, floorY);

            // About 15 px to the right at the subject's depth; sharp, black, 80 %.
            var settings = DropShadowSettings.Default with
            {
                Enabled = true,
                Opacity = 0.8f,
                AngleDegrees = 0f,
                DistanceMeters = 0.72f,
                SoftnessMeters = 0.01f,
                FloorOffsetMeters = 0f,
            };
            DropShadowFrameParams Params(DropShadowSettings s, in DropShadowSubjects subj, float scale) =>
                DropShadowMath.Build(s, subj, W, H, Near, Far, new Vector2(scale), hasDepth: true, reversedZ: true, isOrtho: false, camera: camera);
            PostFxFrameData Frame(DropShadowFrameParams p, float scale) => new()
            {
                Width = W, Height = H, NearPlane = Near, FarPlane = Far,
                DepthScale = new Vector2(scale), HasDepth = true, ReversedZ = true,
                View = view, Projection = proj,
                DropShadowActive = true, DropShadow = p,
            };
            var built = Params(settings, subjects, 1f);
            Assertions.Check(built.BoxCount == 1 && MathF.Abs(built.OffsetUv.X * W - 15f) < 0.5f,
                $"DropShadow WARP scene builds one box and a 15 px offset ({built.OffsetUv.X * W} px)");

            var input = MakeSolidColor(W, H, 200, 200, 200);
            byte[] RenderWith(PostFxPipeline p, in PostFxFrameData frame, nint depth, out bool ok, byte[]? colour = null)
            {
                D3D11Interop.SafeRelease(ref colorTex);
                colorTex = CreateColorTexture(device, W, H, colour ?? input);
                ok = p.Render(context, colorTex, depth, frame) && p.Problem == null;
                return ReadBack(context, colorTex, staging, W, H);
            }

            // 1. Final view.
            var final = RenderWith(pipeline, Frame(built, 1f), depthTex, out var ok);
            Assertions.Check(ok && pipeline.LastActivePassCount == 1, $"DropShadow WARP renders cleanly ({pipeline.Problem})");
            var src = (R: (byte)200, G: (byte)200, B: (byte)200);
            Assertions.Check(Same(Px(final, SubjectPx), src), $"DropShadow WARP leaves the subject unchanged ({Px(final, SubjectPx)})");
            var shadowed = Px(final, ShadowWallPx);
            Assertions.Check(shadowed.R < 140 && shadowed.R == shadowed.G && shadowed.G == shadowed.B,
                $"DropShadow WARP darkens the wall at the offset toward black ({shadowed})");
            Assertions.Check(Same(Px(final, FarWallPx), src), $"DropShadow WARP leaves the wall far from the offset unchanged ({Px(final, FarWallPx)})");
            Assertions.Check(Same(Px(final, BelowFloorShadowPx), src),
                $"DropShadow WARP: the subject below the floor casts no shadow ({Px(final, BelowFloorShadowPx)})");
            Assertions.Check(Same(Px(final, OtherShadowPx), src) && Same(Px(final, OtherPx), src),
                $"DropShadow WARP: an object outside every box neither casts nor is shadowed ({Px(final, OtherShadowPx)}, {Px(final, OtherPx)})");
            Assertions.Check(Same(Px(final, NearerPx), src),
                $"DropShadow WARP: only behind the subject keeps the shadow off a nearer object ({Px(final, NearerPx)})");

            // 2. Without "only behind the subject" the nearer object takes the shadow too.
            var anywhere = RenderWith(pipeline, Frame(Params(settings with { BehindSubjectOnly = false }, subjects, 1f), 1f), depthTex, out ok);
            Assertions.Check(ok && Px(anywhere, NearerPx).R < 140, $"DropShadow WARP shadows the nearer object when not gated ({Px(anywhere, NearerPx)})");

            // 2b. Softness blurs the edge: a wall pixel 3 px past the sharp shadow's right edge turns partly dark, lighter than the core.
            var soft = RenderWith(pipeline, Frame(Params(settings with { SoftnessMeters = 0.2f }, subjects, 1f), 1f), depthTex, out ok);
            var pastEdge = new Vector2((Subject.Z * W + 15f + 3.5f) / W, ShadowWallPx.Y);
            Assertions.Check(ok && Same(Px(final, pastEdge), src) && Px(soft, pastEdge).R < 195 && Px(soft, pastEdge).R > Px(soft, ShadowWallPx).R + 20,
                $"DropShadow WARP softness feathers the edge (sharp {Px(final, pastEdge)}, soft {Px(soft, pastEdge)}, soft core {Px(soft, ShadowWallPx)})");

            // Outline 0 is the path from before the outline: these are the exact values that build rendered (WARP, 2026-12-18).
            Assertions.Check(Px(final, ShadowWallPx) == (96, 96, 96) && Px(soft, pastEdge) == (185, 185, 185) && Px(soft, ShadowWallPx) == (111, 111, 111),
                $"DropShadow WARP with outline 0 renders exactly as before the outline ({Px(final, ShadowWallPx)}, {Px(soft, pastEdge)}, {Px(soft, ShadowWallPx)})");

            // 2c. A second box around the other object makes it cast too (box index 1).
            var two = subjects;
            var oa = HeightFogMath.ReconstructWorldPos(new Vector2(Other.X, Other.Y), SubjectDepth, basis);
            var ob = HeightFogMath.ReconstructWorldPos(new Vector2(Other.Z, Other.W), SubjectDepth, basis);
            two.Add(Vector3.Min(oa, ob) - grow, Vector3.Max(oa, ob) + grow, floorY);
            var both = RenderWith(pipeline, Frame(Params(settings, two, 1f), 1f), depthTex, out ok);
            Assertions.Check(ok && Px(both, OtherShadowPx).R < 140 && Same(Px(both, OtherPx), src) && Px(both, ShadowWallPx).R < 140,
                $"DropShadow WARP second box casts as well ({Px(both, OtherShadowPx)}, other {Px(both, OtherPx)}, first {Px(both, ShadowWallPx)})");

            // 3. Matte view.
            var matte = RenderWith(pipeline, Frame(Params(settings with { DebugView = DropShadowDebugView.Matte }, subjects, 1f), 1f), depthTex, out ok);
            Assertions.Check(ok && Px(matte, SubjectPx).R > 240, $"DropShadow WARP matte shows the subject ({Px(matte, SubjectPx)})");
            Assertions.Check(Px(matte, SubjectBelowFloorPx).R < 10 && Px(matte, OtherPx).R < 10 && Px(matte, FarWallPx).R < 10 && Px(matte, NearerPx).R < 10,
                $"DropShadow WARP matte leaves out the floor cut, the other object, the wall and the nearer object " +
                $"({Px(matte, SubjectBelowFloorPx)}, {Px(matte, OtherPx)}, {Px(matte, FarWallPx)}, {Px(matte, NearerPx)})");

            // 4. Zero boxes: the pass doesn't run and the image is untouched.
            var empty = RenderWith(pipeline, Frame(Params(settings, default, 1f), 1f), depthTex, out ok);
            Assertions.Check(ok && pipeline.LastActivePassCount == 0 && empty.AsSpan().SequenceEqual(input),
                "DropShadow WARP with zero boxes doesn't run and leaves the image unchanged");

            // 5. DLSS 0.67x sub-rect depth gives the same picture.
            var dlss = RenderWith(pipeline, Frame(Params(settings, subjects, 0.67f), 0.67f), dlssDepthTex, out ok);
            Assertions.Check(ok, $"DropShadow WARP DLSS 0.67x renders ({pipeline.Problem})");
            foreach (var at in new[] { SubjectPx, ShadowWallPx, FarWallPx, BelowFloorShadowPx, OtherShadowPx, OtherPx, NearerPx })
                Assertions.Check(Near3(Px(dlss, at), Px(final, at), 8),
                    $"DropShadow WARP DLSS 0.67x matches at ({at.X:F2}, {at.Y:F2}): {Px(dlss, at)} vs {Px(final, at)}");

            // 5b. DLSS 0.5x: the upscaled colour's silhouette reaches one depth texel (2 px) past the depth's. The last subject pixel on the
            // shadow side has wall depth there, so a 1 px closing would shadow it; the 2 px closing (one depth texel) keeps it unchanged.
            var halfDepthTex = CreateDepthTexture(device, W, H, MakeDepth(0.5f, subjectRightTrimPx: 2f));
            try
            {
                var colour = MakeSolidColor(W, H, 200, 200, 200);
                for (var y = (int)(Subject.Y * H); y < (int)(Subject.W * H); y++)
                    for (var x = (int)(Subject.X * W); x < (int)(Subject.Z * W); x++)
                        (colour[(y * W + x) * 4], colour[(y * W + x) * 4 + 1], colour[(y * W + x) * 4 + 2]) = ((byte)120, (byte)200, (byte)60);
                var half = RenderWith(pipeline, Frame(Params(settings, subjects, 0.5f), 0.5f), halfDepthTex, out ok, colour);
                var edgePx = new Vector2((Subject.Z * W - 0.5f) / W, ShadowWallPx.Y);
                Assertions.Check(ok && Same(Px(half, edgePx), ((byte)120, (byte)200, (byte)60)) && Px(half, ShadowWallPx).R < 140,
                    $"DropShadow WARP DLSS 0.5x: no dark rim on the subject's silhouette edge ({Px(half, edgePx)}; wall {Px(half, ShadowWallPx)})");
            }
            finally
            {
                D3D11Interop.SafeRelease(ref halfDepthTex);
            }

            // 6. Chained after the Depth Backdrop (a solid blue behind 7 m): both run with no pipeline problem and the shadow lands on the backdrop.
            var backdrop = BackdropMath.Build(
                BackdropSettings.Default with { Enabled = true, Mode = BackdropMode.Solid, TopColor = new Vector3(0.2f, 0.4f, 0.8f), CutoffMeters = 7f, FeatherMeters = 0.05f },
                new EffectView(W, H, Near, Far, Vector2.One, hasDepth: true, reversedZ: true, isOrtho: false, (view, Matrix4x4.Identity)));
            var chainFrame = Frame(built, 1f) with { BackdropActive = true, Backdrop = backdrop };
            var chain = RenderWith(chained, chainFrame, depthTex, out ok);
            var blue = Px(chain, FarWallPx);
            var blueShadow = Px(chain, ShadowWallPx);
            Assertions.Check(ok && chained.LastActivePassCount == 2 && chained.Problem == null,
                $"DropShadow WARP chained with the backdrop renders with no pipeline problem ({chained.Problem})");
            Assertions.Check(blue.B > blue.R + 40 && blueShadow.B < blue.B - 40,
                $"DropShadow WARP chained: the shadow darkens the backdrop ({blueShadow} vs {blue})");
            Assertions.Check(blueShadow == (25, 49, 98) && blue == (51, 102, 204),
                $"DropShadow WARP chained with outline 0 renders exactly as before the outline ({blueShadow}, {blue})");
        }
        finally
        {
            D3D11Interop.SafeRelease(ref colorTex);
            D3D11Interop.SafeRelease(ref staging);
            D3D11Interop.SafeRelease(ref dlssDepthTex);
            D3D11Interop.SafeRelease(ref depthTex);
            chained.Dispose();
            pipeline.Dispose();
            D3D11Interop.SafeRelease(ref context);
            D3D11Interop.SafeRelease(ref device);
        }
    }

    static bool Same((byte R, byte G, byte B) a, (byte R, byte G, byte B) b) => Near3(a, b, 3);

    static bool Near3((byte R, byte G, byte B) a, (byte R, byte G, byte B) b, int tolerance) =>
        Math.Abs(a.R - b.R) <= tolerance && Math.Abs(a.G - b.G) <= tolerance && Math.Abs(a.B - b.B) <= tolerance;

    static (byte R, byte G, byte B) Px(byte[] rgba, Vector2 uv)
    {
        var x = Math.Clamp((int)(uv.X * W), 0, W - 1);
        var y = Math.Clamp((int)(uv.Y * H), 0, H - 1);
        var i = (y * W + x) * 4;
        return (rgba[i], rgba[i + 1], rgba[i + 2]);
    }

    static bool Inside(Vector4 rect, float u, float v) => u >= rect.X && u < rect.Z && v >= rect.Y && v < rect.W;

    // Reversed-Z raw depth (near / viewZ) of the scene; at a DLSS scale the scene fills the top-left sub-rect and the rest is sky (0).
    // subjectRightTrimPx narrows the subject's right edge by that many output pixels (the depth's silhouette short of the colour's).
    static float[] MakeDepth(float scale, float subjectRightTrimPx = 0f)
    {
        var subject = Subject with { Z = Subject.Z - subjectRightTrimPx / W };
        var d = new float[W * H];
        for (var y = 0; y < H; y++)
        {
            for (var x = 0; x < W; x++)
            {
                var u = (x + 0.5f) / (W * scale);
                var v = (y + 0.5f) / (H * scale);
                float viewZ;
                if (u > 1f || v > 1f)
                    viewZ = 0f;
                else if (Inside(Nearer, u, v))
                    viewZ = NearDepth;
                else if (Inside(subject, u, v) || Inside(Other, u, v))
                    viewZ = SubjectDepth;
                else
                    viewZ = WallDepth;
                d[y * W + x] = viewZ > 0f ? Near / viewZ : 0f;
            }
        }
        return d;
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
