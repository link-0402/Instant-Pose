using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Windows;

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

                JsonObject? dlObj = arguments["depthLight"] as JsonObject;
                var hasDl = dlObj != null;

                JsonObject? bdObj = arguments["backdrop"] as JsonObject;
                var hasBd = bdObj != null;

                JsonObject? fogObj = arguments["fog"] as JsonObject;
                var hasFog = fogObj != null;

                JsonObject? ptObj = arguments["particles"] as JsonObject;
                var hasPt = ptObj != null;

                JsonObject? bloomObj = arguments["bloom"] as JsonObject;
                var hasBloom = bloomObj != null;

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

                JsonObject? gradeObj = arguments["grade"] as JsonObject;
                var hasGrade = gradeObj != null;

                JsonObject? gbufObj = arguments["gbuffer"] as JsonObject;
                var hasEngineHooks = gbufObj != null;

                JsonObject? slObj = arguments["shaderLights"] as JsonObject;
                var hasShaderLights = slObj != null;

                JsonObject? ssgiObj = arguments["ssgi"] as JsonObject;
                var hasSsgi = ssgiObj != null;

                JsonObject? dsObj = arguments["dropShadow"] as JsonObject;
                var hasDropShadow = dsObj != null;

                return OnFramework(() =>
                {
                    if (hasDl)
                        Refuse(session.PostFx.SetDepthLighting(ReadDepthLightingSettings(dlObj!, session.PostFx.DepthLighting)));
                    if (hasBd)
                    {
                        var nextBd = ReadBackdropSettings(bdObj!, session.PostFx.Backdrop);
                        if (bdObj!["snapBehindActor"] is JsonValue snapV && snapV.TryGetValue<bool>(out var snap) && snap &&
                            session.SnapBackdropCutoffMeters() is { } snapped)
                            nextBd = nextBd with { CutoffMeters = snapped };
                        Refuse(session.PostFx.SetBackdrop(nextBd));
                    }
                    if (hasFog)
                    {
                        var nextFog = ReadHeightFogSettings(fogObj!, session.PostFx.HeightFog);
                        if (fogObj!["snapFloorToFeet"] is JsonValue snapF && snapF.TryGetValue<bool>(out var sf) && sf &&
                            session.SnapFogFloorY() is { } floorY)
                            nextFog = nextFog with { FloorY = floorY };
                        // The fog is the World editor's, shared in GPose Together: refused while another member has control, but for its debug view.
                        Refuse(FogActions.Set(session, nextFog));
                    }
                    if (hasPt)
                        Refuse(session.PostFx.SetParticles(ReadParticleSettings(ptObj!, session.PostFx.Particles)));
                    if (hasGr)
                    {
                        var next = ReadGodRaySettings(grObj ?? arguments, session.PostFx.GodRays);
                        Refuse(session.PostFx.SetGodRays(next));
                    }
                    if (hasBloom)
                    {
                        var nextBloom = ReadBloomFlareSettings(bloomObj!, session.PostFx.BloomFlare);
                        Refuse(session.PostFx.SetBloomFlare(nextBloom));
                    }
                    if (hasDof)
                    {
                        var nextDof = ReadDofSettings(dofObj!, session.PostFx.BokehDof);
                        Refuse(session.PostFx.SetDof(nextDof));
                    }
                    if (hasGrade)
                    {
                        var nextGrade = ReadColorGradeSettings(gradeObj!, session.PostFx.ColorGrade);
                        Refuse(session.PostFx.SetColorGrade(nextGrade));
                    }
                    if (hasEngineHooks)
                    {
                        var nextHooks = ReadEngineHooksSettings(gbufObj, session.PostFx.EngineHooks);
                        Refuse(session.PostFx.SetEngineHooks(nextHooks));
                    }
                    if (hasShaderLights)
                        Refuse(session.PostFx.SetShaderLights(ReadShaderLightsSettings(slObj!, session.PostFx.ShaderLights)));
                    if (hasSsgi)
                        Refuse(session.PostFx.SetSsgi(ReadSsgiSettings(ssgiObj!, session.PostFx.Ssgi)));
                    if (hasDropShadow)
                        Refuse(session.PostFx.SetDropShadow(ReadDropShadowSettings(dsObj!, session.PostFx.DropShadow)));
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
                    // The fog too, unless another GPose Together member has control of it.
                    if (session.SceneHeldBy() == null)
                        session.PostFx.ResetAll();
                    else
                        session.PostFx.ResetEffects();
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
                    FogActions.ApplyOld(session, preset.Record);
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
        var dl = fx.DepthLighting;
        var bd = fx.Backdrop;
        var fog = fx.HeightFog;
        var pt = fx.Particles;
        var s = fx.GodRays;
        var bf = fx.BloomFlare;
        var dof = fx.BokehDof;
        var cg = fx.ColorGrade;
        var eh = fx.EngineHooks;
        var sl = fx.ShaderLights;
        var gi = fx.Ssgi;
        var ds = fx.DropShadow;
        var st = fx.Status;
        var host = session.PostFxHost;
        return new JsonObject
        {
            ["message"] = message,
            ["gposing"] = session.GPose.IsGPosing,
            ["bypass"] = fx.Bypass,
            ["activeCount"] = fx.ActiveCount,
            ["depthLight"] = new JsonObject
            {
                ["enabled"] = dl.Enabled,
                ["aoEnabled"] = dl.AoEnabled,
                ["aoStrength"] = Finite(dl.AoStrength),
                ["aoRadiusMeters"] = Finite(dl.AoRadiusMeters),
                ["aoThicknessMeters"] = Finite(dl.AoThicknessMeters),
                ["aoQuality"] = dl.AoQuality.ToString(),
                ["aoFadeStartMeters"] = Finite(dl.AoFadeStartMeters),
                ["aoFadeEndMeters"] = Finite(dl.AoFadeEndMeters),
                ["aoProtectHighlights"] = Finite(dl.AoProtectHighlights),
                ["aoColoredBounce"] = dl.AoColoredBounce,
                ["aoHairAmount"] = Finite(dl.AoHairAmount),
                // Frames in the AO history and whether the last drawn frame started it over: a still camera should climb.
                ["aoAccumulatedFrames"] = st.AoAccumulatedFrames,
                ["aoHistoryReset"] = st.AoHistoryReset,
                // Debug prototype: the setting, and what the render thread made of it since the mode last changed.
                ["aoMidFrame"] = dl.AoMidFrame.ToString(),
                ["aoMidFrameStatus"] = st.AoMidFrame is { } mid
                    ? new JsonObject
                    {
                        ["mode"] = mid.Mode.ToString(),
                        ["frames"] = mid.Frames,
                        ["validated"] = mid.Validated,
                        ["mismatches"] = mid.Mismatches,
                        ["fellBack"] = mid.FellBack,
                        ["gameAoWidth"] = mid.GameAoWidth,
                        ["gameAoHeight"] = mid.GameAoHeight,
                        ["gameAoFormat"] = mid.GameAoFormat,
                        ["latched"] = mid.Latched,
                        ["problem"] = mid.Problem,
                    }
                    : null,
                ["rimEnabled"] = dl.RimEnabled,
                ["rimIntensity"] = Finite(dl.RimIntensity),
                ["debugView"] = dl.DebugView.ToString(),
            },
            ["backdrop"] = new JsonObject
            {
                ["enabled"] = bd.Enabled,
                ["mode"] = bd.Mode.ToString(),
                ["cutoffMeters"] = Finite(bd.CutoffMeters),
                ["featherMeters"] = Finite(bd.FeatherMeters),
                ["opacity"] = Finite(bd.Opacity),
                ["imageFile"] = bd.ImageFile,
                ["imageLoaded"] = host.LastBackdropImageLoaded,
                ["problem"] = host.LastBackdropProblem,
                ["debugView"] = bd.DebugView.ToString(),
            },
            ["fog"] = new JsonObject
            {
                ["enabled"] = fog.Enabled,
                ["density"] = Finite(fog.Density),
                ["heightDensity"] = Finite(fog.HeightDensity),
                ["floorY"] = Finite(fog.FloorY),
                ["heightFalloff"] = Finite(fog.HeightFalloff),
                ["maxOpacity"] = Finite(fog.MaxOpacity),
                ["lightScatterStrength"] = Finite(fog.LightScatterStrength),
                ["linkLights"] = fog.LinkLights,
                ["debugView"] = fog.DebugView.ToString(),
            },
            ["particles"] = new JsonObject
            {
                ["enabled"] = pt.Enabled,
                ["style"] = pt.Style.ToString(),
                ["anchor"] = pt.Anchor.ToString(),
                ["count"] = pt.Count,
                ["size"] = Finite(pt.Size),
                ["opacity"] = Finite(pt.Opacity),
                ["freezeTime"] = pt.FreezeTime,
                ["spriteFile"] = pt.SpriteFile,
                ["problem"] = host.LastParticleProblem,
                ["debugView"] = pt.DebugView.ToString(),
            },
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
            ["bloom"] = new JsonObject
            {
                ["enabled"] = bf.Enabled,
                ["intensity"] = Finite(bf.Intensity),
                ["threshold"] = Finite(bf.Threshold),
                ["radius"] = Finite(bf.Radius),
                ["halation"] = Finite(bf.Halation),
                ["proMist"] = Finite(bf.ProMist),
                ["enableFlares"] = bf.EnableFlares,
                ["flareIntensity"] = Finite(bf.FlareIntensity),
                ["flareLength"] = Finite(bf.FlareLength),
                ["flareGhosts"] = Finite(bf.FlareGhosts),
                ["debugView"] = bf.DebugView.ToString(),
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
            ["grade"] = new JsonObject
            {
                ["enabled"] = cg.Enabled,
                ["exposureEv"] = Finite(cg.ExposureEv),
                ["temperature"] = Finite(cg.Temperature),
                ["tint"] = Finite(cg.Tint),
                ["contrast"] = Finite(cg.Contrast),
                ["tonemap"] = cg.Tonemap.ToString(),
                ["lutFile"] = cg.LutFile,
                ["lutStrength"] = Finite(cg.LutStrength),
                ["lutLoaded"] = host.LastLutLoaded,
                ["lutSize"] = host.LastLutSize,
                ["problem"] = host.LastGradeProblem,
                ["grainAmount"] = Finite(cg.GrainAmount),
                ["vignetteAmount"] = Finite(cg.VignetteAmount),
                ["debugView"] = cg.DebugView.ToString(),
            },
            ["gbuffer"] = new JsonObject
            {
                ["enabled"] = eh.CaptureGBuffer,
                ["debugView"] = eh.GBufferDebugView.ToString(),
                ["active"] = st.GBufferActive,
                ["waiting"] = st.GBufferWaiting,
                ["width"] = st.GBufferWidth,
                ["height"] = st.GBufferHeight,
            },
            ["shaderLights"] = new JsonObject
            {
                ["enabled"] = sl.Enabled,
                ["includeNativeLights"] = sl.IncludeNativeLights,
                ["globalIntensity"] = Finite(sl.GlobalIntensity),
                ["lightCount"] = sl.Lights.Length,
                ["activeLightCount"] = sl.Lights.Count(l => l.Enabled),
                ["debugView"] = sl.DebugView.ToString(),
            },
            ["ssgi"] = new JsonObject
            {
                ["enabled"] = gi.Enabled,
                ["intensity"] = Finite(gi.Intensity),
                ["radiusMeters"] = Finite(gi.RadiusMeters),
                ["saturation"] = Finite(gi.Saturation),
                ["debugView"] = gi.DebugView.ToString(),
            },
            ["dropShadow"] = new JsonObject
            {
                ["enabled"] = ds.Enabled,
                ["color"] = Floats(ds.Color),
                ["opacity"] = Finite(ds.Opacity),
                ["angle"] = Finite(ds.AngleDegrees),
                ["distance"] = Finite(ds.DistanceMeters),
                ["softness"] = Finite(ds.SoftnessMeters),
                ["outline"] = Finite(ds.OutlineMeters),
                ["margin"] = Finite(ds.MarginMeters),
                ["floorOffset"] = Finite(ds.FloorOffsetMeters),
                ["behindSubjectOnly"] = ds.BehindSubjectOnly,
                ["debugView"] = ds.DebugView.ToString(),
                ["boxCount"] = host.LastDropShadowBoxCount,
                ["problem"] = host.LastDropShadowProblem,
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
            .Where(e => e.IsBackbufferRtv0 || e.IsDepthDsv || e.TriggeredHere || e.NumViews >= 2 || e.Rtv0Format == 10 || e.Rtv0Format == 26 || e.Index > t.TotalOmCalls - 45)
            .Select(e => (JsonNode)$"#{e.Index}: views={e.NumViews} rtv0=0x{e.Rtv0Tex:X} dsv=0x{e.DsvTex:X} size={e.Rtv0Width}x{e.Rtv0Height} fmt=[{e.Rtv0Format},{e.Rtv1Format},{e.Rtv2Format},{e.Rtv3Format}] bind=0x{e.Rtv0BindFlags:X}{(e.IsBackbufferRtv0 ? " [BB]" : "")}{(e.IsDepthDsv ? " [DEPTH]" : "")}{(e.TriggeredHere ? " [RAN]" : "")}")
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
            ["gbufferSamples"] = new JsonArray(t.GBufferSamples.Select(s => (JsonNode)s).ToArray()),
            ["normalProbe"] = t.NormalProbe is { } np ? new JsonObject
            {
                ["valid"] = np.Valid,
                ["inferredSpace"] = np.InferredSpace,
                ["dotView"] = Finite(np.DotView),
                ["dotWorld"] = Finite(np.DotWorld),
                ["dotCamBack"] = Finite(np.DotCamBack),
                ["rawNormal"] = Floats(np.RawNormal),
                ["depthNormalView"] = Floats(np.DepthNormalView),
                ["depthNormalWorld"] = Floats(np.DepthNormalWorld),
                ["cameraForwardWorld"] = Floats(np.CameraForwardWorld),
                ["note"] = np.Note,
            } : null,
        };
    }

    private static EngineHooksSettings ReadEngineHooksSettings(JsonObject? gbufObj, EngineHooksSettings current)
    {
        var next = current;
        if (gbufObj != null)
        {
            var gbufDbg = next.GBufferDebugView;
            if (String(gbufObj, "debugView") is { } dbgText && !Enum.TryParse(dbgText, ignoreCase: true, out gbufDbg))
                throw new ArgumentException($"Unknown gbuffer.debugView '{dbgText}'.");
            var capGbuf = gbufObj["enabled"] is JsonValue gv && gv.TryGetValue<bool>(out var gb) ? gb : next.CaptureGBuffer;
            next = next with { CaptureGBuffer = capGbuf, GBufferDebugView = gbufDbg };
        }
        return next;
    }

    private static ShaderLightsSettings ReadShaderLightsSettings(JsonObject obj, ShaderLightsSettings current)
    {
        var dbg = current.DebugView;
        if (String(obj, "debugView") is { } dbgText && !Enum.TryParse(dbgText, ignoreCase: true, out dbg))
            throw new ArgumentException($"Unknown shaderLights.debugView '{dbgText}'.");

        bool BoolArg(string key, bool fallback) => obj[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;
        float FloatArg(string key, float fallback) => obj[key] is JsonValue v && v.TryGetValue<double>(out var d) ? (float)d : fallback;

        var lights = current.Lights;
        if (obj["lights"] is JsonArray arr)
        {
            var parsed = new List<ShaderLightItem>();
            foreach (var elem in arr)
            {
                if (elem is not JsonObject lo || parsed.Count >= ShaderLightsSettings.MaxLights)
                    continue;
                var ltype = ShaderLightType.Point;
                if (String(lo, "type") is { } tStr && !Enum.TryParse(tStr, ignoreCase: true, out ltype))
                    throw new ArgumentException($"Unknown shaderLights light type '{tStr}'.");

                var pos = System.Numerics.Vector3.Zero;
                if (lo["position"] is JsonArray pa && pa.Count >= 3 &&
                    pa[0] is JsonValue p0 && p0.TryGetValue<double>(out var px) &&
                    pa[1] is JsonValue p1 && p1.TryGetValue<double>(out var py) &&
                    pa[2] is JsonValue p2 && p2.TryGetValue<double>(out var pz))
                    pos = new((float)px, (float)py, (float)pz);

                var col = System.Numerics.Vector3.One;
                if (lo["color"] is JsonArray ca && ca.Count >= 3 &&
                    ca[0] is JsonValue c0 && c0.TryGetValue<double>(out var cr) &&
                    ca[1] is JsonValue c1 && c1.TryGetValue<double>(out var cg) &&
                    ca[2] is JsonValue c2 && c2.TryGetValue<double>(out var cb))
                    col = new((float)cr, (float)cg, (float)cb);

                parsed.Add(new ShaderLightItem
                {
                    Id = String(lo, "id") ?? Guid.NewGuid().ToString("N")[..6],
                    Name = String(lo, "name") ?? $"Light {parsed.Count + 1}",
                    Enabled = lo["enabled"] is JsonValue ev && ev.TryGetValue<bool>(out var eb) ? eb : true,
                    Type = ltype,
                    Position = pos,
                    Color = col,
                    Intensity = lo["intensity"] is JsonValue iv && iv.TryGetValue<double>(out var ivd) ? (float)ivd : 3f,
                    Range = lo["range"] is JsonValue rv && rv.TryGetValue<double>(out var rvd) ? (float)rvd : 8f,
                    CastShadows = lo["castShadows"] is JsonValue sv && sv.TryGetValue<bool>(out var sb) ? sb : true,
                });
            }
            lights = parsed.ToArray();
        }

        return current with
        {
            Enabled = BoolArg("enabled", current.Enabled),
            IncludeNativeLights = BoolArg("includeNativeLights", current.IncludeNativeLights),
            GlobalIntensity = FloatArg("globalIntensity", current.GlobalIntensity),
            ShadowStrength = FloatArg("shadowStrength", current.ShadowStrength),
            SssWrap = FloatArg("sssWrap", current.SssWrap),
            DebugView = dbg,
            Lights = lights,
        };
    }

    private static SsgiSettings ReadSsgiSettings(JsonObject obj, SsgiSettings current)
    {
        if (String(obj, "preset") is { } presetName)
            current = SsgiPresets.Apply(current, presetName) ?? throw new ArgumentException($"Unknown SSGI preset '{presetName}'.");
        var dbg = current.DebugView;
        if (String(obj, "debugView") is { } dbgText && !Enum.TryParse(dbgText, ignoreCase: true, out dbg))
            throw new ArgumentException($"Unknown ssgi.debugView '{dbgText}'.");
        bool BoolArg(string key, bool fallback) => obj[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;
        float FloatArg(string key, float fallback) => obj[key] is JsonValue v && v.TryGetValue<double>(out var d) ? (float)d : fallback;
        return current with
        {
            Enabled = BoolArg("enabled", current.Enabled),
            Intensity = FloatArg("intensity", current.Intensity),
            RadiusMeters = FloatArg("radiusMeters", current.RadiusMeters),
            Saturation = FloatArg("saturation", current.Saturation),
            Directions = Int(obj, "directions") ?? current.Directions,
            Steps = Int(obj, "steps") ?? current.Steps,
            DebugView = dbg,
        };
    }

    private static DropShadowSettings ReadDropShadowSettings(JsonObject obj, DropShadowSettings current)
    {
        var dbg = current.DebugView;
        if (String(obj, "debugView") is { } dbgText && (!Enum.TryParse(dbgText, ignoreCase: true, out dbg) || !Enum.IsDefined(dbg)))
            throw new ArgumentException($"Unknown dropShadow.debugView '{dbgText}'.");
        bool BoolArg(string key, bool fallback) => obj[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;
        float FloatArg(string key, float fallback) => obj[key] is JsonValue v && v.TryGetValue<double>(out var d) ? (float)d : fallback;

        var color = current.Color;
        if (obj["color"] is JsonArray c && c.Count >= 3 &&
            c[0] is JsonValue c0 && c0.TryGetValue<double>(out var r) &&
            c[1] is JsonValue c1 && c1.TryGetValue<double>(out var g) &&
            c[2] is JsonValue c2 && c2.TryGetValue<double>(out var bl))
            color = new System.Numerics.Vector3((float)r, (float)g, (float)bl);

        return current with
        {
            Enabled = BoolArg("enabled", current.Enabled),
            Color = color,
            Opacity = FloatArg("opacity", current.Opacity),
            AngleDegrees = FloatArg("angle", current.AngleDegrees),
            DistanceMeters = FloatArg("distance", current.DistanceMeters),
            SoftnessMeters = FloatArg("softness", current.SoftnessMeters),
            OutlineMeters = FloatArg("outline", current.OutlineMeters),
            MarginMeters = FloatArg("margin", current.MarginMeters),
            FloorOffsetMeters = FloatArg("floorOffset", current.FloorOffsetMeters),
            BehindSubjectOnly = BoolArg("behindSubjectOnly", current.BehindSubjectOnly),
            DebugView = dbg,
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

    private static BackdropSettings ReadBackdropSettings(JsonObject obj, BackdropSettings current)
    {
        if (String(obj, "preset") is { } presetName)
            current = BackdropPresets.Apply(current, presetName) ?? throw new ArgumentException($"Unknown backdrop preset '{presetName}'.");

        var mode = current.Mode;
        if (String(obj, "mode") is { } modeText && !Enum.TryParse(modeText, ignoreCase: true, out mode))
            throw new ArgumentException($"Unknown backdrop.mode '{modeText}'.");

        var fit = current.FitMode;
        if (String(obj, "fitMode") is { } fitText && !Enum.TryParse(fitText, ignoreCase: true, out fit))
            throw new ArgumentException($"Unknown backdrop.fitMode '{fitText}'.");

        var dbg = current.DebugView;
        if (String(obj, "debugView") is { } dbgText && !Enum.TryParse(dbgText, ignoreCase: true, out dbg))
            throw new ArgumentException($"Unknown backdrop.debugView '{dbgText}'.");

        bool BoolArg(string key, bool fallback) => obj[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;
        float FloatArg(string key, float fallback) => obj[key] is JsonValue v && v.TryGetValue<double>(out var d) ? (float)d : fallback;

        var top = current.TopColor;
        if (obj["topColor"] is JsonArray tc && tc.Count >= 3 &&
            tc[0] is JsonValue t0 && t0.TryGetValue<double>(out var tr) &&
            tc[1] is JsonValue t1 && t1.TryGetValue<double>(out var tg) &&
            tc[2] is JsonValue t2 && t2.TryGetValue<double>(out var tb))
            top = new System.Numerics.Vector3((float)tr, (float)tg, (float)tb);

        var bot = current.BottomColor;
        if (obj["bottomColor"] is JsonArray bc && bc.Count >= 3 &&
            bc[0] is JsonValue b0 && b0.TryGetValue<double>(out var br) &&
            bc[1] is JsonValue b1 && b1.TryGetValue<double>(out var bg) &&
            bc[2] is JsonValue b2 && b2.TryGetValue<double>(out var bb))
            bot = new System.Numerics.Vector3((float)br, (float)bg, (float)bb);

        return current with
        {
            Enabled = BoolArg("enabled", current.Enabled),
            Mode = mode,
            CutoffMeters = FloatArg("cutoffMeters", current.CutoffMeters),
            FeatherMeters = FloatArg("featherMeters", current.FeatherMeters),
            Opacity = FloatArg("opacity", current.Opacity),
            InvertMask = BoolArg("invertMask", current.InvertMask),
            TopColor = top,
            BottomColor = bot,
            Horizon = FloatArg("horizon", current.Horizon),
            RadialAmount = FloatArg("radialAmount", current.RadialAmount),
            SpillSuppression = FloatArg("spillSuppression", current.SpillSuppression),
            ImageFile = obj.ContainsKey("imageFile") ? String(obj, "imageFile") : current.ImageFile,
            FitMode = fit,
            ImageScale = FloatArg("imageScale", current.ImageScale),
            FollowCameraRoll = BoolArg("followCameraRoll", current.FollowCameraRoll),
            ImageExposure = FloatArg("imageExposure", current.ImageExposure),
            BgExposure = FloatArg("bgExposure", current.BgExposure),
            BgSaturation = FloatArg("bgSaturation", current.BgSaturation),
            BgTemperature = FloatArg("bgTemperature", current.BgTemperature),
            BgTint = FloatArg("bgTint", current.BgTint),
            DebugView = dbg,
        };
    }

    private static ColorGradeSettings ReadColorGradeSettings(JsonObject obj, ColorGradeSettings current)
    {
        if (String(obj, "preset") is { } presetName)
            current = ColorGradePresets.Apply(current, presetName) ?? throw new ArgumentException($"Unknown color grade preset '{presetName}'.");

        var tm = current.Tonemap;
        if (String(obj, "tonemap") is { } tmText && !Enum.TryParse(tmText, ignoreCase: true, out tm))
            throw new ArgumentException($"Unknown grade.tonemap '{tmText}'.");

        var dbg = current.DebugView;
        if (String(obj, "debugView") is { } dbgText && !Enum.TryParse(dbgText, ignoreCase: true, out dbg))
            throw new ArgumentException($"Unknown grade.debugView '{dbgText}'.");

        bool BoolArg(string key, bool fallback) => obj[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;
        float FloatArg(string key, float fallback) => obj[key] is JsonValue v && v.TryGetValue<double>(out var d) ? (float)d : fallback;

        return current with
        {
            Enabled = BoolArg("enabled", current.Enabled),
            ExposureEv = FloatArg("exposureEv", current.ExposureEv),
            Temperature = FloatArg("temperature", current.Temperature),
            Tint = FloatArg("tint", current.Tint),
            Contrast = FloatArg("contrast", current.Contrast),
            Shadows = FloatArg("shadows", current.Shadows),
            Midtones = FloatArg("midtones", current.Midtones),
            Highlights = FloatArg("highlights", current.Highlights),
            SplitStrength = FloatArg("splitStrength", current.SplitStrength),
            Vibrance = FloatArg("vibrance", current.Vibrance),
            Saturation = FloatArg("saturation", current.Saturation),
            Tonemap = tm,
            TonemapStrength = FloatArg("tonemapStrength", current.TonemapStrength),
            LutFile = obj.ContainsKey("lutFile") ? String(obj, "lutFile") : current.LutFile,
            LutStrength = FloatArg("lutStrength", current.LutStrength),
            ChromaticAberration = FloatArg("chromaticAberration", current.ChromaticAberration),
            GrainAmount = FloatArg("grainAmount", current.GrainAmount),
            GrainSize = FloatArg("grainSize", current.GrainSize),
            GrainColored = BoolArg("grainColored", current.GrainColored),
            GrainFreeze = BoolArg("grainFreeze", current.GrainFreeze),
            VignetteAmount = FloatArg("vignetteAmount", current.VignetteAmount),
            DebugView = dbg,
        };
    }

    private static HeightFogSettings ReadHeightFogSettings(JsonObject obj, HeightFogSettings current)
    {
        if (String(obj, "preset") is { } presetName)
            current = HeightFogPresets.Apply(current, presetName) ?? throw new ArgumentException($"Unknown height fog preset '{presetName}'.");

        var dbg = current.DebugView;
        if (String(obj, "debugView") is { } dbgText && !Enum.TryParse(dbgText, ignoreCase: true, out dbg))
            throw new ArgumentException($"Unknown fog.debugView '{dbgText}'.");

        bool BoolArg(string key, bool fallback) => obj[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;
        float FloatArg(string key, float fallback) => obj[key] is JsonValue v && v.TryGetValue<double>(out var d) ? (float)d : fallback;

        return current with
        {
            Enabled = BoolArg("enabled", current.Enabled),
            Density = FloatArg("density", current.Density),
            HeightDensity = FloatArg("heightDensity", current.HeightDensity),
            MaxOpacity = FloatArg("maxOpacity", current.MaxOpacity),
            FloorY = FloatArg("floorY", current.FloorY),
            HeightFalloff = FloatArg("heightFalloff", current.HeightFalloff),
            StartDistance = FloatArg("startDistance", current.StartDistance),
            FarFogCap = FloatArg("farFogCap", current.FarFogCap),
            LightScatterStrength = FloatArg("lightScatterStrength", current.LightScatterStrength),
            Anisotropy = FloatArg("anisotropy", current.Anisotropy),
            LinkLights = BoolArg("linkLights", current.LinkLights),
            NoiseAmount = FloatArg("noiseAmount", current.NoiseAmount),
            NoiseScale = FloatArg("noiseScale", current.NoiseScale),
            FreezeNoise = BoolArg("freezeNoise", current.FreezeNoise),
            NoisePhase = FloatArg("noisePhase", current.NoisePhase),
            DebugView = dbg,
        };
    }

    private static BloomFlareSettings ReadBloomFlareSettings(JsonObject obj, BloomFlareSettings current)
    {
        if (String(obj, "preset") is { } presetName)
            current = BloomFlarePresets.Apply(current, presetName) ?? throw new ArgumentException($"Unknown bloom preset '{presetName}'.");

        var dbg = current.DebugView;
        if (String(obj, "debugView") is { } dbgText && !Enum.TryParse(dbgText, ignoreCase: true, out dbg))
            throw new ArgumentException($"Unknown bloom.debugView '{dbgText}'.");

        bool BoolArg(string key, bool fallback) => obj[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;
        float FloatArg(string key, float fallback) => obj[key] is JsonValue v && v.TryGetValue<double>(out var d) ? (float)d : fallback;

        return current with
        {
            Enabled = BoolArg("enabled", current.Enabled),
            Intensity = FloatArg("intensity", current.Intensity),
            Threshold = FloatArg("threshold", current.Threshold),
            SoftKnee = FloatArg("softKnee", current.SoftKnee),
            Radius = FloatArg("radius", current.Radius),
            Halation = FloatArg("halation", current.Halation),
            ProMist = FloatArg("proMist", current.ProMist),
            EnableFlares = BoolArg("enableFlares", current.EnableFlares),
            FlareIntensity = FloatArg("flareIntensity", current.FlareIntensity),
            FlareLength = FloatArg("flareLength", current.FlareLength),
            FlareThickness = FloatArg("flareThickness", current.FlareThickness),
            FlareAngleDegrees = FloatArg("flareAngleDegrees", current.FlareAngleDegrees),
            FlareGhosts = FloatArg("flareGhosts", current.FlareGhosts),
            FlareUseLightColor = BoolArg("flareUseLightColor", current.FlareUseLightColor),
            FlareOcclusionTolerance = FloatArg("flareOcclusionTolerance", current.FlareOcclusionTolerance),
            DebugView = dbg,
        };
    }

    private static DepthLightingSettings ReadDepthLightingSettings(JsonObject obj, DepthLightingSettings current)
    {
        if (String(obj, "preset") is { } presetName)
            current = DepthLightingPresets.Apply(current, presetName) ?? throw new ArgumentException($"Unknown depthLight preset '{presetName}'.");

        var dbg = current.DebugView;
        if (String(obj, "debugView") is { } dbgText && !Enum.TryParse(dbgText, ignoreCase: true, out dbg))
            throw new ArgumentException($"Unknown depthLight.debugView '{dbgText}'.");

        var quality = current.AoQuality;
        if (String(obj, "aoQuality") is { } qText && (!Enum.TryParse(qText, ignoreCase: true, out quality) || !Enum.IsDefined(quality)))
            throw new ArgumentException($"Unknown depthLight.aoQuality '{qText}': Performance, Balanced or Quality.");

        var midFrame = current.AoMidFrame;
        if (String(obj, "aoMidFrame") is { } mfText && (!Enum.TryParse(mfText, ignoreCase: true, out midFrame) || !Enum.IsDefined(midFrame)))
            throw new ArgumentException($"Unknown depthLight.aoMidFrame '{mfText}': Off, Replace or Multiply.");

        bool BoolArg(string key, bool fallback) => obj[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;
        float FloatArg(string key, float fallback) => obj[key] is JsonValue v && v.TryGetValue<double>(out var d) ? (float)d : fallback;

        return current with
        {
            Enabled = BoolArg("enabled", current.Enabled),
            AoEnabled = BoolArg("aoEnabled", current.AoEnabled),
            AoStrength = FloatArg("aoStrength", current.AoStrength),
            AoRadiusMeters = FloatArg("aoRadiusMeters", current.AoRadiusMeters),
            AoThicknessMeters = FloatArg("aoThicknessMeters", current.AoThicknessMeters),
            AoQuality = quality,
            AoFadeStartMeters = FloatArg("aoFadeStartMeters", current.AoFadeStartMeters),
            AoFadeEndMeters = FloatArg("aoFadeEndMeters", current.AoFadeEndMeters),
            AoProtectHighlights = FloatArg("aoProtectHighlights", current.AoProtectHighlights),
            AoColoredBounce = BoolArg("aoColoredBounce", current.AoColoredBounce),
            AoHairAmount = FloatArg("aoHairAmount", current.AoHairAmount),
            AoMidFrame = midFrame,
            RimEnabled = BoolArg("rimEnabled", current.RimEnabled),
            RimIntensity = FloatArg("rimIntensity", current.RimIntensity),
            RimPower = FloatArg("rimPower", current.RimPower),
            RimAngleDegrees = FloatArg("rimAngleDegrees", current.RimAngleDegrees),
            RimLinkBrightestLight = BoolArg("rimLinkBrightestLight", current.RimLinkBrightestLight),
            DebugView = dbg,
        };
    }

    private static ParticleSettings ReadParticleSettings(JsonObject obj, ParticleSettings current)
    {
        if (String(obj, "preset") is { } presetName)
            current = ParticlePresets.Apply(current, presetName) ?? throw new ArgumentException($"Unknown particles preset '{presetName}'.");

        var style = current.Style;
        if (String(obj, "style") is { } stText && !Enum.TryParse(stText, ignoreCase: true, out style))
            throw new ArgumentException($"Unknown particles.style '{stText}'.");

        var anchor = current.Anchor;
        if (String(obj, "anchor") is { } ancText && !Enum.TryParse(ancText, ignoreCase: true, out anchor))
            throw new ArgumentException($"Unknown particles.anchor '{ancText}'.");

        var dbg = current.DebugView;
        if (String(obj, "debugView") is { } dbgText && !Enum.TryParse(dbgText, ignoreCase: true, out dbg))
            throw new ArgumentException($"Unknown particles.debugView '{dbgText}'.");

        bool BoolArg(string key, bool fallback) => obj[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;
        float FloatArg(string key, float fallback) => obj[key] is JsonValue v && v.TryGetValue<double>(out var d) ? (float)d : fallback;

        return current with
        {
            Enabled = BoolArg("enabled", current.Enabled),
            Style = style,
            Anchor = anchor,
            Count = Int(obj, "count") ?? current.Count,
            Size = FloatArg("size", current.Size),
            Opacity = FloatArg("opacity", current.Opacity),
            Speed = FloatArg("speed", current.Speed),
            Swirl = FloatArg("swirl", current.Swirl),
            DepthSoftness = FloatArg("depthSoftness", current.DepthSoftness),
            Brightness = FloatArg("brightness", current.Brightness),
            Additive = BoolArg("additive", current.Additive),
            FreezeTime = BoolArg("freezeTime", current.FreezeTime),
            TimePhase = FloatArg("timePhase", current.TimePhase),
            SpriteFile = obj.ContainsKey("spriteFile") ? String(obj, "spriteFile") : current.SpriteFile,
            DebugView = dbg,
        };
    }
}
