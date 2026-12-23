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

        var edit = new EffectEdit<ShaderLightsSettings>(s, closeOnEscape);
        using (Ui.Disabled(locked))
            edit.Checkbox("Enable shader PBR lights##fx-sl-on", s.Enabled, static (n, v) => n with { Enabled = v });
        Ui.Tooltip(held ?? "Up to 24 extra lights with contact shadows.");

        if (!s.Enabled)
        {
            if (edit.Changed)
                problem = fx.SetShaderLights(edit.Next);
            return;
        }
        EffectsPanel.DrawGBufferStatus(fx.Status, "fx-sl-gbuf", "shader lights");

        var (anchor, camFwd) = ResolveLightAnchor(session);
        if (Ui.IconTextButton(FontAwesomeIcon.Plus, "Add light##fx-sl-add", held ?? "Add a shader PBR light in front of the camera.",
                enabled: !locked && edit.Next.Lights.Length < ShaderLightsSettings.MaxLights))
        {
            var camPos = anchor + (-camFwd) * 1.2f + Vector3.UnitY * 1.4f;
            var newItem = new ShaderLightItem
            {
                Id = Guid.NewGuid().ToString("N")[..6],
                Name = $"Shader Light {edit.Next.Lights.Length + 1}",
                Type = ShaderLightType.Point,
                Position = camPos,
                Direction = camFwd,
            };
            edit.Set(edit.Next with { Lights = [.. edit.Next.Lights, newItem] });
        }

        using (Ui.Disabled(locked))
        {
            if (EffectRows.Presets(ShaderLightsPresets.Names, "##fx-sl-preset-", name => held ?? $"Replace all shader lights with {name}, placed around the selected actor.") is { } preset &&
                ShaderLightsPresets.Apply(edit.Next, preset, anchor, camFwd) is { } applied)
                edit.Set(applied);

            edit.Checkbox("Mirror placed native lights##fx-sl-native", edit.Next.IncludeNativeLights, static (n, v) => n with { IncludeNativeLights = v });
            edit.Slider("Master intensity", "##fx-sl-global", edit.Next.GlobalIntensity, 0f, 3.0f, "%.2f", static (n, v) => n with { GlobalIntensity = v });
        }

        if (ImGui.TreeNode($"Shader lights ({edit.Next.Lights.Length}/{ShaderLightsSettings.MaxLights})###fx-sl-list"))
        {
            var list = edit.Next.Lights.ToList();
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
                    var light = new EffectEdit<ShaderLightItem>(list[idx], closeOnEscape);
                    var remove = false;
                    using (Ui.Disabled(locked))
                    {
                        light.Combo("Type", "##type", "##t", TypeNames, (int)light.Next.Type, static (n, v) => n with { Type = (ShaderLightType)v });

                        var lPos = light.Next.Position;
                        Ui.Label("Position");
                        ImGui.SetNextItemWidth(-1);
                        if (ImGui.DragFloat3("##pos", ref lPos, 0.02f, -5000f, 5000f, "%.2f"))
                            light.Set(light.Next with { Position = lPos });

                        light.Colour("Colour", "##col", light.Next.Color, static (n, v) => n with { Color = v });
                        light.Slider("Intensity", "##int", light.Next.Intensity, 0f, 30f, "%.2f", static (n, v) => n with { Intensity = v });
                        light.Slider("Range (m)", "##rng", light.Next.Range, 0.5f, 40f, "%.1f m", static (n, v) => n with { Range = v });
                        if (light.Next.Type == ShaderLightType.AreaSoftbox)
                            light.Slider("Softbox radius", "##sbrad", light.Next.SoftboxRadius, 0.05f, 2.5f, "%.2f m", static (n, v) => n with { SoftboxRadius = v });
                        light.Checkbox("Contact shadows##sh", light.Next.CastShadows, static (n, v) => n with { CastShadows = v });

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

                    if (light.Changed)
                    {
                        list[idx] = light.Next;
                        listDirty = true;
                    }
                    ImGui.TreePop();
                }
                ImGui.PopID();
            }

            if (listDirty)
                edit.Set(edit.Next with { Lights = list.ToArray() });
            ImGui.TreePop();
        }

        if (ImGui.TreeNode("Advanced###fx-sl-adv"))
        {
            using (Ui.Disabled(locked))
            {
                edit.Slider("Shadow strength", "##fx-sl-shstr", edit.Next.ShadowStrength, 0f, 1f, "%.2f", static (n, v) => n with { ShadowStrength = v });
                edit.Slider("Skin wrap SSS", "##fx-sl-sss", edit.Next.SssWrap, 0f, 0.8f, "%.2f", static (n, v) => n with { SssWrap = v });
            }

            // Your own viewing aid: never the lobby's, so it stays yours while another member has control.
            edit.Combo("Debug view", "##fx-sl-dbg", "##fx-sl-d", DebugNames, (int)edit.Next.DebugView, static (n, v) => n with { DebugView = (ShaderLightDebugView)v });
            ImGui.TreePop();
        }

        if (edit.Changed)
            problem = fx.SetShaderLights(edit.Next);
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
