using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using InstantPose.Game;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The shader PBR lights' editor (the native Direct3D 11 render hook's G-Buffer lights, <see cref="ShaderLightsSettings"/>), which the main
/// window's details draw while the Lights group's Shader lights row is picked: the switch, Add light, the presets placed around the subject,
/// Mirror placed native lights, the master intensity, each light with its place gizmo, then the shadow values and the debug view. Saved with
/// scenes and effects presets (<see cref="PostFxRecord"/>). In a GPose Together lobby they are one of the controller's shared states
/// (<c>fxlights</c>): while another member has control of the scene (<see cref="PoseSession.SceneHeldBy"/>) everything but the debug view,
/// which stays yours, is greyed with the refusal as its tooltip.
/// </summary>
internal sealed class ShaderLightsPanel(Action closeOnEscape)
{
    private static readonly string[] TypeNames = ["Point", "Spot", "Area softbox"];
    private static readonly string[] DebugNames = ["Final", "Lighting only", "Shadows only"];

    private string? problem;

    /// <summary>The Lights group's row note: how many lights are on, or off.</summary>
    public static string Note(ShaderLightsSettings lights) =>
        lights.Enabled ? lights.Lights.Count(l => l.Enabled) is var on && on == 1 ? "1 light" : $"{on} lights" : "off";

    public void Draw(PoseSession session, PlaceGizmos? places)
    {
        var fx = session.PostFx;
        var s = fx.ShaderLights;
        var held = WorldPanel.DrawHeld(session, "fx-sl-held");
        var locked = held != null;
        if ((problem ?? fx.Status.Problem) is { } err)
            Ui.Banner("fx-sl-problem", Severity.Warning, err);

        var next = s;
        var changed = false;

        var enabled = s.Enabled;
        using (Ui.Disabled(locked))
        {
            if (Ui.Checkbox("Enable shader PBR lights##fx-sl-on", ref enabled))
            {
                next = next with { Enabled = enabled };
                changed = true;
            }
        }
        Ui.Tooltip(held ?? "Unlimited (up to 24) GGX PBR lights using captured G-Buffer normals, albedo, roughness & depth contact shadows. Auto-enables G-Buffer capture.");

        if (!s.Enabled)
        {
            if (changed)
                problem = fx.SetShaderLights(next);
            return;
        }
        EffectsPanel.DrawGBufferStatus(fx.Status, "fx-sl-gbuf", "shader lights");

        var (anchor, camFwd) = ResolveLightAnchor(session);
        if (Ui.IconTextButton(FontAwesomeIcon.Plus, "Add light##fx-sl-add", held ?? "Add a shader PBR light in front of the camera.",
                enabled: !locked && next.Lights.Length < ShaderLightsSettings.MaxLights))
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

        using (Ui.Disabled(locked))
        {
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
                Ui.Tooltip(held ?? $"Apply {preset} around the selected actor/camera.");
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
                using (Ui.Disabled(locked))
                {
                    if (ImGui.Checkbox($"##on", ref lOn))
                    {
                        list[idx] = l with { Enabled = lOn };
                        listDirty = true;
                    }
                }
                ImGui.SameLine();
                var open = ImGui.TreeNode($"{l.Name} ({TypeNames[(int)l.Type]})###fx-sl-node");
                if (places != null)
                {
                    ImGui.SameLine();
                    var lightId = l.Id;
                    using (Ui.Disabled(locked))
                    {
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
                                    // Another member took control of the scene while the gizmo was out.
                                    if (session.SceneHeldBy() is { } refused)
                                        return refused;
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
                }

                if (open)
                {
                    var cur = list[idx];
                    var remove = false;
                    using (Ui.Disabled(locked))
                    {
                        var lType = (int)cur.Type;
                        Ui.Label("Type");
                        ImGui.SetNextItemWidth(-1);
                        if (ImGui.BeginCombo("##type", TypeNames[Math.Clamp(lType, 0, TypeNames.Length - 1)]))
                        {
                            closeOnEscape();
                            for (var t = 0; t < TypeNames.Length; t++)
                            {
                                if (ImGui.Selectable($"{TypeNames[t]}##t{t}", t == lType))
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

                        remove = ImGui.SmallButton("Remove light##rm");
                    }

                    if (remove)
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
            using (Ui.Disabled(locked))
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
            }

            // Your own viewing aid: never the lobby's, so it stays yours while another member has control.
            var dbg = (int)next.DebugView;
            Ui.Label("Debug view");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo("##fx-sl-dbg", DebugNames[Math.Clamp(dbg, 0, DebugNames.Length - 1)]))
            {
                closeOnEscape();
                for (var i = 0; i < DebugNames.Length; i++)
                {
                    if (ImGui.Selectable($"{DebugNames[i]}##fx-sl-d{i}", i == dbg))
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
}
