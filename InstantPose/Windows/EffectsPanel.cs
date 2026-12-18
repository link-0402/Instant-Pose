using System.Diagnostics;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using InstantPose.Game;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// Dedicated editor for all native Direct3D 11 Pre-UI post-processing effects (separate from native FFXIV <see cref="WorldPanel"/>).
/// Owns A/B bypass ("Compare original"), clipboard Copy/Paste, <c>EffectsPresets.json</c> presets, and each effect module.
/// </summary>
internal sealed class EffectsPanel(Action closeOnEscape)
{
    private static readonly string[] DepthLightDebugNames = ["Final", "Normals", "AO visibility", "Rim only", "AO applied", "AO masks (red protected, green hair, blue faded, white sky)", "AO normals"];
    private static readonly string[] AoQualityNames = ["Performance", "Balanced", "Quality"];
    private static readonly string[] BackdropModeNames = ["Solid", "Gradient", "Chroma green", "Chroma magenta", "Custom image", "Split grade only"];
    private static readonly string[] BackdropFitNames = ["Cover", "Contain", "Stretch"];
    private static readonly string[] BackdropDebugNames = ["Final", "Matte only"];
    private static readonly string[] FogDebugNames = ["Final", "Fog only"];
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
    private static readonly string[] ShaderLightTypeNames = ["Point", "Spot", "Area softbox"];
    private static readonly string[] ShaderLightDebugNames = ["Final", "Lighting only", "Shadows only"];
    private static readonly string[] SsgiDebugNames = ["Final", "Bounce only", "Raw bounce"];

    private string? problem;
    private string presetName = string.Empty;
    private string? presetRenaming;
    private string presetRenameText = string.Empty;

    public void Draw(PoseSession session, PlaceGizmos? places = null)
    {
        if (!session.GPose.IsGPosing)
        {
            Ui.EmptyState(FontAwesomeIcon.Magic, "Not in GPose", "Enter GPose to configure native post-processing effects.");
            return;
        }

        var fx = session.PostFx;
        var activeCount = fx.ActiveCount;

        if (Ui.IconTextButton(FontAwesomeIcon.UndoAlt, "Reset all##fx-reset-all",
                "Turn off and reset all native post-processing effects.",
                enabled: activeCount > 0 || fx.Bypass))
        {
            fx.ResetAll();
            problem = null;
        }

        var bypass = fx.Bypass;
        UiHelpers.SameLineIfFits(UiHelpers.ButtonWidth("Compare original"));
        if (Ui.ToggleButton("Compare original##fx-bypass", ref bypass, enabled: fx.AnyEnabled))
            fx.SetBypass(bypass);
        Ui.Tooltip("Temporarily bypass all Pre-UI effects without losing your settings.");

        DrawCopyPaste(fx);
        Ui.HelpTip("Effects render natively in Direct3D 11 right before FFXIV's HUD and overlays, with no ReShade required. Saved with scenes and effects presets.");

        if ((problem ?? fx.Status.Problem) is { } err)
            Ui.Banner("fx-problem", Severity.Warning, err);

        DrawPresets(session, fx);
        DrawDepthLighting(fx);
        DrawDepthBackdrop(session, fx);
        DrawDropShadow(session, fx);
        DrawHeightFog(session, fx);
        DrawParticles(session, fx);
        DrawGodRays(session, fx, places);
        DrawBloomFlare(fx);
        DrawBokehDof(session, fx, places);
        DrawColorGrade(session, fx);
        DrawEngineHooks(fx);
        DrawShaderLights(session, fx, places);
        DrawSsgi(fx);
    }

    private void DrawShaderLights(PoseSession session, PostFxController fx, PlaceGizmos? places)
    {
        var s = fx.ShaderLights;
        Ui.SectionHeader("Shader PBR lights (G-Buffer)", s.Enabled ? $"{s.Lights.Count(l => l.Enabled)} on" : "Off");

        var next = s;
        var changed = false;

        var enabled = s.Enabled;
        if (Ui.Checkbox("Enable shader PBR lights##fx-sl-on", ref enabled))
        {
            next = next with { Enabled = enabled };
            changed = true;
        }
        Ui.Tooltip("Unlimited (up to 24) GGX PBR lights using captured G-Buffer normals, albedo, roughness & depth contact shadows. Auto-enables G-Buffer capture.");

        if (!s.Enabled)
        {
            if (changed)
                problem = fx.SetShaderLights(next);
            return;
        }
        DrawGBufferStatus(fx.Status, "fx-sl-gbuf", "shader lights");

        var (anchor, camFwd) = ResolveLightAnchor(session);
        if (Ui.IconTextButton(FontAwesomeIcon.Plus, "Add light##fx-sl-add", "Add a shader PBR light in front of the camera.",
                enabled: next.Lights.Length < ShaderLightsSettings.MaxLights))
        {
            var camPos = anchor + (-camFwd) * 1.2f + Vector3.UnitY * 1.4f;
            var newItem = new ShaderLightItem
            {
                Id = Guid.NewGuid().ToString("N")[..6],
                Name = $"Shader Light {next.Lights.Length + 1}",
                Type = ShaderLightType.Point,
                Position = camPos,
                Direction = camFwd,
            };
            next = next with { Lights = [.. next.Lights, newItem] };
            changed = true;
        }

        var firstPreset = true;
        foreach (var preset in ShaderLightsPresets.Names)
        {
            var shortName = preset.Split(' ')[0];
            if (!firstPreset)
                UiHelpers.SameLineIfFits(UiHelpers.ButtonWidth(shortName));
            firstPreset = false;
            if (ImGui.SmallButton($"{shortName}##fx-sl-preset-{shortName}") &&
                ShaderLightsPresets.Apply(next, preset, anchor, camFwd) is { } applied)
            {
                next = applied;
                changed = true;
            }
            Ui.Tooltip($"Apply {preset} around the selected actor/camera.");
        }

        var includeNative = next.IncludeNativeLights;
        if (Ui.Checkbox("Mirror placed native lights##fx-sl-native", ref includeNative))
        {
            next = next with { IncludeNativeLights = includeNative };
            changed = true;
        }

        var gInt = next.GlobalIntensity;
        Ui.Label("Master intensity");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-sl-global", ref gInt, 0f, 3.0f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { GlobalIntensity = gInt };
            changed = true;
        }

        if (ImGui.TreeNode($"Shader lights ({next.Lights.Length}/{ShaderLightsSettings.MaxLights})###fx-sl-list"))
        {
            var list = next.Lights.ToList();
            var listDirty = false;
            for (var idx = 0; idx < list.Count; idx++)
            {
                var l = list[idx];
                ImGui.PushID($"fx-sl-item-{l.Id}");
                var lOn = l.Enabled;
                if (ImGui.Checkbox($"##on", ref lOn))
                {
                    list[idx] = l with { Enabled = lOn };
                    listDirty = true;
                }
                ImGui.SameLine();
                var open = ImGui.TreeNode($"{l.Name} ({ShaderLightTypeNames[(int)l.Type]})###fx-sl-node");
                if (places != null)
                {
                    ImGui.SameLine();
                    var lightId = l.Id;
                    places.Toggle(
                        $"fx-sl-{lightId}",
                        () => new PlaceTarget
                        {
                            Id = $"fx-sl-{lightId}",
                            Turns = l.Type != ShaderLightType.Point,
                            Read = () =>
                            {
                                var cur = fx.ShaderLights.Lights.FirstOrDefault(x => x.Id == lightId);
                                return cur == null ? null : (cur.Position, RotationFromDirection(cur.Direction));
                            },
                            Write = (pos, rot) =>
                            {
                                var arr = fx.ShaderLights.Lights.ToArray();
                                var find = Array.FindIndex(arr, x => x.Id == lightId);
                                if (find < 0) return null;
                                var dir = Vector3.Transform(-Vector3.UnitZ, rot);
                                if (dir.LengthSquared() < 1e-5f) dir = arr[find].Direction;
                                arr[find] = arr[find] with { Position = pos, Direction = Vector3.Normalize(dir) };
                                return fx.SetShaderLights(fx.ShaderLights with { Lights = arr });
                            },
                            Live = () => session.GPose.IsGPosing && fx.ShaderLights.Enabled && fx.ShaderLights.Lights.Any(x => x.Id == lightId),
                        },
                        turns: l.Type != ShaderLightType.Point);
                }

                if (open)
                {
                    var cur = list[idx];
                    var lType = (int)cur.Type;
                    Ui.Label("Type");
                    ImGui.SetNextItemWidth(-1);
                    if (ImGui.BeginCombo("##type", ShaderLightTypeNames[Math.Clamp(lType, 0, ShaderLightTypeNames.Length - 1)]))
                    {
                        closeOnEscape();
                        for (var t = 0; t < ShaderLightTypeNames.Length; t++)
                        {
                            if (ImGui.Selectable($"{ShaderLightTypeNames[t]}##t{t}", t == lType))
                            {
                                cur = cur with { Type = (ShaderLightType)t };
                                listDirty = true;
                            }
                        }
                        ImGui.EndCombo();
                    }

                    var lPos = cur.Position;
                    Ui.Label("Position");
                    ImGui.SetNextItemWidth(-1);
                    if (ImGui.DragFloat3("##pos", ref lPos, 0.02f, -5000f, 5000f, "%.2f"))
                    {
                        cur = cur with { Position = lPos };
                        listDirty = true;
                    }

                    var lCol = cur.Color;
                    Ui.Label("Colour");
                    ImGui.SetNextItemWidth(-1);
                    if (ImGui.ColorEdit3("##col", ref lCol))
                    {
                        cur = cur with { Color = lCol };
                        listDirty = true;
                    }

                    var lInt = cur.Intensity;
                    Ui.Label("Intensity");
                    ImGui.SetNextItemWidth(-1);
                    if (ImGui.SliderFloat("##int", ref lInt, 0f, 30f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
                    {
                        cur = cur with { Intensity = lInt };
                        listDirty = true;
                    }

                    var lRange = cur.Range;
                    Ui.Label("Range (m)");
                    ImGui.SetNextItemWidth(-1);
                    if (ImGui.SliderFloat("##rng", ref lRange, 0.5f, 40f, "%.1f m", ImGuiSliderFlags.AlwaysClamp))
                    {
                        cur = cur with { Range = lRange };
                        listDirty = true;
                    }

                    if (cur.Type == ShaderLightType.AreaSoftbox)
                    {
                        var rad = cur.SoftboxRadius;
                        Ui.Label("Softbox radius");
                        ImGui.SetNextItemWidth(-1);
                        if (ImGui.SliderFloat("##sbrad", ref rad, 0.05f, 2.5f, "%.2f m", ImGuiSliderFlags.AlwaysClamp))
                        {
                            cur = cur with { SoftboxRadius = rad };
                            listDirty = true;
                        }
                    }

                    var shOn = cur.CastShadows;
                    if (Ui.Checkbox("Contact shadows##sh", ref shOn))
                    {
                        cur = cur with { CastShadows = shOn };
                        listDirty = true;
                    }

                    if (ImGui.SmallButton("Remove light##rm"))
                    {
                        list.RemoveAt(idx);
                        listDirty = true;
                        ImGui.TreePop();
                        ImGui.PopID();
                        break;
                    }

                    if (listDirty)
                        list[idx] = cur;
                    ImGui.TreePop();
                }
                ImGui.PopID();
            }

            if (listDirty)
            {
                next = next with { Lights = list.ToArray() };
                changed = true;
            }
            ImGui.TreePop();
        }

        if (ImGui.TreeNode("Advanced###fx-sl-adv"))
        {
            var shStr = next.ShadowStrength;
            Ui.Label("Shadow strength");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-sl-shstr", ref shStr, 0f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { ShadowStrength = shStr };
                changed = true;
            }

            var sss = next.SssWrap;
            Ui.Label("Skin wrap SSS");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-sl-sss", ref sss, 0f, 0.8f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { SssWrap = sss };
                changed = true;
            }

            var dbg = (int)next.DebugView;
            Ui.Label("Debug view");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo("##fx-sl-dbg", ShaderLightDebugNames[Math.Clamp(dbg, 0, ShaderLightDebugNames.Length - 1)]))
            {
                closeOnEscape();
                for (var i = 0; i < ShaderLightDebugNames.Length; i++)
                {
                    if (ImGui.Selectable($"{ShaderLightDebugNames[i]}##fx-sl-d{i}", i == dbg))
                    {
                        next = next with { DebugView = (ShaderLightDebugView)i };
                        changed = true;
                    }
                }
                ImGui.EndCombo();
            }

            ImGui.TreePop();
        }

        if (changed)
            problem = fx.SetShaderLights(next);
    }

    private void DrawSsgi(PostFxController fx)
    {
        var s = fx.Ssgi;
        Ui.SectionHeader("Bounce lighting (SSGI)", s.Enabled ? "On" : "Off");

        var next = s;
        var changed = false;

        var enabled = s.Enabled;
        if (Ui.Checkbox("Enable screen-space GI##fx-gi-on", ref enabled))
        {
            next = next with { Enabled = enabled };
            changed = true;
        }
        Ui.Tooltip("Half-res horizon indirect bounce lighting from nearby surfaces and colored studio walls. Auto-enables G-Buffer capture.");

        if (!s.Enabled)
        {
            if (changed)
                problem = fx.SetSsgi(next);
            return;
        }
        DrawGBufferStatus(fx.Status, "fx-gi-gbuf", "bounce light");

        var firstPreset = true;
        foreach (var preset in SsgiPresets.Names)
        {
            var shortName = preset.Split(' ')[0];
            if (!firstPreset)
                UiHelpers.SameLineIfFits(UiHelpers.ButtonWidth(shortName));
            firstPreset = false;
            if (ImGui.SmallButton($"{shortName}##fx-gi-preset-{shortName}"))
                problem = fx.ApplySsgiPreset(preset);
        }

        var intensity = next.Intensity;
        Ui.Label("Bounce intensity");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-gi-int", ref intensity, 0f, 3f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { Intensity = intensity };
            changed = true;
        }

        var rad = next.RadiusMeters;
        Ui.Label("Gather radius (m)");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-gi-rad", ref rad, 0.2f, 6f, "%.2f m", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { RadiusMeters = rad };
            changed = true;
        }

        var sat = next.Saturation;
        Ui.Label("Bounce saturation");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-gi-sat", ref sat, 0f, 2.5f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { Saturation = sat };
            changed = true;
        }

        var dbg = (int)next.DebugView;
        Ui.Label("Debug view");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##fx-gi-dbg", SsgiDebugNames[Math.Clamp(dbg, 0, SsgiDebugNames.Length - 1)]))
        {
            closeOnEscape();
            for (var i = 0; i < SsgiDebugNames.Length; i++)
            {
                if (ImGui.Selectable($"{SsgiDebugNames[i]}##fx-gi-d{i}", i == dbg))
                {
                    next = next with { DebugView = (SsgiDebugView)i };
                    changed = true;
                }
            }
            ImGui.EndCombo();
        }

        if (changed)
            problem = fx.SetSsgi(next);
    }

    /// <summary>The G-Buffer line under a section that can't draw without it (shader lights, SSGI); shown without the
    /// Experimental captures being open.</summary>
    private static void DrawGBufferStatus(PostFxStatus st, string id, string what)
    {
        if (st.GBufferWaiting)
            Ui.Banner(id, Severity.Warning, $"G-Buffer not captured this frame, so {what} can't draw. It is captured while the game draws the 3D scene; if this stays, the capture didn't find the scene's G-Buffer pass.");
        else if (st.GBufferActive)
            Ui.HintWrapped($"G-Buffer captured ({st.GBufferWidth}x{st.GBufferHeight}).");
        else
            Ui.HintWrapped("Waiting for the G-Buffer...");
    }

    private static (Vector3 Anchor, Vector3 Forward) ResolveLightAnchor(PoseSession session)
    {
        var fwd = -Vector3.UnitZ;
        var pos = Vector3.Zero;
        if (Camera.GameCamera.Read() is { View: var v } && Matrix4x4.Invert(v, out var invV))
        {
            pos = invV.Translation;
            fwd = Vector3.Normalize(new Vector3(-invV.M31, -invV.M32, -invV.M33));
        }
        var targetPos = session.ResolveFocusEyeWorld(null) ?? (pos + fwd * 2.5f);
        targetPos.Y = MathF.Max(pos.Y - 1.2f, targetPos.Y - 1.1f);
        return (targetPos, fwd);
    }

    private static Quaternion RotationFromDirection(Vector3 dir)
    {
        var d = dir.LengthSquared() > 1e-5f ? Vector3.Normalize(dir) : -Vector3.UnitZ;
        var yaw = MathF.Atan2(-d.X, -d.Z);
        var pitch = MathF.Asin(Math.Clamp(d.Y, -0.999f, 0.999f));
        return Quaternion.CreateFromYawPitchRoll(yaw, pitch, 0f);
    }

    private void DrawEngineHooks(PostFxController fx)
    {
        var s = fx.EngineHooks;
        var st = fx.Status;
        Ui.SectionHeader("Experimental (Engine Hooks)", s.AnyEnabled ? "On" : "Off");
        if (!ImGui.TreeNode("Experimental engine captures###fx-experimental"))
            return;

        var next = s;
        var changed = false;

        var capGbuf = next.CaptureGBuffer;
        if (Ui.Checkbox("[Experimental] Capture G-Buffer MRTs##fx-eh-gbuf", ref capGbuf))
        {
            next = next with { CaptureGBuffer = capGbuf };
            changed = true;
        }
        Ui.Tooltip("Captures FFXIV's opaque solid G-Buffer (Normals, Material/ORM, Albedo) for inspection and upcoming PBR shader lights / SSGI.");

        if (next.CaptureGBuffer)
        {
            var gbufDbg = (int)next.GBufferDebugView;
            Ui.Label("G-Buffer debug view");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo("##fx-eh-gbuf-dbg", GBufferDebugNames[Math.Clamp(gbufDbg, 0, GBufferDebugNames.Length - 1)]))
            {
                closeOnEscape();
                for (var i = 0; i < GBufferDebugNames.Length; i++)
                {
                    if (ImGui.Selectable($"{GBufferDebugNames[i]}##fx-eh-gbuf-dbg-{i}", i == gbufDbg))
                    {
                        next = next with { GBufferDebugView = (GBufferDebugView)i };
                        changed = true;
                    }
                }
                ImGui.EndCombo();
            }

            var gbufLine = st.GBufferActive
                ? $"G-Buffer capture active ({st.GBufferWidth}x{st.GBufferHeight})."
                : "G-Buffer capture waiting for opaque solid MRT pass...";
            Ui.HintWrapped(gbufLine);
        }

        if (changed)
            problem = fx.SetEngineHooks(next);

        ImGui.TreePop();
    }

    private void DrawDepthLighting(PostFxController fx)
    {
        var s = fx.DepthLighting;
        Ui.SectionHeader("Contact shadows & rim", s.Enabled ? "On" : "Off");

        var next = s;
        var changed = false;

        var enabled = s.Enabled;
        if (Ui.Checkbox("Enable contact shadows & rim##fx-dl-on", ref enabled))
        {
            next = next with { Enabled = enabled };
            changed = true;
        }
        Ui.Tooltip("Screen-space contact shadows (ambient occlusion) under feet, in folds and where props meet, and an editorial silhouette rim light. Each half has its own switch below.");

        if (!s.Enabled)
        {
            if (changed)
                problem = fx.SetDepthLighting(next);
            return;
        }

        UiHelpers.SameLineIfFits(UiHelpers.ButtonWidth("Reset"));
        if (ImGui.SmallButton("Reset##fx-dl-reset"))
        {
            next = DepthLightingSettings.Default with { Enabled = true };
            changed = true;
        }
        Ui.Tooltip("Reset contact shadows and rim light to their defaults.");

        DrawContactShadows(fx, ref next, ref changed);
        DrawRimLight(fx, ref next, ref changed);

        if (ImGui.TreeNode("Debug view###fx-dl-advanced"))
        {
            var dbgIdx = (int)next.DebugView;
            Ui.Label("Debug view", "Shows one stage on its own; no later effect is drawn over it.");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo("##fx-dl-debug", DepthLightDebugNames[Math.Clamp(dbgIdx, 0, DepthLightDebugNames.Length - 1)]))
            {
                closeOnEscape();
                for (var i = 0; i < DepthLightDebugNames.Length; i++)
                {
                    if (ImGui.Selectable($"{DepthLightDebugNames[i]}##fx-dl-dbg-{i}", i == dbgIdx))
                    {
                        next = next with { DebugView = (DepthLightDebugView)i };
                        changed = true;
                    }
                }
                ImGui.EndCombo();
            }
            ImGui.TreePop();
        }

        if (changed)
            problem = fx.SetDepthLighting(next);
    }

    private void DrawDropShadow(PoseSession session, PostFxController fx)
    {
        var s = fx.DropShadow;
        var host = session.PostFxHost;
        Ui.SectionHeader("Drop shadow", s.Enabled ? "On" : "Off");

        var next = s;
        var changed = false;

        var enabled = s.Enabled;
        if (Ui.Checkbox("Enable drop shadow##fx-ds-on", ref enabled))
        {
            next = next with { Enabled = enabled };
            changed = true;
        }
        Ui.Tooltip("A soft offset shadow of your actors, cast onto whatever is behind them.");

        if (!s.Enabled)
        {
            if (changed)
                problem = fx.SetDropShadow(next);
            return;
        }

        if (host.LastDropShadowProblem is { } dsErr)
            Ui.Banner("fx-ds-problem", Severity.Warning, dsErr);
        Ui.HintWrapped("Follows the picked actors, or the focus actor when none is picked.");

        var color = next.Color;
        Ui.Label("Colour");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.ColorEdit3("##fx-ds-color", ref color))
        {
            next = next with { Color = color };
            changed = true;
        }

        var opacity = next.Opacity;
        Ui.Label("Opacity");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-ds-opacity", ref opacity, 0f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { Opacity = opacity };
            changed = true;
        }

        var angle = next.AngleDegrees;
        Ui.Label("Angle", "The way the shadow falls on screen: 0° right, 90° down, 180° left, 270° up.");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-ds-angle", ref angle, 0f, 360f, "%.0f°", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { AngleDegrees = angle };
            changed = true;
        }

        var distance = next.DistanceMeters;
        Ui.Label("Distance (m)");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-ds-distance", ref distance, 0f, 2f, "%.2f m", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { DistanceMeters = distance };
            changed = true;
        }

        var softness = next.SoftnessMeters;
        Ui.Label("Softness (m)");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-ds-softness", ref softness, 0f, 0.5f, "%.3f m", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { SoftnessMeters = softness };
            changed = true;
        }

        var outline = next.OutlineMeters;
        Ui.Label("Outline width (m)", "Grows the shadow evenly around the actor. With Distance 0 and Softness 0 it is a crisp outline.");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-ds-outline", ref outline, 0f, 0.30f, "%.3f m", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { OutlineMeters = outline };
            changed = true;
        }

        if (ImGui.TreeNode("Subject key###fx-ds-key"))
        {
            var margin = next.MarginMeters;
            Ui.Label("Margin (m)", "How far around the actor's bones still counts as the actor (hair, clothes, held items).");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-ds-margin", ref margin, 0f, 1f, "%.2f m", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { MarginMeters = margin };
                changed = true;
            }

            var floorOffset = next.FloorOffsetMeters;
            Ui.Label("Floor offset (m)", "Where the actor is cut from the floor, above their feet; raise it if the floor casts a shadow too.");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-ds-floor", ref floorOffset, -0.5f, 0.5f, "%.2f m", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { FloorOffsetMeters = floorOffset };
                changed = true;
            }

            var behind = next.BehindSubjectOnly;
            if (Ui.Checkbox("Only behind the subject##fx-ds-behind", ref behind))
            {
                next = next with { BehindSubjectOnly = behind };
                changed = true;
            }
            Ui.Tooltip("Keep the shadow off anything nearer the camera than the actor.");

            var matte = next.DebugView == DropShadowDebugView.Matte;
            if (Ui.Checkbox("Show matte##fx-ds-matte", ref matte))
            {
                next = next with { DebugView = matte ? DropShadowDebugView.Matte : DropShadowDebugView.Final };
                changed = true;
            }
            Ui.Tooltip("Show what counts as the actor in white, to tune the margin and floor offset.");

            ImGui.TreePop();
        }

        if (changed)
            problem = fx.SetDropShadow(next);
    }

    private void DrawContactShadows(PostFxController fx, ref DepthLightingSettings next, ref bool changed)
    {
        var aoOn = next.AoEnabled;
        if (Ui.Checkbox("Contact shadows (AO)##fx-dl-aoon", ref aoOn))
        {
            next = next with { AoEnabled = aoOn };
            changed = true;
        }
        Ui.Tooltip("Darkens ambient light where surfaces crowd each other: creases, contact under feet and hands, folds of cloth. Drawn before shader lights and bounce light, so their light isn't darkened.");
        if (!next.AoEnabled)
            return;

        ImGui.Indent();
        var firstPreset = true;
        foreach (var name in DepthLightingPresets.AoNames)
        {
            if (!firstPreset)
                UiHelpers.SameLineIfFits(UiHelpers.ButtonWidth(name));
            firstPreset = false;
            if (ImGui.SmallButton($"{name}##fx-dl-aopreset-{name}"))
                problem = fx.ApplyDepthLightingPreset(name);
            Ui.Tooltip(name switch
            {
                "Contact" => "Tight contact shadows (0.25 m) with thin occluders: feet, hands, folds.",
                "Studio" => "Balanced portrait AO (0.6 m).",
                "Grounded" => "Room-scale grounding for interiors (1.2 m): furniture and walls darken the floor near them.",
                _ => "Gentle AO at the highest quality, with strong highlight protection.",
            });
        }

        var aoStr = next.AoStrength;
        Ui.Label("Strength", "1 is the measured occlusion; higher deepens it, lower softens it.");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-dl-aostr", ref aoStr, 0f, 2f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { AoStrength = aoStr };
            changed = true;
        }

        var aoRad = next.AoRadiusMeters;
        Ui.Label("Radius (m)", "How far around a point other surfaces can shadow it, in metres.");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-dl-aorad", ref aoRad, 0.10f, 2.5f, "%.2f m", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { AoRadiusMeters = aoRad };
            changed = true;
        }

        var aoThick = next.AoThicknessMeters;
        Ui.Label("Thickness (m)", "How deep things are taken to be behind their visible face. Thin keeps hair, fingers and poles from casting dark halos on what's behind them; thick makes walls and furniture occlude fully.");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-dl-aothick", ref aoThick, 0.02f, 1.5f, "%.2f m", ImGuiSliderFlags.AlwaysClamp | ImGuiSliderFlags.Logarithmic))
        {
            next = next with { AoThicknessMeters = aoThick };
            changed = true;
        }

        var qIdx = (int)next.AoQuality;
        Ui.Label("Quality", "Performance: half resolution, 2 slices x 4 steps. Balanced: render resolution, 2 x 6. Quality: render resolution, 3 x 8. A still camera refines the result over a few frames at any setting.");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##fx-dl-aoq", AoQualityNames[Math.Clamp(qIdx, 0, AoQualityNames.Length - 1)]))
        {
            closeOnEscape();
            for (var i = 0; i < AoQualityNames.Length; i++)
            {
                if (ImGui.Selectable($"{AoQualityNames[i]}##fx-dl-aoq-{i}", i == qIdx))
                {
                    next = next with { AoQuality = (AoQuality)i };
                    changed = true;
                }
            }
            ImGui.EndCombo();
        }

        // Hooked: effects are drawing now (Disable unhooks outside GPose); FramesRendered alone never resets.
        if (fx.Status is { Hooked: true, FramesRendered: > 0, GBufferActive: false })
            Ui.HintWrapped("No G-Buffer this frame: AO takes normals from depth alone, coloured bounce is off, and highlight protection assumes a mid-grey surface.");

        if (ImGui.TreeNode("More###fx-dl-ao-more"))
        {
            var protect = next.AoProtectHighlights;
            Ui.Label("Protect highlights", "A heuristic: where a pixel is much brighter than its albedo it is taken to be lit directly (sun, lamps, speculars, glow) and keeps its light. It can also spare bright surfaces that are only ambient-lit.");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-dl-aoprot", ref protect, 0f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { AoProtectHighlights = protect };
                changed = true;
            }

            var bounce = next.AoColoredBounce;
            if (Ui.Checkbox("Coloured bounce##fx-dl-aobounce", ref bounce))
            {
                next = next with { AoColoredBounce = bounce };
                changed = true;
            }
            Ui.Tooltip("Light bouncing between bright surfaces lifts their shadows and tints them with the surface colour; dark surfaces keep the full shadow. Needs the G-Buffer.");

            var hair = next.AoHairAmount;
            Ui.Label("On hair", "How much contact shadow hair receives where it is in front of the body. Hair strands make noisy depth, so less is cleaner.");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-dl-aohair", ref hair, 0f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { AoHairAmount = hair };
                changed = true;
            }

            var fadeStart = next.AoFadeStartMeters;
            Ui.Label("Fade from (m)", "The AO starts fading out at this distance from the camera.");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-dl-aofade0", ref fadeStart, 0.5f, 500f, "%.1f m", ImGuiSliderFlags.Logarithmic | ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { AoFadeStartMeters = fadeStart, AoFadeEndMeters = MathF.Max(next.AoFadeEndMeters, fadeStart + 0.5f) };
                changed = true;
            }

            var fadeEnd = next.AoFadeEndMeters;
            Ui.Label("Gone by (m)", "Beyond this distance there is no AO.");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-dl-aofade1", ref fadeEnd, 1f, 1000f, "%.1f m", ImGuiSliderFlags.Logarithmic | ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { AoFadeEndMeters = fadeEnd, AoFadeStartMeters = MathF.Min(next.AoFadeStartMeters, MathF.Max(0.5f, fadeEnd - 0.5f)) };
                changed = true;
            }

            ImGui.TreePop();
        }
        ImGui.Unindent();
    }

    private void DrawRimLight(PostFxController fx, ref DepthLightingSettings next, ref bool changed)
    {
        var rimOn = next.RimEnabled;
        if (Ui.Checkbox("Silhouette rim light##fx-dl-rimon", ref rimOn))
        {
            next = next with { RimEnabled = rimOn };
            changed = true;
        }
        Ui.Tooltip("Adds a Fresnel rim of light along silhouettes, from a direction you pick or the brightest light. Uses the G-Buffer's smooth normals when available.");
        if (!next.RimEnabled)
            return;

        ImGui.Indent();
        var firstPreset = true;
        foreach (var name in DepthLightingPresets.RimNames)
        {
            var shortName = name.Split(' ')[0];
            if (!firstPreset)
                UiHelpers.SameLineIfFits(UiHelpers.ButtonWidth(shortName));
            firstPreset = false;
            if (ImGui.SmallButton($"{shortName}##fx-dl-rimpreset-{shortName}"))
                problem = fx.ApplyDepthLightingPreset(name);
            Ui.Tooltip($"Apply the {name} rim preset.");
        }

        var rimInt = next.RimIntensity;
        Ui.Label("Rim intensity");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-dl-rimint", ref rimInt, 0f, 4f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { RimIntensity = rimInt };
            changed = true;
        }

        var rimCol = next.RimColor;
        Ui.Label("Rim colour");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.ColorEdit3("##fx-dl-rimcol", ref rimCol))
        {
            next = next with { RimColor = rimCol };
            changed = true;
        }

        var rimAng = next.RimAngleDegrees;
        Ui.Label("Rim azimuth");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-dl-rimang", ref rimAng, 0f, 360f, "%.0f°", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { RimAngleDegrees = rimAng };
            changed = true;
        }

        if (ImGui.TreeNode("More###fx-dl-rim-more"))
        {
            var rimPow = next.RimPower;
            Ui.Label("Rim sharpness");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-dl-rimpow", ref rimPow, 1f, 8f, "%.1f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { RimPower = rimPow };
                changed = true;
            }

            var linkBright = next.RimLinkBrightestLight;
            if (Ui.Checkbox("Link rim direction to brightest light##fx-dl-rimlink", ref linkBright))
            {
                next = next with { RimLinkBrightestLight = linkBright };
                changed = true;
            }
            ImGui.TreePop();
        }
        ImGui.Unindent();
    }

    private void DrawDepthBackdrop(PoseSession session, PostFxController fx)
    {
        var s = fx.Backdrop;
        var host = session.PostFxHost;
        Ui.SectionHeader("Depth backdrop", s.Enabled ? "On" : "Off");

        var next = s;
        var changed = false;

        var enabled = s.Enabled;
        if (Ui.Checkbox("Enable depth backdrop##fx-bd-on", ref enabled))
        {
            next = next with { Enabled = enabled };
            changed = true;
        }
        Ui.Tooltip("Cut out your character behind any depth plane for instant studio backdrops, chroma keys, custom images, or split grading.");

        if (!s.Enabled)
        {
            if (changed)
                problem = fx.SetBackdrop(next);
            return;
        }

        if (host.LastBackdropProblem is { } bdErr)
            Ui.Banner("fx-bd-problem", Severity.Warning, bdErr);

        var firstPreset = true;
        foreach (var name in BackdropPresets.Names)
        {
            var shortName = name.Split(' ')[0];
            if (!firstPreset)
                UiHelpers.SameLineIfFits(UiHelpers.ButtonWidth(shortName));
            firstPreset = false;
            if (ImGui.SmallButton($"{shortName}##fx-bd-preset-{name}"))
                problem = fx.ApplyBackdropPreset(name);
            Ui.Tooltip($"Apply the {name} backdrop preset without changing depth cutoff.");
        }
        UiHelpers.SameLineIfFits(UiHelpers.ButtonWidth("Reset"));
        if (ImGui.SmallButton("Reset##fx-bd-reset"))
        {
            next = BackdropSettings.Default with { Enabled = true };
            changed = true;
        }

        Ui.Label("Mode");
        ImGui.SetNextItemWidth(-1);
        var modeIdx = (int)next.Mode;
        if (ImGui.BeginCombo("##fx-bd-mode", BackdropModeNames[Math.Clamp(modeIdx, 0, BackdropModeNames.Length - 1)]))
        {
            closeOnEscape();
            for (var i = 0; i < BackdropModeNames.Length; i++)
            {
                if (ImGui.Selectable($"{BackdropModeNames[i]}##fx-bd-mode-{i}", i == modeIdx))
                {
                    next = next with { Mode = (BackdropMode)i };
                    changed = true;
                }
            }
            ImGui.EndCombo();
        }

        var cutoff = next.CutoffMeters;
        Ui.Label("Cutoff distance (m)");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-bd-cutoff", ref cutoff, 0.20f, 100f, "%.2f m", ImGuiSliderFlags.Logarithmic | ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { CutoffMeters = cutoff };
            changed = true;
        }

        var snapDist = session.SnapBackdropCutoffMeters();
        if (Ui.IconTextButton(FontAwesomeIcon.Crosshairs, "Snap behind actor##fx-bd-snap",
                snapDist is { } d ? $"Set cutoff 0.80 m behind the selected actor ({d:F2} m)." : "No actor or camera found.",
                enabled: snapDist != null) && snapDist is { } snapped)
        {
            next = next with { CutoffMeters = snapped };
            changed = true;
        }

        var feather = next.FeatherMeters;
        Ui.Label("Edge feather (m)");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-bd-feather", ref feather, 0.005f, 5.0f, "%.3f m", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { FeatherMeters = feather };
            changed = true;
        }

        var opacity = next.Opacity;
        Ui.Label("Opacity");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-bd-opacity", ref opacity, 0f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { Opacity = opacity };
            changed = true;
        }

        if (next.Mode is BackdropMode.Solid or BackdropMode.Gradient)
        {
            var topCol = next.TopColor;
            Ui.Label(next.Mode == BackdropMode.Solid ? "Colour" : "Top colour");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.ColorEdit3("##fx-bd-topcol", ref topCol))
            {
                next = next with { TopColor = topCol };
                changed = true;
            }
        }

        if (next.Mode == BackdropMode.Gradient)
        {
            var botCol = next.BottomColor;
            Ui.Label("Bottom colour");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.ColorEdit3("##fx-bd-botcol", ref botCol))
            {
                next = next with { BottomColor = botCol };
                changed = true;
            }
        }

        if (next.Mode == BackdropMode.CustomImage)
        {
            var currentImg = next.ImageFile ?? "None";
            Ui.Label("Backdrop image", "PNG/JPG/BMP placed in your InstantPose Backdrops folder.");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo("##fx-bd-img", currentImg))
            {
                closeOnEscape();
                if (ImGui.Selectable("None##fx-bd-img-none", next.ImageFile == null))
                {
                    next = next with { ImageFile = null };
                    changed = true;
                }
                foreach (var f in host.BackdropFiles)
                {
                    if (ImGui.Selectable($"{f}##fx-bd-img-{f}", string.Equals(f, next.ImageFile, StringComparison.OrdinalIgnoreCase)))
                    {
                        next = next with { ImageFile = f };
                        changed = true;
                    }
                }
                ImGui.EndCombo();
            }
            if (Ui.IconTextButton(FontAwesomeIcon.Sync, "Refresh##fx-bd-refresh", "Rescan Backdrops folder."))
                host.RefreshAssetLists();
            if (host.BackdropsFolder != null)
            {
                UiHelpers.SameLineIfFits(UiHelpers.IconTextButtonWidth(FontAwesomeIcon.FolderOpen, "Open folder"));
                if (Ui.IconTextButton(FontAwesomeIcon.FolderOpen, "Open folder##fx-bd-folder", "Open the Backdrops folder in Explorer."))
                    OpenFolder(host.BackdropsFolder);
            }

            var fitIdx = (int)next.FitMode;
            Ui.Label("Image fit");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo("##fx-bd-fit", BackdropFitNames[Math.Clamp(fitIdx, 0, BackdropFitNames.Length - 1)]))
            {
                closeOnEscape();
                for (var i = 0; i < BackdropFitNames.Length; i++)
                {
                    if (ImGui.Selectable($"{BackdropFitNames[i]}##fx-bd-fit-{i}", i == fitIdx))
                    {
                        next = next with { FitMode = (BackdropFitMode)i };
                        changed = true;
                    }
                }
                ImGui.EndCombo();
            }

            var imgScale = next.ImageScale;
            Ui.Label("Image zoom");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-bd-imgscale", ref imgScale, 0.25f, 4.0f, "%.2fx", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { ImageScale = imgScale };
                changed = true;
            }

            var imgExp = next.ImageExposure;
            Ui.Label("Image exposure");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-bd-imgexp", ref imgExp, -4f, 4f, "%.2f EV", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { ImageExposure = imgExp };
                changed = true;
            }
        }

        if (next.Mode == BackdropMode.SplitGradeOnly)
        {
            var bgExp = next.BgExposure;
            Ui.Label("Background exposure");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-bd-bgexp", ref bgExp, -4f, 4f, "%.2f EV", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { BgExposure = bgExp };
                changed = true;
            }

            var bgSat = next.BgSaturation;
            Ui.Label("Background saturation");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-bd-bgsat", ref bgSat, 0f, 2f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { BgSaturation = bgSat };
                changed = true;
            }
        }

        if (ImGui.TreeNode("Advanced###fx-bd-advanced"))
        {
            var inv = next.InvertMask;
            if (Ui.Checkbox("Invert mask (replace foreground)##fx-bd-invert", ref inv))
            {
                next = next with { InvertMask = inv };
                changed = true;
            }

            var spill = next.SpillSuppression;
            Ui.Label("Edge decontamination");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-bd-spill", ref spill, 0f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { SpillSuppression = spill };
                changed = true;
            }

            if (next.Mode == BackdropMode.Gradient)
            {
                var horizon = next.Horizon;
                Ui.Label("Gradient horizon");
                ImGui.SetNextItemWidth(-1);
                if (ImGui.SliderFloat("##fx-bd-horizon", ref horizon, 0f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
                {
                    next = next with { Horizon = horizon };
                    changed = true;
                }

                var radial = next.RadialAmount;
                Ui.Label("Radial studio spot");
                ImGui.SetNextItemWidth(-1);
                if (ImGui.SliderFloat("##fx-bd-radial", ref radial, 0f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
                {
                    next = next with { RadialAmount = radial };
                    changed = true;
                }
            }

            if (next.Mode == BackdropMode.CustomImage)
            {
                var pan = next.ImagePan;
                Ui.Label("Image pan");
                ImGui.SetNextItemWidth(-1);
                if (ImGui.SliderFloat2("##fx-bd-pan", ref pan, -1f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
                {
                    next = next with { ImagePan = pan };
                    changed = true;
                }

                var roll = next.FollowCameraRoll;
                if (Ui.Checkbox("Follow camera Dutch roll##fx-bd-roll", ref roll))
                {
                    next = next with { FollowCameraRoll = roll };
                    changed = true;
                }
            }

            if (next.Mode is BackdropMode.SplitGradeOnly or BackdropMode.CustomImage)
            {
                var bgTemp = next.BgTemperature;
                Ui.Label("Background temp");
                ImGui.SetNextItemWidth(-1);
                if (ImGui.SliderFloat("##fx-bd-bgtemp", ref bgTemp, -1f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
                {
                    next = next with { BgTemperature = bgTemp };
                    changed = true;
                }

                var bgTint = next.BgTint;
                Ui.Label("Background tint");
                ImGui.SetNextItemWidth(-1);
                if (ImGui.SliderFloat("##fx-bd-bgtint", ref bgTint, -1f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
                {
                    next = next with { BgTint = bgTint };
                    changed = true;
                }
            }

            var dbgIdx = (int)next.DebugView;
            Ui.Label("Debug view");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo("##fx-bd-debug", BackdropDebugNames[Math.Clamp(dbgIdx, 0, BackdropDebugNames.Length - 1)]))
            {
                closeOnEscape();
                for (var i = 0; i < BackdropDebugNames.Length; i++)
                {
                    if (ImGui.Selectable($"{BackdropDebugNames[i]}##fx-bd-dbg-{i}", i == dbgIdx))
                    {
                        next = next with { DebugView = (BackdropDebugView)i };
                        changed = true;
                    }
                }
                ImGui.EndCombo();
            }

            ImGui.TreePop();
        }

        if (changed)
            problem = fx.SetBackdrop(next);
    }

    private void DrawHeightFog(PoseSession session, PostFxController fx)
    {
        var s = fx.HeightFog;
        Ui.SectionHeader("Height fog & mist", s.Enabled ? "On" : "Off");

        var next = s;
        var changed = false;

        var enabled = s.Enabled;
        if (Ui.Checkbox("Enable height fog##fx-fog-on", ref enabled))
        {
            next = next with { Enabled = enabled };
            changed = true;
        }
        Ui.Tooltip("World-space distance haze and ground-anchored volumetric mist with Instant Pose light scattering.");

        if (!s.Enabled)
        {
            if (changed)
                problem = fx.SetHeightFog(next);
            return;
        }

        var firstPreset = true;
        foreach (var name in HeightFogPresets.Names)
        {
            var shortName = name.Split(' ')[0];
            if (!firstPreset)
                UiHelpers.SameLineIfFits(UiHelpers.ButtonWidth(shortName));
            firstPreset = false;
            if (ImGui.SmallButton($"{shortName}##fx-fog-preset-{shortName}"))
                problem = fx.ApplyHeightFogPreset(name);
            Ui.Tooltip($"Apply the {name} mist preset while keeping floor Y.");
        }
        UiHelpers.SameLineIfFits(UiHelpers.ButtonWidth("Reset"));
        if (ImGui.SmallButton("Reset##fx-fog-reset"))
        {
            next = HeightFogSettings.Default with { Enabled = true };
            changed = true;
        }

        var density = next.Density;
        Ui.Label("Distance density");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-fog-density", ref density, 0f, 0.30f, "%.3f", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { Density = density };
            changed = true;
        }

        var heightDens = next.HeightDensity;
        Ui.Label("Ground mist density");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-fog-hdensity", ref heightDens, 0f, 2.0f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { HeightDensity = heightDens };
            changed = true;
        }

        var floorY = next.FloorY;
        Ui.Label("Mist floor Y");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.DragFloat("##fx-fog-floory", ref floorY, 0.05f, -5000f, 5000f, "%.2f m"))
        {
            next = next with { FloorY = floorY };
            changed = true;
        }

        var feetY = session.SnapFogFloorY();
        if (Ui.IconTextButton(FontAwesomeIcon.ShoePrints, "Snap floor to actor feet##fx-fog-snap",
                feetY is { } fy ? $"Place the mist floor at the actor's grounded feet ({fy:F2} m)." : "No actor found.",
                enabled: feetY != null) && feetY is { } snappedY)
        {
            next = next with { FloorY = snappedY };
            changed = true;
        }

        var falloff = next.HeightFalloff;
        Ui.Label("Height falloff");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-fog-falloff", ref falloff, 0.05f, 5.0f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { HeightFalloff = falloff };
            changed = true;
        }

        var fogCol = next.FogColor;
        Ui.Label("Fog colour");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.ColorEdit3("##fx-fog-col", ref fogCol))
        {
            next = next with { FogColor = fogCol };
            changed = true;
        }

        var scatterStr = next.LightScatterStrength;
        Ui.Label("Light scatter boost");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-fog-scatter", ref scatterStr, 0f, 4f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { LightScatterStrength = scatterStr };
            changed = true;
        }

        var linkLights = next.LinkLights;
        if (Ui.Checkbox("Link placed Instant Pose lights##fx-fog-lights", ref linkLights))
        {
            next = next with { LinkLights = linkLights };
            changed = true;
        }

        if (ImGui.TreeNode("Advanced###fx-fog-advanced"))
        {
            var startDist = next.StartDistance;
            Ui.Label("Start distance (m)");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-fog-start", ref startDist, 0f, 50f, "%.1f m", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { StartDistance = startDist };
                changed = true;
            }

            var farCap = next.FarFogCap;
            Ui.Label("Far sky distance cap (m)");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-fog-cap", ref farCap, 10f, 500f, "%.0f m", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { FarFogCap = farCap };
                changed = true;
            }

            var maxOp = next.MaxOpacity;
            Ui.Label("Max opacity");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-fog-maxop", ref maxOp, 0f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { MaxOpacity = maxOp };
                changed = true;
            }

            var scCol = next.ScatterColor;
            Ui.Label("Scatter tint");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.ColorEdit3("##fx-fog-sccol", ref scCol))
            {
                next = next with { ScatterColor = scCol };
                changed = true;
            }

            var aniso = next.Anisotropy;
            Ui.Label("Anisotropy (H-G g)");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-fog-aniso", ref aniso, -0.8f, 0.92f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { Anisotropy = aniso };
                changed = true;
            }

            var noiseAmt = next.NoiseAmount;
            Ui.Label("Mist turbulence");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-fog-noise", ref noiseAmt, 0f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { NoiseAmount = noiseAmt };
                changed = true;
            }

            var noiseScale = next.NoiseScale;
            Ui.Label("Mist noise scale");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-fog-nscale", ref noiseScale, 0.05f, 2f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { NoiseScale = noiseScale };
                changed = true;
            }

            var freeze = next.FreezeNoise;
            if (Ui.Checkbox("Freeze mist drift##fx-fog-freeze", ref freeze))
            {
                next = next with { FreezeNoise = freeze };
                changed = true;
            }

            var phase = next.NoisePhase;
            Ui.Label("Mist phase");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-fog-phase", ref phase, 0f, 20f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { NoisePhase = phase };
                changed = true;
            }

            var dbgIdx = (int)next.DebugView;
            Ui.Label("Debug view");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo("##fx-fog-debug", FogDebugNames[Math.Clamp(dbgIdx, 0, FogDebugNames.Length - 1)]))
            {
                closeOnEscape();
                for (var i = 0; i < FogDebugNames.Length; i++)
                {
                    if (ImGui.Selectable($"{FogDebugNames[i]}##fx-fog-dbg-{i}", i == dbgIdx))
                    {
                        next = next with { DebugView = (HeightFogDebugView)i };
                        changed = true;
                    }
                }
                ImGui.EndCombo();
            }

            ImGui.TreePop();
        }

        if (changed)
            problem = fx.SetHeightFog(next);
    }

    private void DrawParticles(PoseSession session, PostFxController fx)
    {
        var s = fx.Particles;
        var host = session.PostFxHost;
        Ui.SectionHeader("Atmospheric particles", s.Enabled ? "On" : "Off");

        var next = s;
        var changed = false;

        var enabled = s.Enabled;
        if (Ui.Checkbox("Enable GPU particles##fx-pt-on", ref enabled))
        {
            next = next with { Enabled = enabled };
            changed = true;
        }
        Ui.Tooltip("Depth-occluded instanced floating dust motes, petals, snow, embers, rain streaks, or bokeh orbs.");

        if (!s.Enabled)
        {
            if (changed)
                problem = fx.SetParticles(next);
            return;
        }

        if (host.LastParticleProblem is { } ptErr)
            Ui.Banner("fx-pt-problem", Severity.Warning, ptErr);

        var firstPreset = true;
        foreach (var name in ParticlePresets.Names)
        {
            var shortName = name.Split(' ')[0];
            if (!firstPreset)
                UiHelpers.SameLineIfFits(UiHelpers.ButtonWidth(shortName));
            firstPreset = false;
            if (ImGui.SmallButton($"{shortName}##fx-pt-preset-{shortName}"))
                problem = fx.ApplyParticlePreset(name);
            Ui.Tooltip($"Apply the {name} particle preset.");
        }
        UiHelpers.SameLineIfFits(UiHelpers.ButtonWidth("Reset"));
        if (ImGui.SmallButton("Reset##fx-pt-reset"))
        {
            next = ParticleSettings.Default with { Enabled = true };
            changed = true;
        }

        var styleIdx = (int)next.Style;
        Ui.Label("Style");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##fx-pt-style", ParticleStyleNames[Math.Clamp(styleIdx, 0, ParticleStyleNames.Length - 1)]))
        {
            closeOnEscape();
            for (var i = 0; i < ParticleStyleNames.Length; i++)
            {
                if (ImGui.Selectable($"{ParticleStyleNames[i]}##fx-pt-style-{i}", i == styleIdx))
                {
                    next = next with { Style = (ParticleStyle)i };
                    changed = true;
                }
            }
            ImGui.EndCombo();
        }

        var count = next.Count;
        Ui.Label("Particle count");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderInt("##fx-pt-count", ref count, 16, 1024))
        {
            next = next with { Count = count };
            changed = true;
        }

        var size = next.Size;
        Ui.Label("Particle size (m)");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-pt-size", ref size, 0.008f, 0.30f, "%.3f m", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { Size = size };
            changed = true;
        }

        var opacity = next.Opacity;
        Ui.Label("Opacity");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-pt-opacity", ref opacity, 0f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { Opacity = opacity };
            changed = true;
        }

        var speed = next.Speed;
        Ui.Label("Motion speed");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-pt-speed", ref speed, 0f, 4f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { Speed = speed };
            changed = true;
        }

        var freeze = next.FreezeTime;
        if (Ui.Checkbox("Freeze motion (GPose pause)##fx-pt-freeze", ref freeze))
        {
            next = next with { FreezeTime = freeze };
            changed = true;
        }

        if (next.FreezeTime)
        {
            var phase = next.TimePhase;
            Ui.Label("Scrub phase");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-pt-phase", ref phase, 0f, 20f, "%.2f s", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { TimePhase = phase };
                changed = true;
            }
        }

        if (ImGui.TreeNode("Advanced###fx-pt-advanced"))
        {
            var anchorIdx = (int)next.Anchor;
            Ui.Label("Anchor box around");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo("##fx-pt-anchor", ParticleAnchorNames[Math.Clamp(anchorIdx, 0, ParticleAnchorNames.Length - 1)]))
            {
                closeOnEscape();
                for (var i = 0; i < ParticleAnchorNames.Length; i++)
                {
                    if (ImGui.Selectable($"{ParticleAnchorNames[i]}##fx-pt-anchor-{i}", i == anchorIdx))
                    {
                        next = next with { Anchor = (ParticleAnchor)i };
                        changed = true;
                    }
                }
                ImGui.EndCombo();
            }

            var col = next.Color;
            Ui.Label("Primary colour");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.ColorEdit3("##fx-pt-col1", ref col))
            {
                next = next with { Color = col };
                changed = true;
            }

            var col2 = next.SecondaryColor;
            Ui.Label("Secondary colour");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.ColorEdit3("##fx-pt-col2", ref col2))
            {
                next = next with { SecondaryColor = col2 };
                changed = true;
            }

            var bright = next.Brightness;
            Ui.Label("Brightness");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-pt-bright", ref bright, 0.1f, 6f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { Brightness = bright };
                changed = true;
            }

            var add = next.Additive;
            if (Ui.Checkbox("Additive glow blend##fx-pt-add", ref add))
            {
                next = next with { Additive = add };
                changed = true;
            }

            var dSoft = next.DepthSoftness;
            Ui.Label("Depth fade softness (m)");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-pt-dsoft", ref dSoft, 0.02f, 2f, "%.2f m", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { DepthSoftness = dSoft };
                changed = true;
            }

            var spriteCur = next.SpriteFile ?? "Procedural";
            Ui.Label("Custom sprite PNG");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo("##fx-pt-sprite", spriteCur))
            {
                closeOnEscape();
                if (ImGui.Selectable("Procedural##fx-pt-sprite-none", next.SpriteFile == null))
                {
                    next = next with { SpriteFile = null };
                    changed = true;
                }
                foreach (var f in host.SpriteFiles)
                {
                    if (ImGui.Selectable($"{f}##fx-pt-sprite-{f}", string.Equals(f, next.SpriteFile, StringComparison.OrdinalIgnoreCase)))
                    {
                        next = next with { SpriteFile = f };
                        changed = true;
                    }
                }
                ImGui.EndCombo();
            }
            if (Ui.IconTextButton(FontAwesomeIcon.Sync, "Refresh##fx-pt-refresh", "Rescan Sprites folder."))
                host.RefreshAssetLists();
            if (host.SpritesFolder != null)
            {
                UiHelpers.SameLineIfFits(UiHelpers.IconTextButtonWidth(FontAwesomeIcon.FolderOpen, "Open folder"));
                if (Ui.IconTextButton(FontAwesomeIcon.FolderOpen, "Open folder##fx-pt-folder", "Open the Sprites folder in Explorer."))
                    OpenFolder(host.SpritesFolder);
            }

            var dbgIdx = (int)next.DebugView;
            Ui.Label("Debug view");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo("##fx-pt-debug", ParticleDebugNames[Math.Clamp(dbgIdx, 0, ParticleDebugNames.Length - 1)]))
            {
                closeOnEscape();
                for (var i = 0; i < ParticleDebugNames.Length; i++)
                {
                    if (ImGui.Selectable($"{ParticleDebugNames[i]}##fx-pt-dbg-{i}", i == dbgIdx))
                    {
                        next = next with { DebugView = (ParticleDebugView)i };
                        changed = true;
                    }
                }
                ImGui.EndCombo();
            }

            ImGui.TreePop();
        }

        if (changed)
            problem = fx.SetParticles(next);
    }

    private void DrawBloomFlare(PostFxController fx)
    {
        var s = fx.BloomFlare;
        Ui.SectionHeader("Bloom & anamorphic flares", s.Enabled ? "On" : "Off");

        var next = s;
        var changed = false;

        var enabled = s.Enabled;
        if (Ui.Checkbox("Enable bloom & flares##fx-bloom-on", ref enabled))
        {
            next = next with { Enabled = enabled };
            changed = true;
        }
        Ui.Tooltip("6-mip Karis dual-filter bloom, 35mm halation, Pro-Mist diffusion, and depth-occluded anamorphic streaks from placed Instant Pose lights.");

        if (!s.Enabled)
        {
            if (changed)
                problem = fx.SetBloomFlare(next);
            return;
        }

        var firstPreset = true;
        foreach (var name in BloomFlarePresets.Names)
        {
            var shortName = name.Split(' ')[0];
            if (!firstPreset)
                UiHelpers.SameLineIfFits(UiHelpers.ButtonWidth(shortName));
            firstPreset = false;
            if (ImGui.SmallButton($"{shortName}##fx-bloom-preset-{shortName}"))
                problem = fx.ApplyBloomFlarePreset(name);
            Ui.Tooltip($"Apply the {name} bloom and flare look.");
        }
        UiHelpers.SameLineIfFits(UiHelpers.ButtonWidth("Reset"));
        if (ImGui.SmallButton("Reset##fx-bloom-reset"))
        {
            next = BloomFlareSettings.Default with { Enabled = true };
            changed = true;
        }

        var intensity = next.Intensity;
        Ui.Label("Bloom intensity");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-bloom-int", ref intensity, 0f, 3f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { Intensity = intensity };
            changed = true;
        }

        var threshold = next.Threshold;
        Ui.Label("Threshold");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-bloom-thresh", ref threshold, 0f, 3f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { Threshold = threshold };
            changed = true;
        }

        var radius = next.Radius;
        Ui.Label("Spread radius");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-bloom-radius", ref radius, 0.25f, 2.5f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { Radius = radius };
            changed = true;
        }

        var halation = next.Halation;
        Ui.Label("35mm warm halation");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-bloom-hal", ref halation, 0f, 2f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { Halation = halation };
            changed = true;
        }

        var proMist = next.ProMist;
        Ui.Label("Pro-Mist glow");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-bloom-promist", ref proMist, 0f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { ProMist = proMist };
            changed = true;
        }

        var flares = next.EnableFlares;
        if (Ui.Checkbox("Light-linked anamorphic streaks##fx-bloom-flares", ref flares))
        {
            next = next with { EnableFlares = flares };
            changed = true;
        }

        if (next.EnableFlares)
        {
            var flareInt = next.FlareIntensity;
            Ui.Label("Streak intensity");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-bloom-fint", ref flareInt, 0f, 3f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { FlareIntensity = flareInt };
                changed = true;
            }

            var flareLen = next.FlareLength;
            Ui.Label("Streak length");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-bloom-flen", ref flareLen, 0.05f, 1.5f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { FlareLength = flareLen };
                changed = true;
            }

            var ghosts = next.FlareGhosts;
            Ui.Label("Lens ghosts");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-bloom-ghosts", ref ghosts, 0f, 2f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { FlareGhosts = ghosts };
                changed = true;
            }
        }

        if (ImGui.TreeNode("Advanced###fx-bloom-advanced"))
        {
            var knee = next.SoftKnee;
            Ui.Label("Soft threshold knee");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-bloom-knee", ref knee, 0.05f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { SoftKnee = knee };
                changed = true;
            }

            var thick = next.FlareThickness;
            Ui.Label("Streak thickness");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-bloom-fthick", ref thick, 0.003f, 0.08f, "%.3f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { FlareThickness = thick };
                changed = true;
            }

            var ang = next.FlareAngleDegrees;
            Ui.Label("Streak angle");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-bloom-fang", ref ang, -90f, 90f, "%.0f°", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { FlareAngleDegrees = ang };
                changed = true;
            }

            var useLightCol = next.FlareUseLightColor;
            if (Ui.Checkbox("Inherit placed light colour##fx-bloom-fcol", ref useLightCol))
            {
                next = next with { FlareUseLightColor = useLightCol };
                changed = true;
            }

            var fTint = next.FlareTint;
            Ui.Label("Flare tint");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.ColorEdit3("##fx-bloom-ftint", ref fTint))
            {
                next = next with { FlareTint = fTint };
                changed = true;
            }

            var tol = next.FlareOcclusionTolerance;
            Ui.Label("Depth occlusion bias (m)");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-bloom-ftol", ref tol, 0.02f, 2.0f, "%.2f m", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { FlareOcclusionTolerance = tol };
                changed = true;
            }

            var dbgIdx = (int)next.DebugView;
            Ui.Label("Debug view");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo("##fx-bloom-debug", BloomDebugNames[Math.Clamp(dbgIdx, 0, BloomDebugNames.Length - 1)]))
            {
                closeOnEscape();
                for (var i = 0; i < BloomDebugNames.Length; i++)
                {
                    if (ImGui.Selectable($"{BloomDebugNames[i]}##fx-bloom-dbg-{i}", i == dbgIdx))
                    {
                        next = next with { DebugView = (BloomDebugView)i };
                        changed = true;
                    }
                }
                ImGui.EndCombo();
            }

            ImGui.TreePop();
        }

        if (changed)
            problem = fx.SetBloomFlare(next);
    }

    private void DrawColorGrade(PoseSession session, PostFxController fx)
    {
        var s = fx.ColorGrade;
        var host = session.PostFxHost;
        Ui.SectionHeader("Color grading & LUTs", s.Enabled ? "On" : "Off");

        var next = s;
        var changed = false;

        var enabled = s.Enabled;
        if (Ui.Checkbox("Enable color grading##fx-grade-on", ref enabled))
        {
            next = next with { Enabled = enabled };
            changed = true;
        }
        Ui.Tooltip("Final Pre-UI color grading, .cube 3D LUTs, radial CA, film grain, and vignette. FFXIV HUD & menus stay 100% untinted.");

        if (!s.Enabled)
        {
            if (changed)
                problem = fx.SetColorGrade(next);
            return;
        }

        if (host.LastGradeProblem is { } lutErr)
            Ui.Banner("fx-grade-problem", Severity.Warning, lutErr);

        var firstPreset = true;
        foreach (var name in ColorGradePresets.Names)
        {
            var shortName = name.Split(' ')[0];
            if (!firstPreset)
                UiHelpers.SameLineIfFits(UiHelpers.ButtonWidth(shortName));
            firstPreset = false;
            if (ImGui.SmallButton($"{shortName}##fx-grade-preset-{shortName}"))
                problem = fx.ApplyColorGradePreset(name);
            Ui.Tooltip($"Apply {name} color grade without clearing your selected .cube LUT.");
        }
        UiHelpers.SameLineIfFits(UiHelpers.ButtonWidth("Reset"));
        if (ImGui.SmallButton("Reset##fx-grade-reset"))
        {
            next = ColorGradeSettings.Default with { Enabled = true };
            changed = true;
        }

        // 3D .cube LUT selector
        var currentLut = next.LutFile ?? "None";
        Ui.Label("3D LUT (.cube)", host.LastLutLoaded ? $"Loaded {host.LastLutSize}³ LUT cleanly." : "Drop .cube files in the InstantPose LUTs folder.");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##fx-grade-lut", currentLut))
        {
            closeOnEscape();
            if (ImGui.Selectable("None##fx-grade-lut-none", next.LutFile == null))
            {
                next = next with { LutFile = null };
                changed = true;
            }
            foreach (var f in host.LutFiles)
            {
                if (ImGui.Selectable($"{f}##fx-grade-lut-{f}", string.Equals(f, next.LutFile, StringComparison.OrdinalIgnoreCase)))
                {
                    next = next with { LutFile = f };
                    changed = true;
                }
            }
            ImGui.EndCombo();
        }
        if (Ui.IconTextButton(FontAwesomeIcon.Sync, "Refresh##fx-grade-refresh", "Rescan LUTs folder."))
            host.RefreshAssetLists();
        if (host.LutsFolder != null)
        {
            UiHelpers.SameLineIfFits(UiHelpers.IconTextButtonWidth(FontAwesomeIcon.FolderOpen, "Open folder"));
            if (Ui.IconTextButton(FontAwesomeIcon.FolderOpen, "Open folder##fx-grade-folder", "Open the LUTs folder in Explorer."))
                OpenFolder(host.LutsFolder);
        }

        if (next.LutFile != null)
        {
            var lutStr = next.LutStrength;
            Ui.Label("LUT strength");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-grade-lutstr", ref lutStr, 0f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { LutStrength = lutStr };
                changed = true;
            }
        }

        var exp = next.ExposureEv;
        Ui.Label("Exposure (EV)");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-grade-exp", ref exp, -4f, 4f, "%.2f EV", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { ExposureEv = exp };
            changed = true;
        }

        var temp = next.Temperature;
        Ui.Label("Temperature");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-grade-temp", ref temp, -1f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { Temperature = temp };
            changed = true;
        }

        var tint = next.Tint;
        Ui.Label("Tint");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-grade-tint", ref tint, -1f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { Tint = tint };
            changed = true;
        }

        var contrast = next.Contrast;
        Ui.Label("Contrast");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-grade-contrast", ref contrast, -1f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { Contrast = contrast };
            changed = true;
        }

        var vibrance = next.Vibrance;
        Ui.Label("Vibrance");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-grade-vib", ref vibrance, -1f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { Vibrance = vibrance };
            changed = true;
        }

        var sat = next.Saturation;
        Ui.Label("Saturation");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-grade-sat", ref sat, -1f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { Saturation = sat };
            changed = true;
        }

        var tmIdx = (int)next.Tonemap;
        Ui.Label("Filmic tonemap");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##fx-grade-tm", TonemapNames[Math.Clamp(tmIdx, 0, TonemapNames.Length - 1)]))
        {
            closeOnEscape();
            for (var i = 0; i < TonemapNames.Length; i++)
            {
                if (ImGui.Selectable($"{TonemapNames[i]}##fx-grade-tm-{i}", i == tmIdx))
                {
                    next = next with { Tonemap = (TonemapMode)i };
                    changed = true;
                }
            }
            ImGui.EndCombo();
        }

        var grain = next.GrainAmount;
        Ui.Label("Film grain");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-grade-grain", ref grain, 0f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { GrainAmount = grain };
            changed = true;
        }

        var vig = next.VignetteAmount;
        Ui.Label("Vignette");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-grade-vig", ref vig, 0f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { VignetteAmount = vig };
            changed = true;
        }

        if (ImGui.TreeNode("Advanced###fx-grade-advanced"))
        {
            var sh = next.Shadows;
            Ui.Label("Shadows");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-grade-shadows", ref sh, -1f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { Shadows = sh };
                changed = true;
            }

            var mid = next.Midtones;
            Ui.Label("Midtones");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-grade-mids", ref mid, -1f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { Midtones = mid };
                changed = true;
            }

            var hi = next.Highlights;
            Ui.Label("Highlights");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-grade-hi", ref hi, -1f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { Highlights = hi };
                changed = true;
            }

            var splitStr = next.SplitStrength;
            Ui.Label("Split toning strength");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-grade-splitstr", ref splitStr, 0f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { SplitStrength = splitStr };
                changed = true;
            }

            var shTint = next.ShadowTint;
            Ui.Label("Shadow tint");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.ColorEdit3("##fx-grade-shtint", ref shTint))
            {
                next = next with { ShadowTint = shTint };
                changed = true;
            }

            var hiTint = next.HighlightTint;
            Ui.Label("Highlight tint");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.ColorEdit3("##fx-grade-hitint", ref hiTint))
            {
                next = next with { HighlightTint = hiTint };
                changed = true;
            }

            var ca = next.ChromaticAberration;
            Ui.Label("Chromatic aberration");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-grade-ca", ref ca, 0f, 3f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { ChromaticAberration = ca };
                changed = true;
            }

            var grainFreeze = next.GrainFreeze;
            if (Ui.Checkbox("Freeze grain seed##fx-grade-gfreeze", ref grainFreeze))
            {
                next = next with { GrainFreeze = grainFreeze };
                changed = true;
            }

            var grainColored = next.GrainColored;
            if (Ui.Checkbox("Color film grain##fx-grade-gcolor", ref grainColored))
            {
                next = next with { GrainColored = grainColored };
                changed = true;
            }

            var vigRound = next.VignetteRoundness;
            Ui.Label("Vignette roundness");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-grade-viground", ref vigRound, 0f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { VignetteRoundness = vigRound };
                changed = true;
            }

            var vigFeather = next.VignetteFeather;
            Ui.Label("Vignette feather");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-grade-vigfeather", ref vigFeather, 0.05f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { VignetteFeather = vigFeather };
                changed = true;
            }

            var dbgIdx = (int)next.DebugView;
            Ui.Label("Debug view");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo("##fx-grade-debug", GradeDebugNames[Math.Clamp(dbgIdx, 0, GradeDebugNames.Length - 1)]))
            {
                closeOnEscape();
                for (var i = 0; i < GradeDebugNames.Length; i++)
                {
                    if (ImGui.Selectable($"{GradeDebugNames[i]}##fx-grade-dbg-{i}", i == dbgIdx))
                    {
                        next = next with { DebugView = (ColorGradeDebugView)i };
                        changed = true;
                    }
                }
                ImGui.EndCombo();
            }

            ImGui.TreePop();
        }

        if (changed)
            problem = fx.SetColorGrade(next);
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
        Ui.SectionHeader("Bokeh depth of field", s.Enabled ? "On" : "Off");

        var next = s;
        var changed = false;

        var enabled = s.Enabled;
        if (Ui.Checkbox("Enable bokeh DoF##fx-dof-on", ref enabled))
        {
            next = next with { Enabled = enabled };
            changed = true;
        }
        Ui.Tooltip("Physical thin-lens optical DoF with bone-locked Eye AF, polygonal bokeh, and hair-strand depth.");

        if (!s.Enabled)
        {
            if (changed)
                problem = fx.SetDof(next);
            return;
        }

        if (s.FocusMode == DofFocusMode.ScreenPoint)
            Ui.Hint($"Focus: screen ({s.ScreenPos.X:F2}, {s.ScreenPos.Y:F2}) • {host.LastFocalLengthMm:F0} mm f/{s.Aperture:F1}");
        else
            Ui.Hint($"Focus: {host.LastFocusDistanceMeters:F2} m • {host.LastFocalLengthMm:F0} mm f/{s.Aperture:F1}" +
                    (s.FocusMode == DofFocusMode.TargetEyeAF ? (host.LastEyeTargetResolved ? " (Eye AF locked)" : " (manual fallback)") : string.Empty));
        Ui.HintWrapped("Tip: turn off FFXIV's own Depth of Field in GPose Camera Settings to avoid double blur.");

        var firstPreset = true;
        foreach (var name in DofPresets.Names)
        {
            var shortName = name.Split(' ')[0];
            if (!firstPreset)
                UiHelpers.SameLineIfFits(UiHelpers.ButtonWidth(shortName));
            firstPreset = false;
            if (ImGui.SmallButton($"{shortName}##fx-dof-preset-{shortName}"))
                problem = fx.ApplyDofPreset(name);
            Ui.Tooltip($"Apply {name} optical settings without changing focus mode or target.");
        }
        UiHelpers.SameLineIfFits(UiHelpers.ButtonWidth("Reset"));
        if (ImGui.SmallButton("Reset##fx-dof-reset"))
        {
            next = DofSettings.Default with { Enabled = true };
            changed = true;
        }

        Ui.Label("Focus mode");
        ImGui.SetNextItemWidth(-1);
        var modeIdx = (int)s.FocusMode;
        if (ImGui.BeginCombo("##fx-dof-mode", DofFocusNames[Math.Clamp(modeIdx, 0, DofFocusNames.Length - 1)]))
        {
            closeOnEscape();
            for (var i = 0; i < DofFocusNames.Length; i++)
            {
                if (ImGui.Selectable($"{DofFocusNames[i]}##fx-dof-mode-{i}", i == modeIdx))
                {
                    next = next with { FocusMode = (DofFocusMode)i };
                    changed = true;
                }
            }
            ImGui.EndCombo();
        }

        switch (next.FocusMode)
        {
            case DofFocusMode.TargetEyeAF:
                var actors = session.Tracker.Actors.ToList();
                var currentActor = next.TargetActorIndex is { } pickedIdx ? actors.FirstOrDefault(a => a.ObjectIndex == pickedIdx) : null;
                var actorLabel = currentActor != null ? session.ShownName(currentActor) : "Auto (selected / GPose target)";
                Ui.Label("Lock onto actor");
                ImGui.SetNextItemWidth(-1);
                if (ImGui.BeginCombo("##fx-dof-actor", actorLabel))
                {
                    closeOnEscape();
                    if (ImGui.Selectable("Auto (selected / GPose target)##fx-dof-actor-auto", next.TargetActorIndex == null))
                    {
                        next = next with { TargetActorIndex = null };
                        changed = true;
                    }
                    foreach (var a in actors)
                    {
                        if (ImGui.Selectable($"{session.ShownName(a)} ({a.ObjectIndex})##fx-dof-actor-{a.ObjectIndex}", a.ObjectIndex == next.TargetActorIndex))
                        {
                            next = next with { TargetActorIndex = a.ObjectIndex };
                            changed = true;
                        }
                    }
                    ImGui.EndCombo();
                }
                break;

            case DofFocusMode.WorldSpot:
                var worldPos = next.WorldPos;
                if (!next.HasWorldPos && session.CameraControl.ViewPose is { } camStart)
                {
                    worldPos = camStart.Position + Vector3.Transform(Vector3.UnitZ * 3f, Camera.PoseGizmo.Rotation(
                        Matrix4x4.CreateFromYawPitchRoll(camStart.Yaw, -camStart.Pitch, 0f)));
                    next = next with { WorldPos = worldPos, HasWorldPos = true };
                    changed = true;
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
                {
                    next = next with { WorldPos = worldPos, HasWorldPos = true };
                    changed = true;
                }
                if (Ui.IconTextButton(FontAwesomeIcon.Video, "In front of camera##fx-dof-atcam", "Place the 3D focus point 2.5 m in front of the camera.",
                        enabled: session.CameraControl.ViewPose is not null) && session.CameraControl.ViewPose is { } pose)
                {
                    var p = pose.Position + Vector3.Transform(Vector3.UnitZ * 2.5f, Camera.PoseGizmo.Rotation(
                        Matrix4x4.CreateFromYawPitchRoll(pose.Yaw, -pose.Pitch, 0f)));
                    next = next with { WorldPos = p, HasWorldPos = true };
                    changed = true;
                }
                break;

            case DofFocusMode.ScreenPoint:
                var sp = next.ScreenPos;
                Ui.Label("Focus screen X / Y");
                ImGui.SetNextItemWidth(-1);
                if (ImGui.SliderFloat2("##fx-dof-screen", ref sp, 0f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
                {
                    next = next with { ScreenPos = sp };
                    changed = true;
                }
                break;

            case DofFocusMode.Manual:
                var manualDist = next.ManualDistance;
                Ui.Label("Focus distance (m)");
                ImGui.SetNextItemWidth(-1);
                if (ImGui.SliderFloat("##fx-dof-manual", ref manualDist, 0.10f, 100f, "%.2f m", ImGuiSliderFlags.Logarithmic | ImGuiSliderFlags.AlwaysClamp))
                {
                    next = next with { ManualDistance = manualDist };
                    changed = true;
                }
                break;
        }

        var aperture = next.Aperture;
        Ui.Label("Aperture (f-stop)", "Lower f-stop gives shallower depth of field.");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-dof-aperture", ref aperture, 1.0f, 16.0f, "f/%.1f", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { Aperture = aperture };
            changed = true;
        }

        var maxBlur = next.MaxBlurRadius;
        Ui.Label("Max blur radius");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-dof-maxblur", ref maxBlur, 4f, 48f, "%.0f px", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { MaxBlurRadius = maxBlur };
            changed = true;
        }

        if (next.FocusMode != DofFocusMode.Manual && next.FocusMode != DofFocusMode.ScreenPoint)
        {
            var focusOff = next.FocusOffset;
            Ui.Label("Focus trim (m)", "Fine-tune focus slightly closer (-) or further (+) than the locked eyes.");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-dof-offset", ref focusOff, -2.0f, 2.0f, "%.2f m", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { FocusOffset = focusOff };
                changed = true;
            }
        }

        if (ImGui.TreeNode("Advanced###fx-dof-advanced"))
        {
            var sensorIdx = (int)next.Sensor;
            Ui.Label("Sensor size");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo("##fx-dof-sensor", DofSensorNames[Math.Clamp(sensorIdx, 0, DofSensorNames.Length - 1)]))
            {
                closeOnEscape();
                for (var i = 0; i < DofSensorNames.Length; i++)
                {
                    if (ImGui.Selectable($"{DofSensorNames[i]}##fx-dof-sensor-{i}", i == sensorIdx))
                    {
                        next = next with { Sensor = (DofSensorPreset)i };
                        changed = true;
                    }
                }
                ImGui.EndCombo();
            }

            var smooth = next.FocusSmoothing;
            Ui.Label("Focus damping");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-dof-smooth", ref smooth, 0f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { FocusSmoothing = smooth };
                changed = true;
            }

            var deadZone = next.FocusDeadZone;
            Ui.Label("Sharp zone (m)");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-dof-deadzone", ref deadZone, 0f, 0.5f, "%.2f m", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { FocusDeadZone = deadZone };
                changed = true;
            }

            var nearScale = next.NearScale;
            Ui.Label("Foreground blur");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-dof-near", ref nearScale, 0f, 2f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { NearScale = nearScale };
                changed = true;
            }

            var farScale = next.FarScale;
            Ui.Label("Background blur");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-dof-far", ref farScale, 0f, 2f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { FarScale = farScale };
                changed = true;
            }

            var hlBoost = next.HighlightBoost;
            Ui.Label("Bokeh bloom");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-dof-hlboost", ref hlBoost, 0f, 5f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { HighlightBoost = hlBoost };
                changed = true;
            }

            var hlThresh = next.HighlightThreshold;
            Ui.Label("Bokeh threshold");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-dof-hlthresh", ref hlThresh, 0.1f, 2f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { HighlightThreshold = hlThresh };
                changed = true;
            }

            var blades = next.ApertureBlades;
            Ui.Label("Aperture blades", "0 = round, 5-9 = polygonal.");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderInt("##fx-dof-blades", ref blades, 0, 9))
            {
                next = next with { ApertureBlades = blades is > 0 and < 5 ? 5 : blades };
                changed = true;
            }

            var curve = next.BladeCurvature;
            Ui.Label("Blade roundness");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-dof-curve", ref curve, 0f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { BladeCurvature = curve };
                changed = true;
            }

            var anamorphic = next.AnamorphicRatio;
            Ui.Label("Anamorphic squeeze");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-dof-anamorphic", ref anamorphic, 1f, 2f, "%.2fx", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { AnamorphicRatio = anamorphic };
                changed = true;
            }

            var dbgIdx = (int)next.DebugView;
            Ui.Label("Debug view");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo("##fx-dof-debug", DofDebugNames[Math.Clamp(dbgIdx, 0, DofDebugNames.Length - 1)]))
            {
                closeOnEscape();
                for (var i = 0; i < DofDebugNames.Length; i++)
                {
                    if (ImGui.Selectable($"{DofDebugNames[i]}##fx-dof-dbg-{i}", i == dbgIdx))
                    {
                        next = next with { DebugView = (DofDebugView)i };
                        changed = true;
                    }
                }
                ImGui.EndCombo();
            }

            ImGui.TreePop();
        }

        if (changed)
            problem = fx.SetDof(next);
    }

    private void DrawCopyPaste(PostFxController fx)
    {
        var holds = fx.AnyEnabled;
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
        if (Ui.IconTextButton(FontAwesomeIcon.Paste, "Paste##fx-paste", "Apply copied post-processing effects from the clipboard."))
        {
            if (PostFxRecords.FromText(ImGui.GetClipboardText() ?? string.Empty, out problem) is { } record)
                problem = fx.ApplyRecord(record);
        }
    }

    private void DrawPresets(PoseSession session, PostFxController fx)
    {
        var store = session.PostFxPresets;
        if (!ImGui.CollapsingHeader($"Effects presets ({store.Presets.Count})###fx-presets"))
            return;
        if (store.Unsaved)
            Ui.Hint("Test changes, not saved.");
        if (store.Problem is { } stored)
            Ui.Banner("fx-preset-store", Severity.Warning, stored);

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
            DrawPresetRow(store, fx, preset);
        ImGui.EndTable();
    }

    private void DrawPresetRow(PostFxPresetStore store, PostFxController fx, PostFxPreset preset)
    {
        ImGui.PushID($"fx-preset-{preset.Name}");
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(preset.Name);
        ImGui.TableNextColumn();

        if (Ui.IconButton("apply", FontAwesomeIcon.Check, "Apply this effects preset."))
            problem = fx.ApplyRecord(preset.Record);

        ImGui.SameLine();
        if (Ui.IconButton("rename", FontAwesomeIcon.Pen, "Rename"))
        {
            presetRenaming = preset.Name;
            presetRenameText = preset.Name;
            ImGui.OpenPopup("rename-fx-preset");
        }
        if (presetRenaming == preset.Name && ImGui.BeginPopup("rename-fx-preset"))
        {
            closeOnEscape();
            if (ImGui.IsWindowAppearing())
                ImGui.SetKeyboardFocusHere();
            ImGui.SetNextItemWidth(200 * Theme.Current.Metrics.Scale);
            var done = ImGui.InputTextWithHint("##rename-fx-preset-text", preset.Name, ref presetRenameText, PostFxPresetStore.MaxName, ImGuiInputTextFlags.EnterReturnsTrue);
            if (ImGui.Button("Rename##rename-fx-preset-apply") || done)
            {
                problem = store.Rename(preset.Name, presetRenameText);
                ImGui.CloseCurrentPopup();
            }
            ImGui.EndPopup();
        }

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
        Ui.SectionHeader("God rays", s.Enabled ? "On" : "Off");

        var next = s;
        var changed = false;

        var enabled = s.Enabled;
        if (Ui.Checkbox("Enable god rays##fx-godrays-on", ref enabled))
        {
            next = next with { Enabled = enabled };
            changed = true;
        }
        Ui.Tooltip("Screen-space volumetric light shafts rendered natively in Direct3D 11 before the game's HUD.");

        if (!s.Enabled)
        {
            if (changed)
                problem = fx.SetGodRays(next);
            return;
        }

        // Mood presets in a compact wrapping row.
        var firstPreset = true;
        foreach (var name in GodRayPresets.Names)
        {
            var shortName = name.Split(' ')[0];
            if (!firstPreset)
                UiHelpers.SameLineIfFits(UiHelpers.IconTextButtonWidth(FontAwesomeIcon.Sun, shortName));
            firstPreset = false;
            if (ImGui.SmallButton($"{shortName}##fx-godrays-preset-{shortName}"))
                problem = fx.ApplyGodRayPreset(name);
            Ui.Tooltip($"Apply the {name} mood preset without changing the source position.");
        }
        UiHelpers.SameLineIfFits(UiHelpers.IconTextButtonWidth(FontAwesomeIcon.UndoAlt, "Reset"));
        if (ImGui.SmallButton("Reset##fx-godrays-reset"))
        {
            next = GodRaySettings.Default with { Enabled = true };
            changed = true;
        }

        Ui.Label("Source");
        ImGui.SetNextItemWidth(-1);
        var modeIdx = (int)s.SourceMode;
        if (ImGui.BeginCombo("##fx-godrays-mode", GodRaySourceNames[Math.Clamp(modeIdx, 0, GodRaySourceNames.Length - 1)]))
        {
            closeOnEscape();
            for (var i = 0; i < GodRaySourceNames.Length; i++)
            {
                if (ImGui.Selectable($"{GodRaySourceNames[i]}##fx-godrays-mode-{i}", i == modeIdx))
                {
                    next = next with { SourceMode = (GodRaySourceMode)i };
                    changed = true;
                }
            }
            ImGui.EndCombo();
        }

        switch (next.SourceMode)
        {
            case GodRaySourceMode.Directional:
                var angle = next.AngleDegrees;
                Ui.Label("Angle", "0° is straight above; 90° is right; 315° is top-left.");
                ImGui.SetNextItemWidth(-1);
                if (ImGui.SliderFloat("##fx-godrays-angle", ref angle, 0f, 360f, "%.0f°", ImGuiSliderFlags.AlwaysClamp))
                {
                    next = next with { AngleDegrees = angle };
                    changed = true;
                }
                break;

            case GodRaySourceMode.Screen:
                var screenPos = next.ScreenPos;
                Ui.Label("Screen X / Y", "Normalised screen coordinates (0.5, 0.15 is top-centre).");
                ImGui.SetNextItemWidth(-1);
                if (ImGui.SliderFloat2("##fx-godrays-screen", ref screenPos, -0.5f, 1.5f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
                {
                    next = next with { ScreenPos = screenPos };
                    changed = true;
                }
                break;

            case GodRaySourceMode.WorldSpot:
                var worldPos = next.WorldPos;
                if (!next.HasWorldPos && session.CameraControl.ViewPose is { } camStart)
                {
                    worldPos = camStart.Position + Vector3.Transform(Vector3.UnitZ * 3f, Camera.PoseGizmo.Rotation(
                        Matrix4x4.CreateFromYawPitchRoll(camStart.Yaw, -camStart.Pitch, 0f)));
                    next = next with { WorldPos = worldPos, HasWorldPos = true };
                    changed = true;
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
                {
                    next = next with { WorldPos = worldPos, HasWorldPos = true };
                    changed = true;
                }
                if (Ui.IconTextButton(FontAwesomeIcon.Video, "At camera##fx-godrays-atcam", "Place the god ray spot in front of the camera.",
                        enabled: session.CameraControl.ViewPose is not null) && session.CameraControl.ViewPose is { } pose)
                {
                    next = next with { WorldPos = pose.Position, HasWorldPos = true };
                    changed = true;
                }
                break;

            case GodRaySourceMode.Light:
                var lights = session.Lights.Views;
                var pickedLight = lights.FirstOrDefault(l => l.Id == next.LinkedLightId);
                Ui.Label("Linked light");
                ImGui.SetNextItemWidth(-1);
                if (ImGui.BeginCombo("##fx-godrays-light", pickedLight?.Label ?? (lights.Count == 0 ? "No lights" : "Pick a light")))
                {
                    closeOnEscape();
                    foreach (var light in lights)
                    {
                        if (ImGui.Selectable($"{light.Label}##fx-godrays-light-{light.Id}", light.Id == next.LinkedLightId))
                        {
                            next = next with { LinkedLightId = light.Id };
                            changed = true;
                        }
                    }
                    ImGui.EndCombo();
                }
                break;
        }

        var intensity = next.Intensity;
        Ui.Label("Intensity");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-godrays-intensity", ref intensity, 0f, 5f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { Intensity = intensity };
            changed = true;
        }

        var tint = next.Tint;
        Ui.Label("Colour");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.ColorEdit3("##fx-godrays-tint", ref tint))
        {
            next = next with { Tint = tint };
            changed = true;
        }

        var density = next.Density;
        Ui.Label("Length");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-godrays-density", ref density, 0.10f, 1.50f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { Density = density };
            changed = true;
        }

        var decay = next.Decay;
        Ui.Label("Decay");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-godrays-decay", ref decay, 0.85f, 0.999f, "%.3f", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { Decay = decay };
            changed = true;
        }

        var threshold = next.Threshold;
        Ui.Label("Threshold");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-godrays-threshold", ref threshold, 0f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { Threshold = threshold };
            changed = true;
        }

        var softness = next.Softness;
        Ui.Label("Softness");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##fx-godrays-softness", ref softness, 0.01f, 0.50f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
        {
            next = next with { Softness = softness };
            changed = true;
        }

        var useDepth = next.UseDepth;
        if (Ui.Checkbox("Sky depth mask (outdoors)##fx-godrays-depth", ref useDepth))
        {
            next = next with { UseDepth = useDepth };
            changed = true;
        }
        Ui.Tooltip("Restrict directional/screen emitters to distant sky depth (best outdoors) and apply foreground occlusion. Leave unchecked indoors without open sky, or use World spot / Light mode.");

        var fgOcc = next.ForegroundOcclusion;
        Ui.Label("Foreground occlusion");
        ImGui.SetNextItemWidth(-1);
        using (Ui.Disabled(!next.UseDepth && next.SourceMode is not (GodRaySourceMode.WorldSpot or GodRaySourceMode.Light)))
        {
            if (ImGui.SliderFloat("##fx-godrays-fg", ref fgOcc, 0f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { ForegroundOcclusion = fgOcc };
                changed = true;
            }
        }

        if (ImGui.TreeNode("Advanced###fx-godrays-advanced"))
        {
            var samples = next.Samples;
            Ui.Label("Samples");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderInt("##fx-godrays-samples", ref samples, 16, 128))
            {
                next = next with { Samples = samples };
                changed = true;
            }

            var jitter = next.UseJitter;
            if (Ui.Checkbox("Dither jitter##fx-godrays-jitter", ref jitter))
            {
                next = next with { UseJitter = jitter };
                changed = true;
            }

            var radius = next.SourceRadius;
            Ui.Label("Source radius");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-godrays-radius", ref radius, 0.05f, 2f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { SourceRadius = radius };
                changed = true;
            }

            var falloff = next.Falloff;
            Ui.Label("Falloff");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-godrays-falloff", ref falloff, 0f, 3f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { Falloff = falloff };
                changed = true;
            }

            var weight = next.Weight;
            Ui.Label("Weight");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-godrays-weight", ref weight, 0f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { Weight = weight };
                changed = true;
            }

            var coreGrad = next.CoreGradient;
            Ui.Label("Core gradient");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-godrays-core", ref coreGrad, 0f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { CoreGradient = coreGrad };
                changed = true;
            }

            var screenBlend = next.ScreenBlend;
            if (Ui.Checkbox("Filmic screen blend##fx-godrays-screenblend", ref screenBlend))
            {
                next = next with { ScreenBlend = screenBlend };
                changed = true;
            }

            var skyDepth = next.SkyDepth;
            Ui.Label("Sky depth");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-godrays-skydepth", ref skyDepth, 0.50f, 1f, "%.3f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { SkyDepth = skyDepth };
                changed = true;
            }

            var depthSoft = next.DepthSoftness;
            Ui.Label("Depth softness");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-godrays-depthsoft", ref depthSoft, 0.001f, 0.10f, "%.3f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { DepthSoftness = depthSoft };
                changed = true;
            }

            var occRange = next.OcclusionRange;
            Ui.Label("Occlusion range");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-godrays-occrange", ref occRange, 0.01f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { OcclusionRange = occRange };
                changed = true;
            }

            var sharp = next.BilateralSharpness;
            Ui.Label("Edge sharpness");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##fx-godrays-sharp", ref sharp, 0f, 100f, "%.0f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { BilateralSharpness = sharp };
                changed = true;
            }

            var autoFade = next.AutoFadeOffScreen;
            if (Ui.Checkbox("Auto-fade off-screen##fx-godrays-autofade", ref autoFade))
            {
                next = next with { AutoFadeOffScreen = autoFade };
                changed = true;
            }

            var dbgIdx = (int)next.DebugView;
            Ui.Label("Debug view");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo("##fx-godrays-debug", GodRayDebugNames[Math.Clamp(dbgIdx, 0, GodRayDebugNames.Length - 1)]))
            {
                closeOnEscape();
                for (var i = 0; i < GodRayDebugNames.Length; i++)
                {
                    if (ImGui.Selectable($"{GodRayDebugNames[i]}##fx-godrays-dbg-{i}", i == dbgIdx))
                    {
                        next = next with { DebugView = (GodRayDebugView)i };
                        changed = true;
                    }
                }
                ImGui.EndCombo();
            }

            var passKind = status.Bypass ? "Bypassed" : status.PreUiActive ? "Pre-UI" : (status.FramesRendered > 0 ? "Present fallback" : "waiting");
            var depthText = status.HasDepth ? (status.DepthFellBack ? "solid depth" : "hair depth") : "no depth";
            Ui.HintWrapped($"Render: {passKind}, {status.Width}x{status.Height}, {depthText} ({status.PreUiFrames} pre-UI / {status.FallbackFrames} fallback).");
            ImGui.TreePop();
        }

        if (changed)
            problem = fx.SetGodRays(next);
    }
}
