using System.Text.Json.Nodes;
using InstantPose.Game;

namespace InstantPose.Testing;

internal sealed partial class BridgeTools
{
    private JsonNode EffectsTool(JsonObject arguments)
    {
        var action = String(arguments, "action") ?? "get";
        switch (action)
        {
            case "get":
                return OnFramework(() => EffectsNode("Effects."));

            case "set":
            {
                if (arguments["forcePresent"] is JsonValue fpv && fpv.TryGetValue<bool>(out var fp))
                    session.PostFxHost.ForcePresent = fp;

                var hasBypass = arguments["bypass"] is JsonValue bv && bv.TryGetValue<bool>(out var bypassVal);
                var bypassFlag = hasBypass && arguments["bypass"]!.GetValue<bool>();

                JsonObject? grObj = arguments["godrays"] as JsonObject;
                var hasGr = grObj != null || arguments.ContainsKey("enabled") || arguments.ContainsKey("sourceMode") ||
                            arguments.ContainsKey("angleDegrees") || arguments.ContainsKey("screenPos") ||
                            arguments.ContainsKey("worldPos") || arguments.ContainsKey("linkedLightId") ||
                            arguments.ContainsKey("intensity") || arguments.ContainsKey("tint") ||
                            arguments.ContainsKey("density") || arguments.ContainsKey("decay") ||
                            arguments.ContainsKey("threshold") || arguments.ContainsKey("softness") ||
                            arguments.ContainsKey("samples") || arguments.ContainsKey("useDepth") ||
                            arguments.ContainsKey("foregroundOcclusion") || arguments.ContainsKey("debugView") ||
                            arguments.ContainsKey("preset");

                JsonObject? dofObj = arguments["dof"] as JsonObject;
                var hasDof = dofObj != null;

                return OnFramework(() =>
                {
                    if (hasGr)
                    {
                        var next = ReadGodRaySettings(grObj ?? arguments, session.PostFx.GodRays);
                        Refuse(session.PostFx.SetGodRays(next));
                    }
                    if (hasDof)
                    {
                        var nextDof = ReadDofSettings(dofObj!, session.PostFx.BokehDof);
                        Refuse(session.PostFx.SetDof(nextDof));
                    }
                    if (hasBypass)
                        session.PostFx.SetBypass(bypassFlag);
                    if (session.PostFx.AnyEnabled)
                        session.PostFxHost.Tick(session.PostFx, session.Lights, session.ResolveFocusEyeWorld, 0f, 0f);
                    return EffectsNode("Updated effects.");
                });
            }

            case "off":
                return OnFramework(() =>
                {
                    session.PostFxHost.ForcePresent = false;
                    session.PostFx.ResetAll();
                    return EffectsNode("Effects off.");
                });

            case "trace":
                if (arguments["request"] is JsonValue reqV && reqV.TryGetValue<bool>(out var req) && req)
                    session.PostFxHost.RequestFrameTrace();
                return OnFramework(EffectsTraceNode);

            case "preset_list":
                return OnFramework(() => EffectsPresetsNode("Effects presets."));

            case "preset_save":
            {
                var name = String(arguments, "name") ?? throw new ArgumentException("preset_save: give name.");
                return OnFramework(() =>
                {
                    var record = session.PostFx.CaptureRecord() ?? throw new ArgumentException(PostFxPresetStore.Empty);
                    Refuse(session.PostFxPresets.Save(name, record, persist: false));
                    return EffectsPresetsNode($"Saved effects preset '{name.Trim()}' (unsaved).");
                });
            }

            case "preset_apply":
            {
                var name = String(arguments, "name") ?? throw new ArgumentException("preset_apply: give name.");
                return OnFramework(() =>
                {
                    var preset = session.PostFxPresets.Find(name) ?? throw new ArgumentException(PostFxPresetStore.NoPreset);
                    Refuse(session.PostFx.ApplyRecord(preset.Record));
                    if (session.PostFx.AnyEnabled)
                        session.PostFxHost.Tick(session.PostFx, session.Lights, session.ResolveFocusEyeWorld, 0f, 0f);
                    return EffectsNode($"Applied effects preset '{preset.Name}'.");
                });
            }

            case "preset_delete":
            {
                var name = String(arguments, "name") ?? throw new ArgumentException("preset_delete: give name.");
                return OnFramework(() =>
                {
                    Refuse(session.PostFxPresets.Delete(name, persist: false));
                    return EffectsPresetsNode($"Deleted effects preset '{name.Trim()}' (unsaved).");
                });
            }

            default:
                throw new ArgumentException($"Unknown effects action '{action}': get, set, off, trace, preset_list, preset_save, preset_apply or preset_delete.");
        }
    }

    private JsonObject EffectsNode(string message)
    {
        var fx = session.PostFx;
        var s = fx.GodRays;
        var dof = fx.BokehDof;
        var st = fx.Status;
        var host = session.PostFxHost;
        return new JsonObject
        {
            ["message"] = message,
            ["gposing"] = session.GPose.IsGPosing,
            ["bypass"] = fx.Bypass,
            ["activeCount"] = fx.ActiveCount,
            ["godrays"] = new JsonObject
            {
                ["enabled"] = s.Enabled,
                ["sourceMode"] = s.SourceMode.ToString(),
                ["angleDegrees"] = Finite(s.AngleDegrees),
                ["screenPos"] = new JsonArray(Finite(s.ScreenPos.X), Finite(s.ScreenPos.Y)),
                ["worldPos"] = s.HasWorldPos ? Floats(s.WorldPos) : null,
                ["linkedLightId"] = s.LinkedLightId,
                ["intensity"] = Finite(s.Intensity),
                ["tint"] = Floats(s.Tint),
                ["density"] = Finite(s.Density),
                ["decay"] = Finite(s.Decay),
                ["threshold"] = Finite(s.Threshold),
                ["softness"] = Finite(s.Softness),
                ["samples"] = s.Samples,
                ["useDepth"] = s.UseDepth,
                ["foregroundOcclusion"] = Finite(s.ForegroundOcclusion),
                ["debugView"] = s.DebugView.ToString(),
            },
            ["dof"] = new JsonObject
            {
                ["enabled"] = dof.Enabled,
                ["focusMode"] = dof.FocusMode.ToString(),
                ["targetActorIndex"] = dof.TargetActorIndex,
                ["worldPos"] = dof.HasWorldPos ? Floats(dof.WorldPos) : null,
                ["screenPos"] = new JsonArray(Finite(dof.ScreenPos.X), Finite(dof.ScreenPos.Y)),
                ["manualDistance"] = Finite(dof.ManualDistance),
                ["focusOffset"] = Finite(dof.FocusOffset),
                ["sensor"] = dof.Sensor.ToString(),
                ["aperture"] = Finite(dof.Aperture),
                ["maxBlurRadius"] = Finite(dof.MaxBlurRadius),
                ["apertureBlades"] = dof.ApertureBlades,
                ["anamorphicRatio"] = Finite(dof.AnamorphicRatio),
                ["debugView"] = dof.DebugView.ToString(),
                ["focusDistanceMeters"] = Finite(host.LastFocusDistanceMeters),
                ["focalLengthMm"] = Finite(host.LastFocalLengthMm),
                ["eyeTargetResolved"] = host.LastEyeTargetResolved,
            },
            ["status"] = new JsonObject
            {
                ["hooked"] = st.Hooked,
                ["preUiActive"] = st.PreUiActive,
                ["forcePresent"] = host.ForcePresent,
                ["activePassCount"] = st.ActivePassCount,
                ["framesRendered"] = st.FramesRendered,
                ["preUiFrames"] = st.PreUiFrames,
                ["fallbackFrames"] = st.FallbackFrames,
                ["width"] = st.Width,
                ["height"] = st.Height,
                ["hasDepth"] = st.HasDepth,
                ["depthFellBack"] = st.DepthFellBack,
                ["problem"] = st.Problem,
                ["hooks"] = new JsonArray([.. new[]
                {
                    host.OMSetRenderTargetsHook,
                    host.PresentHook,
                    host.ResizeBuffersHook,
                }.Select(h => (JsonNode)new JsonObject
                {
                    ["name"] = h.Name,
                    ["state"] = h.State.ToString(),
                    ["reason"] = h.Reason,
                    ["totalCalls"] = h.TotalCalls,
                    ["errors"] = h.ErrorCount,
                })]),
            },
        };
    }

    private JsonObject EffectsTraceNode()
    {
        var t = session.PostFxHost.ReadFrameTrace();
        if (t == null)
            return new JsonObject { ["ready"] = false };
        var interesting = t.Entries
            .Where(e => e.IsBackbufferRtv0 || e.IsDepthDsv || e.TriggeredHere || e.NumViews >= 3 || e.Index > t.TotalOmCalls - 25)
            .Select(e => (JsonNode)$"#{e.Index}: views={e.NumViews} rtv0=0x{e.Rtv0Tex:X} dsv=0x{e.DsvTex:X}{(e.IsBackbufferRtv0 ? " [BB]" : "")}{(e.IsDepthDsv ? " [DEPTH]" : "")}{(e.TriggeredHere ? " [RAN]" : "")}")
            .ToArray();
        return new JsonObject
        {
            ["ready"] = true,
            ["prePresentBb"] = $"0x{t.PrePresentBb:X}",
            ["postPresentBb"] = $"0x{t.PostPresentBb:X}",
            ["targetDepth"] = $"0x{t.TargetDepthTex:X}",
            ["totalOmCalls"] = t.TotalOmCalls,
            ["ranAtOmIndex"] = t.RanAtOmIndex,
            ["ranAtPresent"] = t.RanAtPresent,
            ["bbFormat"] = t.BbFormat,
            ["bbBindFlags"] = $"0x{t.BbBindFlags:X}",
            ["bbSamples"] = t.BbSamples,
            ["depthFormat"] = t.DepthFormat,
            ["depthSize"] = $"{t.DepthWidth}x{t.DepthHeight}",
            ["depthBindFlags"] = $"0x{t.DepthBindFlags:X}",
            ["entries"] = new JsonArray(interesting),
        };
    }

    private JsonObject EffectsPresetsNode(string message) => new()
    {
        ["message"] = message,
        ["unsaved"] = session.PostFxPresets.Unsaved,
        ["problem"] = session.PostFxPresets.Problem,
        ["presets"] = new JsonArray([.. session.PostFxPresets.Presets.Select(p => (JsonNode)new JsonObject
        {
            ["name"] = p.Name,
            ["effects"] = PostFxRecords.Write(p.Record),
        })]),
    };

    private static DofSettings ReadDofSettings(JsonObject obj, DofSettings current)
    {
        if (String(obj, "preset") is { } presetName)
            current = DofPresets.Apply(current, presetName) ?? throw new ArgumentException($"Unknown Bokeh DoF preset '{presetName}'.");

        var mode = current.FocusMode;
        if (String(obj, "focusMode") is { } modeText && !Enum.TryParse(modeText, ignoreCase: true, out mode))
            throw new ArgumentException($"Unknown dof.focusMode '{modeText}'.");

        var sensor = current.Sensor;
        if (String(obj, "sensor") is { } sensorText && !Enum.TryParse(sensorText, ignoreCase: true, out sensor))
            throw new ArgumentException($"Unknown dof.sensor '{sensorText}'.");

        var dbg = current.DebugView;
        if (String(obj, "debugView") is { } dbgText && !Enum.TryParse(dbgText, ignoreCase: true, out dbg))
            throw new ArgumentException($"Unknown dof.debugView '{dbgText}'.");

        bool BoolArg(string key, bool fallback) => obj[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;
        float FloatArg(string key, float fallback) => obj[key] is JsonValue v && v.TryGetValue<double>(out var d) ? (float)d : fallback;

        var screenPos = current.ScreenPos;
        if (obj["screenPos"] is JsonArray sp && sp.Count >= 2 &&
            sp[0] is JsonValue sp0 && sp0.TryGetValue<double>(out var sx) &&
            sp[1] is JsonValue sp1 && sp1.TryGetValue<double>(out var sy))
            screenPos = new System.Numerics.Vector2((float)sx, (float)sy);

        var worldPos = current.WorldPos;
        var hasWorld = current.HasWorldPos;
        if (obj["worldPos"] is JsonArray wp && wp.Count >= 3 &&
            wp[0] is JsonValue w0 && w0.TryGetValue<double>(out var wx) &&
            wp[1] is JsonValue w1 && w1.TryGetValue<double>(out var wy) &&
            wp[2] is JsonValue w2 && w2.TryGetValue<double>(out var wz))
        {
            worldPos = new System.Numerics.Vector3((float)wx, (float)wy, (float)wz);
            hasWorld = true;
        }

        return current with
        {
            Enabled = BoolArg("enabled", current.Enabled),
            FocusMode = mode,
            TargetActorIndex = Int(obj, "targetActorIndex") ?? current.TargetActorIndex,
            WorldPos = worldPos,
            HasWorldPos = hasWorld,
            ScreenPos = screenPos,
            ManualDistance = FloatArg("manualDistance", current.ManualDistance),
            FocusOffset = FloatArg("focusOffset", current.FocusOffset),
            FocusSmoothing = FloatArg("focusSmoothing", current.FocusSmoothing),
            Sensor = sensor,
            Aperture = FloatArg("aperture", current.Aperture),
            MaxBlurRadius = FloatArg("maxBlurRadius", current.MaxBlurRadius),
            ApertureBlades = Int(obj, "apertureBlades") ?? current.ApertureBlades,
            BladeCurvature = FloatArg("bladeCurvature", current.BladeCurvature),
            AnamorphicRatio = FloatArg("anamorphicRatio", current.AnamorphicRatio),
            HighlightBoost = FloatArg("highlightBoost", current.HighlightBoost),
            HighlightThreshold = FloatArg("highlightThreshold", current.HighlightThreshold),
            NearScale = FloatArg("nearScale", current.NearScale),
            FarScale = FloatArg("farScale", current.FarScale),
            FocusDeadZone = FloatArg("focusDeadZone", current.FocusDeadZone),
            DebugView = dbg,
        };
    }
}
