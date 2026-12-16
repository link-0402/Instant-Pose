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
    private static readonly string[] GodRaySourceNames = ["Directional", "Screen", "World spot", "Light"];
    private static readonly string[] GodRayDebugNames = ["Final", "Bright mask", "Rays only"];
    private static readonly string[] DofFocusNames = ["Eye AF (bone-locked)", "World spot", "Screen point", "Manual"];
    private static readonly string[] DofSensorNames = ["Full Frame (36 mm)", "Medium Format (53.7 mm)", "APS-C (23.5 mm)"];
    private static readonly string[] DofDebugNames = ["Final", "Focus peaking", "CoC heatmap"];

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
        DrawBokehDof(session, fx, places);
        DrawGodRays(session, fx, places);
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
