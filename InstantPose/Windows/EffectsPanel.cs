using System.Diagnostics;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using InstantPose.Game;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// Dedicated editor for all native Direct3D 11 Pre-UI post-processing effects (separate from native FFXIV <see cref="WorldPanel"/>).
/// Owns A/B bypass ("Compare original"), clipboard Copy/Paste, <c>EffectsPresets.json</c> presets, and each effect module but the shader
/// lights, which the Lights group edits (<see cref="ShaderLightsPanel"/>).
/// </summary>
internal sealed class EffectsPanel(Action closeOnEscape)
{
    private static readonly string[] AoMidFrameNames = ["Off (end of frame)", "Replace", "Multiply"];
    private static readonly string[] DepthLightDebugNames = ["Final", "Normals", "AO visibility", "Rim only", "AO applied", "AO masks (red protected, green hair, blue faded, white sky)", "AO normals"];
    private static readonly string[] AoQualityNames = ["Performance", "Balanced", "Quality"];
    private static readonly string[] BackdropModeNames = ["Solid", "Gradient", "Chroma green", "Chroma magenta", "Custom image", "Split grade only"];
    private static readonly string[] BackdropFitNames = ["Cover", "Contain", "Stretch"];
    private static readonly string[] BackdropDebugNames = ["Final", "Matte only"];
    private static readonly string[] ParticleStyleNames = ["Dust motes", "Snow", "Sakura petals", "Rain streaks", "Warm embers", "Bokeh orbs"];
    private static readonly string[] ParticleAnchorNames = ["Camera", "Selected actor"];
    private static readonly string[] ParticleDebugNames = ["Final", "Particles only"];
    private static readonly string[] BloomDebugNames = ["Final", "Bloom & flares only"];
    private static readonly string[] GodRaySourceNames = ["Directional", "Screen", "World spot", "Light"];
    private static readonly string[] GodRayDebugNames = ["Final", "Bright mask", "Rays only"];
    private static readonly string[] DofFocusNames = ["Eye AF (bone-locked)", "World spot", "Screen point", "Manual"];
    private static readonly string[] DofSensorNames = ["Full Frame (36 mm)", "Medium Format (53.7 mm)", "APS-C (23.5 mm)"];
    private static readonly string[] DofDebugNames = ["Final", "Focus peaking", "CoC heatmap"];
    private static readonly string[] TonemapNames = ["None", "ACES Fitted", "AgX Soft"];
    private static readonly string[] GradeDebugNames = ["Final", "Before / After split"];
    private static readonly string[] GBufferDebugNames = ["Final", "Normals (RT0)", "Material/ORM (RT1)", "Albedo (RT2)"];
    private static readonly string[] SsgiDebugNames = ["Final", "Bounce only", "Raw bounce"];

    private string? problem;
    private string presetName = string.Empty;
    private string? presetRenaming;
    private string presetRenameText = string.Empty;

    public void Draw(PoseSession session, PlaceGizmos? places = null)
    {
        if (!session.GPose.IsGPosing)
        {
            problem = null;
            Ui.EmptyState(FontAwesomeIcon.Magic, "Not in GPose", "Enter GPose to set up effects.");
            return;
        }

        var fx = session.PostFx;
        // The shader lights are the Lights group's row: not counted or reset here.
        var activeCount = fx.ActiveCount - (fx.ShaderLights.Enabled ? 1 : 0);

        if (Ui.IconTextButton(FontAwesomeIcon.UndoAlt, "Reset all##fx-reset-all",
                "Turn off and reset every effect. Shader lights (under Lights) stay.",
                enabled: activeCount > 0 || fx.Bypass))
        {
            fx.ResetEffects();
            problem = null;
        }

        var bypass = fx.Bypass;
        UiHelpers.SameLineIfFits(UiHelpers.ButtonWidth("Compare original"));
        if (Ui.ToggleButton("Compare original##fx-bypass", ref bypass, enabled: fx.AnyEnabled))
            fx.SetBypass(bypass);
        Ui.Tooltip("Show the picture without effects. Your settings stay.");

        DrawCopyPaste(session, fx);
        Ui.HelpTip("Effects don't need ReShade and don't touch the HUD. They're saved with scenes and effects presets.");

        if ((problem ?? fx.Status.Problem) is { } err)
            Ui.Banner("fx-problem", Severity.Warning, err);

        DrawPresets(session, fx);
        ImGui.Spacing();
        Ui.SectionHeader("Lighting");
        DrawDepthLighting(fx);
        DrawDropShadow(session, fx);
        DrawSsgi(fx);
        DrawGodRays(session, fx, places);

        ImGui.Spacing();
        Ui.SectionHeader("Scene");
        DrawDepthBackdrop(session, fx);
        DrawParticles(session, fx);

        ImGui.Spacing();
        Ui.SectionHeader("Lens & colour");
        DrawBloomFlare(fx);
        DrawBokehDof(session, fx, places);
        DrawColorGrade(session, fx);

        ImGui.Spacing();
        Ui.SectionHeader("Experimental");
        DrawEngineHooks(fx);
    }

    // Keep an active effect's rendering failure visible even when its controls are folded.
    private static bool EffectSection(string id, string title, bool enabled, string? failure = null)
    {
        var open = UiHelpers.Section(id, title, enabled ? "On" : "Off");
        if (enabled && failure != null)
            Ui.Banner($"{id}-problem", Severity.Warning, failure);
        return open;
    }

    private void DrawSsgi(PostFxController fx)
    {
        var s = fx.Ssgi;
        var open = EffectSection("fx-gi", "Bounce lighting (SSGI)", s.Enabled);
        if (s.Enabled && (open || !fx.Status.GBufferActive))
            DrawGBufferStatus(fx.Status, "fx-gi-gbuf", "bounce light");
        if (!open)
            return;

        var edit = new EffectEdit<SsgiSettings>(s, closeOnEscape);
        edit.Checkbox("Enable screen-space GI##fx-gi-on", s.Enabled, static (n, v) => n with { Enabled = v });
        Ui.Tooltip("Light bouncing off nearby surfaces and coloured studio walls.");

        if (!s.Enabled)
        {
            if (edit.Changed)
                problem = fx.SetSsgi(edit.Next);
            return;
        }

        if (EffectRows.Presets(SsgiPresets.Names, "##fx-gi-preset-") is { } preset)
            problem = fx.ApplySsgiPreset(preset);

        edit.Slider("Bounce intensity", "##fx-gi-int", edit.Next.Intensity, 0f, 3f, "%.2f", static (n, v) => n with { Intensity = v });
        edit.Slider("Gather radius (m)", "##fx-gi-rad", edit.Next.RadiusMeters, 0.2f, 6f, "%.2f m", static (n, v) => n with { RadiusMeters = v });
        edit.Slider("Bounce saturation", "##fx-gi-sat", edit.Next.Saturation, 0f, 2.5f, "%.2f", static (n, v) => n with { Saturation = v });
        edit.Combo("Debug view", "##fx-gi-dbg", "##fx-gi-d", SsgiDebugNames, (int)edit.Next.DebugView, static (n, v) => n with { DebugView = (SsgiDebugView)v });

        if (edit.Changed)
            problem = fx.SetSsgi(edit.Next);
    }

    /// <summary>The G-Buffer line under a section that can't draw without it (shader lights, SSGI); shown without the
    /// Experimental captures being open.</summary>
    internal static void DrawGBufferStatus(PostFxStatus st, string id, string what)
    {
        if (st.GBufferWaiting)
            Ui.Banner(id, Severity.Warning, $"Not drawing {what}: the game's surface data is missing. If this stays, leave GPose and enter it again.");
        else if (st.GBufferActive)
            Ui.HintWrapped("Ready.");
        else
            Ui.HintWrapped("Starting…");
    }

    private void DrawEngineHooks(PostFxController fx)
    {
        var s = fx.EngineHooks;
        if (!EffectSection("fx-experimental", "Engine captures", s.AnyEnabled))
            return;

        var st = fx.Status;
        var edit = new EffectEdit<EngineHooksSettings>(s, closeOnEscape);
        edit.Checkbox("[Experimental] Capture G-Buffer MRTs##fx-eh-gbuf", edit.Next.CaptureGBuffer, static (n, v) => n with { CaptureGBuffer = v });
        Ui.Tooltip("Captures FFXIV's opaque solid G-Buffer (Normals, Material/ORM, Albedo) for inspection and upcoming PBR shader lights / SSGI.");

        if (edit.Next.CaptureGBuffer)
        {
            edit.Combo("G-Buffer debug view", "##fx-eh-gbuf-dbg", "##fx-eh-gbuf-dbg-", GBufferDebugNames, (int)edit.Next.GBufferDebugView,
                static (n, v) => n with { GBufferDebugView = (GBufferDebugView)v });
            var gbufLine = st.GBufferActive
                ? $"G-Buffer capture active ({st.GBufferWidth}x{st.GBufferHeight})."
                : "G-Buffer capture waiting for opaque solid MRT pass...";
            Ui.HintWrapped(gbufLine);
        }

        if (edit.Changed)
            problem = fx.SetEngineHooks(edit.Next);
    }

    private void DrawDepthLighting(PostFxController fx)
    {
        var s = fx.DepthLighting;
        var open = EffectSection("fx-dl", "Contact shadows & rim", s.Enabled);
        // Hooked: effects are drawing now (Disable unhooks outside GPose); FramesRendered alone never resets.
        if (s.Enabled && s.AoEnabled && fx.Status is { Hooked: true, FramesRendered: > 0, GBufferActive: false })
            Ui.HintWrapped("Surface data is missing, so the shadows are rougher and coloured bounce is off.");
        if (!open)
            return;

        var edit = new EffectEdit<DepthLightingSettings>(s, closeOnEscape);
        edit.Checkbox("Enable contact shadows & rim##fx-dl-on", s.Enabled, static (n, v) => n with { Enabled = v });
        Ui.Tooltip("Screen-space contact shadows (ambient occlusion) under feet, in folds and where props meet, and an editorial silhouette rim light. Each half has its own switch below.");

        if (!s.Enabled)
        {
            if (edit.Changed)
                problem = fx.SetDepthLighting(edit.Next);
            return;
        }

        edit.Reset("##fx-dl-reset", DepthLightingSettings.Default with { Enabled = true });
        Ui.Tooltip("Reset contact shadows and rim light to their defaults.");

        DrawContactShadows(fx, edit);
        DrawRimLight(fx, edit);

        if (ImGui.TreeNode("Debug view###fx-dl-advanced"))
        {
            edit.Combo("Debug view", "##fx-dl-debug", "##fx-dl-dbg-", DepthLightDebugNames, (int)edit.Next.DebugView, static (n, v) => n with { DebugView = (DepthLightDebugView)v },
                help: "Shows one stage on its own; no later effect is drawn over it.");
            edit.Combo("AO in the game's lighting (test)", "##fx-dl-midframe", "##fx-dl-mid-", AoMidFrameNames, (int)edit.Next.AoMidFrame,
                static (n, v) => n with { AoMidFrame = (AoMidFrameMode)v },
                help: "Prototype: writes the AO into the game's own AO texture before the game lights the scene, so the game applies it " +
                      "to its lights itself and transparents, fog and effects draw over it. Replace takes the game's SSAO's place, Multiply adds to it.");
            if (fx.Status.AoMidFrame is { Mode: not AoMidFrameMode.Off } mid)
            {
                var tex = mid.GameAoWidth > 0 ? $"game AO {mid.GameAoWidth}x{mid.GameAoHeight} fmt {mid.GameAoFormat}" : "game AO not found yet";
                Ui.HintWrapped($"Mid-frame {mid.Frames}, validated {mid.Validated}, mismatches {mid.Mismatches}, end of frame {mid.FellBack}; {tex}" +
                               (mid.Latched ? "; switched off" : "") + (mid.Problem is { } p ? $". {p}" : ""));
            }
            ImGui.TreePop();
        }

        if (edit.Changed)
            problem = fx.SetDepthLighting(edit.Next);
    }

    private void DrawDropShadow(PoseSession session, PostFxController fx)
    {
        var s = fx.DropShadow;
        if (!EffectSection("fx-ds", "Drop shadow", s.Enabled, session.PostFxHost.LastDropShadowProblem))
            return;

        var edit = new EffectEdit<DropShadowSettings>(s, closeOnEscape);
        edit.Checkbox("Enable drop shadow##fx-ds-on", s.Enabled, static (n, v) => n with { Enabled = v });
        Ui.Tooltip("A soft offset shadow of your actors, cast onto whatever is behind them.");

        if (!s.Enabled)
        {
            if (edit.Changed)
                problem = fx.SetDropShadow(edit.Next);
            return;
        }

        Ui.HintWrapped("Follows the picked actors, or the focus actor when none is picked.");

        edit.Colour("Colour", "##fx-ds-color", edit.Next.Color, static (n, v) => n with { Color = v });
        edit.Slider("Opacity", "##fx-ds-opacity", edit.Next.Opacity, 0f, 1f, "%.2f", static (n, v) => n with { Opacity = v });
        edit.Slider("Angle", "##fx-ds-angle", edit.Next.AngleDegrees, 0f, 360f, "%.0f°", static (n, v) => n with { AngleDegrees = v },
            help: "The way the shadow falls on screen: 0° right, 90° down, 180° left, 270° up.");
        edit.Slider("Distance (m)", "##fx-ds-distance", edit.Next.DistanceMeters, 0f, 2f, "%.2f m", static (n, v) => n with { DistanceMeters = v });
        edit.Slider("Softness (m)", "##fx-ds-softness", edit.Next.SoftnessMeters, 0f, 0.5f, "%.3f m", static (n, v) => n with { SoftnessMeters = v });
        edit.Slider("Outline width (m)", "##fx-ds-outline", edit.Next.OutlineMeters, 0f, 0.30f, "%.3f m", static (n, v) => n with { OutlineMeters = v },
            help: "Grows the shadow evenly around the actor. With Distance 0 and Softness 0 it is a crisp outline.");

        if (ImGui.TreeNode("Subject key###fx-ds-key"))
        {
            edit.Slider("Margin (m)", "##fx-ds-margin", edit.Next.MarginMeters, 0f, 1f, "%.2f m", static (n, v) => n with { MarginMeters = v },
                help: "How far around the actor's bones still counts as the actor (hair, clothes, held items).");
            edit.Slider("Floor offset (m)", "##fx-ds-floor", edit.Next.FloorOffsetMeters, -0.5f, 0.5f, "%.2f m", static (n, v) => n with { FloorOffsetMeters = v },
                help: "Where the actor is cut from the floor, above their feet; raise it if the floor casts a shadow too.");
            edit.Checkbox("Only behind the subject##fx-ds-behind", edit.Next.BehindSubjectOnly, static (n, v) => n with { BehindSubjectOnly = v });
            Ui.Tooltip("Keep the shadow off anything nearer the camera than the actor.");

            edit.Checkbox("Show matte##fx-ds-matte", edit.Next.DebugView == DropShadowDebugView.Matte,
                static (n, v) => n with { DebugView = v ? DropShadowDebugView.Matte : DropShadowDebugView.Final });
            Ui.Tooltip("Show what counts as the actor in white, to tune the margin and floor offset.");

            ImGui.TreePop();
        }

        if (edit.Changed)
            problem = fx.SetDropShadow(edit.Next);
    }

    private void DrawContactShadows(PostFxController fx, EffectEdit<DepthLightingSettings> edit)
    {
        edit.Checkbox("Contact shadows (AO)##fx-dl-aoon", edit.Next.AoEnabled, static (n, v) => n with { AoEnabled = v });
        Ui.Tooltip("Darkens ambient light where surfaces crowd each other: creases, contact under feet and hands, folds of cloth. Drawn before shader lights and bounce light, so their light isn't darkened.");
        if (!edit.Next.AoEnabled)
            return;

        ImGui.Indent();
        if (EffectRows.Presets(DepthLightingPresets.AoNames, "##fx-dl-aopreset-", static name => name switch
            {
                "Contact" => "Tight contact shadows (0.25 m) with thin occluders: feet, hands, folds.",
                "Studio" => "Balanced portrait AO (0.6 m).",
                "Grounded" => "Room-scale grounding for interiors (1.2 m): furniture and walls darken the floor near them.",
                _ => "Gentle AO at the highest quality, with strong highlight protection.",
            }) is { } preset)
            problem = fx.ApplyDepthLightingPreset(preset);

        edit.Slider("Strength", "##fx-dl-aostr", edit.Next.AoStrength, 0f, 2f, "%.2f", static (n, v) => n with { AoStrength = v },
            help: "1 is the measured occlusion; higher deepens it, lower softens it.");
        edit.Slider("Radius (m)", "##fx-dl-aorad", edit.Next.AoRadiusMeters, 0.10f, 2.5f, "%.2f m", static (n, v) => n with { AoRadiusMeters = v },
            help: "How far around a point other surfaces can shadow it, in metres.");
        edit.Slider("Thickness (m)", "##fx-dl-aothick", edit.Next.AoThicknessMeters, 0.02f, 1.5f, "%.2f m", static (n, v) => n with { AoThicknessMeters = v }, logarithmic: true,
            help: "Lower values stop hair and fingers casting dark halos. Higher values darken more behind walls and furniture.");
        edit.Combo("Quality", "##fx-dl-aoq", "##fx-dl-aoq-", AoQualityNames, (int)edit.Next.AoQuality, static (n, v) => n with { AoQuality = (AoQuality)v },
            help: "Higher settings look cleaner and cost more FPS. A still camera sharpens the result at any setting.");

        if (ImGui.TreeNode("More###fx-dl-ao-more"))
        {
            edit.Slider("Protect highlights", "##fx-dl-aoprot", edit.Next.AoProtectHighlights, 0f, 1f, "%.2f", static (n, v) => n with { AoProtectHighlights = v },
                help: "Keep brightly lit spots from darkening.");
            edit.Checkbox("Coloured bounce##fx-dl-aobounce", edit.Next.AoColoredBounce, static (n, v) => n with { AoColoredBounce = v });
            Ui.Tooltip("Light bouncing between bright surfaces lifts their shadows and tints them with the surface colour; dark surfaces keep the full shadow.");

            edit.Slider("On hair", "##fx-dl-aohair", edit.Next.AoHairAmount, 0f, 1f, "%.2f", static (n, v) => n with { AoHairAmount = v },
                help: "How much contact shadow hair receives where it is in front of the body. Hair strands make noisy depth, so less is cleaner.");
            edit.Slider("Fade from (m)", "##fx-dl-aofade0", edit.Next.AoFadeStartMeters, 0.5f, 500f, "%.1f m",
                static (n, v) => n with { AoFadeStartMeters = v, AoFadeEndMeters = MathF.Max(n.AoFadeEndMeters, v + 0.5f) }, logarithmic: true,
                help: "The AO starts fading out at this distance from the camera.");
            edit.Slider("Gone by (m)", "##fx-dl-aofade1", edit.Next.AoFadeEndMeters, 1f, 1000f, "%.1f m",
                static (n, v) => n with { AoFadeEndMeters = v, AoFadeStartMeters = MathF.Min(n.AoFadeStartMeters, MathF.Max(0.5f, v - 0.5f)) }, logarithmic: true,
                help: "Beyond this distance there is no AO.");
            ImGui.TreePop();
        }
        ImGui.Unindent();
    }

    private void DrawRimLight(PostFxController fx, EffectEdit<DepthLightingSettings> edit)
    {
        edit.Checkbox("Silhouette rim light##fx-dl-rimon", edit.Next.RimEnabled, static (n, v) => n with { RimEnabled = v });
        Ui.Tooltip("Adds a rim of light along silhouettes, from a direction you pick or the brightest light.");
        if (!edit.Next.RimEnabled)
            return;

        ImGui.Indent();
        if (EffectRows.Presets(DepthLightingPresets.RimNames, "##fx-dl-rimpreset-", static name => $"Apply the {name} rim preset.") is { } preset)
            problem = fx.ApplyDepthLightingPreset(preset);

        edit.Slider("Rim intensity", "##fx-dl-rimint", edit.Next.RimIntensity, 0f, 4f, "%.2f", static (n, v) => n with { RimIntensity = v });
        edit.Colour("Rim colour", "##fx-dl-rimcol", edit.Next.RimColor, static (n, v) => n with { RimColor = v });
        edit.Slider("Rim azimuth", "##fx-dl-rimang", edit.Next.RimAngleDegrees, 0f, 360f, "%.0f°", static (n, v) => n with { RimAngleDegrees = v });

        if (ImGui.TreeNode("More###fx-dl-rim-more"))
        {
            edit.Slider("Rim sharpness", "##fx-dl-rimpow", edit.Next.RimPower, 1f, 8f, "%.1f", static (n, v) => n with { RimPower = v });
            edit.Checkbox("Link rim direction to brightest light##fx-dl-rimlink", edit.Next.RimLinkBrightestLight, static (n, v) => n with { RimLinkBrightestLight = v });
            ImGui.TreePop();
        }
        ImGui.Unindent();
    }

    private void DrawDepthBackdrop(PoseSession session, PostFxController fx)
    {
        var s = fx.Backdrop;
        var host = session.PostFxHost;
        if (!EffectSection("fx-bd", "Depth backdrop", s.Enabled, host.LastBackdropProblem))
            return;

        var edit = new EffectEdit<BackdropSettings>(s, closeOnEscape);
        edit.Checkbox("Enable depth backdrop##fx-bd-on", s.Enabled, static (n, v) => n with { Enabled = v });
        Ui.Tooltip("Cut out your character behind any depth plane for instant studio backdrops, chroma keys, custom images, or split grading.");

        if (!s.Enabled)
        {
            if (edit.Changed)
                problem = fx.SetBackdrop(edit.Next);
            return;
        }

        if (EffectRows.Presets(BackdropPresets.Names, "##fx-bd-preset-", static name => $"Apply the {name} backdrop preset without changing depth cutoff.", wholeId: true) is { } preset)
            problem = fx.ApplyBackdropPreset(preset);
        edit.Reset("##fx-bd-reset", BackdropSettings.Default with { Enabled = true });

        edit.Combo("Mode", "##fx-bd-mode", "##fx-bd-mode-", BackdropModeNames, (int)edit.Next.Mode, static (n, v) => n with { Mode = (BackdropMode)v });
        edit.Slider("Cutoff distance (m)", "##fx-bd-cutoff", edit.Next.CutoffMeters, 0.20f, 100f, "%.2f m", static (n, v) => n with { CutoffMeters = v }, logarithmic: true);

        var snapDist = session.SnapBackdropCutoffMeters();
        if (Ui.IconTextButton(FontAwesomeIcon.Crosshairs, "Snap behind actor##fx-bd-snap",
                snapDist is { } d ? $"Set cutoff 0.80 m behind the selected actor ({d:F2} m)." : "No actor or camera found.",
                enabled: snapDist != null) && snapDist is { } snapped)
            edit.Set(edit.Next with { CutoffMeters = snapped });

        edit.Slider("Edge feather (m)", "##fx-bd-feather", edit.Next.FeatherMeters, 0.005f, 5.0f, "%.3f m", static (n, v) => n with { FeatherMeters = v });
        edit.Slider("Opacity", "##fx-bd-opacity", edit.Next.Opacity, 0f, 1f, "%.2f", static (n, v) => n with { Opacity = v });

        if (edit.Next.Mode is BackdropMode.Solid or BackdropMode.Gradient)
            edit.Colour(edit.Next.Mode == BackdropMode.Solid ? "Colour" : "Top colour", "##fx-bd-topcol", edit.Next.TopColor, static (n, v) => n with { TopColor = v });

        if (edit.Next.Mode == BackdropMode.Gradient)
            edit.Colour("Bottom colour", "##fx-bd-botcol", edit.Next.BottomColor, static (n, v) => n with { BottomColor = v });

        if (edit.Next.Mode == BackdropMode.CustomImage)
        {
            edit.FileCombo("Backdrop image", "##fx-bd-img", "None", host.BackdropFiles, edit.Next.ImageFile, static (n, v) => n with { ImageFile = v },
                help: "Put PNG, JPG, BMP, WEBP or TIFF images in the Backdrops folder.");
            DrawFolderButtons(host, "fx-bd", "Backdrops", host.BackdropsFolder);

            edit.Combo("Image fit", "##fx-bd-fit", "##fx-bd-fit-", BackdropFitNames, (int)edit.Next.FitMode, static (n, v) => n with { FitMode = (BackdropFitMode)v });
            edit.Slider("Image zoom", "##fx-bd-imgscale", edit.Next.ImageScale, 0.25f, 4.0f, "%.2fx", static (n, v) => n with { ImageScale = v });
            edit.Slider("Image exposure", "##fx-bd-imgexp", edit.Next.ImageExposure, -4f, 4f, "%.2f EV", static (n, v) => n with { ImageExposure = v });
        }

        if (edit.Next.Mode == BackdropMode.SplitGradeOnly)
        {
            edit.Slider("Background exposure", "##fx-bd-bgexp", edit.Next.BgExposure, -4f, 4f, "%.2f EV", static (n, v) => n with { BgExposure = v });
            edit.Slider("Background saturation", "##fx-bd-bgsat", edit.Next.BgSaturation, 0f, 2f, "%.2f", static (n, v) => n with { BgSaturation = v });
        }

        if (ImGui.TreeNode("Advanced###fx-bd-advanced"))
        {
            edit.Checkbox("Invert mask (replace foreground)##fx-bd-invert", edit.Next.InvertMask, static (n, v) => n with { InvertMask = v });
            edit.Slider("Edge decontamination", "##fx-bd-spill", edit.Next.SpillSuppression, 0f, 1f, "%.2f", static (n, v) => n with { SpillSuppression = v });

            if (edit.Next.Mode == BackdropMode.Gradient)
            {
                edit.Slider("Gradient horizon", "##fx-bd-horizon", edit.Next.Horizon, 0f, 1f, "%.2f", static (n, v) => n with { Horizon = v });
                edit.Slider("Radial studio spot", "##fx-bd-radial", edit.Next.RadialAmount, 0f, 1f, "%.2f", static (n, v) => n with { RadialAmount = v });
            }

            if (edit.Next.Mode == BackdropMode.CustomImage)
            {
                edit.Slider2("Image pan", "##fx-bd-pan", edit.Next.ImagePan, -1f, 1f, "%.2f", static (n, v) => n with { ImagePan = v });
                edit.Checkbox("Follow camera Dutch roll##fx-bd-roll", edit.Next.FollowCameraRoll, static (n, v) => n with { FollowCameraRoll = v });
            }

            if (edit.Next.Mode is BackdropMode.SplitGradeOnly or BackdropMode.CustomImage)
            {
                edit.Slider("Background temp", "##fx-bd-bgtemp", edit.Next.BgTemperature, -1f, 1f, "%.2f", static (n, v) => n with { BgTemperature = v });
                edit.Slider("Background tint", "##fx-bd-bgtint", edit.Next.BgTint, -1f, 1f, "%.2f", static (n, v) => n with { BgTint = v });
            }

            edit.Combo("Debug view", "##fx-bd-debug", "##fx-bd-dbg-", BackdropDebugNames, (int)edit.Next.DebugView, static (n, v) => n with { DebugView = (BackdropDebugView)v });
            ImGui.TreePop();
        }

        if (edit.Changed)
            problem = fx.SetBackdrop(edit.Next);
    }

    private void DrawParticles(PoseSession session, PostFxController fx)
    {
        var s = fx.Particles;
        var host = session.PostFxHost;
        if (!EffectSection("fx-pt", "Atmospheric particles", s.Enabled, host.LastParticleProblem))
            return;

        var edit = new EffectEdit<ParticleSettings>(s, closeOnEscape);
        edit.Checkbox("Enable GPU particles##fx-pt-on", s.Enabled, static (n, v) => n with { Enabled = v });
        Ui.Tooltip("Depth-occluded instanced floating dust motes, petals, snow, embers, rain streaks, or bokeh orbs.");

        if (!s.Enabled)
        {
            if (edit.Changed)
                problem = fx.SetParticles(edit.Next);
            return;
        }

        if (EffectRows.Presets(ParticlePresets.Names, "##fx-pt-preset-", static name => $"Apply the {name} particle preset.") is { } preset)
            problem = fx.ApplyParticlePreset(preset);
        edit.Reset("##fx-pt-reset", ParticleSettings.Default with { Enabled = true });

        edit.Combo("Style", "##fx-pt-style", "##fx-pt-style-", ParticleStyleNames, (int)edit.Next.Style, static (n, v) => n with { Style = (ParticleStyle)v });
        edit.SliderInt("Particle count", "##fx-pt-count", edit.Next.Count, 16, 1024, static (n, v) => n with { Count = v });
        edit.Slider("Particle size (m)", "##fx-pt-size", edit.Next.Size, 0.008f, 0.30f, "%.3f m", static (n, v) => n with { Size = v });
        edit.Slider("Opacity", "##fx-pt-opacity", edit.Next.Opacity, 0f, 1f, "%.2f", static (n, v) => n with { Opacity = v });
        edit.Slider("Motion speed", "##fx-pt-speed", edit.Next.Speed, 0f, 4f, "%.2f", static (n, v) => n with { Speed = v });
        edit.Checkbox("Freeze motion (GPose pause)##fx-pt-freeze", edit.Next.FreezeTime, static (n, v) => n with { FreezeTime = v });

        if (edit.Next.FreezeTime)
            edit.Slider("Scrub phase", "##fx-pt-phase", edit.Next.TimePhase, 0f, 20f, "%.2f s", static (n, v) => n with { TimePhase = v });

        if (ImGui.TreeNode("Advanced###fx-pt-advanced"))
        {
            edit.Combo("Anchor box around", "##fx-pt-anchor", "##fx-pt-anchor-", ParticleAnchorNames, (int)edit.Next.Anchor, static (n, v) => n with { Anchor = (ParticleAnchor)v });
            edit.Colour("Primary colour", "##fx-pt-col1", edit.Next.Color, static (n, v) => n with { Color = v });
            edit.Colour("Secondary colour", "##fx-pt-col2", edit.Next.SecondaryColor, static (n, v) => n with { SecondaryColor = v });
            edit.Slider("Brightness", "##fx-pt-bright", edit.Next.Brightness, 0.1f, 6f, "%.2f", static (n, v) => n with { Brightness = v });
            edit.Checkbox("Additive glow blend##fx-pt-add", edit.Next.Additive, static (n, v) => n with { Additive = v });
            edit.Slider("Depth fade softness (m)", "##fx-pt-dsoft", edit.Next.DepthSoftness, 0.02f, 2f, "%.2f m", static (n, v) => n with { DepthSoftness = v });
            edit.FileCombo("Custom sprite PNG", "##fx-pt-sprite", "Procedural", host.SpriteFiles, edit.Next.SpriteFile, static (n, v) => n with { SpriteFile = v });
            DrawFolderButtons(host, "fx-pt", "Sprites", host.SpritesFolder);

            edit.Combo("Debug view", "##fx-pt-debug", "##fx-pt-dbg-", ParticleDebugNames, (int)edit.Next.DebugView, static (n, v) => n with { DebugView = (ParticleDebugView)v });
            ImGui.TreePop();
        }

        if (edit.Changed)
            problem = fx.SetParticles(edit.Next);
    }

    private void DrawBloomFlare(PostFxController fx)
    {
        var s = fx.BloomFlare;
        if (!EffectSection("fx-bloom", "Bloom & anamorphic flares", s.Enabled))
            return;

        var edit = new EffectEdit<BloomFlareSettings>(s, closeOnEscape);
        edit.Checkbox("Enable bloom & flares##fx-bloom-on", s.Enabled, static (n, v) => n with { Enabled = v });
        Ui.Tooltip("Glow around bright areas, soft diffusion, and streaks from your lights.");

        if (!s.Enabled)
        {
            if (edit.Changed)
                problem = fx.SetBloomFlare(edit.Next);
            return;
        }

        if (EffectRows.Presets(BloomFlarePresets.Names, "##fx-bloom-preset-", static name => $"Apply the {name} bloom and flare look.") is { } preset)
            problem = fx.ApplyBloomFlarePreset(preset);
        edit.Reset("##fx-bloom-reset", BloomFlareSettings.Default with { Enabled = true });

        edit.Slider("Bloom intensity", "##fx-bloom-int", edit.Next.Intensity, 0f, 3f, "%.2f", static (n, v) => n with { Intensity = v });
        edit.Slider("Threshold", "##fx-bloom-thresh", edit.Next.Threshold, 0f, 3f, "%.2f", static (n, v) => n with { Threshold = v });
        edit.Slider("Spread radius", "##fx-bloom-radius", edit.Next.Radius, 0.25f, 2.5f, "%.2f", static (n, v) => n with { Radius = v });
        edit.Slider("35mm warm halation", "##fx-bloom-hal", edit.Next.Halation, 0f, 2f, "%.2f", static (n, v) => n with { Halation = v });
        edit.Slider("Pro-Mist glow", "##fx-bloom-promist", edit.Next.ProMist, 0f, 1f, "%.2f", static (n, v) => n with { ProMist = v });
        edit.Checkbox("Light-linked anamorphic streaks##fx-bloom-flares", edit.Next.EnableFlares, static (n, v) => n with { EnableFlares = v });

        if (edit.Next.EnableFlares)
        {
            edit.Slider("Streak intensity", "##fx-bloom-fint", edit.Next.FlareIntensity, 0f, 3f, "%.2f", static (n, v) => n with { FlareIntensity = v });
            edit.Slider("Streak length", "##fx-bloom-flen", edit.Next.FlareLength, 0.05f, 1.5f, "%.2f", static (n, v) => n with { FlareLength = v });
            edit.Slider("Lens ghosts", "##fx-bloom-ghosts", edit.Next.FlareGhosts, 0f, 2f, "%.2f", static (n, v) => n with { FlareGhosts = v });
        }

        if (ImGui.TreeNode("Advanced###fx-bloom-advanced"))
        {
            edit.Slider("Soft threshold knee", "##fx-bloom-knee", edit.Next.SoftKnee, 0.05f, 1f, "%.2f", static (n, v) => n with { SoftKnee = v });
            edit.Slider("Streak thickness", "##fx-bloom-fthick", edit.Next.FlareThickness, 0.003f, 0.08f, "%.3f", static (n, v) => n with { FlareThickness = v });
            edit.Slider("Streak angle", "##fx-bloom-fang", edit.Next.FlareAngleDegrees, -90f, 90f, "%.0f°", static (n, v) => n with { FlareAngleDegrees = v });
            edit.Checkbox("Inherit placed light colour##fx-bloom-fcol", edit.Next.FlareUseLightColor, static (n, v) => n with { FlareUseLightColor = v });
            edit.Colour("Flare tint", "##fx-bloom-ftint", edit.Next.FlareTint, static (n, v) => n with { FlareTint = v });
            edit.Slider("Depth occlusion bias (m)", "##fx-bloom-ftol", edit.Next.FlareOcclusionTolerance, 0.02f, 2.0f, "%.2f m",
                static (n, v) => n with { FlareOcclusionTolerance = v });
            edit.Combo("Debug view", "##fx-bloom-debug", "##fx-bloom-dbg-", BloomDebugNames, (int)edit.Next.DebugView, static (n, v) => n with { DebugView = (BloomDebugView)v });
            ImGui.TreePop();
        }

        if (edit.Changed)
            problem = fx.SetBloomFlare(edit.Next);
    }

    private void DrawColorGrade(PoseSession session, PostFxController fx)
    {
        var s = fx.ColorGrade;
        var host = session.PostFxHost;
        if (!EffectSection("fx-grade", "Colour grading & LUTs", s.Enabled, host.LastGradeProblem))
            return;

        var edit = new EffectEdit<ColorGradeSettings>(s, closeOnEscape);
        edit.Checkbox("Enable colour grading##fx-grade-on", s.Enabled, static (n, v) => n with { Enabled = v });
        Ui.Tooltip("Colour grading, LUTs, chromatic aberration, film grain and vignette. The HUD keeps its colours.");

        if (!s.Enabled)
        {
            if (edit.Changed)
                problem = fx.SetColorGrade(edit.Next);
            return;
        }

        if (EffectRows.Presets(ColorGradePresets.Names, "##fx-grade-preset-", static name => $"Apply the {name} colour grade without clearing your selected .cube LUT.") is { } preset)
            problem = fx.ApplyColorGradePreset(preset);
        edit.Reset("##fx-grade-reset", ColorGradeSettings.Default with { Enabled = true });

        // 3D .cube LUT selector
        edit.FileCombo("3D LUT (.cube)", "##fx-grade-lut", "None", host.LutFiles, edit.Next.LutFile, static (n, v) => n with { LutFile = v },
            help: host.LastLutLoaded ? $"Loaded, size {host.LastLutSize}." : "Put .cube files in the LUTs folder.");
        DrawFolderButtons(host, "fx-grade", "LUTs", host.LutsFolder);

        if (edit.Next.LutFile != null)
            edit.Slider("LUT strength", "##fx-grade-lutstr", edit.Next.LutStrength, 0f, 1f, "%.2f", static (n, v) => n with { LutStrength = v });

        edit.Slider("Exposure (EV)", "##fx-grade-exp", edit.Next.ExposureEv, -4f, 4f, "%.2f EV", static (n, v) => n with { ExposureEv = v });
        edit.Slider("Temperature", "##fx-grade-temp", edit.Next.Temperature, -1f, 1f, "%.2f", static (n, v) => n with { Temperature = v });
        edit.Slider("Tint", "##fx-grade-tint", edit.Next.Tint, -1f, 1f, "%.2f", static (n, v) => n with { Tint = v });
        edit.Slider("Contrast", "##fx-grade-contrast", edit.Next.Contrast, -1f, 1f, "%.2f", static (n, v) => n with { Contrast = v });
        edit.Slider("Vibrance", "##fx-grade-vib", edit.Next.Vibrance, -1f, 1f, "%.2f", static (n, v) => n with { Vibrance = v });
        edit.Slider("Saturation", "##fx-grade-sat", edit.Next.Saturation, -1f, 1f, "%.2f", static (n, v) => n with { Saturation = v });
        edit.Combo("Filmic tonemap", "##fx-grade-tm", "##fx-grade-tm-", TonemapNames, (int)edit.Next.Tonemap, static (n, v) => n with { Tonemap = (TonemapMode)v });
        edit.Slider("Film grain", "##fx-grade-grain", edit.Next.GrainAmount, 0f, 1f, "%.2f", static (n, v) => n with { GrainAmount = v });
        edit.Slider("Vignette", "##fx-grade-vig", edit.Next.VignetteAmount, 0f, 1f, "%.2f", static (n, v) => n with { VignetteAmount = v });

        if (ImGui.TreeNode("Advanced###fx-grade-advanced"))
        {
            edit.Slider("Shadows", "##fx-grade-shadows", edit.Next.Shadows, -1f, 1f, "%.2f", static (n, v) => n with { Shadows = v });
            edit.Slider("Midtones", "##fx-grade-mids", edit.Next.Midtones, -1f, 1f, "%.2f", static (n, v) => n with { Midtones = v });
            edit.Slider("Highlights", "##fx-grade-hi", edit.Next.Highlights, -1f, 1f, "%.2f", static (n, v) => n with { Highlights = v });
            edit.Slider("Split toning strength", "##fx-grade-splitstr", edit.Next.SplitStrength, 0f, 1f, "%.2f", static (n, v) => n with { SplitStrength = v });
            edit.Colour("Shadow tint", "##fx-grade-shtint", edit.Next.ShadowTint, static (n, v) => n with { ShadowTint = v });
            edit.Colour("Highlight tint", "##fx-grade-hitint", edit.Next.HighlightTint, static (n, v) => n with { HighlightTint = v });
            edit.Slider("Chromatic aberration", "##fx-grade-ca", edit.Next.ChromaticAberration, 0f, 3f, "%.2f", static (n, v) => n with { ChromaticAberration = v });
            edit.Checkbox("Freeze grain seed##fx-grade-gfreeze", edit.Next.GrainFreeze, static (n, v) => n with { GrainFreeze = v });
            edit.Checkbox("Colour film grain##fx-grade-gcolor", edit.Next.GrainColored, static (n, v) => n with { GrainColored = v });
            edit.Slider("Vignette roundness", "##fx-grade-viground", edit.Next.VignetteRoundness, 0f, 1f, "%.2f", static (n, v) => n with { VignetteRoundness = v });
            edit.Slider("Vignette feather", "##fx-grade-vigfeather", edit.Next.VignetteFeather, 0.05f, 1f, "%.2f", static (n, v) => n with { VignetteFeather = v });
            edit.Combo("Debug view", "##fx-grade-debug", "##fx-grade-dbg-", GradeDebugNames, (int)edit.Next.DebugView, static (n, v) => n with { DebugView = (ColorGradeDebugView)v });
            ImGui.TreePop();
        }

        if (edit.Changed)
            problem = fx.SetColorGrade(edit.Next);
    }

    /// <summary>Under a combo of a folder's files: Refresh reads the folder again, Open folder shows it in Explorer.</summary>
    private static void DrawFolderButtons(PostFxHost host, string id, string name, string? folder)
    {
        if (Ui.IconTextButton(FontAwesomeIcon.Sync, $"Refresh##{id}-refresh", $"Rescan {name} folder."))
            host.RefreshAssetLists();
        if (folder == null)
            return;
        UiHelpers.SameLineIfFits(UiHelpers.IconTextButtonWidth(FontAwesomeIcon.FolderOpen, "Open folder"));
        if (Ui.IconTextButton(FontAwesomeIcon.FolderOpen, $"Open folder##{id}-folder", $"Open the {name} folder in Explorer."))
            OpenFolder(folder);
    }

    private static void OpenFolder(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true });
        }
        catch (Exception)
        {
        }
    }

    private void DrawBokehDof(PoseSession session, PostFxController fx, PlaceGizmos? places)
    {
        var s = fx.BokehDof;
        var host = session.PostFxHost;
        if (!EffectSection("fx-dof", "Bokeh depth of field", s.Enabled))
            return;

        var edit = new EffectEdit<DofSettings>(s, closeOnEscape);
        edit.Checkbox("Enable bokeh DoF##fx-dof-on", s.Enabled, static (n, v) => n with { Enabled = v });
        Ui.Tooltip("Physical thin-lens optical DoF with bone-locked Eye AF, polygonal bokeh, and hair-strand depth.");

        if (!s.Enabled)
        {
            if (edit.Changed)
                problem = fx.SetDof(edit.Next);
            return;
        }

        if (s.FocusMode == DofFocusMode.ScreenPoint)
            Ui.Hint($"Focus: screen ({s.ScreenPos.X:F2}, {s.ScreenPos.Y:F2}) • {host.LastFocalLengthMm:F0} mm f/{s.Aperture:F1}");
        else
            Ui.Hint($"Focus: {host.LastFocusDistanceMeters:F2} m • {host.LastFocalLengthMm:F0} mm f/{s.Aperture:F1}" +
                    (s.FocusMode == DofFocusMode.TargetEyeAF ? (host.LastEyeTargetResolved ? " (Eye AF locked)" : " (manual fallback)") : string.Empty));
        Ui.HintWrapped("Tip: turn off FFXIV's own Depth of Field in GPose Camera Settings to avoid double blur.");

        if (EffectRows.Presets(DofPresets.Names, "##fx-dof-preset-", static name => $"Apply {name} optical settings without changing focus mode or target.") is { } preset)
            problem = fx.ApplyDofPreset(preset);
        edit.Reset("##fx-dof-reset", DofSettings.Default with { Enabled = true });

        edit.Combo("Focus mode", "##fx-dof-mode", "##fx-dof-mode-", DofFocusNames, (int)s.FocusMode, static (n, v) => n with { FocusMode = (DofFocusMode)v });

        switch (edit.Next.FocusMode)
        {
            case DofFocusMode.TargetEyeAF:
                var actors = session.Tracker.Actors.ToList();
                var currentActor = edit.Next.TargetActorIndex is { } pickedIdx ? actors.FirstOrDefault(a => a.ObjectIndex == pickedIdx) : null;
                var actorLabel = currentActor != null ? session.ShownName(currentActor) : "Auto (selected / GPose target)";
                Ui.Label("Lock onto actor");
                ImGui.SetNextItemWidth(-1);
                if (ImGui.BeginCombo("##fx-dof-actor", actorLabel))
                {
                    closeOnEscape();
                    if (ImGui.Selectable("Auto (selected / GPose target)##fx-dof-actor-auto", edit.Next.TargetActorIndex == null))
                        edit.Set(edit.Next with { TargetActorIndex = null });
                    foreach (var a in actors)
                    {
                        if (ImGui.Selectable($"{session.ShownName(a)} ({a.ObjectIndex})##fx-dof-actor-{a.ObjectIndex}", a.ObjectIndex == edit.Next.TargetActorIndex))
                            edit.Set(edit.Next with { TargetActorIndex = a.ObjectIndex });
                    }
                    ImGui.EndCombo();
                }
                break;

            case DofFocusMode.WorldSpot:
                var worldPos = edit.Next.WorldPos;
                if (!edit.Next.HasWorldPos && session.CameraControl.ViewPose is { } camStart)
                {
                    worldPos = camStart.Position + Vector3.Transform(Vector3.UnitZ * 3f, Camera.PoseGizmo.Rotation(
                        Matrix4x4.CreateFromYawPitchRoll(camStart.Yaw, -camStart.Pitch, 0f)));
                    edit.Set(edit.Next with { WorldPos = worldPos, HasWorldPos = true });
                }
                Ui.Label("Focus spot");
                if (places != null)
                {
                    ImGui.SameLine();
                    places.Toggle("fx-dof", () => new PlaceTarget
                    {
                        Id = "fx-dof",
                        Turns = false,
                        Read = () => fx.BokehDof.HasWorldPos ? (fx.BokehDof.WorldPos, Quaternion.Identity) : null,
                        Write = (pos, _) => fx.SetDof(fx.BokehDof with { WorldPos = pos, HasWorldPos = true }),
                        Live = () => session.GPose.IsGPosing && fx.BokehDof.Enabled && fx.BokehDof.FocusMode == DofFocusMode.WorldSpot,
                    }, turns: false);
                }
                ImGui.SetNextItemWidth(-1);
                if (ImGui.DragFloat3("##fx-dof-worldpos", ref worldPos, 0.02f, -5000f, 5000f, "%.2f"))
                    edit.Set(edit.Next with { WorldPos = worldPos, HasWorldPos = true });
                if (Ui.IconTextButton(FontAwesomeIcon.Video, "In front of camera##fx-dof-atcam", "Place the 3D focus point 2.5 m in front of the camera.",
                        enabled: session.CameraControl.ViewPose is not null) && session.CameraControl.ViewPose is { } pose)
                {
                    var p = pose.Position + Vector3.Transform(Vector3.UnitZ * 2.5f, Camera.PoseGizmo.Rotation(
                        Matrix4x4.CreateFromYawPitchRoll(pose.Yaw, -pose.Pitch, 0f)));
                    edit.Set(edit.Next with { WorldPos = p, HasWorldPos = true });
                }
                break;

            case DofFocusMode.ScreenPoint:
                edit.Slider2("Focus screen X / Y", "##fx-dof-screen", edit.Next.ScreenPos, 0f, 1f, "%.2f", static (n, v) => n with { ScreenPos = v });
                break;

            case DofFocusMode.Manual:
                edit.Slider("Focus distance (m)", "##fx-dof-manual", edit.Next.ManualDistance, 0.10f, 100f, "%.2f m", static (n, v) => n with { ManualDistance = v }, logarithmic: true);
                break;
        }

        edit.Slider("Aperture (f-stop)", "##fx-dof-aperture", edit.Next.Aperture, 1.0f, 16.0f, "f/%.1f", static (n, v) => n with { Aperture = v },
            help: "Lower f-stop gives shallower depth of field.");
        edit.Slider("Max blur radius", "##fx-dof-maxblur", edit.Next.MaxBlurRadius, 4f, 48f, "%.0f px", static (n, v) => n with { MaxBlurRadius = v });

        if (edit.Next.FocusMode != DofFocusMode.Manual && edit.Next.FocusMode != DofFocusMode.ScreenPoint)
            edit.Slider("Focus trim (m)", "##fx-dof-offset", edit.Next.FocusOffset, -2.0f, 2.0f, "%.2f m", static (n, v) => n with { FocusOffset = v },
                help: "Fine-tune focus slightly closer (-) or further (+) than the locked eyes.");

        if (ImGui.TreeNode("Advanced###fx-dof-advanced"))
        {
            edit.Combo("Sensor size", "##fx-dof-sensor", "##fx-dof-sensor-", DofSensorNames, (int)edit.Next.Sensor, static (n, v) => n with { Sensor = (DofSensorPreset)v });
            edit.Slider("Focus damping", "##fx-dof-smooth", edit.Next.FocusSmoothing, 0f, 1f, "%.2f", static (n, v) => n with { FocusSmoothing = v });
            edit.Slider("Sharp zone (m)", "##fx-dof-deadzone", edit.Next.FocusDeadZone, 0f, 0.5f, "%.2f m", static (n, v) => n with { FocusDeadZone = v });
            edit.Slider("Foreground blur", "##fx-dof-near", edit.Next.NearScale, 0f, 2f, "%.2f", static (n, v) => n with { NearScale = v });
            edit.Slider("Background blur", "##fx-dof-far", edit.Next.FarScale, 0f, 2f, "%.2f", static (n, v) => n with { FarScale = v });
            edit.Slider("Bokeh bloom", "##fx-dof-hlboost", edit.Next.HighlightBoost, 0f, 5f, "%.2f", static (n, v) => n with { HighlightBoost = v });
            edit.Slider("Bokeh threshold", "##fx-dof-hlthresh", edit.Next.HighlightThreshold, 0.1f, 2f, "%.2f", static (n, v) => n with { HighlightThreshold = v });
            edit.SliderInt("Aperture blades", "##fx-dof-blades", edit.Next.ApertureBlades, 0, 9, static (n, v) => n with { ApertureBlades = v is > 0 and < 5 ? 5 : v },
                help: "0 = round, 5-9 = polygonal.");
            edit.Slider("Blade roundness", "##fx-dof-curve", edit.Next.BladeCurvature, 0f, 1f, "%.2f", static (n, v) => n with { BladeCurvature = v });
            edit.Slider("Anamorphic squeeze", "##fx-dof-anamorphic", edit.Next.AnamorphicRatio, 1f, 2f, "%.2fx", static (n, v) => n with { AnamorphicRatio = v });
            edit.Combo("Debug view", "##fx-dof-debug", "##fx-dof-dbg-", DofDebugNames, (int)edit.Next.DebugView, static (n, v) => n with { DebugView = (DofDebugView)v });
            ImGui.TreePop();
        }

        if (edit.Changed)
            problem = fx.SetDof(edit.Next);
    }

    /// <summary>Copy and Paste effects. An older copy's fog is put on too, unless another GPose Together member has control of the scene.</summary>
    private void DrawCopyPaste(PoseSession session, PostFxController fx)
    {
        var holds = fx.ActiveCount > 0;
        UiHelpers.SameLineIfFits(UiHelpers.IconTextButtonWidth(FontAwesomeIcon.Copy, "Copy"));
        if (Ui.IconTextButton(FontAwesomeIcon.Copy, "Copy##fx-copy", holds
                    ? "Copy active post-processing effects to the clipboard."
                    : "Turn on at least one effect first.",
                enabled: holds))
        {
            if (fx.CaptureRecord() is { } record && PostFxRecords.ToText(record, out problem) is { } text)
                ImGui.SetClipboardText(text);
        }

        UiHelpers.SameLineIfFits(UiHelpers.IconTextButtonWidth(FontAwesomeIcon.Paste, "Paste"));
        if (Ui.IconTextButton(FontAwesomeIcon.Paste, "Paste##fx-paste", "Apply copied effects from the clipboard. They replace every effect in use, shader lights included."))
        {
            if (PostFxRecords.FromText(ImGui.GetClipboardText() ?? string.Empty, out problem) is { } record)
            {
                problem = fx.ApplyRecord(record);
                if (problem == null)
                    FogActions.ApplyOld(session, record);
            }
        }
    }

    private void DrawPresets(PoseSession session, PostFxController fx)
    {
        var store = session.PostFxPresets;
        var open = UiHelpers.Section("fx-presets", "Effects presets", store.Presets.Count.ToString());
        if (store.Unsaved)
            Ui.Hint("Test changes, not saved.");
        if (store.Problem is { } stored)
            Ui.Banner("fx-preset-store", Severity.Warning, stored);
        if (!open)
            return;

        var buttonWidth = UiHelpers.IconTextButtonWidth(FontAwesomeIcon.Save, "Replace");
        ImGui.SetNextItemWidth(MathF.Max(80 * Theme.Current.Metrics.Scale, ImGui.GetContentRegionAvail().X - buttonWidth - ImGui.GetStyle().ItemSpacing.X));
        var enter = ImGui.InputTextWithHint("##fx-preset-name", "Preset name", ref presetName, PostFxPresetStore.MaxName, ImGuiInputTextFlags.EnterReturnsTrue);
        UiHelpers.SameLineIfFits(buttonWidth);
        var record = fx.CaptureRecord();
        var refusal = record != null ? PostFxPresetStore.NameProblem(presetName) : PostFxPresetStore.Empty;
        var replaces = refusal == null && store.Find(presetName) != null;
        if ((Ui.IconTextButton(FontAwesomeIcon.Save, replaces ? "Replace##fx-preset-save" : "Save##fx-preset-save",
                 refusal ?? (replaces ? $"Replace the preset {presetName.Trim()}." : "Save the active effects as a preset."),
                 enabled: refusal == null) || (enter && refusal == null)) && record != null)
            problem = store.Save(presetName, record);

        if (store.Presets.Count == 0)
        {
            Ui.Hint("No effects presets yet.");
            return;
        }

        if (!ImGui.BeginTable("fx-presets-table", 2, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit))
            return;
        ImGui.TableSetupColumn("Preset", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("Actions", ImGuiTableColumnFlags.WidthFixed);
        foreach (var preset in store.Presets.ToArray())
            DrawPresetRow(session, store, fx, preset);
        ImGui.EndTable();
    }

    /// <summary>One preset's row. Apply puts an older preset's fog on too, unless another GPose Together member has control of the scene.</summary>
    private void DrawPresetRow(PoseSession session, PostFxPresetStore store, PostFxController fx, PostFxPreset preset)
    {
        ImGui.PushID($"fx-preset-{preset.Name}");
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(preset.Name);
        ImGui.TableNextColumn();

        if (Ui.IconButton("apply", FontAwesomeIcon.Check, "Apply this preset. It replaces every effect in use, shader lights included."))
        {
            problem = fx.ApplyRecord(preset.Record);
            if (problem == null)
                FogActions.ApplyOld(session, preset.Record);
        }

        ImGui.SameLine();
        if (Ui.IconButton("rename", FontAwesomeIcon.Pen, "Rename"))
        {
            presetRenaming = preset.Name;
            presetRenameText = preset.Name;
            ImGui.OpenPopup("rename-fx-preset");
        }
        if (presetRenaming == preset.Name &&
            UiHelpers.RenamePopup("rename-fx-preset", preset.Name, ref presetRenameText, PostFxPresetStore.MaxName, closeOnEscape))
            problem = store.Rename(preset.Name, presetRenameText);

        ImGui.SameLine();
        if (Ui.IconButton("delete", FontAwesomeIcon.Trash, "Delete", danger: true))
            ImGui.OpenPopup("delete-fx-preset");
        if (UiHelpers.ConfirmPopup("delete-fx-preset", $"Delete the effects preset {preset.Name}?", "Delete", closeOnEscape))
            problem = store.Delete(preset.Name);

        ImGui.PopID();
    }

    private void DrawGodRays(PoseSession session, PostFxController fx, PlaceGizmos? places)
    {
        var s = fx.GodRays;
        var status = fx.Status;
        if (!EffectSection("fx-godrays", "God rays", s.Enabled))
            return;

        var edit = new EffectEdit<GodRaySettings>(s, closeOnEscape);
        edit.Checkbox("Enable god rays##fx-godrays-on", s.Enabled, static (n, v) => n with { Enabled = v });
        Ui.Tooltip("Shafts of light from a direction, a spot or one of your lights.");

        if (!s.Enabled)
        {
            if (edit.Changed)
                problem = fx.SetGodRays(edit.Next);
            return;
        }

        // Mood presets in a compact wrapping row.
        if (EffectRows.Presets(GodRayPresets.Names, "##fx-godrays-preset-", static name => $"Apply the {name} mood preset without changing the source position.",
                width: static name => UiHelpers.IconTextButtonWidth(FontAwesomeIcon.Sun, name)) is { } preset)
            problem = fx.ApplyGodRayPreset(preset);
        edit.Reset("##fx-godrays-reset", GodRaySettings.Default with { Enabled = true }, width: UiHelpers.IconTextButtonWidth(FontAwesomeIcon.UndoAlt, "Reset"));

        edit.Combo("Source", "##fx-godrays-mode", "##fx-godrays-mode-", GodRaySourceNames, (int)s.SourceMode, static (n, v) => n with { SourceMode = (GodRaySourceMode)v });

        switch (edit.Next.SourceMode)
        {
            case GodRaySourceMode.Directional:
                edit.Slider("Angle", "##fx-godrays-angle", edit.Next.AngleDegrees, 0f, 360f, "%.0f°", static (n, v) => n with { AngleDegrees = v },
                    help: "0° is straight above; 90° is right; 315° is top-left.");
                break;

            case GodRaySourceMode.Screen:
                edit.Slider2("Screen X / Y", "##fx-godrays-screen", edit.Next.ScreenPos, -0.5f, 1.5f, "%.2f", static (n, v) => n with { ScreenPos = v },
                    help: "Normalised screen coordinates (0.5, 0.15 is top-centre).");
                break;

            case GodRaySourceMode.WorldSpot:
                var worldPos = edit.Next.WorldPos;
                if (!edit.Next.HasWorldPos && session.CameraControl.ViewPose is { } camStart)
                {
                    worldPos = camStart.Position + Vector3.Transform(Vector3.UnitZ * 3f, Camera.PoseGizmo.Rotation(
                        Matrix4x4.CreateFromYawPitchRoll(camStart.Yaw, -camStart.Pitch, 0f)));
                    edit.Set(edit.Next with { WorldPos = worldPos, HasWorldPos = true });
                }
                Ui.Label("Spot position");
                if (places != null)
                {
                    ImGui.SameLine();
                    places.Toggle("fx-godrays", () => new PlaceTarget
                    {
                        Id = "fx-godrays",
                        Turns = false,
                        Read = () => fx.GodRays.HasWorldPos ? (fx.GodRays.WorldPos, Quaternion.Identity) : null,
                        Write = (pos, _) => fx.SetGodRays(fx.GodRays with { WorldPos = pos, HasWorldPos = true }),
                        Live = () => session.GPose.IsGPosing && fx.GodRays.Enabled && fx.GodRays.SourceMode == GodRaySourceMode.WorldSpot,
                    }, turns: false);
                }
                ImGui.SetNextItemWidth(-1);
                if (ImGui.DragFloat3("##fx-godrays-worldpos", ref worldPos, 0.02f, -5000f, 5000f, "%.2f"))
                    edit.Set(edit.Next with { WorldPos = worldPos, HasWorldPos = true });
                if (Ui.IconTextButton(FontAwesomeIcon.Video, "At camera##fx-godrays-atcam", "Place the god ray spot where the camera is.",
                        enabled: session.CameraControl.ViewPose is not null) && session.CameraControl.ViewPose is { } pose)
                    edit.Set(edit.Next with { WorldPos = pose.Position, HasWorldPos = true });
                break;

            case GodRaySourceMode.Light:
                var lights = session.Lights.Views;
                var pickedLight = lights.FirstOrDefault(l => l.Id == edit.Next.LinkedLightId);
                Ui.Label("Linked light");
                ImGui.SetNextItemWidth(-1);
                if (ImGui.BeginCombo("##fx-godrays-light", pickedLight?.Label ?? (lights.Count == 0 ? "No lights" : "Pick a light")))
                {
                    closeOnEscape();
                    foreach (var light in lights)
                    {
                        if (ImGui.Selectable($"{light.Label}##fx-godrays-light-{light.Id}", light.Id == edit.Next.LinkedLightId))
                            edit.Set(edit.Next with { LinkedLightId = light.Id });
                    }
                    ImGui.EndCombo();
                }
                break;
        }

        edit.Slider("Intensity", "##fx-godrays-intensity", edit.Next.Intensity, 0f, 5f, "%.2f", static (n, v) => n with { Intensity = v });
        edit.Colour("Colour", "##fx-godrays-tint", edit.Next.Tint, static (n, v) => n with { Tint = v });
        edit.Slider("Length", "##fx-godrays-density", edit.Next.Density, 0.10f, 1.50f, "%.2f", static (n, v) => n with { Density = v });
        edit.Slider("Decay", "##fx-godrays-decay", edit.Next.Decay, 0.85f, 0.999f, "%.3f", static (n, v) => n with { Decay = v });
        edit.Slider("Threshold", "##fx-godrays-threshold", edit.Next.Threshold, 0f, 1f, "%.2f", static (n, v) => n with { Threshold = v });
        edit.Slider("Softness", "##fx-godrays-softness", edit.Next.Softness, 0.01f, 0.50f, "%.2f", static (n, v) => n with { Softness = v });
        edit.Checkbox("Sky depth mask (outdoors)##fx-godrays-depth", edit.Next.UseDepth, static (n, v) => n with { UseDepth = v });
        Ui.Tooltip("Restrict directional/screen emitters to distant sky depth (best outdoors) and apply foreground occlusion. Leave unchecked indoors without open sky, or use World spot / Light mode.");

        var fgOcc = edit.Next.ForegroundOcclusion;
        Ui.Label("Foreground occlusion");
        ImGui.SetNextItemWidth(-1);
        using (Ui.Disabled(!edit.Next.UseDepth && edit.Next.SourceMode is not (GodRaySourceMode.WorldSpot or GodRaySourceMode.Light)))
        {
            if (ImGui.SliderFloat("##fx-godrays-fg", ref fgOcc, 0f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
                edit.Set(edit.Next with { ForegroundOcclusion = fgOcc });
        }

        if (ImGui.TreeNode("Advanced###fx-godrays-advanced"))
        {
            edit.SliderInt("Samples", "##fx-godrays-samples", edit.Next.Samples, 16, 128, static (n, v) => n with { Samples = v });
            edit.Checkbox("Dither jitter##fx-godrays-jitter", edit.Next.UseJitter, static (n, v) => n with { UseJitter = v });
            edit.Slider("Source radius", "##fx-godrays-radius", edit.Next.SourceRadius, 0.05f, 2f, "%.2f", static (n, v) => n with { SourceRadius = v });
            edit.Slider("Falloff", "##fx-godrays-falloff", edit.Next.Falloff, 0f, 3f, "%.2f", static (n, v) => n with { Falloff = v });
            edit.Slider("Weight", "##fx-godrays-weight", edit.Next.Weight, 0f, 1f, "%.2f", static (n, v) => n with { Weight = v });
            edit.Slider("Core gradient", "##fx-godrays-core", edit.Next.CoreGradient, 0f, 1f, "%.2f", static (n, v) => n with { CoreGradient = v });
            edit.Checkbox("Filmic screen blend##fx-godrays-screenblend", edit.Next.ScreenBlend, static (n, v) => n with { ScreenBlend = v });
            edit.Slider("Sky depth", "##fx-godrays-skydepth", edit.Next.SkyDepth, 0.50f, 1f, "%.3f", static (n, v) => n with { SkyDepth = v });
            edit.Slider("Depth softness", "##fx-godrays-depthsoft", edit.Next.DepthSoftness, 0.001f, 0.10f, "%.3f", static (n, v) => n with { DepthSoftness = v });
            edit.Slider("Occlusion range", "##fx-godrays-occrange", edit.Next.OcclusionRange, 0.01f, 1f, "%.2f", static (n, v) => n with { OcclusionRange = v });
            edit.Slider("Edge sharpness", "##fx-godrays-sharp", edit.Next.BilateralSharpness, 0f, 100f, "%.0f", static (n, v) => n with { BilateralSharpness = v });
            edit.Checkbox("Auto-fade off-screen##fx-godrays-autofade", edit.Next.AutoFadeOffScreen, static (n, v) => n with { AutoFadeOffScreen = v });
            edit.Combo("Debug view", "##fx-godrays-debug", "##fx-godrays-dbg-", GodRayDebugNames, (int)edit.Next.DebugView, static (n, v) => n with { DebugView = (GodRayDebugView)v });

            var passKind = status.Bypass ? "Bypassed" : status.PreUiActive ? "Pre-UI" : (status.FramesRendered > 0 ? "Present fallback" : "waiting");
            var depthText = status.HasDepth ? (status.DepthFellBack ? "solid depth" : "hair depth") : "no depth";
            Ui.HintWrapped($"Render: {passKind}, {status.Width}x{status.Height}, {depthText} ({status.PreUiFrames} pre-UI / {status.FallbackFrames} fallback).");
            if (status.AoMidFrame is { Mode: not AoMidFrameMode.Off } mid)
                Ui.HintWrapped($"Mid-frame AO ({mid.Mode}): {mid.Frames} drawn, {mid.Validated} validated, {mid.Mismatches} mismatches, " +
                               $"{mid.FellBack} at end of frame, game AO {mid.GameAoWidth}x{mid.GameAoHeight} fmt {mid.GameAoFormat}" +
                               (mid.Latched ? ", switched off" : "") + ".");
            ImGui.TreePop();
        }

        if (edit.Changed)
            problem = fx.SetGodRays(edit.Next);
    }
}
